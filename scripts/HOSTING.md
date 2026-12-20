# Hosting Exchange Online Mailbox Status Dashboard (Windows x64 Standalone)

This package contains a **self-contained Windows x64 executable** (`MailboxDashboard.exe`) that bundles the entire Exchange Control Center (Blazor UI, `/api/v1/*` REST API, Background Collector Worker, and SQLite database engine) with **no .NET runtime or Docker required** on the target host.

## Quick Start (Interactive)

1. Extract the package to a folder on the hosting machine (for example, `C:\Services\MailboxDashboard`).
2. Double-click `MailboxDashboard.exe` or run from PowerShell:
   ```powershell
   .\MailboxDashboard.exe
   ```
3. Open a browser to `http://localhost:5080` (or `http://<server-ip>:5080`).

To change the port or bind address:
```powershell
.\MailboxDashboard.exe --urls "http://0.0.0.0:8080"
```
(Or edit `"Urls"` in `appsettings.json`.)

## Install as a Windows Service (Recommended for Servers)

Run an elevated PowerShell prompt in the extracted folder:
```powershell
.\Install-WindowsService.ps1 -Install -Port 5080
```

To remove the service later:
```powershell
.\Install-WindowsService.ps1 -Uninstall
```

## Configuration (`/config` UI & `appsettings.json`)

- **Browser Configuration Page (`/config`)**: Open `http://localhost:5080/config` to configure paths, Microsoft Graph / Exchange Online authentication, quota thresholds, alert emails, raw JSON settings, and dashboard visualization presets (**Executive M365 Operations**, **Neon Analytics**, or **Custom Mix**).
- **Live Override File**: Settings saved from `/config` are written to `mailbox-dashboard.config.json` in the application directory and reloaded live (restart the service only when changing `StorageMode` or `SqlitePath`).
- **Database**: Uses SQLite at `data\mailbox-dashboard.db` automatically (zero dependencies). To switch to PostgreSQL and/or Redis, populate `ConnectionStrings:mailboxdb` and `ConnectionStrings:cache` in `appsettings.json`.
- **Collectors**:
  - Defaults to `Demo` so all dashboards work immediately.
  - Set `MailboxDashboard:Collection:DefaultCollector` to `MicrosoftGraph` (with `TenantId`, `ClientId`, `ClientSecret`, and `config\graph-mailbox-mapping.csv`) or `ExchangeOnlinePowerShell` (with PowerShell 7 + `ExchangeOnlineManagement`) for live tenant collection.
- **Health Checks**:
  - Readiness: `GET /health`
  - Liveness: `GET /alive`
  - OpenAPI spec: `GET /openapi/v1.json`
  - Runtime config API: `GET/PUT /api/v1/config` and `GET/PUT /api/v1/config/raw`
