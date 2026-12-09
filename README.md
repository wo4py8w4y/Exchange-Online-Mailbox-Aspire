# Exchange Online Mailbox Status Dashboard — Microsoft Aspire (.NET 10)

A distributed, observable **.NET 10 + Microsoft Aspire 13.6.5** re-architecture of the [Exchange Online Mailbox Status Dashboard](https://github.com/wo4py8w4y/Exchange-Online-Mailbox-Status-Dashboard), featuring a Blazor Interactive Server Exchange Control Center UI, ASP.NET Core Minimal APIs, EF Core (PostgreSQL + containerless SQLite fallback), Redis caching, and a pluggable background collector worker supporting **Synthetic Demo Data**, **Native Microsoft Graph v1.0**, **Exchange Online PowerShell Bridge**, and **Legacy `data.json`/`history.json` import/export**.

---

## Architecture

```
                         ┌─────────────────────────────────────┐
                         │    MailboxDashboard.AppHost         │
                         │  (Microsoft Aspire Orchestrator)    │
                         └──────┬──────────┬──────────┬────────┘
                                │          │          │
              ┌─────────────────┘          │          └────────────────┐
              ▼                            ▼                           ▼
┌───────────────────────────┐  ┌──────────────────────────┐  ┌──────────────────────────┐
│  MailboxDashboard.Web     │  │ MailboxDashboard.Api     │  │ MailboxDashboard.Worker  │
│  Blazor Web App (.NET 10) │─▶│ ASP.NET Core Minimal API │  │ Background Collector     │
│  Interactive Server + ECC │  │ OpenAPI + Caching + Jobs │  │ PeriodicTimer Scheduler  │
└───────────────────────────┘  └────────────┬─────────────┘  └────────────┬─────────────┘
                                            │                             │
                                            ├──────────────┬──────────────┘
                                            ▼              ▼
                                   ┌─────────────────┐  ┌───────────────┐
                                   │ PostgreSQL (EF) │  │ Redis Cache   │
                                   │ (or SQLite dev) │  │ (or InMemory) │
                                   └─────────────────┘  └───────────────┘
```

### Projects

| Project | Purpose |
| --- | --- |
| `src/MailboxDashboard.AppHost` | Microsoft Aspire AppHost orchestrating PostgreSQL, Redis, API, Collector Worker, and Blazor Web Frontend (plus `--UseSqliteFallback=true` for containerless local development). |
| `src/MailboxDashboard.ServiceDefaults` | OpenTelemetry logging, distributed tracing (`MailboxDashboard.Collector`), custom collection metrics, health checks (`/health`, `/alive`), service discovery, and HTTP resilience. |
| `src/MailboxDashboard.Core` | Domain entities keyed durably on `ExchangeGuid`, API contracts, `ScopeEvaluationEngine` (`*`, `?`, `re:`), `MailboxValidationEngine`, `ReportBuilder` (CSV/JSON + SHA-256), and `LegacyJsonMapper`. |
| `src/MailboxDashboard.Infrastructure` | Dual-provider `MailboxDbContext` (PostgreSQL + SQLite), `DemoDataMailboxCollector`, `MicrosoftGraphMailboxCollector`, `ExchangeOnlinePowerShellCollector`, `AlertNotificationService`, `CollectionOrchestrator`, and `MailboxQueryService`. |
| `src/MailboxDashboard.ApiService` | RESTful Minimal API (`/api/v1/*`) with Redis distributed caching, OpenAPI, on-demand collection triggers, validation/repair, and report exports. |
| `src/MailboxDashboard.CollectorWorker` | Background worker running scheduled mailbox collections and emitting OpenTelemetry metrics & traces into the Aspire Dashboard. |
| `src/MailboxDashboard.Web` | Blazor Interactive Server **Exchange Control Center** Aspire frontend referencing `MailboxDashboard.Web.Ui`. |
| `src/MailboxDashboard.Web.Ui` | Shared Razor Class Library containing all Exchange Control Center pages, SVG charts, themes, and UI state. |
| `src/MailboxDashboard.Standalone` | Self-contained all-in-one host (`MailboxDashboard.exe`) bundling Blazor UI + Minimal API + Background Collector + SQLite/PostgreSQL + Windows Service support for easy single-machine distribution. |
| `tests/MailboxDashboard.Tests` | xUnit unit and end-to-end API integration tests. |

---

## Quick Start

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Docker / Podman (for Aspire PostgreSQL + Redis containers) — **optional** if using SQLite fallback mode

### 1. Run with full Aspire stack (PostgreSQL + Redis)

```bash
dotnet run --project src/MailboxDashboard.AppHost
```

Aspire launches the **Aspire Dashboard** (logs, distributed traces, custom metrics, resource status), provisions PostgreSQL (`mailboxdb`) and Redis (`cache`), seeds realistic demo mailbox history automatically on first start, and serves the Blazor **Exchange Control Center**.

### 2. Run containerless with SQLite + In-Memory Cache fallback (no Docker required)

```bash
dotnet run --project src/MailboxDashboard.AppHost -- --UseSqliteFallback=true
```

### 3. Build a Distributable Self-Contained Executable (`win-x64`)

Build an all-in-one `MailboxDashboard.exe` (no .NET runtime or Docker required on the target Windows host) with Windows Service installation scripts:

```bash
# Linux / macOS:
./scripts/publish-standalone.sh win-x64

# Windows PowerShell:
.\scripts\Publish-Standalone.ps1 -Runtime win-x64
```

Output is written to `dist/win-x64/` and packaged as `dist/MailboxDashboard-win-x64.zip` with a `.sha256` checksum. See [scripts/HOSTING.md](scripts/HOSTING.md) for target-host deployment and Windows Service installation.

### 4. Run unit and integration tests

```bash
dotnet test MailboxDashboard.slnx
```

---

## Collectors & Live Tenant Configuration

### Synthetic Demo Data (`Demo`)
Enabled by default on first boot (`SeedDemoDataOnStartup: true`) so every chart, delegation access map, licensing gap, retention hold, and threshold alert works immediately without touching Exchange Online.

### Native C# Microsoft Graph v1.0 (`MicrosoftGraph`)
Faithfully implements the least-privileged Graph collector pattern from the reference repository:

| Endpoint | Application Permission | Admin Consent | Purpose |
| --- | --- | --- | --- |
| `/v1.0/reports/getMailboxUsageDetail(period='D7')` | `Reports.Read.All` | Yes | Storage, item counts, quotas, archive presence, last activity |
| `/v1.0/users?$select=id,displayName,...` | `User.Read.All` | Yes | Stable Graph user ID, primary SMTP, Exchange service plan |
| `/v1.0/users/{id}/mailboxSettings/userPurpose` | `MailboxSettings.Read` | Yes | User, shared, room, equipment, or linked classification |

- Requires a durable `GraphUserId,ExchangeGuid` CSV mapping (see [`config/graph-mailbox-mapping.example.csv`](config/graph-mailbox-mapping.example.csv)). Never fabricates `ExchangeGuid`.
- Refuses concealed usage-report identities rather than guessing.
- Marks Exchange-only fields (`ArchiveSizeGB`, `ArchiveItemCount`, `LastLogonTime`, `Permissions`, `Retention`, `LicenseRequired`) in `UnavailableFields` metadata so the UI displays **Unavailable** instead of misleading zeroes.

Configure via `dotnet user-secrets` or environment variables:

```json
{
  "MailboxDashboard": {
    "Collection": { "DefaultCollector": "MicrosoftGraph" },
    "Graph": {
      "TenantId": "<tenant-id>",
      "ClientId": "<app-client-id>",
      "ClientSecret": "<client-secret>",
      "MappingCsvPath": "config/graph-mailbox-mapping.csv",
      "UsagePeriod": "D7"
    }
  }
}
```

### Exchange Online PowerShell Bridge (`ExchangeOnlinePowerShell`)
Runs PowerShell 7 (`pwsh`) with `ExchangeOnlineManagement` (`Exchange.ManageAsApp` certificate auth or delegated sign-in) for full live Exchange statistics, archive sizes, delegation permissions, MRM holds, and `SKUAssigned` licensing compliance.

### Legacy Reference Repo Compatibility (`data.json` / `history.json`)
Visit **Reports & Backups** (`/reports`) in the Blazor UI (or `POST /api/v1/data/import` / `GET /api/v1/data/export/legacy-data`) to import existing `data.json` or `history.json` files from the original PowerShell `Exchange-Online-Mailbox-Status-Dashboard` or export SHA-256 verified snapshots.
