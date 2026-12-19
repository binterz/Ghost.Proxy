# Ghost.Proxy

A self-hosted **reverse-proxy management plane** built on [YARP](https://microsoft.github.io/YARP/).
YARP is the data-plane engine that actually moves traffic; Ghost.Proxy wraps it with a
**Blazor Server management UI**, **dynamic runtime configuration** of host rules (no restarts),
and **automated TLS** via Let's Encrypt (ACME) with HTTP-01 and DNS-01 challenges.

In short: **YARP does the proxying; Ghost.Proxy is the control plane you operate it with.**

## Features

- **Dynamic host rules** — add/edit/enable/disable/delete routing rules (hostname + optional
  path prefix → backend target) that hot-reload into YARP at runtime.
- **Management UI** — nginxproxymanager/IIS-style admin panel with full CRUD:
  - `/` — host rules
  - `/certificates` — request / renew / delete certificates, with status, expiry and errors
  - `/settings` — database-backed runtime settings with hot-apply overrides
- **Automated certificates** — ACME issuance/renewal via Certes (Let's Encrypt staging by
  default, production or custom directory supported), HTTP-01 and DNS-01 challenges.
- **DNS provider integration** — Technitium first (pluggable `IDnsProvider` abstraction) for
  DNS-01 challenge automation.
- **Async execution modes** — issue certificates in-process (`HostedService`) or offload to an
  Azure Function via Service Bus (`AzureFunction`).
- **TLS termination** — optional Kestrel HTTPS listener with per-hostname SNI certificate
  selection from the issued-certificate store.
- **SQLite persistence** — host rules, certificate records and settings in one embedded EF Core
  database; issued certificates stored as PFX files on disk.

## Architecture

| Project | Responsibility |
|---------|----------------|
| `src/Ghost.Proxy` | Host: YARP data plane, Blazor management UI, minimal management API, composition root |
| `src/Ghost.Proxy.Core` | Domain model, EF Core persistence, dynamic YARP config, rules & settings services |
| `src/Ghost.Proxy.Certificates` | ACME lifecycle (Certes), challenge handlers, issuance orchestration, execution modes, cert storage |
| `src/Ghost.Proxy.Dns` | DNS providers (Technitium REST client) |
| `src/Ghost.Proxy.Functions` | Azure Functions (isolated worker): Service Bus trigger that executes certificate work |

Dependency direction: `Host/Functions → {Core, Certificates, Dns}`, `Certificates/Dns → Core`.
Full details in [`docs/agent/architecture.md`](docs/agent/architecture.md).

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (`dotnet --version` to confirm)
- For DNS-01: a reachable Technitium DNS server (or another provider you wire up)
- For `AzureFunction` mode: an Azure Service Bus namespace + the Functions runtime

## Getting started

```bash
dotnet restore
dotnet build
dotnet test
dotnet run --project src/Ghost.Proxy
```

The app starts at **http://localhost:5228** (see `src/Ghost.Proxy/Properties/launchSettings.json`
for the HTTPS profile). On first run it creates the SQLite database (`ghost-proxy.db`) and
opens the management UI. The database and `certs/` directory are git-ignored.

> **Note:** the management UI has no authentication yet — expose it only on trusted networks.
> YARP routes match on explicit hostnames, so the UI is unaffected by host rules unless a rule
> targets the UI's own host.

## Configuration

Configuration is **BYO**: `appsettings.json`, environment variables, or Docker. The standard
`__` double-underscore convention maps to sections, e.g. `Certificates__Mode=HostedService`.
Keep secrets (connection strings, DNS tokens, PFX password) in environment variables or user
secrets — never commit them.

### Connection string

| Key | Default | Purpose |
|-----|---------|---------|
| `ConnectionStrings:GhostProxy` | `Data Source=ghost-proxy.db` | SQLite database for rules, certificates and settings |

### `Certificates` section

| Key | Default | Purpose |
|-----|---------|---------|
| `Mode` | `Disabled` | `Disabled` \| `HostedService` \| `AzureFunction` — who runs issuance |
| `Challenge:Type` | `Http01` | `Http01` \| `Dns01` — ACME challenge type |
| `Acme:Server` | `LetsEncryptStaging` | `LetsEncryptStaging` \| `LetsEncryptProduction` \| `Custom` |
| `Acme:DirectoryUrl` | — | Required when `Server` is `Custom` |
| `Acme:ContactEmail` | — | ACME account contact |
| `Acme:AccountKeyPath` | `certs/acme-account.key` | Persisted ACME account key |
| `Storage:CertificateDirectory` | `certs` | Where issued PFX files live |
| `Storage:PfxPassword` | *(empty)* | PFX encryption password (secret) |
| `ServiceBus:ConnectionString` | — | Required in `AzureFunction` mode (secret) |
| `ServiceBus:QueueName` | — | Required in `AzureFunction` mode |
| `Tls:Enabled` | `false` | Enable the Kestrel HTTPS listener |
| `Tls:Port` | `5443` | HTTPS listen port |
| `Tls:RefreshIntervalSeconds` | `30` | SNI certificate snapshot refresh interval |
| `ReconcileIntervalMinutes` | `10` | Worker reconciliation cadence |
| `RenewalThresholdDays` | `30` | Renew when expiry is within this window |
| `ValidationPollSeconds` / `ValidationTimeoutMinutes` | `5` / `5` | ACME validation polling |

### `Dns:Technitium` section (DNS-01)

| Key | Purpose |
|-----|---------|
| `ServerUrl` | Technitium server URL (required) |
| `Token` | API token — **or** configure `User` + `Password` and a token is created automatically |
| `Zone` | Optional DNS zone for TXT challenge records |
| `TtlSeconds` | Optional TXT record TTL (0 omits it) |

### Example

```jsonc
{
  "ConnectionStrings": { "GhostProxy": "Data Source=ghost-proxy.db" },
  "Certificates": {
    "Mode": "HostedService",
    "Challenge": { "Type": "Dns01" },
    "Acme": { "Server": "LetsEncryptStaging", "ContactEmail": "ops@example.com" },
    "Storage": { "CertificateDirectory": "certs" },
    "Tls": { "Enabled": true, "Port": 5443 }
  },
  "Dns": { "Technitium": { "ServerUrl": "https://dns.example.com:5380", "Zone": "example.com" } }
}
```

## Certificate issuance

- **`Disabled`** — no executor runs; requests stay `Pending` (UI shows a notice).
- **`HostedService`** — an in-process background worker reconciles due certificates.
  HTTP-01 challenges are served by the Host itself (`/.well-known/acme-challenge/*`).
- **`AzureFunction`** — the Host publishes work items to a Service Bus queue;
  `Ghost.Proxy.Functions` consumes them and runs the same issuance stack. Only **DNS-01**
  is supported in this mode (the Function cannot serve the Host's HTTP endpoint).

To run the Functions executor, copy
`src/Ghost.Proxy.Functions/local.settings.sample.json` to `local.settings.json`, fill in the
Service Bus connection and queue, and point it at the **same** SQLite database and certificate
directory as the Host.

## Management UI & API

UI pages: `/` (host rules), `/certificates`, `/settings` — all editable at runtime.

A minimal JSON API mirrors the UI (useful for scripting):

| Method & path | Action |
|---------------|--------|
| `GET /_ghost/rules` | List host rules |
| `POST /_ghost/rules` | Create a rule (`hostname`, `pathPrefix?`, `targetAddress`) |
| `PUT /_ghost/rules/{id}` | Update a rule |
| `DELETE /_ghost/rules/{id}` | Delete a rule |
| `GET /_ghost/certificates` | List certificates |
| `POST /_ghost/certificates` | Request a certificate (`hostname`) |
| `DELETE /_ghost/certificates/{id}` | Delete a certificate (and its PFX) |

## Runtime settings (database-backed)

The `/settings` page manages a single-row `AppSettings` table. A blank field means "inherit".
Precedence is **database override → appsettings/environment → code default**, resolved at the
point of use, so these values **hot-apply** without a restart:

- Renewal threshold (days) and reconcile interval (minutes)
- ACME server, custom directory URL, contact email
- DNS-01 zone and TTL

Secrets (Service Bus connection string, DNS credentials, PFX password) and startup-only
settings (execution mode, challenge type, TLS listener, storage paths) deliberately stay in
appsettings/environment and are shown read-only on the settings page.

## Development

```bash
dotnet build                      # build the solution
dotnet test                       # run all tests (xUnit)
dotnet format                     # apply formatting (use --verify-no-changes in CI)
```

Tests live under `tests/` (one project per production area). Coding conventions and agent
workflow live in [`AGENTS.md`](AGENTS.md) and [`docs/agent/`](docs/agent/).

## Status & limitations

Pre-production:

- The Technitium provider and the full ACME flow are built from documented APIs but **not yet
  exercised against live servers**.
- Single-node deployment; multi-node/HA is TBD.
- The management UI has **no authentication/authorization** yet.
- Schema bootstraps with EF Core `EnsureCreated` (+ a startup guard for the settings table);
  proper migrations are on the backlog.