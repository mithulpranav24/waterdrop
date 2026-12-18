using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using WaterDrop.Core.Transfer;
using Xunit;

namespace WaterDrop.Core.Tests;

public sealed class TcpTransferIntegrationTests : IDisposable
{
    private readonly string _rootDir;
    private readonly string _sourceDir;
    private readonly string _destDir;

    public TcpTransferIntegrationTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), $"waterdrop-xfer-{Guid.NewGuid():N}");
        _sourceDir = Path.Combine(_rootDir, "src");
        _destDir = Path.Combine(_rootDir, "dst");
        Directory.CreateDirectory(_sourceDir);
        Directory.CreateDirectory(_destDir);
    }

    [Fact]
    public async Task LoopbackTransferPreservesFilesNestedFoldersEmptyDirectoriesAndTimestamps()
    {
        string standaloneFile = Path.Combine(_sourceDir, "readme.txt");
        await File.WriteAllTextAsync(standaloneFile, "hello waterdrop");

        string folderRoot = Path.Combine(_sourceDir, "ProjectBundle");
        string nestedDir = Path.Combine(folderRoot, "docs", "assets");
        string emptyDir = Path.Combine(folderRoot, "empty-folder");
        Directory.CreateDirectory(nestedDir);
        Directory.CreateDirectory(emptyDir);

        string emptyFile = Path.Combine(folderRoot, "empty.bin");
        await File.WriteAllBytesAsync(emptyFile, []);

        string largeFile = Path.Combine(nestedDir, "payload.bin");
        byte[] largeBytes = RandomNumberGenerator.GetBytes((2 * 1024 * 1024) + 137);
        await File.WriteAllBytesAsync(largeFile, largeBytes);

        DateTimeOffset expectedTimestamp = new(2026, 5, 1, 12, 30, 0, TimeSpan.Zero);
        File.SetLastWriteTimeUtc(largeFile, expectedTimestamp.UtcDateTime);

        TransferBatch batch = TransferManifestBuilder.BuildFromPaths([standaloneFile, folderRoot]);
        List<TransferProgress> serverProgress = [];
        List<TransferProgress> clientProgress = [];

        await using TcpTransferServer server = new(
            0,
            (offer, _) => Task.FromResult(TransferDecision.Accept(_destDir)),
            new SyncProgress<TransferProgress>(serverProgress.Add));
        server.Start();

        Guid customSessionId = Guid.NewGuid();
        TcpTransferClient client = new(Guid.NewGuid(), "Sender-PC");
        TransferResult result = await client.SendAsync(
            new IPEndPoint(IPAddress.Loopback, server.BoundPort),
            Guid.NewGuid(),
            "Receiver-PC",
            batch,
            new SyncProgress<TransferProgress>(clientProgress.Add),
            customSessionId);

        Assert.Equal(customSessionId, result.SessionId);
        Assert.Equal(TransferState.Completed, result.State);
        Assert.Equal(3, result.FilesTransferred);
        Assert.Equal(4, result.DirectoriesCreated);
        Assert.Equal(batch.TotalBytes, result.BytesTransferred);

        Assert.Equal("hello waterdrop", await File.ReadAllTextAsync(Path.Combine(_destDir, "readme.txt")));
        Assert.True(Directory.Exists(Path.Combine(_destDir, "ProjectBundle", "empty-folder")));
        Assert.Empty(await File.ReadAllBytesAsync(Path.Combine(_destDir, "ProjectBundle", "empty.bin")));

        string receivedLargePath = Path.Combine(_destDir, "ProjectBundle", "docs", "assets", "payload.bin");
        Assert.Equal(largeBytes, await File.ReadAllBytesAsync(receivedLargePath));
        Assert.Equal(expectedTimestamp.UtcDateTime, File.GetLastWriteTimeUtc(receivedLargePath));

        Assert.Empty(Directory.EnumerateFiles(_destDir, $"*{WaterDropProtocol.PartialFileExtension}", SearchOption.AllDirectories));
        Assert.Contains(clientProgress, p => p.State == TransferState.Completed && p.ProgressPercentage == 100.0);
        Assert.Contains(serverProgress, p => p.State == TransferState.Completed);
    }

    [Fact]
    public async Task DeclinedOfferWritesNoFilesAndReportsDeclined()
    {
        string file = Path.Combine(_sourceDir, "secret.txt");
        await File.WriteAllTextAsync(file, "do not transfer");
        TransferBatch batch = TransferManifestBuilder.BuildFromPaths([file]);

        await using TcpTransferServer server = new(
            0,
            (_, _) => Task.FromResult(TransferDecision.Decline("User declined")));
        server.Start();

        TcpTransferClient client = new(Guid.NewGuid(), "Sender-PC");
        TransferResult result = await client.SendAsync(
            new IPEndPoint(IPAddress.Loopback, server.BoundPort),
            Guid.NewGuid(),
            "Receiver-PC",
            batch);

        Assert.Equal(TransferState.Declined, result.State);
        Assert.Equal("User declined", result.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_destDir));
    }

    [Fact]
    public async Task MidStreamCancelFrameCleansUpPartialTempFile()
    {
        TaskCompletionSource<TransferResult> serverFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource firstChunkReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);

        await using TcpTransferServer server = new(
            0,
            (_, _) => Task.FromResult(TransferDecision.Accept(_destDir)),
            new SyncProgress<TransferProgress>(p =>
            {
                if (p.State == TransferState.Transferring && p.BytesTransferred > 0)
                {
                    firstChunkReceived.TrySetResult();
                }
            }));
        server.TransferFinished += (_, r) => serverFinished.TrySetResult(r);
        server.Start();

        using TcpClient rawClient = new();
        await rawClient.ConnectAsync(IPAddress.Loopback, server.BoundPort);
        await using NetworkStream stream = rawClient.GetStream();

        await TransferFraming.WritePreambleAsync(stream, ProtocolCapabilities.None, CancellationToken.None);
        await TransferFraming.WriteJsonFrameAsync(
            stream,
            FrameType.Offer,
            new TransferOffer(Guid.NewGuid(), Guid.NewGuid(), "Sender-PC", 1, 0, 10_000_000, ["partial.bin"]),
            CancellationToken.None);

        (FrameType respType, _) = await TransferFraming.ReadFrameAsync(stream, CancellationToken.None);
        Assert.Equal(FrameType.OfferResponse, respType);

        await TransferFraming.WriteJsonFrameAsync(
            stream,
            FrameType.FileHeader,
            new FileHeaderPayload("partial.bin", 10_000_000, DateTimeOffset.UtcNow),
            CancellationToken.None);

        // Send an initial chunk, allow the 150 ms progress throttle window to elapse, then send a second chunk.
        byte[] chunk = RandomNumberGenerator.GetBytes(64 * 1024);
        await TransferFraming.WriteFrameAsync(stream, FrameType.FileChunk, chunk, CancellationToken.None);
        await stream.FlushAsync();
        await Task.Delay(180);
        await TransferFraming.WriteFrameAsync(stream, FrameType.FileChunk, chunk, CancellationToken.None);
        await stream.FlushAsync();

        await firstChunkReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotEmpty(Directory.EnumerateFiles(_destDir, $"*{WaterDropProtocol.PartialFileExtension}", SearchOption.AllDirectories));

        // Now send Cancel mid-stream and verify the server deletes the .waterdrop.part file.
        await TransferFraming.WriteFrameAsync(stream, FrameType.Cancel, ReadOnlyMemory<byte>.Empty, CancellationToken.None);
        await stream.FlushAsync();

        TransferResult serverResult = await serverFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TransferState.Cancelled, serverResult.State);
        Assert.Empty(Directory.EnumerateFiles(_destDir, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ClientCancellationWhilePendingApprovalReturnsCancelled()
    {
        string file = Path.Combine(_sourceDir, "wait.txt");
        await File.WriteAllTextAsync(file, "waiting");
        TransferBatch batch = TransferManifestBuilder.BuildFromPaths([file]);

        TaskCompletionSource offerArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using TcpTransferServer server = new(
            0,
            async (_, ct) =>
            {
                offerArrived.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return TransferDecision.Accept(_destDir);
            });
        server.Start();

        using CancellationTokenSource cts = new();
        TcpTransferClient client = new(Guid.NewGuid(), "Sender-PC");

        Task<TransferResult> sendTask = client.SendAsync(
            new IPEndPoint(IPAddress.Loopback, server.BoundPort),
            Guid.NewGuid(),
            "Receiver-PC",
            batch,
            cancellationToken: cts.Token);

        await offerArrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cts.CancelAsync();

        TransferResult result = await sendTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TransferState.Cancelled, result.State);
        Assert.Empty(Directory.EnumerateFiles(_destDir, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ChecksumMismatchRejectsFileAndDeletesPartialTempFile()
    {
        TaskCompletionSource<TransferResult> serverFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using TcpTransferServer server = new(
            0,
            (_, _) => Task.FromResult(TransferDecision.Accept(_destDir)));
        server.TransferFinished += (_, r) => serverFinished.TrySetResult(r);
        server.Start();

        using TcpClient rawClient = new();
        await rawClient.ConnectAsync(IPAddress.Loopback, server.BoundPort);
        await using NetworkStream stream = rawClient.GetStream();

        await TransferFraming.WritePreambleAsync(stream, ProtocolCapabilities.None, CancellationToken.None);
        await TransferFraming.WriteJsonFrameAsync(
            stream,
            FrameType.Offer,
            new TransferOffer(Guid.NewGuid(), Guid.NewGuid(), "Spoof-Sender", 1, 0, 5, ["bad.txt"]),
            CancellationToken.None);

        (FrameType respType, byte[] respPayload) = await TransferFraming.ReadFrameAsync(stream, CancellationToken.None);
        Assert.Equal(FrameType.OfferResponse, respType);
        Assert.True(TransferFraming.DeserializeJson<OfferResponsePayload>(respPayload).Accepted);

        await TransferFraming.WriteJsonFrameAsync(
            stream,
            FrameType.FileHeader,
            new FileHeaderPayload("bad.txt", 5, DateTimeOffset.UtcNow),
            CancellationToken.None);
        await TransferFraming.WriteFrameAsync(stream, FrameType.FileChunk, "hello"u8.ToArray(), CancellationToken.None);
        await TransferFraming.WriteJsonFrameAsync(
            stream,
            FrameType.FileCommit,
            new FileCommitPayload("0000000000000000"),
            CancellationToken.None);
        await stream.FlushAsync();

        (FrameType errType, byte[] errPayload) = await TransferFraming.ReadFrameAsync(stream, CancellationToken.None);
        Assert.Equal(FrameType.TransferError, errType);
        string message = TransferFraming.DeserializeJson<TransferErrorPayload>(errPayload).Message;
        Assert.Contains("Checksum mismatch", message, StringComparison.OrdinalIgnoreCase);

        TransferResult serverResult = await serverFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TransferState.Failed, serverResult.State);
        Assert.Empty(Directory.EnumerateFiles(_destDir, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task WirePathTraversalAttemptIsRejectedBeforeWritingOutsideRoot()
    {
        TaskCompletionSource<TransferResult> serverFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using TcpTransferServer server = new(
            0,
            (_, _) => Task.FromResult(TransferDecision.Accept(_destDir)));
        server.TransferFinished += (_, r) => serverFinished.TrySetResult(r);
        server.Start();

        using TcpClient rawClient = new();
        await rawClient.ConnectAsync(IPAddress.Loopback, server.BoundPort);
        await using NetworkStream stream = rawClient.GetStream();

        await TransferFraming.WritePreambleAsync(stream, ProtocolCapabilities.None, CancellationToken.None);
        await TransferFraming.WriteJsonFrameAsync(
            stream,
            FrameType.Offer,
            new TransferOffer(Guid.NewGuid(), Guid.NewGuid(), "Attacker", 1, 0, 4, ["evil.txt"]),
            CancellationToken.None);
        await TransferFraming.ReadFrameAsync(stream, CancellationToken.None);

        await TransferFraming.WriteJsonFrameAsync(
            stream,
            FrameType.FileHeader,
            new FileHeaderPayload("../escaped.txt", 4, DateTimeOffset.UtcNow),
            CancellationToken.None);
        await stream.FlushAsync();

        (FrameType errType, _) = await TransferFraming.ReadFrameAsync(stream, CancellationToken.None);
        Assert.Equal(FrameType.TransferError, errType);

        TransferResult serverResult = await serverFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TransferState.Failed, serverResult.State);
        Assert.False(File.Exists(Path.Combine(_rootDir, "escaped.txt")));
    }

    [Theory]
    [InlineData(FileConflictPolicy.Rename, "existing-content", "new-content", true)]
    [InlineData(FileConflictPolicy.Overwrite, "new-content", "", false)]
    [InlineData(FileConflictPolicy.Skip, "existing-content", "", false)]
    public async Task FileConflictPoliciesBehaveAsConfigured(
        FileConflictPolicy policy,
        string expectedOriginalFileContent,
        string expectedRenamedContent,
        bool expectRenamedFile)
    {
        string srcFile = Path.Combine(_sourceDir, "note.txt");
        await File.WriteAllTextAsync(srcFile, "new-content");
        await File.WriteAllTextAsync(Path.Combine(_destDir, "note.txt"), "existing-content");

        TransferBatch batch = TransferManifestBuilder.BuildFromPaths([srcFile]);

        await using TcpTransferServer server = new(
            0,
            (_, _) => Task.FromResult(TransferDecision.Accept(_destDir, policy)));
        server.Start();

        TcpTransferClient client = new(Guid.NewGuid(), "Sender-PC");
        TransferResult result = await client.SendAsync(
            new IPEndPoint(IPAddress.Loopback, server.BoundPort),
            Guid.NewGuid(),
            "Receiver-PC",
            batch);

        Assert.Equal(TransferState.Completed, result.State);
        Assert.Equal(expectedOriginalFileContent, await File.ReadAllTextAsync(Path.Combine(_destDir, "note.txt")));

        string renamedPath = Path.Combine(_destDir, "note (1).txt");
        Assert.Equal(expectRenamedFile, File.Exists(renamedPath));
        if (expectRenamedFile)
        {
            Assert.Equal(expectedRenamedContent, await File.ReadAllTextAsync(renamedPath));
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
