# Vivi Connect

**Network Control Center for Windows** · 1.5 Beta

Developed by **Blue THT** · [MIT License](LICENSE)

[Русский](README.md)

Vivi Connect is a local Windows dashboard for already-installed VPN clients and Zapret. It is not a VPN provider and does not bundle either network tool.

![Synthetic demonstration](docs/dashboard.png)

## Features

- Independently control VPN and Zapret, with optional simultaneous operation.
- Choose installed VPN clients; learn accessible connect/disconnect buttons once via Windows UI Automation or open the client manually.
- Move supported client windows to a background Windows virtual desktop, with minimization as a fallback.
- Score existing BAT strategies using prioritized Discord and YouTube connectivity checks; remember successful strategies per network and optionally try a verified fallback after repeated failures.
- Game Filter / IPSet and YouTube WS for supported Zapret releases.

## Get started

Download the portable win-x64 ZIP from Releases once published, verify its SHA-256, extract it, and launch Vivi Connect.exe. Install trusted VPN/Zapret clients separately. Select the installed client and Zapret folder; configure the strategy. Administrator rights are required for controlling elevated processes and network-filter utilities. Do not select untrusted executables or BAT files.

Built with .NET 10.0.16 LTS. Windows 10/11 x64 are targets; virtual desktop integration is OS-build dependent. FixNet is experimental; manual operation is available. Tests are not a guarantee of VPN connectivity, voice calls, video or every Windows version. A manual full strategy scan requests confirmation before temporarily disconnecting the selected VPN. No VPN credentials are required by Vivi Connect.

Local settings/trained controls/history are stored in %LOCALAPPDATA%\Vivi Connect NCC. Existing predecessor profiles may be read once without overwriting the old files. Connectivity checks make ordinary HTTPS/TLS/ping requests; requested IPSet updates download from the official Flowseal repository. No telemetry or registration is included. This beta is unsigned; verify the archive and do not disable Windows security. See the [Russian instructions](docs/USAGE.md) for further details.

Build with the pinned .NET 10 SDK: `dotnet build -c Release`. For a self-contained win-x64 release, see [README.md](README.md). [Changelog](CHANGELOG.md). Report bugs without sharing private data, VPN configuration or credentials.

The project is independent of VPN vendors and Zapret; third-party license notices are preserved under licenses/. Project code is distributed under the [MIT License](LICENSE).
