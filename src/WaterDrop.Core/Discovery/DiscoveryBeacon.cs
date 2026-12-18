using System.Text.Json;
using System.Text.Json.Serialization;
using WaterDrop.Core.Networking;

namespace WaterDrop.Core.Discovery;

/// <summary>
/// Serializable UDP beacon payload advertised by a WaterDrop peer.
/// </summary>
public sealed record DiscoveryBeacon(
    ushort ProtocolVersion,
    uint Flags,
    Guid DeviceId,
    string DeviceName,
    ushort TransferPort,
    LinkType LinkType,
    long LinkSpeedMbps)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>
    /// Serializes this beacon to UTF-8 JSON bytes.
    /// </summary>
    public byte[] ToUtf8Bytes() => JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions);

    /// <summary>
    /// Attempts to deserialize and validate a UDP beacon payload.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> payload, out DiscoveryBeacon? beacon)
    {
        beacon = null;
        if (payload.IsEmpty || payload.Length > 4096)
        {
            return false;
        }

        try
        {
            DiscoveryBeacon? parsed = JsonSerializer.Deserialize<DiscoveryBeacon>(payload, JsonOptions);
            if (parsed is null ||
                parsed.ProtocolVersion == 0 ||
                parsed.DeviceId == Guid.Empty ||
                string.IsNullOrWhiteSpace(parsed.DeviceName) ||
                parsed.TransferPort == 0)
            {
                return false;
            }

            beacon = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
