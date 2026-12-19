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
  - `/certificates` — request / renew / retry / delete certificates, with status, expiry and errors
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
- **Structured logging** — Serilog with console output and an optional [Seq](https://datalust.co/seq)
  sink (bundled as an opt-in compose fragment under `services/seq/`).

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
- For DNS-01: a Technitium DNS server (or another provider you wire up) **and public DNS
  delegation for the challenge zone** — Let's Encrypt validates from the internet (see
  [Certificate issuance](#certificate-issuance))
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

## Docker

A `compose.yaml` runs the Host (management UI + proxy + certificate engine) in one container.
All persistent state lives in the `ghost-data` volume, mounted at `/data`:

| Path | Contents |
|------|----------|
| `/data/ghost-proxy.db` | SQLite database (host rules, certificates, settings) |
| `/data/certs/` | Issued PFX files + ACME account key |

### Quickstart

```bash
cp .env.example .env    # edit values; .env is git-ignored — keep secrets there
docker compose up -d
```

The management UI is at **http://localhost:8080**. Follow logs with `docker compose logs -f`;
stop with `docker compose down` (the volume persists across restarts).

### Applying environment variables

Configuration follows the standard .NET convention: `Section__SubSection__Key` (double
underscores) maps to configuration paths — e.g. `Certificates__Acme__Server` sets
`Certificates:Acme:Server`. Environment variables **override** `appsettings.json`. Three ways
to apply them, in order of preference:

1. **`.env` file** — `docker compose` reads `.env` from the project directory automatically
   and substitutes values into `compose.yaml` (`${VARIABLE:-default}` syntax). Copy
   `.env.example` and edit; never commit `.env`. (Or keep it outside the repo entirely — see
   below.)
2. **`compose.yaml`** — add/edit entries under the service's `environment:` mapping.
3. **Shell or CLI** — `GHOST_HTTP_PORT=9090 docker compose up -d` (compose interpolates from
   the shell environment), or `docker compose run -e KEY=VALUE ...` for one-off runs.

#### Keeping the env file outside the repo (recommended for secrets)

The env file does not have to live in the repository — useful if you don't want tools or
agents with repo access to see your secrets. Point compose at it with `--env-file`:

```bash
install -d -m 700 ~/.config/ghost-proxy
cp .env.example ~/.config/ghost-proxy/ghost-proxy.env
chmod 600 ~/.config/ghost-proxy/ghost-proxy.env
$EDITOR ~/.config/ghost-proxy/ghost-proxy.env   # fill in real values

docker compose --env-file ~/.config/ghost-proxy/ghost-proxy.env up -d
```

Behaviour (verified with Docker Compose v5):

- `--env-file` takes any path your shell can read and **replaces** the repo's `.env` for
  interpolation — nothing secret needs to exist inside the repo.
- Shell environment variables take precedence over `--env-file`, so this works too:
  `set -a; source ~/.config/ghost-proxy/ghost-proxy.env; set +a; docker compose up -d`
- Everything else (compose file, image, volumes) is unaffected — only the file location
  changes. The flag is not persisted, so repeat `--env-file` on every compose invocation
  (or wrap the commands in a shell alias/function).

Example — DNS-01 challenges via Technitium with production ACME (put in `.env`):

```bash
CERTIFICATES_MODE=HostedService
CERTIFICATES_CHALLENGE_TYPE=Dns01
ACME_SERVER=LetsEncryptProduction
ACME_CONTACT_EMAIL=ops@example.com
TECHNITIUM_SERVER_URL=https://dns.example.com:5380
TECHNITIUM_TOKEN=your-api-token
TECHNITIUM_ZONE=example.com
```

Runtime-tunable values (renewal threshold, reconcile interval, ACME server, DNS-01 zone/TTL)
can also be changed later in the **Settings** UI page — those edits are stored in the database
and take precedence over environment variables.

### Ports

| Container port | Host mapping | Purpose |
|----------------|--------------|---------|
| 8080 | `${GHOST_HTTP_PORT:-8080}` | Management UI + proxied HTTP traffic |
| 5443 | `${GHOST_TLS_PORT:-5443}` | TLS termination for managed hostnames (`TLS_ENABLED=true`) |

For real deployments set `GHOST_HTTP_PORT=80` (required for HTTP-01 challenges) and map TLS
via `GHOST_TLS_PORT=443` + `TLS_ENABLED=true`.

### Optional: Seq log server

Logs go to the console by default. To also ship them to [Seq](https://datalust.co/seq), merge
the optional fragment — same project and network, the main stack file is untouched:

```bash
docker compose -f compose.yaml -f services/seq/compose.yaml up -d
```

- Seq UI + query API: **http://localhost:5341** — no login (the bundled instance is a
  localhost-only dev setup: authentication disabled, ingestion open, port bound to 127.0.0.1).
- The Host ships logs to Seq over the container network; no ingest port is published to the host.
- The host port is overridable via `SEQ_UI_PORT` (default 5341) — pick a free port if something
  else on the host already uses it.
- Logs persist in the `seq-data` volume; stop with the same two `-f` flags and `down`.
- To ship logs to **your own** Seq instead, skip the fragment and set `SEQ_SERVER_URL`
  (plus `SEQ_API_KEY` if that instance requires it) in `.env`.

### Notes

- The container runs as **non-root** (uid/gid 1001). Named volumes work out of the box; for
  **bind mounts** on Linux, `chown` the host directory to `1001:1001` first.
- **Data Protection keys are ephemeral:** they live inside the container
  (`/app/.aspnet/DataProtection-Keys`), not the `ghost-data` volume. After a rebuild or
  recreate, a browser holding an older antiforgery cookie logs
  `The antiforgery token could not be decrypted` once — harmless; the UI re-issues a token.
  Persisting the keys across recreations is on the backlog.
- Backup = back up the `ghost-data` volume (database + certificates):
  `docker run --rm -v ghost-proxy_ghost-data:/data -v "$PWD:/backup" alpine tar czf /backup/ghost-data.tgz -C /data .`
- The optional **Azure Functions executor is not containerized**: the upstream
  `dotnet-isolated` image has no arm64 manifest, and `AzureFunction` mode targets Azure anyway.
  Deploy `Ghost.Proxy.Functions` to Azure (or run it locally with Functions Core Tools) and
  point the Host at the same Service Bus queue (`SERVICE_BUS_CONNECTION`, `SERVICE_BUS_QUEUE`)
  and database.

## Configuration

Configuration is **BYO**: `appsettings.json`, environment variables, or Docker. The standard
`__` double-underscore convention maps to sections, e.g. `Certificates__Mode=HostedService`.
Keep secrets (connection strings, DNS tokens, PFX password) in environment variables or user
secrets — never commit them. For the container stack and how to apply environment variables
(`.env`, `environment:`, shell), see the [Docker](#docker) section.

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

> The zone must be **publicly resolvable** for DNS-01 validation — the Technitium server itself
> may stay private (see [Certificate issuance](#certificate-issuance)).

### Logging (Serilog)

The Host logs through [Serilog](https://serilog.net): the console sink is always on, and a
**Seq** sink is enabled when a server URL is set. Default levels: `Information` overall;
`Warning` for `Microsoft.AspNetCore` and `Microsoft.EntityFrameworkCore` (framework logs —
including per-command SQL traces — are noisy at Information). The former `Logging` appsettings
section is superseded and removed — these defaults are now configured in code.

| Key | Default | Purpose |
|-----|---------|---------|
| `Serilog:Seq:ServerUrl` | *(empty)* | Seq server URL — when set, log events are also shipped there (env: `Serilog__Seq__ServerUrl`) |
| `Serilog:Seq:ApiKey` | *(empty)* | Optional API key for Seq instances that require authenticated ingestion |

Docker: set `SEQ_SERVER_URL` / `SEQ_API_KEY` in `.env` for an external Seq, or run the bundled
instance — see [Docker → Optional: Seq log server](#optional-seq-log-server).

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
- **`HostedService`** — an in-process background worker reconciles due certificates; new
  requests are dispatched to the worker **immediately** (fire-and-forget — issuance can take
  minutes with DNS-01). The reconcile loop (default every 10 minutes, tunable in Settings) is
  the backstop for renewals. HTTP-01 challenges are served by the Host itself
  (`/.well-known/acme-challenge/*`).
- **`AzureFunction`** — the Host publishes work items to a Service Bus queue;
  `Ghost.Proxy.Functions` consumes them and runs the same issuance stack. Only **DNS-01**
  is supported in this mode (the Function cannot serve the Host's HTTP endpoint).

Failed certificates are never retried automatically — re-queue them with **Retry** on the
certificates page or `POST /_ghost/certificates/{id}/retry`. The same action re-queues an issued
certificate early and recovers a `Renewing` row orphaned by a crash (once it is older than the
validation timeout); while issuance is genuinely in progress it is refused.

**DNS-01 requires public DNS.** Let's Encrypt validates challenges from the internet: the zone
holding `_acme-challenge.<hostname>` must be **publicly resolvable** — delegated in the parent
zone to an internet-reachable server that serves the same records. Your Technitium server can
live on a private network (the Host only needs to reach its API), but without a public
delegation, validation fails with `No TXT record found` even though the record write succeeds.
Quick check — add any TXT record to the zone in Technitium, then resolve it publicly:

```bash
dig +short TXT <record-name> @8.8.8.8    # empty / NXDOMAIN ⇒ not publicly visible
```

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
| `POST /_ghost/certificates/{id}/retry` | Force-retry issuance (failed / stuck certificates) |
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

- The Technitium provider and ACME flow are exercised against a **live Technitium server and
  Let's Encrypt staging** (DNS-01 record writes + order/authorization polling work); full
  issuance additionally requires **public DNS delegation** for the challenge zone (see
  [Certificate issuance](#certificate-issuance)).
- Single-node deployment; multi-node/HA is TBD.
- The management UI has **no authentication/authorization** yet.
- Schema bootstraps with EF Core `EnsureCreated` (+ a startup guard for the settings table);
  proper migrations are on the backlog.