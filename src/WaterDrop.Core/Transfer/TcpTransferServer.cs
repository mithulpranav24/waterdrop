using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Hashing;
using System.Net;
using System.Net.Sockets;

namespace WaterDrop.Core.Transfer;

/// <summary>
/// Direct TCP server accepting incoming WaterDrop transfer offers and verifying streaming XxHash64 checksums.
/// </summary>
public sealed class TcpTransferServer : IAsyncDisposable
{
    private readonly ushort _listenPort;
    private readonly Func<TransferOffer, CancellationToken, Task<TransferDecision>> _authorizationHandler;
    private readonly IProgress<TransferProgress>? _progress;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _activeSessions = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;

    /// <summary>
    /// Initializes a new TCP transfer server.
    /// </summary>
    public TcpTransferServer(
        ushort listenPort,
        Func<TransferOffer, CancellationToken, Task<TransferDecision>> authorizationHandler,
        IProgress<TransferProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(authorizationHandler);
        _listenPort = listenPort;
        _authorizationHandler = authorizationHandler;
        _progress = progress;
    }

    /// <summary>
    /// Gets the actual TCP port bound by the server after <see cref="Start"/>.
    /// </summary>
    public int BoundPort { get; private set; }

    /// <summary>
    /// Raised when a session finishes (completed, declined, cancelled, or failed).
    /// </summary>
    public event EventHandler<TransferResult>? TransferFinished;

    /// <summary>
    /// Requests cancellation of an active incoming transfer session by its session identifier.
    /// </summary>
    public bool CancelSession(Guid sessionId)
    {
        if (_activeSessions.TryGetValue(sessionId, out CancellationTokenSource? sessionCts))
        {
            sessionCts.Cancel();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Starts listening for incoming TCP transfer connections.
    /// </summary>
    public void Start()
    {
        if (_cts is not null)
        {
            return;
        }

        TcpListener listener = new(IPAddress.Any, _listenPort);
        listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        listener.Start();

        _listener = listener;
        BoundPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        _cts = new CancellationTokenSource();
        _acceptLoopTask = AcceptLoopAsync(listener, _cts.Token);
    }

    /// <summary>
    /// Stops accepting new transfers and cancels active incoming connections.
    /// </summary>
    public async Task StopAsync()
    {
        if (_cts is null)
        {
            return;
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        _listener?.Stop();
        _listener = null;

        if (_acceptLoopTask is not null)
        {
            await _acceptLoopTask.ConfigureAwait(false);
        }

        _cts.Dispose();
        _cts = null;
        _acceptLoopTask = null;
        BoundPort = 0;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                TcpClient client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                _ = Task.Run(() => HandleClientAsync(client, cancellationToken), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken serverCancellationToken)
    {
        using TcpClient ownedClient = client;
        TransferFraming.ConfigureTcpSocket(ownedClient.Client);
        await using NetworkStream stream = ownedClient.GetStream();

        Guid sessionId = Guid.Empty;
        Guid senderDeviceId = Guid.Empty;
        string senderName = "Unknown";
        long totalBytes = 0;
        int totalFiles = 0;
        long bytesReceived = 0;
        int filesCompleted = 0;
        int directoriesCreated = 0;
        string? currentFile = null;
        string? activePartFilePath = null;
        CancellationTokenSource? sessionCts = null;
        TransferMetricsTracker? tracker = null;

        byte[] headerBuffer = new byte[TransferFraming.FrameHeaderSize];
        byte[] payloadBuffer = ArrayPool<byte>.Shared.Rent(TransferFraming.MaxChunkBytes);

        try
        {
            await TransferFraming.ReadPreambleAsync(stream, serverCancellationToken).ConfigureAwait(false);

            (FrameType offerFrameType, int offerLength) =
                await TransferFraming.ReadFrameIntoBufferAsync(stream, headerBuffer, payloadBuffer, serverCancellationToken)
                    .ConfigureAwait(false);
            if (offerFrameType != FrameType.Offer)
            {
                throw new InvalidDataException($"Expected Offer frame, received {offerFrameType}.");
            }

            TransferOffer offer = TransferFraming.DeserializeJson<TransferOffer>(payloadBuffer.AsSpan(0, offerLength));
            sessionId = offer.SessionId;
            senderDeviceId = offer.SenderDeviceId;
            senderName = offer.SenderDeviceName;
            totalBytes = offer.TotalBytes;
            totalFiles = offer.TotalFiles;

            sessionCts = CancellationTokenSource.CreateLinkedTokenSource(serverCancellationToken);
            _activeSessions[sessionId] = sessionCts;
            CancellationToken sessionToken = sessionCts.Token;

            _progress?.Report(TransferFraming.CreateStaticProgress(
                sessionId,
                TransferDirection.Receive,
                senderDeviceId,
                senderName,
                TransferState.PendingApproval,
                0,
                totalBytes,
                0,
                totalFiles,
                null));

            TransferDecision decision = await _authorizationHandler(offer, sessionToken).ConfigureAwait(false);
            if (!decision.Accepted)
            {
                string declineReason = decision.DeclineReason ?? "Transfer declined by recipient.";
                await TransferFraming.WriteJsonFrameAsync(
                    stream,
                    FrameType.OfferResponse,
                    new OfferResponsePayload(false, declineReason),
                    sessionToken).ConfigureAwait(false);
                await stream.FlushAsync(sessionToken).ConfigureAwait(false);

                _progress?.Report(TransferFraming.CreateStaticProgress(
                    sessionId,
                    TransferDirection.Receive,
                    senderDeviceId,
                    senderName,
                    TransferState.Declined,
                    0,
                    totalBytes,
                    0,
                    totalFiles,
                    null,
                    declineReason));

                TransferFinished?.Invoke(this, new TransferResult(sessionId, TransferState.Declined, 0, 0, 0, declineReason));
                return;
            }

            if (string.IsNullOrWhiteSpace(decision.DestinationDirectory))
            {
                throw new InvalidOperationException("Accepted transfer decision must specify a destination directory.");
            }

            string destinationRoot = Path.GetFullPath(decision.DestinationDirectory);
            Directory.CreateDirectory(destinationRoot);
            EnsureSufficientDiskSpace(destinationRoot, totalBytes);

            await TransferFraming.WriteJsonFrameAsync(
                stream,
                FrameType.OfferResponse,
                new OfferResponsePayload(true, null),
                sessionToken).ConfigureAwait(false);
            await stream.FlushAsync(sessionToken).ConfigureAwait(false);

            tracker = new TransferMetricsTracker();
            long lastProgressTimestamp = Stopwatch.GetTimestamp();

            _progress?.Report(tracker.CreateProgress(
                sessionId,
                TransferDirection.Receive,
                senderDeviceId,
                senderName,
                TransferState.Transferring,
                0,
                totalBytes,
                0,
                totalFiles,
                null));

            while (true)
            {
                (FrameType frameType, int length) =
                    await TransferFraming.ReadFrameIntoBufferAsync(stream, headerBuffer, payloadBuffer, sessionToken)
                        .ConfigureAwait(false);

                if (frameType == FrameType.Directory)
                {
                    DirectoryPayload dir = TransferFraming.DeserializeJson<DirectoryPayload>(payloadBuffer.AsSpan(0, length));
                    string targetDir = TransferPathValidator.ResolveSafeDestinationPath(destinationRoot, dir.RelativePath);
                    Directory.CreateDirectory(targetDir);
                    directoriesCreated++;
                    continue;
                }

                if (frameType == FrameType.FileHeader)
                {
                    FileHeaderPayload header = TransferFraming.DeserializeJson<FileHeaderPayload>(payloadBuffer.AsSpan(0, length));
                    if (header.SizeBytes < 0)
                    {
                        throw new InvalidDataException($"Negative file size for '{header.RelativePath}'.");
                    }

                    currentFile = TransferPathValidator.NormalizeRelativePath(header.RelativePath);
                    string targetFilePath = TransferPathValidator.ResolveSafeDestinationPath(destinationRoot, currentFile);
                    string? parentDir = Path.GetDirectoryName(targetFilePath);
                    if (!string.IsNullOrWhiteSpace(parentDir))
                    {
                        Directory.CreateDirectory(parentDir);
                    }

                    string partFilePath = $"{targetFilePath}.{Guid.NewGuid():N}{WaterDropProtocol.PartialFileExtension}";
                    activePartFilePath = partFilePath;
                    bool committed = false;

                    try
                    {
                        XxHash64 hasher = new();
                        long fileBytesWritten = 0;

                        FileStreamOptions writeOptions = new()
                        {
                            Mode = FileMode.CreateNew,
                            Access = FileAccess.Write,
                            Share = FileShare.None,
                            BufferSize = WaterDropProtocol.DefaultFileBufferSize,
                            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                            PreallocationSize = header.SizeBytes > 0 ? header.SizeBytes : 0
                        };

                        await using (FileStream partStream = new(partFilePath, writeOptions))
                        {
                            while (true)
                            {
                                (FrameType dataFrameType, int dataLength) =
                                    await TransferFraming.ReadFrameIntoBufferAsync(stream, headerBuffer, payloadBuffer, sessionToken)
                                        .ConfigureAwait(false);

                                if (dataFrameType == FrameType.FileChunk)
                                {
                                    fileBytesWritten += dataLength;
                                    if (fileBytesWritten > header.SizeBytes)
                                    {
                                        throw new InvalidDataException(
                                            $"Received more bytes than declared for '{currentFile}'.");
                                    }

                                    ReadOnlyMemory<byte> chunkMem = payloadBuffer.AsMemory(0, dataLength);
                                    hasher.Append(chunkMem.Span);
                                    await partStream.WriteAsync(chunkMem, sessionToken).ConfigureAwait(false);
                                    bytesReceived += dataLength;

                                    if (Stopwatch.GetElapsedTime(lastProgressTimestamp).TotalMilliseconds >= 150)
                                    {
                                        lastProgressTimestamp = Stopwatch.GetTimestamp();
                                        _progress?.Report(tracker.CreateProgress(
                                            sessionId,
                                            TransferDirection.Receive,
                                            senderDeviceId,
                                            senderName,
                                            TransferState.Transferring,
                                            bytesReceived,
                                            totalBytes,
                                            filesCompleted,
                                            totalFiles,
                                            currentFile));
                                    }

                                    continue;
                                }

                                if (dataFrameType == FrameType.FileCommit)
                                {
                                    if (fileBytesWritten != header.SizeBytes)
                                    {
                                        throw new InvalidDataException(
                                            $"Size mismatch for '{currentFile}': expected {header.SizeBytes}, got {fileBytesWritten}.");
                                    }

                                    FileCommitPayload commit = TransferFraming.DeserializeJson<FileCommitPayload>(
                                        payloadBuffer.AsSpan(0, dataLength));
                                    string actualHash = TransferFraming.FormatHashHex(hasher);
                                    if (!string.Equals(actualHash, commit.XxHash64Hex, StringComparison.OrdinalIgnoreCase))
                                    {
                                        throw new InvalidDataException(
                                            $"Checksum mismatch for '{currentFile}'.");
                                    }

                                    await partStream.FlushAsync(sessionToken).ConfigureAwait(false);
                                    break;
                                }

                                if (dataFrameType == FrameType.Cancel)
                                {
                                    throw new OperationCanceledException("Transfer cancelled by sender.");
                                }

                                throw new InvalidDataException(
                                    $"Unexpected frame {dataFrameType} during file transfer for '{currentFile}'.");
                            }
                        }

                        CommitPartialFile(partFilePath, targetFilePath, header.LastWriteTimeUtc, decision.ConflictPolicy);
                        committed = true;
                        activePartFilePath = null;
                        filesCompleted++;

                        lastProgressTimestamp = Stopwatch.GetTimestamp();
                        _progress?.Report(tracker.CreateProgress(
                            sessionId,
                            TransferDirection.Receive,
                            senderDeviceId,
                            senderName,
                            TransferState.Transferring,
                            bytesReceived,
                            totalBytes,
                            filesCompleted,
                            totalFiles,
                            currentFile));
                    }
                    finally
                    {
                        if (!committed)
                        {
                            TryDeleteFile(partFilePath);
                            activePartFilePath = null;
                        }
                    }

                    continue;
                }

                if (frameType == FrameType.TransferComplete)
                {
                    await TransferFraming.WriteFrameAsync(
                        stream,
                        FrameType.TransferComplete,
                        ReadOnlyMemory<byte>.Empty,
                        sessionToken).ConfigureAwait(false);
                    await stream.FlushAsync(sessionToken).ConfigureAwait(false);

                    _progress?.Report(tracker.CreateProgress(
                        sessionId,
                        TransferDirection.Receive,
                        senderDeviceId,
                        senderName,
                        TransferState.Completed,
                        bytesReceived,
                        totalBytes,
                        filesCompleted,
                        totalFiles,
                        null));

                    TransferFinished?.Invoke(
                        this,
                        new TransferResult(sessionId, TransferState.Completed, bytesReceived, filesCompleted, directoriesCreated));
                    return;
                }

                if (frameType == FrameType.Cancel)
                {
                    throw new OperationCanceledException("Transfer cancelled by sender.");
                }

                throw new InvalidDataException($"Unexpected frame {frameType} in transfer session.");
            }
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(activePartFilePath);

            if (sessionId != Guid.Empty)
            {
                const string cancelMessage = "Transfer cancelled.";
                TransferProgress progress = tracker is not null
                    ? tracker.CreateProgress(sessionId, TransferDirection.Receive, senderDeviceId, senderName, TransferState.Cancelled, bytesReceived, totalBytes, filesCompleted, totalFiles, currentFile, cancelMessage)
                    : TransferFraming.CreateStaticProgress(sessionId, TransferDirection.Receive, senderDeviceId, senderName, TransferState.Cancelled, bytesReceived, totalBytes, filesCompleted, totalFiles, currentFile, cancelMessage);
                _progress?.Report(progress);
                TransferFinished?.Invoke(
                    this,
                    new TransferResult(sessionId, TransferState.Cancelled, bytesReceived, filesCompleted, directoriesCreated, cancelMessage));
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            TryDeleteFile(activePartFilePath);
            await TrySendErrorAsync(stream, ex.Message).ConfigureAwait(false);

            if (sessionId != Guid.Empty)
            {
                TransferProgress progress = tracker is not null
                    ? tracker.CreateProgress(sessionId, TransferDirection.Receive, senderDeviceId, senderName, TransferState.Failed, bytesReceived, totalBytes, filesCompleted, totalFiles, currentFile, ex.Message)
                    : TransferFraming.CreateStaticProgress(sessionId, TransferDirection.Receive, senderDeviceId, senderName, TransferState.Failed, bytesReceived, totalBytes, filesCompleted, totalFiles, currentFile, ex.Message);
                _progress?.Report(progress);
                TransferFinished?.Invoke(
                    this,
                    new TransferResult(sessionId, TransferState.Failed, bytesReceived, filesCompleted, directoriesCreated, ex.Message));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(payloadBuffer);

            if (sessionId != Guid.Empty)
            {
                _activeSessions.TryRemove(sessionId, out _);
            }

            sessionCts?.Dispose();
        }
    }

    private static void EnsureSufficientDiskSpace(string destinationRoot, long requiredBytes)
    {
        if (requiredBytes <= 0)
        {
            return;
        }

        string? root = Path.GetPathRoot(destinationRoot);
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        DriveInfo drive = new(root);
        if (drive.IsReady && drive.AvailableFreeSpace < requiredBytes)
        {
            throw new IOException(
                $"Insufficient free disk space on '{drive.Name}': need {requiredBytes} bytes, available {drive.AvailableFreeSpace} bytes.");
        }
    }

    private static void CommitPartialFile(
        string partFilePath,
        string targetFilePath,
        DateTimeOffset lastWriteTimeUtc,
        FileConflictPolicy conflictPolicy)
    {
        if (File.Exists(targetFilePath))
        {
            switch (conflictPolicy)
            {
                case FileConflictPolicy.Skip:
                    TryDeleteFile(partFilePath);
                    return;

                case FileConflictPolicy.Rename:
                    targetFilePath = TransferPathValidator.ResolveUniquePath(targetFilePath);
                    break;

                case FileConflictPolicy.Overwrite:
                    break;
            }
        }

        File.SetLastWriteTimeUtc(partFilePath, lastWriteTimeUtc.UtcDateTime);
        File.Move(partFilePath, targetFilePath, overwrite: conflictPolicy == FileConflictPolicy.Overwrite);
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore best-effort temp cleanup failures.
        }
    }

    private static async Task TrySendErrorAsync(NetworkStream stream, string message)
    {
        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromMilliseconds(500));
            await TransferFraming.WriteJsonFrameAsync(
                stream,
                FrameType.TransferError,
                new TransferErrorPayload(message),
                timeout.Token).ConfigureAwait(false);
            await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            // Peer socket may already be closed.
        }
    }
}
