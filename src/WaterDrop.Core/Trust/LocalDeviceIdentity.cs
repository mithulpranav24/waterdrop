namespace WaterDrop.Core.Trust;

/// <summary>
/// Persistent local device identity and user preferences stored in device.json.
/// </summary>
public sealed record LocalDeviceIdentity
{
    /// <summary>
    /// Persistent unique identifier generated once per installation.
    /// </summary>
    public required Guid DeviceId { get; init; }

    /// <summary>
    /// User-configurable display name advertised to nearby peers.
    /// </summary>
    public required string DeviceName { get; init; }

    /// <summary>
    /// Default destination folder for incoming transfers.
    /// </summary>
    public required string DefaultSaveFolder { get; init; }

    /// <summary>
    /// Preferred TCP transfer listening port.
    /// </summary>
    public ushort TransferPort { get; init; } = WaterDropProtocol.DefaultTransferPort;

    /// <summary>
    /// Preferred UDP discovery listening port.
    /// </summary>
    public ushort DiscoveryPort { get; init; } = WaterDropProtocol.DefaultDiscoveryPort;

    /// <summary>
    /// Whether transfer speeds should be displayed in Mbps instead of MB/s.
    /// </summary>
    public bool PreferMbps { get; init; }

    /// <summary>
    /// Whether WaterDrop automatically checks GitHub Releases for updates on startup.
    /// </summary>
    public bool AutoCheckUpdates { get; init; } = true;

    /// <summary>
    /// Whether verified updates are automatically downloaded and installed.
    /// </summary>
    public bool AutoInstallUpdates { get; init; }
}
