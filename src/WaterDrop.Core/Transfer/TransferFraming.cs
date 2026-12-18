using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Hashing;
using System.Net.Sockets;
using System.Text.Json;

namespace WaterDrop.Core.Transfer;

internal enum FrameType : byte
{
    Offer = 1,
    OfferResponse = 2,
    Directory = 3,
    FileHeader = 4,
    FileChunk = 5,
    FileCommit = 6,
    TransferComplete = 7,
    TransferError = 8,
    Cancel = 9
}

internal sealed record OfferResponsePayload(bool Accepted, string? Reason);

internal sealed record DirectoryPayload(string RelativePath);

internal sealed record FileHeaderPayload(string RelativePath, long SizeBytes, DateTimeOffset LastWriteTimeUtc);

internal sealed record FileCommitPayload(string XxHash64Hex);

internal sealed record TransferErrorPayload(string Message);

internal sealed class TransferMetricsTracker
{
    private readonly long _startTimestamp = Stopwatch.GetTimestamp();
    private long _lastSampleTimestamp;
    private long _lastSampleBytes;

    public TransferMetricsTracker()
    {
        _lastSampleTimestamp = _startTimestamp;
        StartedUtc = DateTimeOffset.UtcNow;
    }

    public DateTimeOffset StartedUtc { get; }
    public double PeakSpeedBytesPerSecond { get; private set; }
    public double MinSpeedBytesPerSecond { get; private set; }

    public TransferProgress CreateProgress(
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
        string? message = null)
    {
        long now = Stopwatch.GetTimestamp();
        TimeSpan elapsed = Stopwatch.GetElapsedTime(_startTimestamp, now);
        double elapsedSeconds = elapsed.TotalSeconds;
        double averageSpeed = elapsedSeconds > 0.02 && bytesTransferred > 0
            ? bytesTransferred / elapsedSeconds
            : 0.0;

        double sampleSeconds = Stopwatch.GetElapsedTime(_lastSampleTimestamp, now).TotalSeconds;
        long deltaBytes = bytesTransferred - _lastSampleBytes;
        double currentSpeed = sampleSeconds >= 0.05 && deltaBytes >= 0
            ? deltaBytes / sampleSeconds
            : averageSpeed;

        if (sampleSeconds >= 0.15)
        {
            _lastSampleTimestamp = now;
            _lastSampleBytes = bytesTransferred;
        }

        if (state == TransferState.Transferring && currentSpeed > 0)
        {
            if (currentSpeed > PeakSpeedBytesPerSecond)
            {
                PeakSpeedBytesPerSecond = currentSpeed;
            }

            if (MinSpeedBytesPerSecond <= 0 || currentSpeed < MinSpeedBytesPerSecond)
            {
                MinSpeedBytesPerSecond = currentSpeed;
            }
        }
        else if (state == TransferState.Completed && averageSpeed > 0)
        {
            if (PeakSpeedBytesPerSecond <= 0 || averageSpeed > PeakSpeedBytesPerSecond)
            {
                PeakSpeedBytesPerSecond = averageSpeed;
            }

            if (MinSpeedBytesPerSecond <= 0 || averageSpeed < MinSpeedBytesPerSecond)
            {
                MinSpeedBytesPerSecond = averageSpeed;
            }

            currentSpeed = averageSpeed;
        }

        double speedForEta = currentSpeed > 1.0 ? currentSpeed : averageSpeed;
        TimeSpan? eta = null;
        if (state == TransferState.Completed)
        {
            eta = TimeSpan.Zero;
        }
        else if (speedForEta > 1.0 && totalBytes > bytesTransferred)
        {
            double remainingSeconds = (totalBytes - bytesTransferred) / speedForEta;
            eta = TimeSpan.FromSeconds(Math.Min(remainingSeconds, TimeSpan.FromDays(7).TotalSeconds));
        }

        return new TransferProgress
        {
            SessionId = sessionId,
            Direction = direction,
            PeerDeviceId = peerDeviceId,
            PeerDeviceName = peerDeviceName,
            State = state,
            BytesTransferred = bytesTransferred,
            TotalBytes = totalBytes,
            FilesCompleted = filesCompleted,
            TotalFiles = totalFiles,
            CurrentFileRelativePath = currentFile,
            SpeedBytesPerSecond = currentSpeed,
            AverageSpeedBytesPerSecond = averageSpeed,
            PeakSpeedBytesPerSecond = PeakSpeedBytesPerSecond,
            MinSpeedBytesPerSecond = MinSpeedBytesPerSecond,
            StartedUtc = StartedUtc,
            Elapsed = elapsed,
            EstimatedTimeRemaining = eta,
            Message = message
        };
    }
}

internal static class TransferFraming
{
    public const int FrameHeaderSize = 5;
    public const int MaxControlPayloadBytes = 1024 * 1024;
    public const int MaxChunkBytes = 2 * 1024 * 1024;

    private static readonly byte[] MagicBytes = "WDT1"u8.ToArray();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static async Task WritePreambleAsync(
        Stream stream,
        ProtocolCapabilities flags,
        CancellationToken cancellationToken)
    {
        byte[] preamble = new byte[10];
        MagicBytes.CopyTo(preamble, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(preamble.AsSpan(4, 2), WaterDropProtocol.ProtocolVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(preamble.AsSpan(6, 4), (uint)flags);
        await stream.WriteAsync(preamble, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<(ushort Version, ProtocolCapabilities Flags)> ReadPreambleAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        byte[] preamble = new byte[10];
        await stream.ReadExactlyAsync(preamble, cancellationToken).ConfigureAwait(false);

        if (!preamble.AsSpan(0, 4).SequenceEqual(MagicBytes))
        {
            throw new InvalidDataException("Invalid WaterDrop transfer preamble magic bytes.");
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(preamble.AsSpan(4, 2));
        if (version != WaterDropProtocol.ProtocolVersion)
        {
            throw new InvalidDataException($"Unsupported WaterDrop protocol version: {version}.");
        }

        ProtocolCapabilities flags = (ProtocolCapabilities)BinaryPrimitives.ReadUInt32LittleEndian(preamble.AsSpan(6, 4));
        return (version, flags);
    }

    public static async Task WriteJsonFrameAsync<T>(
        Stream stream,
        FrameType frameType,
        T payload,
        CancellationToken cancellationToken)
    {
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        await WriteFrameAsync(stream, frameType, jsonBytes, cancellationToken).ConfigureAwait(false);
    }

    public static async Task WriteFrameAsync(
        Stream stream,
        FrameType frameType,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken)
    {
        int totalLength = FrameHeaderSize + payload.Length;
        byte[] rented = ArrayPool<byte>.Shared.Rent(totalLength);
        try
        {
            rented[0] = (byte)frameType;
            BinaryPrimitives.WriteInt32LittleEndian(rented.AsSpan(1, 4), payload.Length);
            if (!payload.IsEmpty)
            {
                payload.Span.CopyTo(rented.AsSpan(FrameHeaderSize));
            }

            await stream.WriteAsync(rented.AsMemory(0, totalLength), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Writes a pre-framed buffer whose first 5 bytes are reserved for the frame header.
    /// </summary>
    public static async Task WritePreFramedChunkAsync(
        Stream stream,
        byte[] bufferWithReservedHeader,
        int payloadLength,
        CancellationToken cancellationToken)
    {
        bufferWithReservedHeader[0] = (byte)FrameType.FileChunk;
        BinaryPrimitives.WriteInt32LittleEndian(bufferWithReservedHeader.AsSpan(1, 4), payloadLength);
        await stream.WriteAsync(
            bufferWithReservedHeader.AsMemory(0, FrameHeaderSize + payloadLength),
            cancellationToken).ConfigureAwait(false);
    }

    public static async Task<(FrameType Type, byte[] Payload)> ReadFrameAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        byte[] header = new byte[FrameHeaderSize];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);

        FrameType type = (FrameType)header[0];
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1, 4));
        int maxAllowed = type == FrameType.FileChunk ? MaxChunkBytes : MaxControlPayloadBytes;

        if (length < 0 || length > maxAllowed)
        {
            throw new InvalidDataException($"Frame {type} length {length} is out of allowed bounds.");
        }

        if (length == 0)
        {
            return (type, []);
        }

        byte[] payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        return (type, payload);
    }

    public static async Task<(FrameType Type, int Length)> ReadFrameIntoBufferAsync(
        Stream stream,
        byte[] headerBuffer,
        byte[] reusablePayloadBuffer,
        CancellationToken cancellationToken)
    {
        await stream.ReadExactlyAsync(headerBuffer.AsMemory(0, FrameHeaderSize), cancellationToken).ConfigureAwait(false);

        FrameType type = (FrameType)headerBuffer[0];
        int length = BinaryPrimitives.ReadInt32LittleEndian(headerBuffer.AsSpan(1, 4));
        int maxAllowed = type == FrameType.FileChunk ? MaxChunkBytes : MaxControlPayloadBytes;

        if (length < 0 || length > maxAllowed || length > reusablePayloadBuffer.Length)
        {
            throw new InvalidDataException($"Frame {type} length {length} is out of allowed bounds.");
        }

        if (length > 0)
        {
            await stream.ReadExactlyAsync(reusablePayloadBuffer.AsMemory(0, length), cancellationToken)
                .ConfigureAwait(false);
        }

        return (type, length);
    }

    public static T DeserializeJson<T>(ReadOnlySpan<byte> payload)
    {
        T? value = JsonSerializer.Deserialize<T>(payload, JsonOptions);
        return value ?? throw new InvalidDataException($"Failed to deserialize {typeof(T).Name} payload.");
    }

    public static string FormatHashHex(XxHash64 hasher) =>
        Convert.ToHexStringLower(hasher.GetCurrentHash());

    public static void ConfigureTcpSocket(Socket socket)
    {
        socket.NoDelay = true;
        socket.SendBufferSize = WaterDropProtocol.DefaultSocketBufferSize;
        socket.ReceiveBufferSize = WaterDropProtocol.DefaultSocketBufferSize;
    }

    public static TransferProgress CreateStaticProgress(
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
        string? message = null) =>
        new()
        {
            SessionId = sessionId,
            Direction = direction,
            PeerDeviceId = peerDeviceId,
            PeerDeviceName = peerDeviceName,
            State = state,
            BytesTransferred = bytesTransferred,
            TotalBytes = totalBytes,
            FilesCompleted = filesCompleted,
            TotalFiles = totalFiles,
            CurrentFileRelativePath = currentFile,
            Message = message
        };
}
