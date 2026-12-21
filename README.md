<div align="center">

# WaterDrop

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Platform: Windows 10/11](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6.svg)](https://learn.microsoft.com/windows/apps/winui/winui3/)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![CI](https://github.com/mithulpranav24/waterdrop/actions/workflows/ci.yml/badge.svg)](https://github.com/mithulpranav24/waterdrop/actions/workflows/ci.yml)

</div>

WaterDrop lets you transfer files and folders directly between two Windows PCs on the same network. No internet, cloud uploads, or USB/Disk drives required.
- **Works over Ethernet, Hotspot, or Wi-Fi** :Automatically discovers the other PC and prioritizes the fastest available link (direct Ethernet cable first, then Windows Mobile Hotspot, then local Wi-Fi).
- **Files & Folders** : Drag and drop or browse for individual files or entire folder trees (preserving folder structure).
- **Fast & Verified** : Direct TCP transfers with live speed tracking.
- **Trusted Devices** : Accept or decline incoming transfers, or mark a PC as trusted for automatic acceptance of future transfers.

## Install

1. Go to the [Latest Release](https://github.com/mithulpranav24/waterdrop/releases/latest) page.
2. Download **`WaterDrop-Setup-1.0.0.exe`**.
3. Run the installer on **both PCs**.

### Build from Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/) on Windows (`x64`):

```powershell
git clone https://github.com/mithulpranav24/waterdrop.git
cd waterdrop
dotnet run --project src/WaterDrop.App/WaterDrop.App.csproj
```

## Quick Start

1. Connect both PCs using one of:
   - An **Ethernet cable** plugged directly between the two PCs (or into the same switch/router)
   - **Windows Mobile Hotspot** enabled on one PC with the other connected to it
   - The same **local Wi-Fi** network
2. Open **WaterDrop** on both PCs.
3. On the sending PC, go to **Send & Nearby**, drop or pick your files/folders, and select the other PC.
4. On the receiving PC, click **Accept** (or **Trust** to auto-accept future transfers).

## Contributing

Contributions are very welcome! Please read [CONTRIBUTING.md](CONTRIBUTING.md) and our [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) before opening a pull request.

## License

Licensed under the [MIT License](LICENSE).
