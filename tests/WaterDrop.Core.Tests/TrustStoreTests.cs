using WaterDrop.Core.Trust;
using Xunit;

namespace WaterDrop.Core.Tests;

public sealed class TrustStoreTests : IDisposable
{
    private readonly string _tempDir;

    public TrustStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"waterdrop-trust-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void LocalDeviceStorePersistsIdentityAndRecoversFromCorruption()
    {
        string filePath = Path.Combine(_tempDir, "device.json");
        LocalDeviceStore store = new(filePath);

        LocalDeviceIdentity created = store.LoadOrCreate();
        Assert.NotEqual(Guid.Empty, created.DeviceId);
        Assert.False(string.IsNullOrWhiteSpace(created.DeviceName));
        Assert.True(File.Exists(filePath));

        LocalDeviceIdentity updated = created with
        {
            DeviceName = "Mithul-Laptop",
            DefaultSaveFolder = Path.Combine(_tempDir, "Inbox")
        };
        store.Save(updated);

        LocalDeviceIdentity reloaded = new LocalDeviceStore(filePath).LoadOrCreate();
        Assert.Equal(updated, reloaded);

        // Simulate corrupted JSON file.
        File.WriteAllText(filePath, "{corrupt");
        LocalDeviceIdentity recovered = new LocalDeviceStore(filePath).LoadOrCreate();
        Assert.NotEqual(Guid.Empty, recovered.DeviceId);
    }

    [Fact]
    public void TrustedDeviceStoreSupportsTrustAutoAcceptAndRemovalAcrossReloads()
    {
        string filePath = Path.Combine(_tempDir, "trusted-devices.json");
        Guid peerId = Guid.NewGuid();

        TrustedDeviceStore store = new(filePath);
        Assert.False(store.IsTrusted(peerId));
        Assert.False(store.ShouldAutoAccept(peerId));

        TrustedDevice added = store.TrustDevice(peerId, "Workstation-B", autoAccept: false);
        Assert.True(store.IsTrusted(peerId));
        Assert.False(store.ShouldAutoAccept(peerId));
        Assert.Equal("Workstation-B", added.DisplayName);

        Assert.True(store.SetAutoAccept(peerId, true));
        Assert.True(store.ShouldAutoAccept(peerId));

        TrustedDeviceStore reloaded = new(filePath);
        Assert.True(reloaded.IsTrusted(peerId));
        Assert.True(reloaded.ShouldAutoAccept(peerId));
        Assert.Single(reloaded.GetAll());

        Assert.True(reloaded.Remove(peerId));
        Assert.False(reloaded.IsTrusted(peerId));
        Assert.Empty(new TrustedDeviceStore(filePath).GetAll());
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
