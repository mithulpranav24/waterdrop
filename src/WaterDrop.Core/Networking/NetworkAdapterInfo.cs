using System.Net;
using System.Net.NetworkInformation;

namespace WaterDrop.Core.Networking;

/// <summary>
/// Lightweight snapshot of a network interface's IPv4 configuration for testable adapter ranking.
/// </summary>
public sealed record NetworkAdapterSnapshot(
    string Id,
    string Name,
    string Description,
    NetworkInterfaceType InterfaceType,
    OperationalStatus OperationalStatus,
    long SpeedBitsPerSecond,
    IPAddress IPv4Address,
    IPAddress? SubnetMask);

/// <summary>
/// Ranked, eligible IPv4 network interface selected for peer discovery and transfer.
/// </summary>
public sealed record NetworkAdapterInfo(
    string Id,
    string Name,
    string Description,
    LinkType LinkType,
    long LinkSpeedMbps,
    IPAddress IPv4Address,
    IPAddress SubnetMask,
    IPAddress BroadcastAddress,
    bool IsApipa,
    bool IsSoftAp)
{
    /// <summary>
    /// Formats a human-readable link badge (for example, "Ethernet • 1 Gbps" or "Hotspot").
    /// </summary>
    public string FormatBadge() => FormatLinkBadge(LinkType, LinkSpeedMbps);

    /// <summary>
    /// Formats a human-readable link badge from link type and link speed.
    /// </summary>
    public static string FormatLinkBadge(LinkType linkType, long linkSpeedMbps)
    {
        string typeLabel = linkType switch
        {
            LinkType.Ethernet => "Ethernet",
            LinkType.Hotspot => "Hotspot",
            LinkType.WiFi => "Wi-Fi",
            _ => "Network"
        };

        if (linkSpeedMbps <= 0)
        {
            return typeLabel;
        }

        if (linkSpeedMbps >= 1000 && linkSpeedMbps % 1000 == 0)
        {
            return $"{typeLabel} • {linkSpeedMbps / 1000} Gbps";
        }

        if (linkSpeedMbps >= 1000)
        {
            return $"{typeLabel} • {linkSpeedMbps / 1000.0:0.#} Gbps";
        }

        return $"{typeLabel} • {linkSpeedMbps} Mbps";
    }
}
