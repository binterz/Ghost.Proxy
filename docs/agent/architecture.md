# Architecture

How Ghost.Proxy is structured.

> **Status:** scaffold + **first vertical slice** (dynamic, DB-backed host rules → YARP) +
> **Blazor Server management UI** (full CRUD: host rules, certificates, database-backed
> settings incl. DNS-provider config) + **certificates subsystem** (ACME issuance/renewal
> with HTTP-01 & DNS-01, HostedService and Azure Function execution modes, Kestrel SNI TLS
> termination) are implemented. Persistence is **MySQL** (shared across the compose stack);
> DNS-provider credentials are encrypted at rest with an ASP.NET Core **Data Protection key
> ring**. Schema is managed with **EF Core migrations** (applied at startup), and a DB-backed
> **certificate request/issuance history** is reviewable in the UI/API. Observability: structured
> logs via Serilog (optional Seq sink) and **OpenTelemetry
> metrics** exported over OTLP to an optional Collector → Prometheus → Grafana stack
> (`services/observability` fragment; not yet Docker-smoke-tested). The Technitium DNS provider
> and ACME flow were **verified against a live Technitium
> server + Let's Encrypt staging** (before the move to database-backed DNS settings); the
> Cloudflare provider is implemented and unit-tested (not yet live). Full DNS-01 issuance
> needs **public DNS** for the challenge zone — a Cloudflare-hosted zone removes the blocker;
> see `tasks.md` → Next. A compose smoke test of the MySQL + key ring stack is pending.

## Current state

Solution build and format verification pass. The 35 focused DNS provider HTTP-contract tests pass;
the full 138-test suite currently fails during Windows teardown when temporary SQLite files remain
locked. The Host runs YARP with a dynamic,
MySQL-backed host-rule config, exposes a minimal management API (`/_ghost/rules`,
`/_ghost/certificates`), serves a Blazor Server management UI (host rules at `/`,
certificates at `/certificates`, certificate history at `/certificate-history`, settings at
`/settings`, DNS records at `/dns-records`), and can terminate TLS for
managed hostnames via Kestrel SNI using issued certificates. Runtime-tunable settings
(renewal threshold, reconcile interval, ACME server/directory/contact) are stored in the
database (`AppSettings` table) and hot-applied; DNS-provider settings (provider choice,
credentials, zone, TTL) live in a second single-row table (`DnsSettings`) with credentials
encrypted at rest, resolved at use time so they hot-apply too. Startup-only settings and
remaining secrets stay in appsettings/environment. Certificate issuance runs either
in-process (`HostedService` mode) or via a Service Bus-triggered Azure Function
(`AzureFunction` mode), selected by configuration. Logging runs through Serilog (console
sink; optional Seq sink via the `services/seq` compose fragment). Metrics are collected via
**OpenTelemetry** (ASP.NET Core / `HttpClient` / .NET runtime instrumentation plus the
app-defined `GhostProxyMetrics` meter) and exported over **OTLP** to an optional Collector →
Prometheus → Grafana stack (`services/observability` compose fragment; config-gated by
`Observability:Otlp:Endpoint`, empty = collect-only). Certificate issuance is fully logged: every
lifecycle event (requested / processing / issued / failed / retry-forced / deleted) is appended to
a DB-backed `CertificateEvents` history (best-effort writes via `CertificateHistoryService`, so a
logging failure never breaks issuance), reviewable in the UI (`/certificate-history` + expandable
rows on `/certificates`) and via `/_ghost/certificate-history*`. The schema is managed with
**EF Core migrations** — the Host runs `MigrateAsync` at startup (`InitialCreate` +
`AddCertificateEventHistory`).

The `/dns-records` UI uses a separate `IDnsRecordManager` contract from ACME's `IDnsProvider`:
Cloudflare record mutations use per-record IDs, and Technitium mutations use a configured zone
plus the selected record's name, type and value. The editor supports A, AAAA, CNAME, TXT and MX;
unsupported record types are listed read-only.

## Layout

```
Ghost.Proxy/
├── Ghost.Proxy.slnx
├── services/                    # Optional sidecar compose fragments (merged with -f)
│   ├── seq/                     #   Seq log server (opt-in structured-log sink)
│   └── observability/           #   OTel Collector + Prometheus + Grafana metrics stack
│                                #   (collector config, prometheus.yml, Grafana provisioning)
├── src/
│   ├── Ghost.Proxy/                 # Host (ASP.NET Core): YARP data plane + Blazor Server
│   │   │                            #   management UI + composition root / DI wiring
│   │   ├── Components/              #   Blazor UI: App / Routes / Layout + Pages
│   │   │                            #   (HostRules, Certificates, CertificateHistory, DnsRecords, Settings)
│   │   ├── Middleware/              #   AcmeHttp01ChallengeMiddleware (serves /.well-known/acme-challenge/*)
│   │   └── wwwroot/                 #   static assets (app.css)
│   ├── Ghost.Proxy.Core/            # Domain model, mapper, dynamic YARP config, EF Core,
│   │   │                            #   rule/settings services, cert/DNS abstractions
│   │   ├── Certificates/            #   ManagedCertificate, CertificateStatus, AcmeServer,
│   │   │                            #   CertificateEvent/EventType (history log)
│   │   ├── Dns/                     #   IDnsProvider, DnsProviderType
│   │   ├── HostRules/               #   HostRule, mapper, service
│   │   ├── Persistence/             #   GhostProxyDbContext + AddGhostProxyPersistence
│   │   │                            #   (MySQL) + AddGhostProxyDataProtection (key ring)
│   │   │                            #   + Migrations/ (EF Core) + design-time factory
│   │   ├── Proxying/                #   ProxyConfigManager
│   │   └── Settings/                #   AppSettings + SettingsService (DB-backed overrides),
│   │                                #   DnsSettings + DnsSettingsService (encrypted secrets)
│   ├── Ghost.Proxy.Certificates/    # ACME cert lifecycle (Certes), challenge handlers,
│   │   │                            #   issuance orchestration, storage, execution modes,
│   │   │                            #   certificate history logging
│   │   ├── Hosting/                 #   CertificateHostedService, work publisher service,
│   │   │                            #   SniCertificateSelector + TLS refresh service
│   │   ├── Issuance/                #   ICertificateIssuer, Certes issuer, challenge handlers
│   │   ├── ServiceBus/              #   work item/publisher (Null + Service Bus impls)
│   │   └── Storage/                 #   ICertificateStore, FileCertificateStore (PFX per host)
│   ├── Ghost.Proxy.Dns/             # DNS provider implementations + ConfiguredDnsProvider
│   │   │                            #   (resolves the active provider from DnsSettings at use)
│   │   ├── Technitium/              #   Technitium REST client (IDnsProvider)
│   │   └── Cloudflare/              #   Cloudflare REST client (IDnsProvider)
│   └── Ghost.Proxy.Functions/       # Azure Functions (isolated worker): Service Bus
│                                    #   trigger that executes certificate work items
└── tests/
    ├── Ghost.Proxy.Core.Tests/
    ├── Ghost.Proxy.Certificates.Tests/
    └── Ghost.Proxy.Dns.Tests/
```

## Components & dependencies

| Project | Responsibility | References / packages |
|---------|----------------|-----------------------|
| `Ghost.Proxy.Core` | `HostRule` model; `HostRuleMapper` (rules → YARP `RouteConfig`/`ClusterConfig`); `ProxyConfigManager` (dynamic config via YARP's `InMemoryConfigProvider`); `HostRuleService` (CRUD + reload); EF Core `GhostProxyDbContext` + `AddGhostProxyPersistence` (MySQL, required connection string) + `AddGhostProxyDataProtection` (key ring); `ManagedCertificate` domain; `AcmeServer` enum; `IDnsProvider` + `IDnsRecordManager` + `DnsRecord` + `DnsProviderType`; `AppSettings` + `SettingsService`; `DnsSettings` + `DnsSettingsService` (encrypt/decrypt secrets via `IDataProtectionProvider`); `GhostProxyMetrics` (app-defined OpenTelemetry meter: cert-issuance counter by outcome + host-rule-count gauge); `CertificateEvent`/`CertificateEventType` (history-log entities) + EF Core migrations (`InitialCreate`, `AddCertificateEventHistory`) + design-time `GhostProxyDbContextFactory`. | `Yarp.ReverseProxy`, `Microsoft.EntityFrameworkCore(.Relational/.Design)`, `MySql.EntityFrameworkCore`, `Microsoft.AspNetCore.DataProtection` (+ Azure Blob/KeyVault providers), `Azure.Identity`, `Microsoft.Extensions.Logging.Abstractions`, `System.Diagnostics.DiagnosticSource` (implicit — `Counter<T>`/`ObservableGauge<T>`; no explicit package needed in .NET 10) |
| `Ghost.Proxy.Dns` | `IDnsProvider` implementations: **Technitium** and **Cloudflare** REST clients (ACME TXT set/delete plus zone record list/add/update/delete through `IDnsRecordManager`), plus `ConfiguredDnsProvider` — resolves the active provider from `DnsSettings` at use time (snapshot cache) via config-free `AddGhostProxyDns`. | `Core`, `Microsoft.Extensions.Http` |
| `Ghost.Proxy.Certificates` | ACME issuance/renewal via **Certes**: account-key persistence, order/authorization polling, HTTP-01 + DNS-01 challenge handlers (one abstraction, config-selected), `CertificateService` (CRUD + due/renewal state machine, live settings reads), `CertificateWorker`, `CertificateHistoryService` (best-effort lifecycle-event log), `FileCertificateStore`, execution modes (`Disabled`/`HostedService`/`AzureFunction`), Service Bus work publisher, Kestrel SNI certificate selector. | `Core`, `Certes`, `Azure.Messaging.ServiceBus`, `Microsoft.Extensions.*` |
| `Ghost.Proxy.Functions` | Azure Functions **isolated worker** app: Service Bus queue trigger processes `CertificateWorkItem`s through the same issuance stack as the Host (shares the MySQL DB + key ring). | `Core`, `Certificates`, `Dns`, `Microsoft.Azure.Functions.Worker(.Sdk/.Extensions.ServiceBus)` |
| `Ghost.Proxy` (Host) | Composition root: hosts YARP, EF Core/MySQL (**migrations applied at startup**), DI wiring, minimal management API (`/_ghost/rules`, `/_ghost/certificates`, `/_ghost/certificate-history`), Blazor Server management UI (host rules / certificates / certificate history / DNS records / settings incl. DNS-provider config), HTTP-01 challenge middleware, optional Kestrel HTTPS listener with SNI certificate selection, Serilog logging bootstrap, OpenTelemetry metrics bootstrap (`AddOpenTelemetry().WithMetrics(...)` + conditional OTLP exporter). | `Core`, `Certificates`, `Dns`, `Serilog.AspNetCore`, `Serilog.Sinks.Seq`, `OpenTelemetry.Extensions.Hosting`, `OpenTelemetry.Exporter.OpenTelemetryProtocol`, `OpenTelemetry.Instrumentation.AspNetCore`/`.Http`/`.Runtime`, `System.Text.Json` (pinned) |

Dependency direction: `Host → {Core, Certificates, Dns}`, `Functions → {Core, Certificates,
Dns}`, `Certificates → Core`, `Dns → Core`. `Core` references no other Ghost project — it
is the domain/abstractions hub, so implementations depend on its contracts, not the other
way around.

## Data / request flow

- **Data plane (hot path):** client → YARP (in Host) → backend. Rules/clusters live in
  memory and YARP handles traffic; the management layer is **not** on this path (per the
  performance constraint in `context.md`).
- **Control plane (rules):** the management UI (Blazor) and the minimal API both call
  `HostRuleService` (singleton), which mutates host rules → persists via EF Core (MySQL,
  one `DbContext` per operation via `IDbContextFactory`) → `ProxyConfigManager.Reload` maps
  rules through `HostRuleMapper` and calls YARP's `InMemoryConfigProvider.Update(...)`,
  which re-raises the config `ChangeToken` → YARP reloads **without a restart**.
- **Control plane (certificates):** the `/certificates` UI page and `POST /_ghost/certificates`
  → `CertificateService.RequestAsync` persists a `Pending` row → a work item is published
  (dispatched in-process in `HostedService` mode, via Service Bus in `AzureFunction` mode,
  ignored in `Disabled` mode). The page's **Retry** action and `POST /_ghost/certificates/{id}/retry`
  → `ForceRetryAsync` reset a `Failed`, `Issued` or stale-`Renewing` row to `Pending` and publish
  the same work item; genuinely in-progress issuance is refused.
  Execution: `CertificateWorker` picks due certificates (`Pending`, expiring within
  `RenewalThresholdDays`, or stale `Renewing` after a crash) → claims one via a conditional
  `ExecuteUpdate` (safe across Host + Function) → `CertesCertificateIssuer` runs the ACME
   order (HTTP-01 via the Host's challenge middleware, or DNS-01 via `IDnsProvider`) → PFX
   is written by `FileCertificateStore` → row marked `Issued` (or `Failed` + error).
- **History (certificates):** `CertificateService` (requested / retry-forced / deleted) and
  `CertificateWorker` (processing / issued / failed) append `CertificateEvent`s through
  `CertificateHistoryService` — **best-effort** (errors are logged, never thrown), so logging can't
  break or roll back issuance. `CertificateId` is a plain Guid with **no FK** and the hostname is
  denormalised, so history survives certificate deletion. Read via the `/certificate-history` page
  (recent events, filterable by hostname/event type) and per-certificate expansion on
  `/certificates`; API: `GET /_ghost/certificate-history`, `GET /_ghost/certificates/{id}/history`.
- **Control plane (settings):** the `/settings` UI page CRUDs two single-row tables.
  `AppSettings` via `SettingsService`: a null field means "inherit"; consumers resolve
  **DB override → appsettings/environment → code default** at the point of use
  (`CertificateService` renewal threshold, `CertificateHostedService` reconcile interval,
  `CertesCertificateIssuer` ACME server/directory/contact), so changes hot-apply without a
  restart. `DnsSettings` via `DnsSettingsService`: provider choice, zone, TTL (plaintext)
  plus credentials (**encrypted at rest** with ASP.NET Core Data Protection — per-field
  purposes under `Ghost.Proxy.DnsSettings.*`; write-only UI fields, blank keeps the stored
  value, "Clear DNS settings" deletes the row). `ConfiguredDnsProvider` reads `DnsSettings`
  at use time (snapshot cache per provider type), so provider changes hot-apply. Remaining
  secrets (Service Bus connection string, PFX password) and startup-only settings
  (execution mode, challenge type, TLS listener, storage paths) stay configuration-driven;
  the settings page shows them read-only.
- **TLS termination:** when `Certificates:Tls:Enabled`, Kestrel listens on
  `Certificates:Tls:Port` with `ServerCertificateSelector` backed by `SniCertificateSelector`
  — a snapshot of the cert store refreshed on a timer (and rate-limited on misses), so newly
  issued certs are served without a restart.
- **Observability (metrics):** the Host registers a `Meter("Ghost.Proxy")` plus ASP.NET Core /
  `HttpClient` / .NET runtime instrumentation. The app-defined `GhostProxyMetrics` (singleton,
  registered by `AddGhostCertificateIssuance` so both composition roots get it) records
  certificate-issuance outcomes (counter, tagged `outcome`) and the host-rule count (gauge,
  updated by `ProxyConfigManager.Reload`). When `Observability:Otlp:Endpoint` is set, metrics are
  pushed over OTLP/HTTP to the OTel Collector, which remote-writes them to Prometheus; Grafana
  queries Prometheus and renders the provisioned Ghost.Proxy dashboard.

## External dependencies

| Package | Version | Used by | Why |
|---------|---------|---------|-----|
| `Yarp.ReverseProxy` | 2.3.0 | Core | Reverse-proxy engine (data plane) |
| `Microsoft.EntityFrameworkCore` | 10.0.16 | Core | Persistence abstractions |
| `Microsoft.EntityFrameworkCore.Relational` | 10.0.16 | Core | Relational mapping (tables/indexes); provider-agnostic |
| `Microsoft.EntityFrameworkCore.Design` | 10.0.16 | Core (build-time) | `dotnet ef` migrations tooling; `PrivateAssets=all` so it never ships |
| `MySql.EntityFrameworkCore` | 10.0.12 | Core | MySQL provider (`UseMySQL`) — production persistence |
| `Microsoft.AspNetCore.DataProtection` | 10.0.16 | Core | Encrypts DNS-provider secrets at rest (key ring) |
| `Azure.Extensions.AspNetCore.DataProtection.Blobs` / `.Keys` | 1.5.5 / 1.6.5 | Core | Optional Azure Blob key ring storage / Key Vault key wrapping |
| `Azure.Identity` | 1.21.0 | Core | `DefaultAzureCredential` for Blob/Key Vault key ring auth |
| `Microsoft.EntityFrameworkCore.Sqlite` | 10.0.16 | tests only | Test-only stand-in for MySQL (production has no SQLite) |
| `Certes` | 4.1.0 | Certificates | ACME client (Let's Encrypt issuance/renewal) |
| `Azure.Messaging.ServiceBus` | 7.20.1 | Certificates | Work-item publisher for `AzureFunction` mode |
| `Microsoft.Azure.Functions.Worker` / `.Sdk` / `.Extensions.ServiceBus` | 2.1.0 / 2.0.5 / 5.24.0 | Functions | Isolated-worker runtime + Service Bus trigger |
| `Serilog.AspNetCore` | 11.0.1 | Host | Serilog logging pipeline + `UseSerilog` host integration |
| `Serilog.Sinks.Seq` | 9.2.0 | Host | Optional Seq sink (enabled by `Serilog:Seq:ServerUrl`) |
| `OpenTelemetry.Extensions.Hosting` | 1.15.3 | Host | `AddOpenTelemetry().WithMetrics(...)` metrics pipeline |
| `OpenTelemetry.Exporter.OpenTelemetryProtocol` | 1.15.3 | Host | OTLP export (enabled by `Observability:Otlp:Endpoint`) |
| `OpenTelemetry.Instrumentation.AspNetCore` / `.Http` / `.Runtime` | 1.15.2 / 1.15.1 / 1.15.1 | Host | Auto-instrumentation: HTTP server requests, outbound HTTP calls, .NET runtime (GC / thread pool / exceptions) |
| `System.Text.Json` | 11.0.1 | Host (pinned) | Direct pin overriding the vulnerable transitive 11.0.0 (CVE-2026-128145 / CVE-2026-136570) |
| `Microsoft.Extensions.Logging.Abstractions` | 10.0.16 | Core, Certificates, Dns | `ILogger<T>` injection in services and middleware |
| Technitium + Cloudflare DNS clients | hand-rolled | Dns | No official NuGet clients; REST per each provider's API docs |

## Decision log

Record significant decisions here (date, decision, rationale).

- **2026-12-18** — Proxy engine is **YARP**; Ghost.Proxy is the management/control plane
  around it (not a reimplementation of a proxy).
- **2026-12-18** — **Modular** solution: `Core` / `Certificates` / `Dns` / `Host` (+ tests).
- **2026-12-18** — Persistence is **SQLite via EF Core** (embedded, fits BYO-docker
  simplicity; EF Core keeps a later swap to Postgres cheap).
- **2026-12-18** — Management UI is **Blazor Server** (.NET-native admin panel).
- **2026-12-18** — Target **.NET 10**; solution format `.slnx`.
- **2026-12-18** — EF Core pinned to **10.x** (11.x targets net11.0 and is incompatible
  with net10.0).
- **2026-12-18** — Dynamic config uses YARP's built-in **`InMemoryConfigProvider`**:
  `ProxyConfigManager` holds one instance (registered as the single `IProxyConfigProvider`)
  and calls `Update(routes, clusters, revisionId)` on rule changes, re-raising the
  `ChangeToken` so YARP hot-reloads. No custom provider needed. Verified: a rule added at
  runtime is matched by YARP without a restart.
- **2026-12-18** — Note: the .NET template engine cache (`~/.templateengine`) is unwritable
  in this sandbox; `dotnet new`/`dotnet add` require `DOTNET_CLI_HOME` pointed at a writable
  dir. Build/test/run of existing projects is unaffected.
- **2026-12-18** — Blazor Server UI uses the .NET 10 pattern: the `App.razor` shell is
  static SSR and interactivity is opted into **per page** via `@rendermode InteractiveServer`
  (no render mode on `<Routes />`). Component set kept deliberately conservative (plain
  `/app.css` link, `<HeadOutlet />`, `_framework/blazor.web.js`; no `ResourcePreloader` /
  `ImportMap` / `Assets[...]` fingerprinting yet) so the build doesn't depend on features
  that couldn't be validated in-sandbox. Revisit the modern asset pipeline as a polish item.
- **2026-12-18** — `HostRuleService` takes **`IDbContextFactory<GhostProxyDbContext>`** (one
  context per operation) and is registered **singleton**, so it can be injected into
  long-lived, circuit-scoped Blazor components without sharing a `DbContext` across
  operations or tripping scope validation. (`AddDbContextFactory` registers the factory as
  singleton and the context as scoped — verified.)
- **2026-12-18** — Management UI and YARP share the Host's endpoint routing. YARP routes
  match on **explicit hostnames** (`HostRuleMapper` sets `Hosts`), so the UI at `/` is
  unaffected unless a rule targets the UI's own host. The runtime SQLite file
  (`ghost-proxy.db`) is git-ignored.
- **2026-12-18** — ACME client is **Certes 4.1.0** (native net10.0 target). Polling order /
  authorization status goes through the public `IResourceContext<T>` interface (the concrete
  context types are internal). Account keys are ES256, persisted as PKCS#8 (`KeyInfo`) at
  `Certificates:Acme:AccountKeyPath` (0600 on Unix), reloaded on start.
- **2026-12-18** — Certificate timestamps are **`DateTime` (UTC)**, not `DateTimeOffset`:
  EF Core 10 + SQLite cannot translate `DateTimeOffset` comparisons in `Where` clauses
  (verified — the due/renewal query fails to translate). `DateTime` is portable if the
  provider is swapped later.
- **2026-12-18** — Challenge handling is **one abstraction (`IAcmeChallengeHandler`) with
  two implementations** (HTTP-01, DNS-01); the config (`Certificates:Challenge:Type`)
  selects which is registered. HTTP-01 tokens live in an in-memory store served by the
  Host's `AcmeHttp01ChallengeMiddleware` — therefore **HTTP-01 is only valid in
  `HostedService` mode** (the Function cannot serve the Host's public endpoint); the
  startup wiring rejects `AzureFunction` + `Http01` with a clear error.
- **2026-12-18** — Execution is **config-driven** (`Certificates:Mode`): `Disabled`,
  `HostedService` (in-process `BackgroundService` reconciliation loop), or `AzureFunction`
  (Host publishes work items to a Service Bus queue; `Ghost.Proxy.Functions` consumes them).
  Both executors share the identical issuance stack (`AddGhostCertificateIssuance`) and the
  same SQLite DB + cert directory. Work claiming uses a conditional `ExecuteUpdate` so a
  certificate cannot be processed twice concurrently.
- **2026-12-18** — Technitium has **no official NuGet client**; the Dns project hand-rolls a
  REST client against the official APIDOCS.md (bearer `Authorization` header; token via
  `user/createToken` when user/password are configured instead of a pre-made token; TXT
  records set with `overwrite=true`, deleted by value). Response envelope is
  `{status, response|errorMessage}`. **Not yet verified against a live server.**
- **2026-12-18** — TLS termination uses Kestrel's **`HttpsConnectionAdapterOptions.ServerCertificateSelector`**
  (per-handshake SNI callback) reading from `SniCertificateSelector`, a snapshot of
  `FileCertificateStore.LoadAllAsync()` refreshed on a timer + rate-limited on misses.
  PFX files are stored per hostname under `Certificates:Storage:CertificateDirectory`.
- **2026-12-18** — The management UI exposes **full CRUD**: host rules (add/edit/enable-disable/
  delete at `/`), certificates (request/renew/delete at `/certificates`), and settings
  (edit/clear at `/settings`). `HostRuleService.UpdateAsync` + `PUT /_ghost/rules/{id}` back
  the host-rule edit; certificates reuse `RequestAsync` for both create and renew (it resets a
  non-pending row to `Pending`), publishing an `Issue` work item either way.
- **2026-12-18** — Runtime settings are a **single-row `AppSettings` table** (Core) with nullable
  override fields; a null field means "inherit". Precedence is **DB override → appsettings/env →
  code default**, resolved at the point of use by `SettingsService.GetOverridesAsync()` callers
  (`CertificateService`, `CertificateHostedService`, `CertesCertificateIssuer`,
  `TechnitiumDnsProvider`), so edits hot-apply. Secrets (Service Bus connection string, DNS
  token/user/password, PFX password) and startup-only settings (execution mode, challenge type,
  TLS listener, storage paths, account-key path) deliberately stay configuration-driven and are
  shown read-only on the settings page. `AcmeServer` moved to Core so the settings entity can
  reference it without the Certificates project.
- **2026-12-18** — Schema evolution stays on **`EnsureCreated` + an explicit guard** for now
  (no EF migrations yet): the Host runs `CREATE TABLE IF NOT EXISTS "AppSettings"` at startup so
  pre-existing databases pick up new tables. The raw SQL mirrors `GhostProxyDbContext` and must
  be kept in sync manually; revisit when moving to migrations. *(Superseded 2026-12-21 — the guard
  went with the MySQL switch, and `EnsureCreated` itself is now replaced by migrations; see below.)*
- **2026-12-19** — **Docker**: single Host image (multi-stage `sdk:10.0` → `aspnet:10.0`,
  non-root uid/gid 1001 `ghost`) with **all persistent state under `/data`** (SQLite DB, PFX
  store, ACME account key), mounted as the `ghost-data` named volume; HTTP on 8080, TLS
  termination on 5443. Configuration is env-var driven (`Section__Key`); `.env` (git-ignored,
  templated by `.env.example`) is the documented way to apply values via compose interpolation.
  The **Functions executor is not containerized** — the upstream `dotnet-isolated:4` image has
  no arm64 manifest (verified 2026-12-19) and `AzureFunction` mode targets Azure anyway; deploy
  it to Azure or run it with Functions Core Tools against the same queue/DB. Verified:
  `docker compose build` + `up` serve the UI and create the DB in the volume.
- **2026-12-19** — **Serilog** is the logging pipeline (`UseSerilog` in the composition root):
  console sink always on; **Seq sink optional**, enabled by `Serilog:Seq:ServerUrl` (optional
  `Serilog:Seq:ApiKey`). The appsettings `Logging` section is superseded and removed; its
  defaults (Information overall, Warning for Microsoft.AspNetCore) are reproduced in code.
  `ILogger<T>` is injected into the rule/settings/certificate services, the HTTP-01 challenge
  middleware and the UI pages (failures are logged, not just shown). The Serilog chain resolved
  a **vulnerable transitive `System.Text.Json` 11.0.0** (CVE-2026-128145 / CVE-2026-136570,
  high-severity DoS) via `Microsoft.Extensions.DependencyModel` 11 — pinned **11.0.1** as a
  direct Host reference to override it (build warning-free again).
- **2026-12-19** — **Optional Seq via compose fragment merge** (`services/seq/compose.yaml`,
  used with `-f`): opt-in without modifying the main stack; the fragment also supplies the
  `Serilog__Seq__ServerUrl` environment merge (fragment value wins over the main file's
  `SEQ_SERVER_URL` passthrough). The bundled instance is a localhost-only dev setup:
  `SEQ_FIRSTRUN_NOAUTHENTICATION` (recent Seq images refuse to start without an admin
  password or an explicit opt-out), open ingestion, and a single published port (UI + query
  API) bound to 127.0.0.1, overridable via `SEQ_UI_PORT` (default 5341); the Host reaches Seq
  in-network at `ghost-proxy-seq:5341` with no ingest port published. Services/containers are
  named `ghost-proxy` /   `ghost-proxy-seq` (explicit `container_name`s) for unambiguous
  identification. Verified:
  `docker compose config` merge + live run — startup and rule-CRUD events with structured
  properties land in Seq.
- **2026-12-19** — **`HostedService` certificate mode dispatches immediately:** the mode's
  `ICertificateWorkPublisher` is `LocalCertificateWorkPublisher` (was a no-op), which hands
  work items straight to `CertificateWorker.ProcessWorkItemAsync` **fire-and-forget** —
  issuance (ACME order + DNS propagation) can take minutes and must outlive the HTTP request
  and its cancellation token. Double-processing is prevented by the existing conditional
  `TryMarkRenewing` claim. The reconcile loop stays as the renewal backstop. Worker logging
  filled in around this: loop start (with configured interval), per-certificate "processing"
  line, issued/failed (existing), idle/contended passes at Debug.
- **2026-12-19** — **Forced certificate retry** (`ForceRetryAsync` + `POST /_ghost/certificates/{id}/retry`):
  the certificates-page action became status-aware (Renew for `Issued`, Retry otherwise) and no
  longer disables itself mid-flight. Force-reset is allowed for `Failed`, `Issued` and **stale**
  `Renewing` rows (orphaned by a crash — same `ValidationTimeoutMinutes + 5` threshold as the due
   predicate, shared via `StaleRenewingBefore`); fresh `Pending`/`Renewing` is refused (would risk
   duplicate issuance). `Failed` remains excluded from the reconcile due set — manual retry only.
- **2026-12-19** — **Cloudflare DNS provider + `Dns:Provider` selection:** `AddGhostProxyDns`
  picks the provider at startup (`Technitium` default, case-insensitive; both composition
  roots). The Cloudflare client uses the v4 API with a **scoped API token** (Zone / DNS /
  Edit; Zone / Zone / Read only for name lookup): TXT **set** = list existing + one
  transactional `dns_records/batch` call (deletes run before posts), **delete** = list +
  value match (quote-tolerant) + batch; the zone is resolved by name once and cached, or
  supplied directly as `ZoneId`. TTL `0` → Cloudflare automatic (`1`). *(Superseded the same
  day by the database-backed DNS settings below — the selection moved out of config.)*
- **2026-12-19** — **Persistence is MySQL-only** (supersedes the 2026-12-18 SQLite
  decision): `MySql.EntityFrameworkCore` (`UseMySQL` — note the capitalisation;
  `ServerVersion` no longer exists), `ConnectionStrings:GhostProxy` required with a
  fail-fast startup error. Rationale: the compose stack should expose **one shareable
  database** for other services, and MySQL covers multi-process/HA needs SQLite can't. The
  old dev `ghost-proxy.db` is left untouched and git-ignored (legacy). Unit tests keep an
  embedded **SQLite stand-in** (test-only package) so the suite stays fast and dependency-free;
  a MySQL integration-test pass is on the backlog. The `CREATE TABLE IF NOT EXISTS
  "AppSettings"` startup guard was removed — MySQL `EnsureCreated` covers schema bootstrap.
  *(Schema bootstrap later moved to EF Core migrations — see 2026-12-21.)*
- **2026-12-19** — **DNS-provider settings moved to the database** (`DnsSettings`,
  single-row, like `AppSettings`): provider type, zone, TTL and credentials are edited in
  **Settings → DNS** and resolved **at use time** by `ConfiguredDnsProvider` (snapshot cache
  per provider type), so changes hot-apply with no restart — `AddGhostProxyDns()` is now
  config-free in both composition roots. All `Dns:*` config/env (`DNS_PROVIDER`,
  `TECHNITIUM_*`, `CLOUDFLARE_*`) removed; `AppSettings.Dns01Zone/Dns01TtlSeconds`
  superseded. Secret UI fields are **write-only** (blank = keep stored value); "Clear DNS
  settings" deletes the row.
- **2026-12-19** — **DNS secrets are encrypted at rest with ASP.NET Core Data Protection**
  (reversible — tokens are reused for API auth, so hashing/salting was ruled out):
  `DnsSettingsService` protects each secret field under its own purpose
  (`Ghost.Proxy.DnsSettings.<field>`); the stored columns carry the `CfDJ`-prefixed
  protected payload, so the database alone never reveals them. Key ring storage is
  configurable (`Secrets:KeyRing:*`): **FileSystem** (default; `Path` required, fail-fast —
  compose mounts it under `/data/secrets/keys` on the `ghost-data` volume) or **AzureBlob**
  (blob URI with `DefaultAzureCredential`, or connection-string form), optionally wrapped
  with an **Azure Key Vault** key (`AzureKeyVault:KeyIdentifier`, `ProtectKeysWithAzureKeyVault`).
  Application name fixed at `Ghost.Proxy` so Host + Functions share a ring automatically;
  the ring must be shared by every process reading DNS settings and must survive restarts —
  losing it makes stored secrets undecryptable (re-enter in the UI; a key-mismatch decrypt
  failure surfaces as `InvalidOperationException` and the settings page still loads).
  Packages: `Microsoft.AspNetCore.DataProtection` 10.0.16 (works standalone in
  non-ASP.NET hosts — verified), `Azure.Extensions.AspNetCore.DataProtection.Blobs` 1.5.5 /
  `.Keys` 1.6.5 + `Azure.Identity` 1.21.0 (the deprecated
  `Microsoft.AspNetCore.DataProtection.AzureStorage/AzureKeyVault` 3.x packages were ruled
   out). This also resolves the old "ephemeral Data Protection keys in Docker" item — keys
   now persist in the volume.
- **2026-12-20** — **OpenTelemetry metrics → Prometheus/Grafana** (opt-in): the Host wires
  `AddOpenTelemetry().WithMetrics(...)` with ASP.NET Core / `HttpClient` / .NET runtime
  instrumentation plus the app-defined `GhostProxyMetrics` meter (certificate-issuance counter
  tagged by outcome, host-rule-count gauge). OTLP export is config-gated
  (`Observability:Otlp:Endpoint`; empty = collect-only, no exporter). Custom meters live in
  **Core** so both composition roots can use them; they're registered by
  `AddGhostCertificateIssuance` (the shared issuance extension both Host and Functions call), so
  the Functions executor gets the meter with no extra wiring. The `services/observability/compose.yaml`
  fragment runs an **OTel Collector** (OTLP/HTTP in :4318 → `prometheusremotewrite` out) →
  **Prometheus** (`--web.enable-remote-write-receiver`, 15-day retention) → **Grafana**
  (provisioned Prometheus datasource + Ghost.Proxy dashboard). Chose Collector + remote-write over
  Prometheus's experimental OTLP receiver for stability; Seq remains the log sink (it is not a
  metrics backend). Grafana/Prometheus bind to 127.0.0.1 (dev; Grafana anonymous viewer access).
  Not yet Docker-smoke-tested (no Docker credentials in this environment). Dashboard PromQL uses
   standard OTel→Prometheus metric names (`http_server_request_duration_seconds_*`,
   `process_runtime_dotnet_*`, `ghost_proxy_*`); unit-suffix conversion can vary by collector
   version, so a panel may need a query tweak.
- **2026-12-21** — **Schema management moved from `EnsureCreated` to EF Core migrations**
  (supersedes the 2026-12-18 "EnsureCreated for now" decision): the Host runs `MigrateAsync` at
  startup. `InitialCreate` baselines the existing schema (HostRules, ManagedCertificates,
  AppSettings, DnsSettings) and `AddCertificateEventHistory` adds the new history table — two
  migrations so the baseline stays reviewable separately from the new feature. Adds
  `Microsoft.EntityFrameworkCore.Design` 10.0.16 (build-time only) + a design-time
  `GhostProxyDbContextFactory` (placeholder connection string — tooling-only, never used at
  runtime). Caveat: a database already created by `EnsureCreated` (no `__EFMigrationsHistory`)
  would need a one-time baseline before `Migrate` succeeds — not expected for the current dev
  volume, which never ran the Host. Tests still use `EnsureCreated` on SQLite (the MySQL
  migrations don't apply there).
- **2026-12-21** — **Certificate request/issuance history lives in the database**
  (`CertificateEvents`), not just in logs (Seq/console): issues must be reviewable without
  external log infrastructure. Events recorded: requested / processing / issued / failed /
  retry-forced / deleted, each with a message (failure errors; issuance expiry + serial). Written
  **best-effort** by `CertificateService` + `CertificateWorker` via `CertificateHistoryService`
  (a logging failure never breaks issuance — a throw after `MarkIssuedAsync` would otherwise be
  caught and wrongly mark an issued cert failed). **No FK on `CertificateId` + hostname
  denormalised** so history outlives deletion (deleted certs stay reviewable; the per-certificate
  history endpoint never 404s). UI: dedicated `/certificate-history` page + expandable rows on
  `/certificates`. Rejected: Seq as the source of truth (retention/availability), and appending
  history onto the certificate row (unbounded growth, lost on delete).