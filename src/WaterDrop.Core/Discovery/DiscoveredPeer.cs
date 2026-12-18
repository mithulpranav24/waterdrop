using System.Net;
using WaterDrop.Core.Networking;

namespace WaterDrop.Core.Discovery;

/// <summary>
/// A single active network path on which a remote peer was observed.
/// </summary>
public sealed record PeerLink(
    IPAddress Address,
    LinkType LinkType,
    long LinkSpeedMbps,
    DateTimeOffset LastSeenUtc)
{
    /// <summary>
    /// Human-readable link badge for UI presentation.
    /// </summary>
    public string Badge => NetworkAdapterInfo.FormatLinkBadge(LinkType, LinkSpeedMbps);
}

/// <summary>
/// Represents a discovered remote WaterDrop peer and its highest-priority active link.
/// </summary>
public sealed record DiscoveredPeer(
    Guid DeviceId,
    string DeviceName,
    ushort ProtocolVersion,
    ProtocolCapabilities Flags,
    ushort TransferPort,
    PeerLink ActiveLink,
    IReadOnlyList<PeerLink> Links)
{
    /// <summary>
    /// Gets the remote TCP endpoint selected for file transfers.
    /// </summary>
    public IPEndPoint TransferEndPoint => new(ActiveLink.Address, TransferPort);

    /// <summary>
    /// Gets the active link badge (for example, "Ethernet • 1 Gbps").
    /// </summary>
    public string LinkBadge => ActiveLink.Badge;
}
