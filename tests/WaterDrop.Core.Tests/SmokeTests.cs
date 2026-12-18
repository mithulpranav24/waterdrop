using Xunit;

namespace WaterDrop.Core.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void ProtocolConstantsAreInitialized()
    {
        Assert.Equal((ushort)1, WaterDropProtocol.ProtocolVersion);
        Assert.True(WaterDropProtocol.DefaultDiscoveryPort > 0);
        Assert.True(WaterDropProtocol.DefaultTransferPort > 0);
    }
}
