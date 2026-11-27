# WaterDrop Architecture Specification

This document outlines the planned architecture for **WaterDrop** (`v1.0`).

## 1. High-Level Design

WaterDrop uses a **symmetric peer-to-peer** design—the same application runs on both laptops and acts as both sender and receiver.

```text
+-----------------------------------+       +-----------------------------------+
|         WaterDrop.App             |       |         WaterDrop.App             |
|     WinUI 3 + MVVM + Windows      |       |     WinUI 3 + MVVM + Windows      |
+-----------------+-----------------+       +-----------------+-----------------+
                  |                                           |
+-----------------v-----------------+       +-----------------v-----------------+
|         WaterDrop.Core            |       |         WaterDrop.Core            |
|  - NetworkAdapterSelector         |       |  - NetworkAdapterSelector         |
|  - UdpPeerDiscovery               | <===> |  - UdpPeerDiscovery               |
|  - TcpTransferServer / Client     |  TCP  |  - TcpTransferServer / Client     |
|  - TrustedDeviceStore             |       |  - TrustedDeviceStore             |
+-----------------------------------+       +-----------------------------------+
```

## 2. Network Interface Selection & Prioritization

WaterDrop inspects active IPv4 interfaces via `NetworkInterface.GetAllNetworkInterfaces()` and ranks them so multi-homed laptops (e.g., plugged into Ethernet *and* connected to Wi-Fi) automatically transfer over the fastest link:

1. **Direct / Wired Ethernet** (`NetworkInterfaceType.Ethernet` / `GigabitEthernet`)
   * Supports zero-config **APIPA** (`169.254.x.x`) when two laptops are connected directly with an Ethernet cable, as well as standard router/switch DHCP subnets.
2. **Windows Mobile Hotspot / Hosted Network** (`192.168.137.x` or wireless SoftAP adapter)
3. **Same Wi-Fi LAN** (`NetworkInterfaceType.Wireless80211`)

Virtual VPN tunnels, loopback adapters, and disconnected interfaces are excluded from discovery by default.

## 3. Peer Discovery (UDP)

* **Port:** Fixed discovery UDP port (configurable fallback if occupied).
* **Mechanism:** Periodic broadcast/multicast beacons sent across eligible IPv4 interfaces' subnet broadcast addresses.
* **Beacon Payload (JSON / compact header):**
  * `ProtocolVersion` (`uint16`)
  * `Flags` (`uint32` — reserved for future capabilities such as `SupportsTls`)
  * `DeviceId` (persistent per-install `Guid` stored in `%LocalAppData%\WaterDrop\device.json`)
  * `DeviceName` (`Environment.MachineName` or user alias)
  * `TransferPort` (`ushort`)
  * `LinkType` (`Ethernet` | `Hotspot` | `WiFi`)
  * `LinkSpeedMbps` (`long`)
* Peers expire from the nearby list if no beacon is received within the TTL window (e.g., 6 seconds).

## 4. Transfer Protocol (TCP)

* **Transport:** Direct TCP stream on `TransferPort` (`v1` uses plain TCP; `Flags` in the handshake header reserves bitmasks for TLS upgrade in `v1.1+`).
* **Session Flow:**
  1. **Offer Handshake:** Sender sends `DeviceId`, `DeviceName`, `SessionId`, total item count, total byte size, and manifest summary.
  2. **Authorization:**
     * If `DeviceId` is in `TrustedDeviceStore` with `AutoAccept == true`, receiver immediately replies `Accepted`.
     * Otherwise, receiver displays an **Accept / Decline** UI prompt.
  3. **Item Streaming:**
     * Directories are created first (preserving empty folders).
     * Each file frame includes normalized relative path (strictly validated against path traversal), file size, and last-modified timestamp, followed by raw payload bytes and a trailing streaming hash (`XxHash64` / `SHA-256`).
  4. **Completion / Cancellation:** Either side can cancel mid-stream; partial temporary files (`.waterdrop.part`) are cleaned up on cancellation or checksum mismatch.

## 5. Trusted Devices & Storage

Stored locally in `%LocalAppData%\WaterDrop\trusted-devices.json`:
* `DeviceId` (`Guid`)
* `DisplayName` (`string`)
* `AddedUtc` (`DateTimeOffset`)
* `LastSeenUtc` (`DateTimeOffset`)
* `AutoAccept` (`bool`)

## 6. Windows Packaging & Firewall

* **Packaging:** Unpackaged WinUI 3 (`WindowsPackageType=None`, `WindowsAppSDKSelfContained=true`) published as `win-x64` and bundled into a single `WaterDrop-Setup-<version>.exe` via **Inno Setup 6**.
* **Firewall:** Relies on the standard Windows Defender Firewall first-run prompt when binding the discovery/transfer sockets, plus a passive diagnostic check in Settings.
