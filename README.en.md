<img src="src/AdminConsoleFor1C.App/Assets/Square150x150Logo.scale-100.png" width="96" height="96" align="right" alt="AdminConsoleFor1C icon">

# AdminConsoleFor1C (1C:Enterprise Server Administration Console)

[Русский](README.md) | **English**

[![Latest release](https://img.shields.io/github/v/release/PlotnikovDL/AdminConsoleFor1C)](https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/PlotnikovDL/AdminConsoleFor1C/total)](https://github.com/PlotnikovDL/AdminConsoleFor1C/releases)
[![MIT License](https://img.shields.io/github/license/PlotnikovDL/AdminConsoleFor1C)](LICENSE)
[![CI](https://img.shields.io/github/actions/workflow/status/PlotnikovDL/AdminConsoleFor1C/ci.yml?label=CI)](https://github.com/PlotnikovDL/AdminConsoleFor1C/actions/workflows/ci.yml)
[![WinGet](https://img.shields.io/winget/v/PlotnikovDL.AdminConsoleFor1C)](https://github.com/microsoft/winget-pkgs/pulls?q=is%3Apr+PlotnikovDL.AdminConsoleFor1C)

A single native Windows desktop console for managing **1C:Enterprise 8.3 and 8.5** servers across Windows and Linux. A calm **Overview** start dashboard highlights infrastructure health and surfaces alerts directly on the Windows 11 taskbar icon, alongside clusters, infobases, scheduled backups, active user sessions, license balances, local Windows services, and server resource usage in one window - without re-registering the built-in MMC snap-in between platform versions.

> **UI language:** Russian UI only (the Inno Setup installer supports both Russian and English).
> **Disclaimer:** Independent free open-source project (`AdminConsoleFor1C`, MIT). Not affiliated with 1C Company and not the commercial "1C:Administration Center" ("1С:Центр администрирования") included in the 1C Corporate Toolset (КИП).

Current release: **[2.0.0](https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/tag/v2.0.0)** ([Russian release notes](docs/releases/2.0.0.md)).

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/overview-dark.png">
  <source media="(prefers-color-scheme: light)" srcset="docs/screenshots/overview.png">
  <img alt="AdminConsoleFor1C 2.0 Overview dashboard in light and dark themes" src="docs/screenshots/overview.png">
</picture>

## Why teams use AdminConsoleFor1C

| Operational challenge | How AdminConsoleFor1C helps |
|---|---|
| **At-a-glance morning health checks** | The **Overview** dashboard summarizes servers, backups, active sessions, and license headroom in one calm view, lists prioritized issues with 1-click navigation, and reflects warning/critical states on the Windows 11 taskbar icon |
| **Mixed `8.3` and `8.5` servers on Windows and Linux** | Manage production Linux clusters, Windows hosts, staging `8.5` servers, and VPN branch offices in one window without `RegMSC.cmd` |
| **Unattended nightly backups and disk safety** | Run hot MS SQL Server / PostgreSQL backups and `.dt` exports on a Windows Task Scheduler schedule (even after server reboot without user logon), with automatic integrity verification and retention cleanup |
| **Stress-free 1C configuration updates** | One guided "Prepare for update" dialog locks new logins and background jobs, warns and disconnects active sessions, and takes a safety backup before you launch Designer |
| **Unexpected license shortages or expiring keys** | Track `Total / Occupied / Remaining` seats across software `.lic` pools, HASP hardware keys, and remote servers, with early expiration alerts and per-user breakdown |
| **Sudden slowdowns and DBMS locks** | Spot blocking user sessions, high-memory worker processes, and stopped Windows services in seconds |

## Quick install

Install via **WinGet** (`2.0.0` submitted in [microsoft/winget-pkgs#522097](https://github.com/microsoft/winget-pkgs/pull/522097), `1.5.0` currently live in WinGet):

```powershell
winget install --id PlotnikovDL.AdminConsoleFor1C --exact
```

Or download directly from [GitHub Releases](https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/latest):
- **Installer (Inno Setup):** `AdminConsoleFor1C-2.0.0-win-x64-setup.exe` (`53.88 MB` + `.sha256`).
- **Portable ZIP:** `AdminConsoleFor1C-2.0.0-win-x64-portable.zip` (`75.64 MB` + `.sha256`).

Runs on **Windows 10/11 and Windows Server (`x64`)**. Self-contained `.NET` and Windows App SDK runtime is bundled; no JVM or extra servers are required. Standard 1C platform administration tools (`rac`/`ras`) installed on the admin workstation are used to communicate with 1C clusters.

## Feature tour (Russian UI only)

| Scheduled backups & unattended Task Scheduler | Guided infobase update preparation |
|---|---|
| [![Scheduled backups workspace](docs/screenshots/backups-jobs.png)](docs/screenshots/backups-jobs.png) | [![Prepare infobase for update](docs/screenshots/infobases-prepare-update.png)](docs/screenshots/infobases-prepare-update.png) |

| Active sessions & DBMS lock inspection | License balance, HASP keys & expiration alerts |
|---|---|
| [![Active sessions and details](docs/screenshots/sessions-details.png)](docs/screenshots/sessions-details.png) | [![Available licenses and remaining seats](docs/screenshots/licenses-available.png)](docs/screenshots/licenses-available.png) |

| Clusters 8.3 & 8.5 (Windows & Linux) | Local Windows services & live resource usage |
|---|---|
| [![Clusters and working processes](docs/screenshots/clusters.png)](docs/screenshots/clusters.png) | [![Processes RAM and CPU usage](docs/screenshots/processes.png)](docs/screenshots/processes.png) |

## Key capabilities

- **Overview dashboard & live taskbar icon:** single-glance infrastructure health banner, prioritized attention items with direct navigation, four summary cards, and a 3-state Windows 11 taskbar alert overlay (`ITaskbarList3.SetOverlayIcon`).
- **Backup center:** hot SQL backups (`MS SQL Server` and `PostgreSQL`) and `ibcmd` `.dt` exports, native Windows Task Scheduler jobs running headless in the background, integrity verification, safe retention rotation, confirmed restore, and Windows Event Log reporting.
- **Infobases:** unified cross-server inventory with instant lock indicators, one-click 1C client/Designer launch with version matching, safe cluster migration without recreating databases, and the 3-step update preparation dialog.
- **Sessions:** cross-cluster session list with one-click counter filters (Designer, background jobs, locks, hibernating), detailed session cards, and graceful termination with user messages.
- **Licenses (read-only):** unified `Total / Occupied / Remaining` view across local `.lic` files, HASP hardware keys, and remote cluster pools, plus occupied license breakdown.
- **Clusters, services & processes:** read-only cluster topology and worker process metrics, local Windows service management with one-time elevation mode, and live RAM/CPU process monitoring.
- **Native Windows 11 experience:** light and dark themes, flicker-free in-place list updates, column chooser, keyboard shortcuts, and built-in GitHub Releases updater with SHA-256 verification.

## Good to know

- **Client OS & language:** runs on **Windows `x64` only** (manages both Windows and Linux 1C servers remotely). Application UI is **Russian UI only**.
- **Read-only safety:** `Clusters` and `Licenses` sections are read-only by design.
- **Local-only data:** connects directly to your 1C servers and DBMS; optional saved passwords are encrypted with Windows DPAPI (`CurrentUser`).
- **Unsigned binaries:** release EXE files are currently unsigned (Windows SmartScreen may display a prompt; verify `.sha256` before running).

## Community & feedback

- **Questions & feature ideas:** [GitHub Discussions](https://github.com/PlotnikovDL/AdminConsoleFor1C/discussions)
- **Bug reports:** [GitHub Issues](https://github.com/PlotnikovDL/AdminConsoleFor1C/issues)
- **Support the project:** if `AdminConsoleFor1C` saves you time, consider giving the repository a **Star** on GitHub so other 1C administrators can discover it.

## Documentation

- [README.md](README.md) - full Russian overview with 19 feature screenshots, comparison table, and FAQ.
- [docs/releases/2.0.0.md](docs/releases/2.0.0.md) - release notes and automated test summary (`710/710`).
- [SECURITY.md](SECURITY.md) - security model and vulnerability reporting.
- [docs/rac-commands.md](docs/rac-commands.md) - `rac`, `.lic`, and Sentinel LDK technical reference.
- [docs/technology-stack.md](docs/technology-stack.md) and [docs/ui-guidelines.md](docs/ui-guidelines.md) - architecture and WinUI 3 guidelines.
- [CONTRIBUTING.md](CONTRIBUTING.md) and [LICENSE](LICENSE) (MIT).
