using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace WaterDrop.Core.Networking;

/// <summary>
/// Inspects and ranks active IPv4 network interfaces so multi-homed peers prefer Ethernet over Hotspot and Wi-Fi.
/// </summary>
public static class NetworkAdapterSelector
{
    private static readonly string[] ExcludedAdapterKeywords =
    [
        "vpn",
        "wireguard",
        "wintun",
        "tailscale",
        "zerotier",
        "openvpn",
        "tap-windows",
        "nordlynx",
        "protonvpn",
        "mullvad",
        "anyconnect",
        "fortinet",
        "pulse secure",
        "hyper-v",
        "vethernet",
        "vmware",
        "virtualbox",
        "vbox",
        "wsl",
        "npcap",
        "bluetooth",
        "loopback",
        "teredo",
        "isatap",
        "6to4"
    ];

    /// <summary>
    /// Discovers and ranks eligible active IPv4 adapters on the local host.
    /// </summary>
    public static IReadOnlyList<NetworkAdapterInfo> GetEligibleAdapters()
    {
        List<NetworkAdapterSnapshot> snapshots = [];

        foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            if (!nic.Supports(NetworkInterfaceComponent.IPv4))
            {
                continue;
            }

            IPInterfaceProperties properties = nic.GetIPProperties();
            foreach (UnicastIPAddressInformation unicast in properties.UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                {
                    continue;
                }

                snapshots.Add(new NetworkAdapterSnapshot(
                    nic.Id,
                    nic.Name,
                    nic.Description,
                    nic.NetworkInterfaceType,
                    nic.OperationalStatus,
                    nic.Speed,
                    unicast.Address,
                    unicast.IPv4Mask));
            }
        }

        return SelectAndRank(snapshots);
    }

    /// <summary>
    /// Filters and ranks a collection of interface snapshots according to WaterDrop link priority rules.
    /// </summary>
    public static IReadOnlyList<NetworkAdapterInfo> SelectAndRank(IEnumerable<NetworkAdapterSnapshot> snapshots)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        List<NetworkAdapterInfo> candidates = [];

        foreach (NetworkAdapterSnapshot snapshot in snapshots)
        {
            if (TryCreateAdapterInfo(snapshot, out NetworkAdapterInfo? info) && info is not null)
            {
                candidates.Add(info);
            }
        }

        candidates.Sort(ComparePriority);
        return candidates;
    }

    /// <summary>
    /// Compares two link candidates so higher-priority links sort first (descending priority).
    /// </summary>
    public static int CompareLinkPriority(LinkType leftType, long leftSpeedMbps, LinkType rightType, long rightSpeedMbps)
    {
        int typeCompare = ((int)rightType).CompareTo((int)leftType);
        if (typeCompare != 0)
        {
            return typeCompare;
        }

        return rightSpeedMbps.CompareTo(leftSpeedMbps);
    }

    private static int ComparePriority(NetworkAdapterInfo left, NetworkAdapterInfo right)
    {
        int baseCompare = CompareLinkPriority(left.LinkType, left.LinkSpeedMbps, right.LinkType, right.LinkSpeedMbps);
        if (baseCompare != 0)
        {
            return baseCompare;
        }

        // Prefer routable subnets over APIPA when link type and speed are tied.
        int apipaCompare = left.IsApipa.CompareTo(right.IsApipa);
        if (apipaCompare != 0)
        {
            return apipaCompare;
        }

        return string.CompareOrdinal(left.IPv4Address.ToString(), right.IPv4Address.ToString());
    }

    private static bool TryCreateAdapterInfo(NetworkAdapterSnapshot snapshot, out NetworkAdapterInfo? info)
    {
        info = null;

        if (snapshot.OperationalStatus != OperationalStatus.Up)
        {
            return false;
        }

        if (snapshot.IPv4Address.AddressFamily != AddressFamily.InterNetwork ||
            IPAddress.IsLoopback(snapshot.IPv4Address))
        {
            return false;
        }

        if (IsExcludedInterfaceType(snapshot.InterfaceType))
        {
            return false;
        }

        bool isSoftAp = IsSoftApAdapter(snapshot);
        if (!isSoftAp && HasExcludedKeyword(snapshot.Name, snapshot.Description))
        {
            return false;
        }

        bool isApipa = IsApipaAddress(snapshot.IPv4Address);
        LinkType? linkType = ClassifyLinkType(snapshot, isSoftAp);
        if (linkType is null)
        {
            return false;
        }

        // Ignore unconfigured APIPA addresses on non-Ethernet links (e.g., half-connected Wi-Fi).
        if (isApipa && linkType != LinkType.Ethernet)
        {
            return false;
        }

        IPAddress mask = NormalizeMask(snapshot.SubnetMask, isApipa);
        IPAddress broadcast = ComputeBroadcastAddress(snapshot.IPv4Address, mask);
        long speedMbps = snapshot.SpeedBitsPerSecond > 0
            ? snapshot.SpeedBitsPerSecond / 1_000_000
            : 0;

        info = new NetworkAdapterInfo(
            snapshot.Id,
            snapshot.Name,
            snapshot.Description,
            linkType.Value,
            speedMbps,
            snapshot.IPv4Address,
            mask,
            broadcast,
            isApipa,
            isSoftAp);

        return true;
    }

    private static bool IsExcludedInterfaceType(NetworkInterfaceType type) =>
        type is NetworkInterfaceType.Loopback
            or NetworkInterfaceType.Tunnel
            or NetworkInterfaceType.Ppp
            or NetworkInterfaceType.Slip
            or NetworkInterfaceType.Unknown;

    private static bool HasExcludedKeyword(string name, string description)
    {
        foreach (string keyword in ExcludedAdapterKeywords)
        {
            if (name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                description.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSoftApAdapter(NetworkAdapterSnapshot snapshot)
    {
        byte[] bytes = snapshot.IPv4Address.GetAddressBytes();
        if (bytes[0] == 192 && bytes[1] == 168 && bytes[2] == 137)
        {
            return true;
        }

        return snapshot.Description.Contains("Wi-Fi Direct Virtual Adapter", StringComparison.OrdinalIgnoreCase)
            || snapshot.Description.Contains("Hosted Network Virtual Adapter", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsApipaAddress(IPAddress address)
    {
        byte[] bytes = address.GetAddressBytes();
        return bytes[0] == 169 && bytes[1] == 254;
    }

    private static LinkType? ClassifyLinkType(NetworkAdapterSnapshot snapshot, bool isSoftAp)
    {
        if (isSoftAp)
        {
            return LinkType.Hotspot;
        }

        if (snapshot.InterfaceType is NetworkInterfaceType.Ethernet
            or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx
            or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.Ethernet3Megabit)
        {
            return LinkType.Ethernet;
        }

        if (snapshot.InterfaceType == NetworkInterfaceType.Wireless80211)
        {
            return LinkType.WiFi;
        }

        return null;
    }

    private static IPAddress NormalizeMask(IPAddress? mask, bool isApipa)
    {
        if (mask is not null && mask.AddressFamily == AddressFamily.InterNetwork && !mask.Equals(IPAddress.Any))
        {
            return mask;
        }

        return isApipa
            ? IPAddress.Parse("255.255.0.0")
            : IPAddress.Parse("255.255.255.0");
    }

    /// <summary>
    /// Computes the IPv4 directed broadcast address for an address and subnet mask.
    /// </summary>
    public static IPAddress ComputeBroadcastAddress(IPAddress address, IPAddress subnetMask)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(subnetMask);

        byte[] ipBytes = address.GetAddressBytes();
        byte[] maskBytes = subnetMask.GetAddressBytes();

        if (ipBytes.Length != 4 || maskBytes.Length != 4)
        {
            return IPAddress.Broadcast;
        }

        byte[] broadcastBytes = new byte[4];
        for (int i = 0; i < 4; i++)
        {
            broadcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
        }

        return new IPAddress(broadcastBytes);
    }
}
