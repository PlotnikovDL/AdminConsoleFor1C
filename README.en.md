<img src="src/AdminConsoleFor1C.App/Assets/Square150x150Logo.scale-100.png" width="96" height="96" align="right" alt="AdminConsoleFor1C icon">

# AdminConsoleFor1C (1C:Enterprise Server Administration Console)

[Русский](README.md) | **English**

[![Latest release](https://img.shields.io/github/v/release/PlotnikovDL/AdminConsoleFor1C)](https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/latest)
[![MIT License](https://img.shields.io/github/license/PlotnikovDL/AdminConsoleFor1C)](LICENSE)
[![CI](https://github.com/PlotnikovDL/AdminConsoleFor1C/actions/workflows/ci.yml/badge.svg)](https://github.com/PlotnikovDL/AdminConsoleFor1C/actions/workflows/ci.yml)
[![WinGet](https://img.shields.io/winget/v/PlotnikovDL.AdminConsoleFor1C)](https://github.com/microsoft/winget-pkgs/pulls?q=is%3Apr+PlotnikovDL.AdminConsoleFor1C)

Free, independent, open-source (MIT) alternative to the built-in **1C:Enterprise** server administration MMC snap-in (`1CV8 Servers.msc` / `radmin.dll`) for Windows 10/11 and Windows Server, built with WinUI 3. It provides a native desktop RAS/RAC GUI to manage Windows services, processes, clusters, infobases, backups, sessions, and licenses across multiple 1C **8.3 and 8.5** servers (Windows and Linux, including over VPN) in a single window - without re-registering `RegMSC.cmd`.

> **UI language:** Russian only (the Inno Setup installer supports both Russian and English).
> **Disclaimer:** Not affiliated with 1C Company and not the commercial "1C:Administration Center" ("1С:Центр администрирования") included in the 1C Corporate Toolset (КИП).

Current release: **[1.5.0](https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/tag/v1.5.0)** ([Russian release notes](docs/releases/1.5.0.md)).

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/sessions-dark.png">
  <source media="(prefers-color-scheme: light)" srcset="docs/screenshots/sessions.png">
  <img alt="1C:Enterprise sessions across 8.3 and 8.5 servers in light and dark themes" src="docs/screenshots/sessions.png">
</picture>

## Quick install

Install via WinGet (`1.5.0` submitted in [microsoft/winget-pkgs#517539](https://github.com/microsoft/winget-pkgs/pull/517539), `1.4.0` is published via [microsoft/winget-pkgs#510579](https://github.com/microsoft/winget-pkgs/pull/510579)):

```powershell
winget install --id PlotnikovDL.AdminConsoleFor1C --exact
```

Or download directly from [GitHub Releases](https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/latest):
- **Installer (Inno Setup):** `AdminConsoleFor1C-1.5.0-win-x64-setup.exe` (`53.48 MB` + `.sha256`).
- **Portable ZIP:** `AdminConsoleFor1C-1.5.0-win-x64-portable.zip` (`75.23 MB` + `.sha256`).

## Key facts

| Item | Value |
|---|---|
| Client OS | Windows 10 1809 (build 17763)+, Windows 11, Windows Server 2019+, `x64` |
| 1C:Enterprise servers | `8.3` and `8.5` side by side (tested on `8.3.27` and `8.5.1`), Windows and Linux |
| Supported DBMS | `MS SQL Server`, `PostgreSQL`, `IBM DB2`, `Oracle Database` |
| RAS modes | Local pooled `ras.exe` (`host:1540`, 3-minute TTL) or direct remote `ras` (`host:1545`) |
| Runtime | Self-contained `.NET` and Windows App SDK; no JVM or ITS Java archive required |
| Automated checks | `705/705` (`603` unit tests + `102` ViewModel state checks) |
| UI language | Russian only |
| License | MIT |

## Features

- **Windows services:** register, edit, start, stop, restart, and delete local `ragent.exe` and `ras.exe` services (with gMSA support, automatic discovery of unregistered agents, and an optional elevated worker session to avoid repeated UAC prompts).
- **Processes:** inspect and terminate `ragent.exe`, `rmngr.exe`, `rphost.exe`, `ras.exe`, `dbgs.exe`, `crserver.exe`, and `ibsrv.exe` with RAM, CPU %, uptime, PID, and role-labeled IPv4/IPv6 ports.
- **Clusters (read-only):** view clusters, working servers, cluster managers, `rphost` worker processes (performance, capacity, connections, memory, call times), and cluster parameters across `8.3` and `8.5` simultaneously, with direct links to local Windows services.
- **Infobases:** inspect details, create empty server infobases, edit parameters (`rac infobase update`), migrate registration between clusters without recreating the database (`--create-database` is omitted), toggle session/scheduled-job locks with background status loading across the full list, launch 1C clients (thin client, thick client, Designer) with automatic version matching, copy `Srvr/Ref` connection strings, and drop registrations with name confirmation.
- **Backups and restore:** manual and scheduled SQL backups (**MS SQL Server** `.bak` via `Microsoft.Data.SqlClient` and **PostgreSQL** `pg_dump -Fc`) and `ibcmd` `.dt` exports with automatic `rac` infobase locking, saved job profiles (`backup-jobs.json`, DPAPI-encrypted credentials), native Windows Task Scheduler integration (`\AdminConsoleFor1C\...`) with headless `--backup-run` execution, safe retention rotation, integrity verification, confirmed restore, `.ps1` script export, and Windows Event Log reporting (Event IDs `101`-`120`).
- **Sessions:** compact `WinUI.TableView` with column chooser, context menus, quick filters (Designer, background jobs, locks, hibernating) with counters, right-hand details pane, selection persistence on refresh, and bulk termination.
- **Licenses (read-only):** available and remaining counts from local `.lic` files (without storing PIN codes or signatures), HASP hardware keys via Sentinel LDK Admin Control Center (`127.0.0.1:1947`, with USB PnP fallback), and remote `rac` pools; occupied server and client licenses.
- **Updates and settings:** system/light/dark themes with Mica, configurable refresh intervals and RAS/`rac` timeouts, extra `1cv8` paths, saved column visibility, and built-in GitHub Releases auto-updater with SHA-256 verification.

## Limitations

- Client runs on **Windows `x64` only** (Linux 1C servers are managed remotely via `ras:1545`).
- Application UI is **Russian only**.
- `Clusters` and `Licenses` views are **read-only**.
- Release EXE binaries are currently **unsigned** (Windows SmartScreen may display a warning; verify `.sha256` before running).
- 1C platform components (`rac.exe` / `ras.exe`) are not bundled.
- Because `rac infobase update` does not support `--security-level`, use infobase registration migration to change that setting.
- Standalone thin client installations under `Program Files\1cv8t` are not scanned automatically unless added to extra `1cv8` directories.
- Saved passwords (opt-in) are encrypted with Windows DPAPI (`CurrentUser`), but `rac.exe` requires passwords as CLI arguments (masked in UI, errors, and logs).

## Documentation (Russian)

- [README.md](README.md) - full documentation, comparison table, screenshots, and FAQ.
- [docs/rac-commands.md](docs/rac-commands.md) - `rac` CLI, `.lic`, and Sentinel LDK ACC reference (including `8.3` / `8.5` quirks).
- [docs/technology-stack.md](docs/technology-stack.md) - stack, packages, and architecture.
- [SECURITY.md](SECURITY.md) - security model and vulnerability reporting.
- [CONTRIBUTING.md](CONTRIBUTING.md) - contribution guide.
