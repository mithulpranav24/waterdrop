using System.Net;
using System.Net.NetworkInformation;
using WaterDrop.Core.Networking;
using Xunit;

namespace WaterDrop.Core.Tests;

public sealed class NetworkAdapterSelectorTests
{
    [Fact]
    public void SelectAndRankPrioritizesEthernetOverHotspotAndWiFi()
    {
        NetworkAdapterSnapshot[] snapshots =
        [
            new(
                "wifi-1",
                "Wi-Fi",
                "Intel(R) Wi-Fi 6 AX201",
                NetworkInterfaceType.Wireless80211,
                OperationalStatus.Up,
                866_000_000,
                IPAddress.Parse("192.168.1.42"),
                IPAddress.Parse("255.255.255.0")),
            new(
                "hotspot-1",
                "Local Area Connection* 10",
                "Microsoft Wi-Fi Direct Virtual Adapter #2",
                NetworkInterfaceType.Wireless80211,
                OperationalStatus.Up,
                300_000_000,
                IPAddress.Parse("192.168.137.1"),
                IPAddress.Parse("255.255.255.0")),
            new(
                "eth-apipa",
                "Ethernet",
                "Realtek PCIe GbE Family Controller",
                NetworkInterfaceType.Ethernet,
                OperationalStatus.Up,
                1_000_000_000,
                IPAddress.Parse("169.254.12.34"),
                IPAddress.Parse("255.255.0.0"))
        ];

        IReadOnlyList<NetworkAdapterInfo> ranked = NetworkAdapterSelector.SelectAndRank(snapshots);

        Assert.Equal(3, ranked.Count);
        Assert.Equal(LinkType.Ethernet, ranked[0].LinkType);
        Assert.True(ranked[0].IsApipa);
        Assert.Equal(IPAddress.Parse("169.254.255.255"), ranked[0].BroadcastAddress);
        Assert.Equal("Ethernet • 1 Gbps", ranked[0].FormatBadge());

        Assert.Equal(LinkType.Hotspot, ranked[1].LinkType);
        Assert.True(ranked[1].IsSoftAp);
        Assert.Equal(IPAddress.Parse("192.168.137.255"), ranked[1].BroadcastAddress);

        Assert.Equal(LinkType.WiFi, ranked[2].LinkType);
        Assert.Equal("Wi-Fi • 866 Mbps", ranked[2].FormatBadge());
    }

    [Fact]
    public void SelectAndRankFiltersOutVpnLoopbackDisconnectedAndWifiApipa()
    {
        NetworkAdapterSnapshot[] snapshots =
        [
            new(
                "loopback",
                "Loopback Pseudo-Interface 1",
                "Software Loopback Interface 1",
                NetworkInterfaceType.Loopback,
                OperationalStatus.Up,
                10_000_000_000,
                IPAddress.Loopback,
                IPAddress.Parse("255.0.0.0")),
            new(
                "vpn-wg",
                "wg0",
                "WireGuard Tunnel",
                NetworkInterfaceType.Tunnel,
                OperationalStatus.Up,
                1_000_000_000,
                IPAddress.Parse("10.0.0.2"),
                IPAddress.Parse("255.255.255.0")),
            new(
                "vpn-tailscale",
                "Tailscale",
                "Tailscale Tunnel",
                NetworkInterfaceType.Ethernet,
                OperationalStatus.Up,
                1_000_000_000,
                IPAddress.Parse("100.64.0.10"),
                IPAddress.Parse("255.192.0.0")),
            new(
                "hyperv",
                "vEthernet (Default Switch)",
                "Hyper-V Virtual Ethernet Adapter",
                NetworkInterfaceType.Ethernet,
                OperationalStatus.Up,
                10_000_000_000,
                IPAddress.Parse("172.20.0.1"),
                IPAddress.Parse("255.255.255.240")),
            new(
                "eth-down",
                "Ethernet 2",
                "Intel Gigabit Ethernet",
                NetworkInterfaceType.Ethernet,
                OperationalStatus.Down,
                1_000_000_000,
                IPAddress.Parse("192.168.50.10"),
                IPAddress.Parse("255.255.255.0")),
            new(
                "wifi-apipa",
                "Wi-Fi",
                "Intel Wi-Fi",
                NetworkInterfaceType.Wireless80211,
                OperationalStatus.Up,
                400_000_000,
                IPAddress.Parse("169.254.99.10"),
                IPAddress.Parse("255.255.0.0")),
            new(
                "eth-valid",
                "Ethernet",
                "Intel I225-V 2.5GbE",
                NetworkInterfaceType.GigabitEthernet,
                OperationalStatus.Up,
                2_500_000_000,
                IPAddress.Parse("192.168.1.25"),
                IPAddress.Parse("255.255.255.0"))
        ];

        IReadOnlyList<NetworkAdapterInfo> ranked = NetworkAdapterSelector.SelectAndRank(snapshots);

        NetworkAdapterInfo only = Assert.Single(ranked);
        Assert.Equal("eth-valid", only.Id);
        Assert.Equal(LinkType.Ethernet, only.LinkType);
        Assert.Equal("Ethernet • 2.5 Gbps", only.FormatBadge());
    }

    [Fact]
    public void SelectAndRankPrefersFasterAndNonApipaWithinSameLinkType()
    {
        NetworkAdapterSnapshot[] snapshots =
        [
            new(
                "eth-100",
                "USB Ethernet",
                "Realtek USB FE",
                NetworkInterfaceType.Ethernet,
                OperationalStatus.Up,
                100_000_000,
                IPAddress.Parse("192.168.1.50"),
                IPAddress.Parse("255.255.255.0")),
            new(
                "eth-1g-apipa",
                "Ethernet",
                "Realtek PCIe GbE",
                NetworkInterfaceType.Ethernet,
                OperationalStatus.Up,
                1_000_000_000,
                IPAddress.Parse("169.254.1.2"),
                IPAddress.Parse("255.255.0.0")),
            new(
                "eth-1g-lan",
                "Ethernet 2",
                "Intel PCIe GbE",
                NetworkInterfaceType.Ethernet,
                OperationalStatus.Up,
                1_000_000_000,
                IPAddress.Parse("192.168.1.51"),
                IPAddress.Parse("255.255.255.0"))
        ];

        IReadOnlyList<NetworkAdapterInfo> ranked = NetworkAdapterSelector.SelectAndRank(snapshots);

        Assert.Equal(3, ranked.Count);
        Assert.Equal("eth-1g-lan", ranked[0].Id);
        Assert.Equal("eth-1g-apipa", ranked[1].Id);
        Assert.Equal("eth-100", ranked[2].Id);
    }
}
