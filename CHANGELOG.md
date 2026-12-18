# Changelog

All notable changes to **WaterDrop** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.0.0] - 2026-12-18

### Added
- Initial open-source repository structure, MIT license, community health files, GitHub issue/PR templates, CI/release workflows, and architecture specification.
- `WaterDrop.Core` peer-to-peer networking and transfer library:
  - Active IPv4 interface ranking prioritizing Ethernet (`169.254.x.x` APIPA and LAN), Windows Mobile Hotspot (`192.168.137.x`), and Wi-Fi LAN while filtering disconnected, loopback, and tunnel adapters.
  - UDP peer discovery with TTL expiry, unicast reply support, and automatic selection of the highest-priority link when peers advertise across multiple interfaces.
  - Direct TCP transfer server and client supporting individual files and recursive folder hierarchies (preserving relative paths and empty directories), strict destination path-traversal validation, streaming `XxHash64` verification, `.waterdrop.part` temporary files, progress metrics, and cancellation cleanup.
  - Persistent local device identity, trusted-device store with optional auto-accept, and transfer history persistence under `%LocalAppData%\WaterDrop`.
- `WaterDrop.App` unpackaged WinUI 3 desktop client (`win-x64`, self-contained Windows App SDK):
  - Fluent UI navigation for **Send & Nearby**, **Transfers**, **Trusted Devices**, and **Settings**, plus a flat 2D WaterDrop app icon.
  - Guided Send & Nearby workflow with file/folder pickers, drag-and-drop, nearby device selection, incoming Accept/Decline/Trust prompts, and live send/receive progress with speed sparklines, `MB/s` / `Mbps` unit toggle, and transfer history.
  - Settings for device name, default download folder, network diagnostics, and GitHub Releases update checker with SHA-256 verification.
- `WaterDrop.Core.Tests` xUnit unit and loopback integration test suite.
- `WaterDrop.iss` Inno Setup 6 installer script producing `WaterDrop-Setup-<version>.exe` and `SHA256SUMS.txt` artifacts.

[unreleased]: https://github.com/mithulpranav24/waterdrop/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/mithulpranav24/waterdrop/releases/tag/v1.0.0
