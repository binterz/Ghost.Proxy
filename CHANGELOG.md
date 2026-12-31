# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

> **Pre-1.0:** the project has no tagged releases yet. The versions below are retroactive
> labels for development milestones (dates are the commits they capture); the first tagged
> release will formalise them. Every change since must add an entry under **Unreleased**
> (see `AGENTS.md` → Development workflow).

**Current state (2026-12-21):** solution builds green, 114 unit tests pass, `dotnet format`
clean. The management UI offers full CRUD for host rules, certificates and database-backed
settings (hot-applied), plus forced certificate retry, database-backed DNS-provider
settings with encrypted secrets, and a database-backed certificate request/issuance history
(reviewable in the UI/API without external logs). Persistence is **MySQL** so the whole stack can share one
database; DNS-provider credentials are encrypted at rest with an ASP.NET Core Data Protection
key ring (FileSystem or Azure Blob, optional Key Vault wrapping). Logging runs through Serilog
(console + optional Seq sink); metrics are collected via OpenTelemetry and can be exported over
OTLP to a bundled, opt-in Prometheus + Grafana stack. The Docker Compose stack now runs the Host + a MySQL server
with persistent volumes; the MySQL/keyring migration is pending one end-to-end compose smoke
test (Docker credentials are unavailable in the development environment). The Technitium
provider and ACME flow were exercised against a live Technitium server + Let's Encrypt staging
before the move to database-backed DNS settings; a Cloudflare DNS provider is implemented and
unit-tested but not yet live. Full DNS-01 issuance is pending public DNS for the challenge
zone — a Cloudflare-hosted zone removes the blocker. The management UI has no authentication
yet; schema is managed with EF Core migrations applied at startup.

## [Unreleased]

### Added

- **Docker support:** multi-stage `Dockerfile` for the Host (non-root uid 1001; all persistent
  state — SQLite DB, PFX store, ACME account key — under `/data`), a `compose.yaml` stack with
  a named `ghost-data` volume, `.env.example` documenting every variable, and `.dockerignore`.
  Verified end-to-end: `docker compose up` serves the UI and creates the database in the volume.
  The Azure Functions executor is not containerized (no arm64 manifest upstream; `AzureFunction`
  mode targets Azure) — deploy it to Azure or run it with Functions Core Tools.
- `README.md` — public-facing overview and setup guide, including a **Docker** section covering
  the compose stack, volume layout, port mappings, and how to apply environment variables
  (`.env`, an env file **outside the repo** via `--env-file`, `environment:`, or shell;
  `Section__Key` convention).
- `CHANGELOG.md` (this file), with a workflow rule that it is kept current with every
  user-visible change.
- **Serilog structured logging** for the Host: console sink always on; optional **Seq** sink
  enabled by `Serilog:Seq:ServerUrl` (env `Serilog__Seq__ServerUrl`, optional
  `Serilog:Seq:ApiKey`). `ILogger<T>` wired through the rule/settings/certificate services,
  the HTTP-01 challenge middleware and the management UI pages (failures are logged, not just
  shown in the UI); a startup summary line reports the effective certificate configuration.
- **Optional Seq log server** — `services/seq/compose.yaml`, merged into the main stack with
  `docker compose -f compose.yaml -f services/seq/compose.yaml up -d` (no changes to the main
  file). Localhost-only dev instance: authentication disabled (`SEQ_FIRSTRUN_NOAUTHENTICATION`,
  required by recent Seq images), ingestion open, logs persist in the `seq-data` volume. A single
  host port (UI + query API) is published on 127.0.0.1, overridable via `SEQ_UI_PORT` (default
  5341); the Host reaches Seq in-network (`ghost-proxy-seq:5341`) with no ingest port published.
  Services and containers are named `ghost-proxy` / `ghost-proxy-seq` so they are
  unambiguous alongside other compose projects. Verified end-to-end: startup and rule-CRUD
  events with structured properties land in Seq.
- **OpenTelemetry metrics + Prometheus/Grafana dashboard:** the Host now collects metrics via
  OpenTelemetry — ASP.NET Core (HTTP server), `HttpClient` and .NET runtime instrumentation,
  plus app-defined `GhostProxyMetrics` (certificate-issuance counter tagged by outcome,
  host-rule-count gauge). Metrics are exported over **OTLP** when `Observability:Otlp:Endpoint`
  is set (env `Observability__Otlp__Endpoint`); when unset, meters are still collected but
  nothing is exported. A new opt-in compose fragment `services/observability/compose.yaml`
  (merged with `docker compose -f compose.yaml -f services/observability/compose.yaml up -d`)
  runs an **OpenTelemetry Collector** (receives OTLP, remote-writes to Prometheus) +
  **Prometheus** (`--web.enable-remote-write-receiver`, 15-day retention) + **Grafana** with an
  auto-provisioned Prometheus datasource and a **Ghost.Proxy dashboard** (HTTP traffic, runtime
  health, certificate issuance, host rules) — no manual setup. Grafana/Prometheus bind to
  127.0.0.1 (dev; Grafana allows anonymous viewer access). Not yet smoke-tested in Docker
  (no Docker credentials in this environment).
- **Forced certificate retry:** the certificates-page action is now status-aware (**Renew** for
  issued certificates, **Retry** otherwise) and re-queues issuance via the new
  `CertificateService.ForceRetryAsync`, exposed as `POST /_ghost/certificates/{id}/retry`. Unlike
  the old Renew button it also resets **stale `Renewing`** rows (orphaned by a crash) instead of
  disabling itself mid-flight; genuinely in-progress issuance is refused (409). `Failed` rows
   still never auto-retry — the reconcile due set is unchanged.
- **Cloudflare DNS provider:** hand-rolled Cloudflare v4 client behind `IDnsProvider`: scoped
  API tokens (Zone / DNS / Edit — see `README.md`), zone resolved by name (cached) or given as
  an id, TXT set = one transactional `dns_records/batch` replace, delete = value match.
- **Database-backed DNS provider settings + UI:** new single-row `DnsSettings` table and
  `DnsSettingsService` (Core); `ConfiguredDnsProvider` (Dns) resolves the active provider
  (Technitium or Cloudflare) **at use time** from the database, so provider and credential
  changes **hot-apply** with no restart. The settings page gains a **DNS** section: provider
  choice, server/zone/TTL, and write-only credential fields (blank keeps the stored value)
  with a "Clear DNS settings" action. `AppSettings.Dns01Zone/Dns01TtlSeconds` are superseded.
- **MySQL-only persistence:** EF Core switched from SQLite to MySQL
  (`MySql.EntityFrameworkCore`, `UseMySQL`); `ConnectionStrings:GhostProxy` is now **required**
  (the app fails fast with an example connection string if missing). `compose.yaml` gains a
  `ghost-proxy-db` service (mysql:8.4, healthcheck, `ghost-db-data` volume, credentials from
  `MYSQL_ROOT_PASSWORD`/`MYSQL_PASSWORD`, host port `MYSQL_PORT`) so the Host and other stack
  services can share one database. The pre-existing dev `ghost-proxy.db` SQLite file is left
  untouched and ignored (legacy).
- **Data Protection key ring for at-rest secret encryption:** DNS-provider secrets
  (Technitium token/user/password, Cloudflare token) are encrypted with ASP.NET Core Data
  Protection before they touch the database. Key ring storage is configurable via
  `Secrets:KeyRing:*`: `FileSystem` (default; `Path` required, fail-fast) or `AzureBlob`
  (blob URI with `DefaultAzureCredential`, or connection-string form), optionally wrapped with
  an Azure Key Vault key (`AzureKeyVault:KeyIdentifier`). Application name is fixed
  (`Ghost.Proxy`) so the Host and Functions executor share a key ring; the compose stack
  persists keys in the `ghost-data` volume (`/data/secrets/keys`). Losing the key ring makes
   stored secrets undecryptable — re-enter them in Settings → DNS.
- **Certificate request/issuance history:** every notable certificate lifecycle event is appended
  to a new `CertificateEvents` table (append-only; hostname denormalised so history outlives the
  certificate) — `requested` / `processing` / `issued` / `failed` / `retry forced` / `deleted`.
  Written by `CertificateService` (request, forced retry, delete) and `CertificateWorker`
  (processing, issued, failed) through a best-effort `CertificateHistoryService` — a logging
  failure never breaks or rolls back issuance. View it on the new **`/certificate-history`** page
  (filterable by hostname / event type) or expand **History** on any `/certificates` row; also
  exposed as `GET /_ghost/certificate-history` and `GET /_ghost/certificates/{id}/history`. Review
  certificate issues without external logs (Seq/console).
- **DNS record editor:** the new `/dns-records` page manages A, AAAA, CNAME, TXT and MX records
  in the configured Technitium or Cloudflare zone. Unsupported types stay read-only; Cloudflare
  records are addressed individually and retain their proxy status during edits, while Technitium
  record management requires an explicit configured zone.

### Fixed

- DNS-01 issuance now waits for the expected TXT value to appear in public DNS before asking ACME
  to validate, retries DNS-related invalid authorizations with fresh orders and exponential
  backoff, and retains challenge TXT records until the retry sequence finishes. Expanded
  certificate history now highlights the complete issuance failure diagnostic.

### Changed

- **Schema is now managed with EF Core migrations** (replaces the `EnsureCreated` bootstrap): the
  Host applies pending migrations at startup (`MigrateAsync`). `InitialCreate` captures the
  pre-existing schema and `AddCertificateEventHistory` adds the history table. Adds
  `Microsoft.EntityFrameworkCore.Design` + a design-time `GhostProxyDbContextFactory` to Core for
  `dotnet ef` tooling. A database created by the old `EnsureCreated` path (no
  `__EFMigrationsHistory`) needs a one-time baseline before `Migrate` will run on it. Unit tests
  still use `EnsureCreated` on the SQLite stand-in.

- Logging now runs through Serilog (`UseSerilog` in the composition root); the `Logging`
  section was removed from `appsettings*.json` — its defaults (Information overall, Warning
  for `Microsoft.AspNetCore`) are reproduced in code. Console output format changes accordingly.
- **`HostedService` certificate mode processes requests immediately:** the in-process work
  publisher now dispatches work items straight to `CertificateWorker` (fire-and-forget —
  issuance can outlive the HTTP request) instead of being a no-op; the reconcile loop remains
  the backstop for renewals. The worker now logs its start (with the configured interval),
  each certificate it begins processing, and idle/contended passes (Debug), alongside the
  existing issued/failed lines.
- **ACME failure diagnostics:** when an authorization reaches a terminal status the exception
  now includes the CA's reason taken from the challenge resource (e.g. `NXDOMAIN` vs
  `Incorrect TXT record` — Certes' `Authorization` model drops the ACME error object), and
  the DNS-01 handler logs the challenge record name it writes/removes (TXT value at Debug).
- **EF Core command logging is suppressed at the default level:** a Serilog override floors
  `Microsoft.EntityFrameworkCore` at `Warning`, so console/Seq no longer fill with
  `Executed DbCommand` traces from every reconcile pass.
- The settings page was reorganised: a **Certificates** section (AppSettings overrides) and a
  new **DNS** section (provider settings); DNS rows were removed from the read-only
  startup-configuration table. DNS-01 zone/TTL moved out of the AppSettings overrides into
  `DnsSettings` (see Added).

### Removed

- **`Dns:*` configuration entirely** — the `Dns:Provider`, `Dns:Technitium:*` and
  `Dns:Cloudflare:*` sections and their Docker env vars (`DNS_PROVIDER`, `TECHNITIUM_*`,
  `CLOUDFLARE_*`) are gone; DNS providers are configured in the UI instead
  (Settings → DNS). `AddGhostProxyDns()` no longer takes configuration.
- `AppSettings.Dns01Zone` / `Dns01TtlSeconds` overrides and their settings-page fields
  (superseded by `DnsSettings`).
- The startup schema guard (`CREATE TABLE IF NOT EXISTS "AppSettings"`) — no longer needed
  with MySQL `EnsureCreated`.

### Security

- Pinned `System.Text.Json` to **11.0.1** in the Host: the new Serilog dependency chain
  resolved the vulnerable **11.0.0** transitively (CVE-2026-128145, CVE-2026-136570 — both
  high-severity DoS). The direct reference overrides the transitive pick; build is warning-free.

## [0.2.0] - 2026-12-19

Full-CRUD management plane: hosts, certificates and settings are all manageable at
runtime, with database-backed settings that hot-apply.

### Added

- **Host rules — edit:** `HostRuleService.UpdateAsync` + `PUT /_ghost/rules/{id}`;
  edit form on the host-rules page (shared with the add form).
- **Certificates page** (`/certificates`): list with status / issued / expires / last
  error, request, renew (re-queues issuance), delete; notice when `Certificates:Mode`
  is `Disabled` (requests stay pending without an executor).
- **Settings page** (`/settings`) over a new single-row `AppSettings` table and
  `SettingsService` (Core): view, edit, save and clear (reset to inherit) overrides.
- **Hot-applied runtime settings** — precedence *DB override → appsettings/env → code
  default*, resolved at the point of use: renewal threshold, reconcile interval, ACME
  server / custom directory URL / contact email, DNS-01 zone / TTL. `CertificateHostedService`
  re-reads the reconcile interval each pass; `CertesCertificateIssuer` invalidates its
  cached ACME account when the effective directory changes.
- Read-only **startup configuration** summary on the settings page (execution mode,
  challenge type, TLS, storage, work queue, Technitium URL); secrets and startup-only
  settings remain configuration-driven.
- Startup schema guard (`CREATE TABLE IF NOT EXISTS "AppSettings"`) so pre-existing
  `EnsureCreated` databases pick up the new table.
- Layout navigation (Host rules / Certificates / Settings) and certificate status badges.
- `AcmeServer` enum moved to Core so the settings entity can reference it without the
  Certificates project.
- Tests: `SettingsServiceTests`, `HostRuleServiceTests` (including YARP hot-reload
  assertions), and override-precedence tests for certificates and the Technitium
  provider.

### Changed

- `CertificateService`, `CertificateHostedService`, `CertesCertificateIssuer` and
  `TechnitiumDnsProvider` read their tunables from `SettingsService` (with config
  fallback) instead of only the startup options snapshot.

## [0.1.0] - 2026-12-18

First vertical slice plus the certificates subsystem: the proxy works end-to-end with
dynamic rules, automated TLS and a first management UI.

### Added

- **Dynamic host rules → YARP:** `HostRule` model, EF Core/SQLite persistence
  (one context per operation via `IDbContextFactory`), `HostRuleMapper` +
  `ProxyConfigManager` over YARP's `InMemoryConfigProvider` — rules hot-reload without
  a restart; minimal API `/_ghost/rules` (list/create/delete).
- **Blazor Server management UI** (per-page `InteractiveServer`): host-rules page (`/`)
  with list / add / enable-disable / delete.
- **Certificates subsystem:** ACME issuance/renewal via Certes (Let's Encrypt **staging**
  default, production/custom supported), HTTP-01 + DNS-01 challenge handlers behind one
  abstraction, `CertificateService` + `CertificateWorker` (conditional claim, safe across
  Host + Function), `FileCertificateStore` (PFX per hostname), execution modes
  (`Disabled` / `HostedService` / `AzureFunction`), Service Bus work publisher,
  management API `/_ghost/certificates`, HTTP-01 challenge middleware, and Kestrel SNI
  TLS termination (`ServerCertificateSelector` over a refreshed certificate snapshot).
- **Technitium DNS provider** — hand-rolled REST client (bearer token, TXT add/delete)
  behind the pluggable `IDnsProvider` abstraction.
- **Azure Functions executor** (`Ghost.Proxy.Functions`): isolated worker with a Service
  Bus queue trigger running the same issuance stack as the Host.
- **Modular solution** (`Core` / `Certificates` / `Dns` / `Host` / `Functions` + three
  test projects), agent docs under `docs/agent/`, xUnit test suites.