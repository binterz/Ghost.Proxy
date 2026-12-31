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
  - `/certificate-history` — database-backed request/issuance history for reviewing issues
  - `/dns-records` — edit records in the configured Technitium or Cloudflare zone
  - `/settings` — database-backed runtime settings with hot-apply overrides
- **Automated certificates** — ACME issuance/renewal via Certes (Let's Encrypt staging by
  default, production or custom directory supported), HTTP-01 and DNS-01 challenges.
- **Certificate history** — an append-only, database-backed log of every certificate request and
  issuance event (requested / processing / issued / failed / retry / deleted), viewable in the UI
  (per-certificate and across all certificates) or via the API — review issues without external logs.
- **DNS provider integration** — Technitium and Cloudflare providers behind a pluggable
  `IDnsProvider` abstraction, selected and configured in the management UI (**Settings → DNS**)
  for DNS-01 challenge automation and the DNS record editor; provider credentials are encrypted
  at rest.
- **Async execution modes** — issue certificates in-process (`HostedService`) or offload to an
  Azure Function via Service Bus (`AzureFunction`).
- **TLS termination** — optional Kestrel HTTPS listener with per-hostname SNI certificate
  selection from the issued-certificate store.
- **MySQL persistence** — host rules, certificate records, certificate history and settings in one
  EF Core database that the whole stack can share (schema managed with EF Core migrations); issued
  certificates stored as PFX files on disk.
- **Structured logging** — Serilog with console output and an optional [Seq](https://datalust.co/seq)
  sink (bundled as an opt-in compose fragment under `services/seq/`).
- **Metrics & dashboards** — OpenTelemetry metrics (HTTP server/client, .NET runtime, plus
  app-defined certificate and host-rule metrics) exported over OTLP to an opt-in
  **Prometheus + Grafana** stack (bundled as a compose fragment under `services/observability/`).

## Architecture

| Project | Responsibility |
|---------|----------------|
| `src/Ghost.Proxy` | Host: YARP data plane, Blazor management UI, minimal management API, composition root |
| `src/Ghost.Proxy.Core` | Domain model, EF Core persistence, dynamic YARP config, rules & settings services |
| `src/Ghost.Proxy.Certificates` | ACME lifecycle (Certes), challenge handlers, issuance orchestration, execution modes, cert storage |
| `src/Ghost.Proxy.Dns` | DNS providers (Technitium + Cloudflare REST clients), resolved from database settings at use time |
| `src/Ghost.Proxy.Functions` | Azure Functions (isolated worker): Service Bus trigger that executes certificate work |

Dependency direction: `Host/Functions → {Core, Certificates, Dns}`, `Certificates/Dns → Core`.
Full details in [`docs/agent/architecture.md`](docs/agent/architecture.md).

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (`dotnet --version` to confirm)
- A **MySQL** server (8.x) — the compose stack includes one (`ghost-proxy-db`); for local runs
  without Docker, point `ConnectionStrings:GhostProxy` at any MySQL instance
- For DNS-01: a supported DNS provider (Technitium or Cloudflare) **and public DNS delegation
  for the challenge zone** — Let's Encrypt validates from the internet (see
  [Certificate issuance](#certificate-issuance))
- For `AzureFunction` mode: an Azure Service Bus namespace + the Functions runtime

## Getting started

```bash
dotnet restore
dotnet build
dotnet test
```

The app needs a MySQL database and a Data Protection key ring directory before it starts:

```bash
cp .env.example .env                    # set MYSQL_ROOT_PASSWORD + MYSQL_PASSWORD (required)
docker compose up -d ghost-proxy-db     # start the bundled MySQL (published on localhost:3306)

ConnectionStrings__GhostProxy="Server=localhost;Port=3306;Database=ghost_proxy;User Id=ghost;Password=<MYSQL_PASSWORD>" \
  dotnet run --project src/Ghost.Proxy
```

In the Development environment the key ring directory defaults to `secrets/keys` under the
project (git-ignored). The app starts at **http://localhost:5228** (see
`src/Ghost.Proxy/Properties/launchSettings.json` for the HTTPS profile). On first run it
applies the EF Core migrations to create the database schema and opens the management UI.

> **Note:** the management UI has no authentication yet — expose it only on trusted networks.
> YARP routes match on explicit hostnames, so the UI is unaffected by host rules unless a rule
> targets the UI's own host.

## Docker

A `compose.yaml` runs the Host (management UI + proxy + certificate engine) and a MySQL
server (`ghost-proxy-db`) in one project. Persistent state lives in two named volumes:

| Volume | Mounted at | Contents |
|--------|------------|----------|
| `ghost-data` | `/data` (Host) | Issued PFX files + ACME account key (`/data/certs/`), Data Protection key ring (`/data/secrets/keys/`) |
| `ghost-db-data` | `/var/lib/mysql` (db) | MySQL data — host rules, certificates, settings, encrypted DNS settings |

Other apps in your stack can share the database: connect at `ghost-proxy-db:3306` on the
compose network with the same credentials (it is also published on `127.0.0.1:${MYSQL_PORT}`
for host-side tools).

### Quickstart

```bash
cp .env.example .env    # set MYSQL_ROOT_PASSWORD + MYSQL_PASSWORD (required); .env is git-ignored
docker compose up -d
```

The MySQL credentials initialize the data volume on **first run** — changing them later does
not alter an existing volume. The management UI is at **http://localhost:8080**. Follow logs
with `docker compose logs -f`; stop with `docker compose down` (volumes persist across
restarts).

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

Example — DNS-01 challenges with production ACME (put in `.env`):

```bash
CERTIFICATES_CHALLENGE_TYPE=Dns01
ACME_SERVER=LetsEncryptProduction
ACME_CONTACT_EMAIL=ops@example.com
```

The DNS provider itself (Technitium or Cloudflare) is **no longer configured via environment
variables**: after the first start, open **Settings → DNS** in the management UI and enter the
provider, credentials, zone and TTL. Secrets entered there are encrypted at rest (ASP.NET Core
Data Protection, key ring on the `ghost-data` volume), and provider changes hot-apply — no
restart.

Other runtime-tunable values (renewal threshold, reconcile interval, ACME server/directory/
contact) can also be changed later in the **Settings** UI page — those edits are stored in the
database and take precedence over environment variables.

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

### Optional: metrics & dashboards (Prometheus + Grafana)

The Host collects OpenTelemetry metrics (HTTP request rate/duration/status, outbound HTTP
calls, .NET runtime health, plus certificate-issuance and host-rule metrics). To store and
visualise them, merge the optional fragment — same project and network, the main stack file is
untouched:

```bash
docker compose -f compose.yaml -f services/observability/compose.yaml up -d
```

This starts three services (all `ghost-proxy`-prefixed):

- **`ghost-proxy-otelcol`** — an OpenTelemetry Collector. The Host pushes metrics to it over
  OTLP/HTTP (`ghost-proxy-otelcol:4318`, in-network only); it remote-writes them to Prometheus.
- **`ghost-proxy-prometheus`** — the metrics backend (remote-write receiver, 15-day retention).
  UI / query API at **http://localhost:9090** (override with `PROMETHEUS_PORT`; localhost-only).
- **`ghost-proxy-grafana`** — dashboards. UI at **http://localhost:3000** (override with
  `GRAFANA_PORT`; localhost-only). The Prometheus datasource and the **Ghost.Proxy** dashboard
  are provisioned automatically — open Grafana and the dashboard is there (anonymous viewer
  access is enabled for this localhost dev instance; set `GRAFANA_PASSWORD` for the admin login).

The fragment points the Host at the collector by merging in `Observability__Otlp__Endpoint`;
without it the Host collects metrics but exports nothing. To ship metrics to an **external**
collector instead, skip the fragment and set `OTEL_ENDPOINT` (e.g. `http://collector:4318`) in
`.env`.

> The dashboard's PromQL uses standard OpenTelemetry→Prometheus metric names
> (`http_server_request_duration_seconds_*`, `process_runtime_dotnet_*`,
> `ghost_proxy_*`). If a panel is empty on your setup, check the exact name in Prometheus
> (`http://localhost:9090` → Status/Targets, or the metric autocomplete) and adjust the query —
> unit-suffix conversion can vary slightly by collector version.

### Notes

- The container runs as **non-root** (uid/gid 1001). Named volumes work out of the box; for
  **bind mounts** on Linux, `chown` the host directory to `1001:1001` first.
- **Data Protection keys are persisted** in the `ghost-data` volume (`/data/secrets/keys`) and
  survive rebuilds/recreations. They encrypt the DNS-provider secrets stored in the database:
  **back the volume up together with the database**, and note that losing it makes stored
  secrets undecryptable (re-enter them in Settings → DNS).
- Backup = back up **both** volumes (`ghost-data` — certificates + key ring — and
  `ghost-db-data` — the database):
  `docker run --rm -v ghost-proxy_ghost-data:/data -v ghost-proxy_ghost-db-data:/db -v "$PWD:/backup" alpine tar czf /backup/ghost-proxy-backup.tgz -C /data . -C /db .`
- The optional **Azure Functions executor is not containerized**: the upstream
  `dotnet-isolated` image has no arm64 manifest, and `AzureFunction` mode targets Azure anyway.
  Deploy `Ghost.Proxy.Functions` to Azure (or run it locally with Functions Core Tools / a
  custom container) and point it at the same Service Bus queue (`SERVICE_BUS_CONNECTION`,
  `SERVICE_BUS_QUEUE`), the **same MySQL database**, and the **same Data Protection key ring**
  (a shared file-system path, or `Secrets:KeyRing:Provider=AzureBlob` for Azure-native
  deployments — see [Configuration](#configuration)).

## Configuration

Configuration is **BYO**: `appsettings.json`, environment variables, or Docker. The standard
`__` double-underscore convention maps to sections, e.g. `Certificates__Mode=HostedService`.
Keep secrets (connection strings, PFX password, Service Bus connection) in environment
variables or user secrets — never commit them. DNS-provider credentials are an exception: they
are entered in the management UI and stored **encrypted** in the database (see
[Secrets](#secrets-section-data-protection-key-ring)). For the container stack and how to
apply environment variables (`.env`, `environment:`, shell), see the [Docker](#docker) section.

### Connection string

| Key | Default | Purpose |
|-----|---------|---------|
| `ConnectionStrings:GhostProxy` | *(required)* | MySQL connection string for rules, certificates and settings — e.g. `Server=localhost;Port=3306;Database=ghost_proxy;User Id=ghost;Password=…`. The app fails fast at startup if it is missing. |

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

### `Secrets` section (Data Protection key ring)

DNS-provider secrets stored in the database (Technitium token/user/password, Cloudflare token)
are encrypted with [ASP.NET Core Data
Protection](https://learn.microsoft.com/aspnet/core/security/data-protection/introduction),
and the key ring storage is configurable:

| Key | Default | Purpose |
|-----|---------|---------|
| `KeyRing:Provider` | `FileSystem` | `FileSystem` \| `AzureBlob` |
| `KeyRing:Path` | — | Required for `FileSystem`: key ring directory. Keep it away from the database (compose uses `/data/secrets/keys`; development defaults to `secrets/keys` under the project). The app fails fast if it is missing when `Provider=FileSystem`. |
| `KeyRing:AzureBlob:Url` | — | For `AzureBlob`: full blob URI. Authenticated with `DefaultAzureCredential` (managed identity, Azure CLI or environment credentials). |
| `KeyRing:AzureBlob:ConnectionString` | — | Alternative to `Url`: blob connection string (used with `ContainerName` + `BlobName`). |
| `KeyRing:AzureBlob:ContainerName` / `BlobName` | — | Required with the connection-string form. |
| `KeyRing:AzureKeyVault:KeyIdentifier` | — | Optional hardening: wrap the key ring keys with an Azure Key Vault key (`DefaultAzureCredential`). |

> The key ring must be **shared by every process** that reads the DNS settings (Host and the
> Functions executor when in `AzureFunction` mode) and must **survive restarts** — losing it
> makes stored DNS secrets undecryptable (re-enter them in Settings → DNS). The application
> name is fixed (`Ghost.Proxy`), so Host and Functions share a key ring automatically when
> pointed at the same storage.

### DNS provider (database-backed)

The DNS provider is **not** configured in appsettings/environment anymore. After the first
start, open **Settings → DNS** in the management UI and choose the provider, credentials,
challenge zone and TTL:

- **Technitium** — server URL, API token (or user + password; a token is created
  automatically), zone, TTL. The zone must be **publicly resolvable** for DNS-01 validation —
  the Technitium server itself may stay private (see
  [Certificate issuance](#certificate-issuance)).
- **Cloudflare** — scoped API token (Zone / DNS / Edit, restricted to the challenge zone),
  zone by name or id (name resolution needs Zone / Zone / Read), TTL (0 = automatic).

Secret fields are write-only: a blank field keeps the stored value; "Clear DNS settings"
deletes the stored row. Provider and settings changes **hot-apply** — no restart.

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

### Metrics (OpenTelemetry)

The Host collects metrics through OpenTelemetry and exports them over **OTLP** when an endpoint
is configured. Instrumentation: ASP.NET Core (HTTP server requests), `HttpClient` (outbound
calls), the .NET runtime (GC, thread pool, exceptions), and app-defined `GhostProxyMetrics`
(certificate issuance by outcome, host-rule count). When no endpoint is set, meters are still
collected but nothing is exported (no overhead beyond the instruments themselves).

| Key | Default | Purpose |
|-----|---------|---------|
| `Observability:Otlp:Endpoint` | *(empty)* | OTLP endpoint (e.g. `http://ghost-proxy-otelcol:4318`). When set, metrics are pushed there (env: `Observability__Otlp__Endpoint`) |

Docker: use the bundled Prometheus + Grafana stack, or set `OTEL_ENDPOINT` in `.env` for an
external collector — see
[Docker → Optional: metrics & dashboards](#optional-metrics--dashboards-prometheus--grafana).

### Example

```jsonc
{
  "ConnectionStrings": {
    "GhostProxy": "Server=localhost;Port=3306;Database=ghost_proxy;User Id=ghost;Password=…"
  },
  "Certificates": {
    "Mode": "HostedService",
    "Challenge": { "Type": "Dns01" },
    "Acme": { "Server": "LetsEncryptStaging", "ContactEmail": "ops@example.com" },
    "Storage": { "CertificateDirectory": "certs" },
    "Tls": { "Enabled": true, "Port": 5443 }
  },
  "Secrets": {
    "KeyRing": { "Provider": "FileSystem", "Path": "/data/secrets/keys" }
  }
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
zone to an internet-reachable authoritative server. With the **Cloudflare** provider this is
satisfied automatically for zones hosted there (challenge TXT records are written straight into
the public zone). With **Technitium**, the server can live on a private network (the Host only
needs to reach its API), but its zone must additionally be delegated to internet-reachable
servers — otherwise validation fails with `No TXT record found` even though the record write
succeeds. Quick check — add any TXT record to the zone, then resolve it publicly:

Before submitting a DNS-01 challenge to ACME, Ghost.Proxy checks the expected TXT value through
Cloudflare's public DNS-over-HTTPS resolver up to six times with exponential backoff (1–16 seconds).
If ACME still reports a DNS/TXT-related invalid authorization, issuance retries with a fresh order
up to five times, also with exponential backoff. Challenge TXT values stay published across those
retries and are removed after issuance finishes or all retries fail. The final CA diagnostic is
recorded in certificate history and is highlighted in the expanded history on `/certificates`.

```bash
dig +short TXT <record-name> @8.8.8.8    # empty / NXDOMAIN ⇒ not publicly visible
```

To run the Functions executor, copy
`src/Ghost.Proxy.Functions/local.settings.sample.json` to `local.settings.json`, fill in the
Service Bus connection and queue, and point it at the **same** MySQL database and certificate
directory as the Host — plus the **same Data Protection key ring** (file-system path, or
`Secrets:KeyRing:Provider=AzureBlob`; see [Configuration](#configuration)). Only DNS-01 works
in this mode, so also configure the DNS provider in the UI (**Settings → DNS**).

## Certificate history

Every notable certificate lifecycle event is appended to a database-backed history log
(`CertificateEvents`), so you can review what happened — and *why* a certificate failed — without
digging through external logs (Seq, console). Events recorded:

- **requested** — a certificate was requested or re-requested (re-requests note the previous status);
- **processing** — a worker claimed the certificate and began issuance;
- **issued** — issuance succeeded (the message carries the expiry and serial number);
- **failed** — issuance failed (the message carries the error);
- **retry forced** — an operator reset a failed / issued / stale row;
- **deleted** — the certificate was deleted.

History is **append-only and outlives the certificate**: deleting a certificate keeps its events
(the hostname is denormalised onto each row), so past issues stay reviewable. Writes are
best-effort — a failure to record an event is logged but never fails or rolls back the certificate
operation itself.

View it in the UI at **`/certificate-history`** (all recent events, filterable by hostname / event
type), or expand **History** on any row of the **`/certificates`** page. The same data is available
via the API (see below).

## Management UI & API

UI pages: `/` (host rules), `/certificates`, `/certificate-history`, `/dns-records`, `/settings` — all editable at runtime.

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
| `GET /_ghost/certificates/{id}/history` | Request/issuance history for one certificate (kept after deletion) |
| `GET /_ghost/certificate-history` | Recent history events across all certificates |

## Runtime settings (database-backed)

The `/settings` page manages two single-row database tables:

**Certificate settings** (`AppSettings`) — a blank field means "inherit". Precedence is
**database override → appsettings/environment → code default**, resolved at the point of use,
so these values **hot-apply** without a restart:

- Renewal threshold (days) and reconcile interval (minutes)
- ACME server, custom directory URL, contact email

**DNS provider settings** (`DnsSettings`) — provider (Technitium or Cloudflare), credentials,
challenge zone and TTL for DNS-01. The active provider is resolved at use time, so changes
**hot-apply** with no restart. Secret fields are write-only (blank keeps the stored value) and
are **encrypted at rest** with ASP.NET Core Data Protection — the database alone never reveals
them (see [Secrets](#secrets-section-data-protection-key-ring)).

## DNS record management

The **`/dns-records`** page lists the records in the provider and zone currently configured under
**Settings → DNS**. It supports add, edit and delete for A, AAAA, CNAME, TXT and MX records; other
record types are displayed read-only. When editing, the record name and type stay fixed so a save
cannot silently target a different record. Cloudflare operations use the individual record ID,
paginate zone results, and preserve the existing proxy setting when updating. Technitium record
management requires an explicit zone in DNS settings and targets each record by its existing
name, type and value; ACME challenge TXT handling remains separate from this editor.

The configured credentials must allow reading the zone's records and creating, editing and deleting
DNS records. For Cloudflare, use a token scoped to the selected zone with DNS edit permission. Keep
the management UI restricted to a trusted network; the UI currently has no authentication.

Remaining secrets (Service Bus connection string, PFX password) and startup-only settings
(execution mode, challenge type, TLS listener, storage paths) deliberately stay in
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
  Let's Encrypt staging** (DNS-01 record writes + order/authorization polling work); the
  Cloudflare provider is implemented and unit-tested but not yet exercised against a live
  zone. Full issuance additionally requires **public DNS** for the challenge zone (see
  [Certificate issuance](#certificate-issuance)).
- The MySQL switch, database-backed DNS settings, the Data Protection key ring and the new
  **EF Core migrations** (applied by the Host at startup) have not yet been verified end-to-end in
  Docker — the compose stack needs one `docker compose up -d` smoke test.
- The OpenTelemetry metrics stack (the `services/observability` Collector + Prometheus +
  Grafana fragment) is newly added and **not yet smoke-tested in Docker** — the compose
  config, OTLP wiring and dashboard are in place, but the runtime flow (metrics landing in
  Prometheus and rendering in Grafana) is unverified. Dashboard PromQL metric names follow the
  standard OTel→Prometheus conversion and may need a tweak per collector version.
- Single-node deployment; multi-node/HA is TBD.
- The management UI has **no authentication/authorization** yet.
- Schema is managed with **EF Core migrations** — the Host applies them at startup (`MigrateAsync`).
  `InitialCreate` baselines the pre-existing tables and `AddCertificateEventHistory` adds the
  certificate history log. A database created by the old `EnsureCreated` bootstrap (no
  `__EFMigrationsHistory` table) needs a one-time baseline before `Migrate` will run on it. Unit
  tests still run against an embedded SQLite stand-in via `EnsureCreated` (not the MySQL
  migrations) — a MySQL integration-test pass is on the backlog.