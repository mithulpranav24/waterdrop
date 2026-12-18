namespace WaterDrop.Core.Networking;

/// <summary>
/// Physical or host-provided network link category used to prioritize multi-homed peers.
/// </summary>
public enum LinkType
{
    /// <summary>
    /// Standard Wi-Fi LAN interface.
    /// </summary>
    WiFi = 1,

    /// <summary>
    /// Windows Mobile Hotspot / SoftAP interface (e.g. 192.168.137.x).
    /// </summary>
    Hotspot = 2,

    /// <summary>
    /// Wired Ethernet interface (including direct-cable APIPA 169.254.x.x).
    /// </summary>
    Ethernet = 3
}
