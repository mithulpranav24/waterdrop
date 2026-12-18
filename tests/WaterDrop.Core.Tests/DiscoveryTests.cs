using System.Net;
using WaterDrop.Core.Discovery;
using WaterDrop.Core.Networking;
using Xunit;

namespace WaterDrop.Core.Tests;

public sealed class DiscoveryTests
{
    [Fact]
    public void BeaconSerializationRoundTripsAndRejectsInvalidPayloads()
    {
        DiscoveryBeacon original = new(
            WaterDropProtocol.ProtocolVersion,
            (uint)ProtocolCapabilities.SupportsTls,
            Guid.NewGuid(),
            "Laptop-A",
            47902,
            LinkType.Ethernet,
            1000);

        byte[] payload = original.ToUtf8Bytes();
        Assert.True(DiscoveryBeacon.TryParse(payload, out DiscoveryBeacon? parsed));
        Assert.Equal(original, parsed);

        Assert.False(DiscoveryBeacon.TryParse([], out _));
        Assert.False(DiscoveryBeacon.TryParse("{not-json"u8, out _));
        Assert.False(DiscoveryBeacon.TryParse("{\"protocolVersion\":0}"u8, out _));
    }

    [Fact]
    public void PeerDiscoveryTableMergesLinksPrefersEthernetAndExpiresByTtl()
    {
        MutableTimeProvider clock = new(new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero));
        Guid localId = Guid.NewGuid();
        Guid remoteId = Guid.NewGuid();
        PeerDiscoveryTable table = new(localId, TimeSpan.FromSeconds(6), clock);

        // Self-beacon must be ignored.
        Assert.False(table.RecordBeacon(
            new DiscoveryBeacon(1, 0, localId, "Self", 47902, LinkType.Ethernet, 1000),
            IPAddress.Parse("192.168.1.10")));
        Assert.Empty(table.GetPeers());

        // Remote discovered on Wi-Fi first.
        Assert.True(table.RecordBeacon(
            new DiscoveryBeacon(1, 0, remoteId, "Peer-PC", 47902, LinkType.WiFi, 866),
            IPAddress.Parse("192.168.1.20")));

        DiscoveredPeer peer = Assert.Single(table.GetPeers());
        Assert.Equal(LinkType.WiFi, peer.ActiveLink.LinkType);
        Assert.Equal("Wi-Fi • 866 Mbps", peer.LinkBadge);

        // Same peer also discovered over direct Ethernet 2 seconds later -> automatically promotes Ethernet.
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(table.RecordBeacon(
            new DiscoveryBeacon(1, 0, remoteId, "Peer-PC", 47902, LinkType.Ethernet, 1000),
            IPAddress.Parse("169.254.10.20")));

        peer = Assert.Single(table.GetPeers());
        Assert.Equal(LinkType.Ethernet, peer.ActiveLink.LinkType);
        Assert.Equal(IPAddress.Parse("169.254.10.20"), peer.ActiveLink.Address);
        Assert.Equal(2, peer.Links.Count);

        // Refresh only Wi-Fi at t=+5s; Ethernet expires at t=+9s (7s after +2s), downgrading back to Wi-Fi.
        clock.Advance(TimeSpan.FromSeconds(3));
        table.RecordBeacon(
            new DiscoveryBeacon(1, 0, remoteId, "Peer-PC", 47902, LinkType.WiFi, 866),
            IPAddress.Parse("192.168.1.20"));

        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.True(table.PurgeExpired());
        peer = Assert.Single(table.GetPeers());
        Assert.Equal(LinkType.WiFi, peer.ActiveLink.LinkType);

        // Advance past Wi-Fi TTL -> peer expires completely.
        clock.Advance(TimeSpan.FromSeconds(7));
        Assert.True(table.PurgeExpired());
        Assert.Empty(table.GetPeers());
    }

    [Fact]
    public async Task UdpPeerDiscoveryExchangesBeaconsOverLoopback()
    {
        Guid idA = Guid.NewGuid();
        Guid idB = Guid.NewGuid();

        await using UdpPeerDiscovery peerA = new(new UdpPeerDiscoveryOptions
        {
            DeviceId = idA,
            DeviceName = "Peer-Alpha",
            TransferPort = 51001,
            DiscoveryPort = 0,
            BeaconInterval = TimeSpan.FromMilliseconds(150),
            PeerTtl = TimeSpan.FromSeconds(5),
            BroadcastOnAdapters = false
        });

        peerA.Start();
        Assert.True(peerA.BoundPort > 0);

        TaskCompletionSource<IReadOnlyList<DiscoveredPeer>> discoveredTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        peerA.PeersChanged += (_, peers) =>
        {
            if (peers.Any(p => p.DeviceId == idB))
            {
                discoveredTcs.TrySetResult(peers);
            }
        };

        await using UdpPeerDiscovery peerB = new(new UdpPeerDiscoveryOptions
        {
            DeviceId = idB,
            DeviceName = "Peer-Beta",
            TransferPort = 51002,
            DiscoveryPort = 0,
            BeaconInterval = TimeSpan.FromMilliseconds(150),
            PeerTtl = TimeSpan.FromSeconds(5),
            BroadcastOnAdapters = false,
            AdditionalBroadcastTargets = [new IPEndPoint(IPAddress.Loopback, peerA.BoundPort)]
        });

        peerB.Start();
        await peerB.BroadcastOnceAsync();

        IReadOnlyList<DiscoveredPeer> peers = await discoveredTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        DiscoveredPeer beta = Assert.Single(peers, p => p.DeviceId == idB);
        Assert.Equal("Peer-Beta", beta.DeviceName);
        Assert.Equal((ushort)51002, beta.TransferPort);
        Assert.Equal(IPAddress.Loopback, beta.ActiveLink.Address);
    }

    [Fact]
    public async Task UdpPeerDiscoveryRepliesUnicastWhenBroadcastIsOneWay()
    {
        Guid idA = Guid.NewGuid();
        Guid idB = Guid.NewGuid();

        // Peer A has no broadcast targets (simulates host that never sees Peer B's broadcasts).
        await using UdpPeerDiscovery peerA = new(new UdpPeerDiscoveryOptions
        {
            DeviceId = idA,
            DeviceName = "Peer-Alpha",
            TransferPort = 51011,
            DiscoveryPort = 0,
            BeaconInterval = TimeSpan.FromMilliseconds(150),
            PeerTtl = TimeSpan.FromSeconds(5),
            BroadcastOnAdapters = false
        });

        peerA.Start();

        // Peer B broadcasts only to Peer A (one-way path).
        await using UdpPeerDiscovery peerB = new(new UdpPeerDiscoveryOptions
        {
            DeviceId = idB,
            DeviceName = "Peer-Beta",
            TransferPort = 51012,
            DiscoveryPort = 0,
            BeaconInterval = TimeSpan.FromMilliseconds(150),
            PeerTtl = TimeSpan.FromSeconds(5),
            BroadcastOnAdapters = false,
            AdditionalBroadcastTargets = [new IPEndPoint(IPAddress.Loopback, peerA.BoundPort)]
        });

        TaskCompletionSource<IReadOnlyList<DiscoveredPeer>> peerBDiscoveredAlpha =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        peerB.PeersChanged += (_, peers) =>
        {
            if (peers.Any(p => p.DeviceId == idA))
            {
                peerBDiscoveredAlpha.TrySetResult(peers);
            }
        };

        peerB.Start();
        await peerB.BroadcastOnceAsync();

        // Peer B should still discover Peer A via Peer A's unicast reply beacon.
        IReadOnlyList<DiscoveredPeer> peers = await peerBDiscoveredAlpha.Task.WaitAsync(TimeSpan.FromSeconds(5));
        DiscoveredPeer alpha = Assert.Single(peers, p => p.DeviceId == idA);
        Assert.Equal("Peer-Alpha", alpha.DeviceName);
        Assert.Equal((ushort)51011, alpha.TransferPort);
        Assert.Equal(IPAddress.Loopback, alpha.ActiveLink.Address);
    }

    private sealed class MutableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow += delta;
    }
}
