namespace WaterDrop.Core;

/// <summary>
/// Core protocol constants for WaterDrop peer discovery and TCP transfers.
/// </summary>
public static class WaterDropProtocol
{
    /// <summary>
    /// Current wire protocol version.
    /// </summary>
    public const ushort ProtocolVersion = 1;

    /// <summary>
    /// Default UDP port used for peer discovery beacons.
    /// </summary>
    public const ushort DefaultDiscoveryPort = 47901;

    /// <summary>
    /// Default TCP port used for direct file transfers.
    /// </summary>
    public const ushort DefaultTransferPort = 47902;

    /// <summary>
    /// Default interval between outgoing discovery beacons.
    /// </summary>
    public static readonly TimeSpan DefaultBeaconInterval = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Default peer expiration window when beacons stop arriving.
    /// </summary>
    public static readonly TimeSpan DefaultPeerTtl = TimeSpan.FromSeconds(6);

    /// <summary>
    /// Temporary file suffix used while streaming incoming files before hash verification.
    /// </summary>
    public const string PartialFileExtension = ".waterdrop.part";

    /// <summary>
    /// Default TCP streaming chunk size (512 KiB).
    /// </summary>
    public const int DefaultBufferSize = 512 * 1024;

    /// <summary>
    /// Socket send and receive buffer size (2 MiB) for high-bandwidth Ethernet and Wi-Fi links.
    /// </summary>
    public const int DefaultSocketBufferSize = 2 * 1024 * 1024;

    /// <summary>
    /// File stream I/O buffer size (1 MiB) for sequential disk reads and writes.
    /// </summary>
    public const int DefaultFileBufferSize = 1024 * 1024;
}

/// <summary>
/// Capability bitmask carried in discovery beacons and TCP handshake headers.
/// </summary>
[Flags]
public enum ProtocolCapabilities : uint
{
    /// <summary>
    /// Baseline unencrypted v1 capability set.
    /// </summary>
    None = 0,

    /// <summary>
    /// Reserved bit indicating future TLS transport support.
    /// </summary>
    SupportsTls = 1 << 0
}
