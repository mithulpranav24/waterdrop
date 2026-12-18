using System.Buffers;
using System.Diagnostics;
using System.IO.Hashing;
using System.Net;
using System.Net.Sockets;

namespace WaterDrop.Core.Transfer;

/// <summary>
/// Direct TCP client for sending batches of files and directories to a remote WaterDrop peer.
/// </summary>
public sealed class TcpTransferClient
{
    private readonly Guid _localDeviceId;
    private readonly string _localDeviceName;

    /// <summary>
    /// Initializes a new transfer client identifying the local device.
    /// </summary>
    public TcpTransferClient(Guid localDeviceId, string localDeviceName)
    {
        if (localDeviceId == Guid.Empty)
        {
            throw new ArgumentException("Local DeviceId must be non-empty.", nameof(localDeviceId));
        }

        if (string.IsNullOrWhiteSpace(localDeviceName))
        {
            throw new ArgumentException("Local DeviceName cannot be empty.", nameof(localDeviceName));
        }

        _localDeviceId = localDeviceId;
        _localDeviceName = localDeviceName;
    }

    /// <summary>
    /// Connects to <paramref name="endpoint"/>, negotiates an offer, and streams all directories and files.
    /// </summary>
    public async Task<TransferResult> SendAsync(
        IPEndPoint endpoint,
        Guid remoteDeviceId,
        string remoteDeviceName,
        TransferBatch batch,
        IProgress<TransferProgress>? progress = null,
        Guid? sessionIdOverride = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(batch);

        Guid sessionId = sessionIdOverride is { } explicitId && explicitId != Guid.Empty
            ? explicitId
            : Guid.NewGuid();
        long bytesTransferred = 0;
        int filesCompleted = 0;
        string? currentFile = null;
        TransferMetricsTracker? tracker = null;

        using TcpClient tcpClient = new(AddressFamily.InterNetwork);
        await tcpClient.ConnectAsync(endpoint.Address, endpoint.Port, cancellationToken).ConfigureAwait(false);
        TransferFraming.ConfigureTcpSocket(tcpClient.Client);

        await using NetworkStream stream = tcpClient.GetStream();

        try
        {
            await TransferFraming.WritePreambleAsync(stream, ProtocolCapabilities.None, cancellationToken).ConfigureAwait(false);

            TransferOffer offer = new(
                sessionId,
                _localDeviceId,
                _localDeviceName,
                batch.Files.Count,
                batch.Directories.Count,
                batch.TotalBytes,
                batch.PreviewNames);

            progress?.Report(TransferFraming.CreateStaticProgress(
                sessionId,
                TransferDirection.Send,
                remoteDeviceId,
                remoteDeviceName,
                TransferState.PendingApproval,
                0,
                batch.TotalBytes,
                0,
                batch.Files.Count,
                null));

            await TransferFraming.WriteJsonFrameAsync(stream, FrameType.Offer, offer, cancellationToken)
                .ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

            (FrameType responseType, byte[] responsePayload) =
                await TransferFraming.ReadFrameAsync(stream, cancellationToken).ConfigureAwait(false);

            if (responseType == FrameType.TransferError)
            {
                TransferErrorPayload err = TransferFraming.DeserializeJson<TransferErrorPayload>(responsePayload);
                progress?.Report(TransferFraming.CreateStaticProgress(
                    sessionId,
                    TransferDirection.Send,
                    remoteDeviceId,
                    remoteDeviceName,
                    TransferState.Failed,
                    bytesTransferred,
                    batch.TotalBytes,
                    filesCompleted,
                    batch.Files.Count,
                    currentFile,
                    err.Message));
                return new TransferResult(sessionId, TransferState.Failed, bytesTransferred, filesCompleted, 0, err.Message);
            }

            if (responseType != FrameType.OfferResponse)
            {
                throw new InvalidDataException($"Unexpected frame {responseType} while waiting for OfferResponse.");
            }

            OfferResponsePayload decision = TransferFraming.DeserializeJson<OfferResponsePayload>(responsePayload);
            if (!decision.Accepted)
            {
                string declineMessage = decision.Reason ?? "Transfer declined by recipient.";
                progress?.Report(TransferFraming.CreateStaticProgress(
                    sessionId,
                    TransferDirection.Send,
                    remoteDeviceId,
                    remoteDeviceName,
                    TransferState.Declined,
                    0,
                    batch.TotalBytes,
                    0,
                    batch.Files.Count,
                    null,
                    declineMessage));
                return new TransferResult(sessionId, TransferState.Declined, 0, 0, 0, declineMessage);
            }

            tracker = new TransferMetricsTracker();
            long lastProgressTimestamp = Stopwatch.GetTimestamp();

            progress?.Report(tracker.CreateProgress(
                sessionId,
                TransferDirection.Send,
                remoteDeviceId,
                remoteDeviceName,
                TransferState.Transferring,
                0,
                batch.TotalBytes,
                0,
                batch.Files.Count,
                null));

            int directoriesSent = 0;
            foreach (TransferManifestDirectory directory in batch.Directories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await TransferFraming.WriteJsonFrameAsync(
                    stream,
                    FrameType.Directory,
                    new DirectoryPayload(directory.RelativePath),
                    cancellationToken).ConfigureAwait(false);
                directoriesSent++;
            }

            // Reserve the leading 5 bytes for the frame header so each chunk is sent in one WriteAsync syscall.
            byte[] framedBuffer = ArrayPool<byte>.Shared.Rent(TransferFraming.FrameHeaderSize + WaterDropProtocol.DefaultBufferSize);
            try
            {
                XxHash64 hasher = new();

                foreach (TransferManifestFile file in batch.Files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    currentFile = file.RelativePath;
                    hasher.Reset();

                    await TransferFraming.WriteJsonFrameAsync(
                        stream,
                        FrameType.FileHeader,
                        new FileHeaderPayload(file.RelativePath, file.SizeBytes, file.LastWriteTimeUtc),
                        cancellationToken).ConfigureAwait(false);

                    FileStreamOptions readOptions = new()
                    {
                        Mode = FileMode.Open,
                        Access = FileAccess.Read,
                        Share = FileShare.Read,
                        BufferSize = WaterDropProtocol.DefaultFileBufferSize,
                        Options = FileOptions.Asynchronous | FileOptions.SequentialScan
                    };

                    await using FileStream fileStream = new(file.SourcePath, readOptions);

                    long remaining = file.SizeBytes;
                    while (remaining > 0)
                    {
                        int toRead = (int)Math.Min(WaterDropProtocol.DefaultBufferSize, remaining);
                        int read = await fileStream.ReadAsync(
                            framedBuffer.AsMemory(TransferFraming.FrameHeaderSize, toRead),
                            cancellationToken).ConfigureAwait(false);
                        if (read == 0)
                        {
                            throw new EndOfStreamException($"Unexpected end of source file '{file.SourcePath}'.");
                        }

                        hasher.Append(framedBuffer.AsSpan(TransferFraming.FrameHeaderSize, read));
                        await TransferFraming.WritePreFramedChunkAsync(stream, framedBuffer, read, cancellationToken)
                            .ConfigureAwait(false);

                        remaining -= read;
                        bytesTransferred += read;

                        if (Stopwatch.GetElapsedTime(lastProgressTimestamp).TotalMilliseconds >= 150)
                        {
                            lastProgressTimestamp = Stopwatch.GetTimestamp();
                            progress?.Report(tracker.CreateProgress(
                                sessionId,
                                TransferDirection.Send,
                                remoteDeviceId,
                                remoteDeviceName,
                                TransferState.Transferring,
                                bytesTransferred,
                                batch.TotalBytes,
                                filesCompleted,
                                batch.Files.Count,
                                currentFile));
                        }
                    }

                    string hashHex = TransferFraming.FormatHashHex(hasher);
                    await TransferFraming.WriteJsonFrameAsync(
                        stream,
                        FrameType.FileCommit,
                        new FileCommitPayload(hashHex),
                        cancellationToken).ConfigureAwait(false);

                    filesCompleted++;
                    lastProgressTimestamp = Stopwatch.GetTimestamp();
                    progress?.Report(tracker.CreateProgress(
                        sessionId,
                        TransferDirection.Send,
                        remoteDeviceId,
                        remoteDeviceName,
                        TransferState.Transferring,
                        bytesTransferred,
                        batch.TotalBytes,
                        filesCompleted,
                        batch.Files.Count,
                        currentFile));
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(framedBuffer);
            }

            await TransferFraming.WriteFrameAsync(stream, FrameType.TransferComplete, ReadOnlyMemory<byte>.Empty, cancellationToken)
                .ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

            (FrameType ackType, byte[] ackPayload) =
                await TransferFraming.ReadFrameAsync(stream, cancellationToken).ConfigureAwait(false);

            if (ackType == FrameType.TransferError)
            {
                TransferErrorPayload err = TransferFraming.DeserializeJson<TransferErrorPayload>(ackPayload);
                ReportTerminalProgress(progress, tracker, sessionId, TransferDirection.Send, remoteDeviceId, remoteDeviceName, TransferState.Failed, bytesTransferred, batch.TotalBytes, filesCompleted, batch.Files.Count, currentFile, err.Message);
                return new TransferResult(sessionId, TransferState.Failed, bytesTransferred, filesCompleted, directoriesSent, err.Message);
            }

            if (ackType == FrameType.Cancel)
            {
                const string cancelledMsg = "Transfer cancelled by recipient.";
                ReportTerminalProgress(progress, tracker, sessionId, TransferDirection.Send, remoteDeviceId, remoteDeviceName, TransferState.Cancelled, bytesTransferred, batch.TotalBytes, filesCompleted, batch.Files.Count, currentFile, cancelledMsg);
                return new TransferResult(sessionId, TransferState.Cancelled, bytesTransferred, filesCompleted, directoriesSent, cancelledMsg);
            }

            if (ackType != FrameType.TransferComplete)
            {
                throw new InvalidDataException($"Unexpected frame {ackType} while waiting for completion acknowledgement.");
            }

            ReportTerminalProgress(progress, tracker, sessionId, TransferDirection.Send, remoteDeviceId, remoteDeviceName, TransferState.Completed, bytesTransferred, batch.TotalBytes, filesCompleted, batch.Files.Count, null, null);
            return new TransferResult(sessionId, TransferState.Completed, bytesTransferred, filesCompleted, directoriesSent);
        }
        catch (OperationCanceledException)
        {
            await TrySendCancelAsync(stream).ConfigureAwait(false);
            ReportTerminalProgress(progress, tracker, sessionId, TransferDirection.Send, remoteDeviceId, remoteDeviceName, TransferState.Cancelled, bytesTransferred, batch.TotalBytes, filesCompleted, batch.Files.Count, currentFile, "Transfer cancelled.");
            return new TransferResult(sessionId, TransferState.Cancelled, bytesTransferred, filesCompleted, 0, "Transfer cancelled.");
        }
        catch (Exception ex) when (ex is IOException or SocketException or InvalidDataException or UnauthorizedAccessException)
        {
            ReportTerminalProgress(progress, tracker, sessionId, TransferDirection.Send, remoteDeviceId, remoteDeviceName, TransferState.Failed, bytesTransferred, batch.TotalBytes, filesCompleted, batch.Files.Count, currentFile, ex.Message);
            return new TransferResult(sessionId, TransferState.Failed, bytesTransferred, filesCompleted, 0, ex.Message);
        }
    }

    private static void ReportTerminalProgress(
        IProgress<TransferProgress>? progress,
        TransferMetricsTracker? tracker,
        Guid sessionId,
        TransferDirection direction,
        Guid peerDeviceId,
        string peerDeviceName,
        TransferState state,
        long bytesTransferred,
        long totalBytes,
        int filesCompleted,
        int totalFiles,
        string? currentFile,
        string? message)
    {
        if (progress is null)
        {
            return;
        }

        TransferProgress report = tracker is not null
            ? tracker.CreateProgress(sessionId, direction, peerDeviceId, peerDeviceName, state, bytesTransferred, totalBytes, filesCompleted, totalFiles, currentFile, message)
            : TransferFraming.CreateStaticProgress(sessionId, direction, peerDeviceId, peerDeviceName, state, bytesTransferred, totalBytes, filesCompleted, totalFiles, currentFile, message);

        progress.Report(report);
    }

    private static async Task TrySendCancelAsync(NetworkStream stream)
    {
        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromMilliseconds(500));
            await TransferFraming.WriteFrameAsync(stream, FrameType.Cancel, ReadOnlyMemory<byte>.Empty, timeout.Token)
                .ConfigureAwait(false);
            await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort cancel notification during teardown.
        }
    }
}
