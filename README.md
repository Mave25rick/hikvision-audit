# Hikvision Audit (VideoRetention Pro)

[![.NET CI](https://github.com/Mave25rick/hikvision-audit/actions/workflows/ci.yml/badge.svg)](https://github.com/Mave25rick/hikvision-audit/actions/workflows/ci.yml)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)

> Leer esta documentación en español: [README.es.md](README.es.md)

Desktop application built with C# / WPF (.NET 10) and a companion Windows Service for auditing Hikvision recorders (NVRs, DVRs, and HVRs) over the ISAPI protocol.

This project was built to solve a practical operational problem when managing dozens of recorders across distributed sites: logging into each device one by one via a web browser or iVMS-4200 does not scale and frequently produces misleading retention figures whenever disks contain recording gaps, device clocks drift, or local accounts are created without authorization.

---

## Screenshots

| Store & Recorder Monitoring | Hardware Inventory & S.M.A.R.T. Health |
| :---: | :---: |
| ![Stores](docs/screenshots/01-stores.png) | ![Inventory](docs/screenshots/02-inventory.png) |

| NVR User Governance & Forensic Alerts | Consolidated Retention Reports |
| :---: | :---: |
| ![Users & Security](docs/screenshots/03-users-security.png) | ![Consolidated Reports](docs/screenshots/04-consolidated-reports.png) |

---

## Current Capabilities (What Is Implemented Today)

### 1. Accurate Recording Retention Verification
Rather than trusting the oldest timestamp returned by a naive query, the retention engine cross-checks `ISAPI/ContentMgmt/search` responses against common Hikvision firmware quirks:
- **Device Clock Alignment (`/ISAPI/System/time`):** uses the recorder's internal clock as the reference frame to avoid timezone skew and flags recorders whose clock drifts by more than 24 hours from the host.
- **365-Day Query Clamping Detection:** several DVR firmwares (such as `V4.21.x`) echo back the exact lower query boundary when asked for a wide date range. The search service detects clamped boundaries and bisects the actual start of the recording cycle.
- **Orphan / Locked Clip Filtering:** if a disk holds an old locked clip separated from the current overwrite cycle by 14 or more empty days, the analyzer measures the active continuous cycle rather than reporting an inflated retention span.
- **Fallen Camera vs. Empty Port Classification:** before skipping a channel currently showing `NO VIDEO`, the analyzer checks for existing disk recordings, inventory history, custom channel names, or configured IP cameras so offline cameras with historical footage are still audited.
- **Three Continuity Inspection Modes** (configurable from 1 to 60 months):
  - *Fast*: locates the first and last clip of the active cycle.
  - *Smart Continuity*: checks each of the last 7 days individually plus proportional checkpoints across the full historical span.
  - *Deep Audit*: verifies day-by-day recording presence.

### 2. Review Workflow and Consolidated Excel Reports
- Completed analysis runs enter a review queue where operators can inspect per-channel results, adjust notes, or reject anomalous runs before approval.
- Approved runs can be grouped into consolidated historical reports and exported to Excel (`.xlsx`) with separate date and time columns for both the first and last recorded clip on every channel.

### 3. Hardware Inventory and S.M.A.R.T. Disk Health
- Centralized collection of recorder model, firmware version, serial number, and MAC address, tracking hardware replacements over time.
- Unified view (per site or across all sites) of IP and analog cameras with live signal status.
- Storage bay inspection and S.M.A.R.T. attribute parsing (`PowerOnHours`, model, serial number, capacity, and health status), raising preventive wear alerts once a drive exceeds 35,040 power-on hours (~4 years) or reports degraded health.

### 4. NVR User Governance and 24/7 Forensic Worker
- **Account & Permission Auditing:** retrieves device accounts and per-camera permissions (`ISAPI/Security/users` and `userPermission`), separating whitelisted accounts from temporary or unauthorized users.
- **Multi-Generation Firmware Support:** handles `ISAPI ver20`, `ver10` (including native slot-template cloning on 16/32-slot TurboHD DVRs and lowercase role constraints), and event searches across both `log.hikvision.com` and `log.std-cgi.com` (`V3.3.x` and `V3.4.x` devices).
- **Single & Bulk Provisioning:** create accounts with per-camera privileges (`Live View`, `Playback`, `Log Search`), whitelist existing accounts, or bulk-delete unauthorized users with automatic CSV audit logs.
- **Strict Forensic Timestamp Separation:** clearly separates the true device creation timestamp (`Creación en NVR`, derived strictly from `remoteCfgPara` / `localCfgPara` configuration events) from the audit discovery timestamp (`Detectado Auditoría`), never conflating routine logins with account creation dates.
- **Autonomous `VideoRetentionPro.AuditWorker`:** background worker service ready to run 24/7 as a Windows Service to track active sessions and detect newly created accounts before the recorder's circular log buffer rotates.

---

## Current Limitations & Project Roadmap (Where Contributors Can Help)

1. **Hikvision Firmware Log Constraints:** Hikvision recorders do not store an account creation date in `/ISAPI/Security/users`; they only log `CfgPara` events in a ~2,000-entry circular buffer without naming the target user. Running `AuditWorker` continuously is currently required to guarantee zero missed creation events on high-traffic recorders.
2. **Multi-Vendor Support (Dahua / ONVIF / Uniview):** networking under `Infrastructure/Hikvision` currently targets Hikvision ISAPI XML exclusively. Abstracting vendor providers to support Dahua HTTP CGI and ONVIF Profile S / Profile G is a primary goal.
3. **Multi-User 3-Tier Server Architecture (`v2.0` Goal) & Worker Portability:** persistence currently supports embedded **SQLite** (zero-config default) and **SQL Server**, while recorder credentials use Windows DPAPI locally. Introducing an ASP.NET Core API server layer (`v2.0`), PostgreSQL support, and a shared/portable key vault will let multiple remote operators connect without direct DB or NVR network access and enable Linux / Docker deployments for `AuditWorker`.
4. **Outbound Alerting Channels:** adding Webhook, SMTP, Telegram, or Microsoft Teams notifications when `AuditWorker` detects unauthorized accounts, S.M.A.R.T. disk warnings, or retention drops.
5. **Broader Firmware Coverage:** expanding XML parser test fixtures with sanitized payloads from DeepinMind, AcuSense `V5.x`, I/M-Series NVRs, and legacy hybrid DVRs.
6. **UI Localization (i18n):** the C# codebase identifiers are in English while the WPF UI labels currently default to Spanish; adding `.resx` multi-language support (English / Spanish) is an open area for contributors.

---

## Solution Structure

- `VideoRetentionPro/`: Main WPF desktop client (`.NET 10`) organized into `Domain`, `Application`, `Infrastructure`, and `Presentation` layers.
- `VideoRetentionPro.AuditWorker/`: Autonomous background worker (`.NET 10`) capable of running as a console process or Windows Service.
- `VideoRetentionPro.Tests/`: 204 unit and integration tests (xUnit, Moq, FluentAssertions, SQLite/InMemory).

---

## Quick Start & Installation

### Option 1: Portable Zero-Install Release (SQLite Embedded)
No external database server is required:
1. Download `HikvisionAudit-v1.0.0-win-x64.zip` from [GitHub Releases](https://github.com/Mave25rick/hikvision-audit/releases).
2. Extract the archive and run `VideoRetentionPro.exe`. On first launch, it creates a local SQLite database at `data/hikvision-audit.db` in WAL mode.
3. Want to explore the interface before adding your own recorders? Launch with `--demo`:
```powershell
.\VideoRetentionPro.exe --demo
```

### Option 2: Build from Source

#### Prerequisites
- **OS:** Windows 10 / 11 or Windows Server 2019+ (x64).
- **SDK:** [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
- **Database:** Embedded **SQLite** by default (zero setup), or optional **Microsoft SQL Server** for centralized deployments.

```powershell
git clone https://github.com/Mave25rick/hikvision-audit.git
cd hikvision-audit
dotnet build -c Release
dotnet run --project VideoRetentionPro -c Release
```

### Option 3: Enterprise SQL Server Mode (Optional)
To point the client and `AuditWorker` to a centralized SQL Server instance, use the built-in **Database Configuration** dialog in Settings (`Configuración` -> `Base de Datos`) or configure `appsettings.Local.json` / `appsettings.json`:
```json
{
  "Database": {
    "Provider": "SqlServer"
  },
  "ConnectionStrings": {
    "DefaultConnection": "Server=localhost;Database=HkDB;Trusted_Connection=True;TrustServerCertificate=True"
  }
}
```
When using `SqlServer`, Entity Framework Core applies all pending migrations automatically at startup.

### Publish Standalone Portable Build
```powershell
dotnet publish VideoRetentionPro/VideoRetentionPro.csproj -c Release -r win-x64 --self-contained true -p:ExcludeLocalAppSettings=true -o ./publish/app
```

### Register the 24/7 Windows Service (Optional)
```powershell
dotnet publish VideoRetentionPro.AuditWorker/VideoRetentionPro.AuditWorker.csproj -c Release -r win-x64 --self-contained true -o C:\Services\HikvisionAuditWorker

# Run in an elevated PowerShell prompt:
sc.exe create "VideoRetentionAuditService" binPath= "C:\Services\HikvisionAuditWorker\VideoRetentionPro.AuditWorker.exe" start= auto
sc.exe start "VideoRetentionAuditService"
```

### Run Tests
```powershell
dotnet test -c Release
```

---

## Contributing

1. Fork the repository and create a feature or fix branch.
2. When reporting XML parsing issues on a specific Hikvision model, please include the recorder model, firmware version, and a sanitized XML response (removing real serial numbers, usernames, and IP addresses).
3. Ensure all tests pass (`dotnet test -c Release`) before submitting a Pull Request.

---

## Operational Disclaimer & License

This software reads recording metadata, hardware health, and user configuration via HTTP/ISAPI; it does not download, stream, or store video backups. Physical recording integrity remains the responsibility of the underlying NVR/DVR hardware.

Licensed under the **GNU General Public License v3.0 (GPL-3.0)**. See [LICENSE](LICENSE) for full details.
