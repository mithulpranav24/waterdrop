namespace WaterDrop.Core.Trust;

/// <summary>
/// Persisted trust entry for a known remote WaterDrop device.
/// </summary>
public sealed record TrustedDevice
{
    /// <summary>
    /// Remote peer's persistent device identifier.
    /// </summary>
    public required Guid DeviceId { get; init; }

    /// <summary>
    /// Last known display name of the trusted peer.
    /// </summary>
    public required string DisplayName { get; init; }

    /// <summary>
    /// UTC timestamp when this device was first trusted.
    /// </summary>
    public required DateTimeOffset AddedUtc { get; init; }

    /// <summary>
    /// UTC timestamp when this device was last seen or transferred with.
    /// </summary>
    public required DateTimeOffset LastSeenUtc { get; init; }

    /// <summary>
    /// Whether incoming offers from this device are automatically accepted into the default folder.
    /// </summary>
    public bool AutoAccept { get; init; }
}
