using WaterDrop.Core.Transfer;
using Xunit;

namespace WaterDrop.Core.Tests;

public sealed class TransferHistoryStoreTests : IDisposable
{
    private readonly string _tempDir;

    public TransferHistoryStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"waterdrop-history-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void HistoryStorePersistsEntriesAcrossReloadsAndClearsCleanly()
    {
        string filePath = Path.Combine(_tempDir, "transfers.json");
        TransferHistoryStore store = new(filePath);
        Assert.Empty(store.GetAll());

        Guid sessionId = Guid.NewGuid();
        TransferHistoryEntry entry = new()
        {
            SessionId = sessionId,
            Direction = TransferDirection.Receive,
            PeerDeviceId = Guid.NewGuid(),
            PeerDeviceName = "Friend-PC",
            State = TransferState.Completed,
            BytesTransferred = 1024 * 1024,
            TotalBytes = 1024 * 1024,
            FilesCompleted = 1,
            TotalFiles = 1,
            DestinationFolder = @"C:\Downloads\WaterDrop",
            StartedUtc = DateTimeOffset.UtcNow.AddSeconds(-5),
            CompletedUtc = DateTimeOffset.UtcNow,
            DurationSeconds = 5.0,
            AverageSpeedBytesPerSecond = 200_000,
            PeakSpeedBytesPerSecond = 300_000,
            MinSpeedBytesPerSecond = 150_000,
            SpeedSamplesBytesPerSecond = [150_000, 220_000, 300_000]
        };

        store.Upsert(entry);

        TransferHistoryStore reloaded = new(filePath);
        TransferHistoryEntry loaded = Assert.Single(reloaded.GetAll());
        Assert.Equal(sessionId, loaded.SessionId);
        Assert.Equal("Friend-PC", loaded.PeerDeviceName);
        Assert.Equal(3, loaded.SpeedSamplesBytesPerSecond.Count);
        Assert.Equal(300_000, loaded.PeakSpeedBytesPerSecond);

        reloaded.Clear();
        Assert.Empty(new TransferHistoryStore(filePath).GetAll());
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
