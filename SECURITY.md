# Security Policy

## Supported Versions

WaterDrop is currently under initial development toward `v1.0.0`. Security fixes will be applied to `main` and the latest minor release once published.

| Version | Supported |
| ------- | --------- |
| `main`  | Yes       |

## Threat Model & v1 Scope

WaterDrop is designed for direct peer-to-peer transfers between two trusted Windows PCs (direct Ethernet cable, Mobile Hotspot, or private local Wi-Fi):

* **Authorization:** Unknown incoming transfer requests always require explicit **Accept / Decline** confirmation on the receiving device unless the sender has been explicitly added to **Trusted Devices**.
* **Path Safety:** Incoming file paths are strictly validated and canonicalized against the destination directory to prevent directory traversal (`..` / rooted path) writes outside the target folder.
* **Wire Encryption (Planned):** v1 transfers payloads over unencrypted TCP for maximum link throughput and simplicity. TLS transport encryption and pairing verification are planned for a future release. Until then, avoid enabling auto-accept for untrusted devices on shared/public networks.

## Reporting a Vulnerability

Please **do not** open a public GitHub issue for security vulnerabilities (such as path traversal, remote code execution, firewall/trust bypass, or denial-of-service bugs).

Instead, please report them privately via:

1. **GitHub Security Advisories** ("Report a vulnerability" in the repository's **Security** tab), or
2. Email at `mithulpranav24826@gmail.com` with `[WaterDrop Security]` in the subject line.

Please include:
* A description of the issue and its potential impact
* Steps to reproduce or a proof-of-concept
* The version/commit you tested against

We aim to acknowledge reports within 72 hours and coordinate a fix before public disclosure.
