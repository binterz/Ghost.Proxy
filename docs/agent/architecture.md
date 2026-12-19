# Architecture

How Ghost.Proxy is structured.

> **Status:** scaffold + **first vertical slice** (dynamic, DB-backed host rules → YARP) +
> **Blazor Server management UI** (full CRUD: host rules, certificates, database-backed
> settings) + **certificates subsystem** (ACME issuance/renewal with HTTP-01 & DNS-01,
> HostedService and Azure Function execution modes, Kestrel SNI TLS termination) are
> implemented. The Technitium DNS provider and ACME flow are **verified against a live
> Technitium server + Let's Encrypt staging**; full DNS-01 issuance is pending public DNS
> delegation for the challenge zone — see `tasks.md` → Next.

## Current state

Solution builds green (`dotnet build`), all unit tests pass (`dotnet test`: Core, Dns,
Certificates), and `dotnet format` is clean. The Host runs YARP with a dynamic,
SQLite-backed host-rule config, exposes a minimal management API (`/_ghost/rules`,
`/_ghost/certificates`), serves a Blazor Server management UI (host rules at `/`,
certificates at `/certificates`, settings at `/settings`), and can terminate TLS for
managed hostnames via Kestrel SNI using issued certificates. Runtime-tunable settings
(renewal threshold, reconcile interval, ACME server/directory/contact, DNS-01 zone/TTL)
are stored in the database (`AppSettings` table) and hot-applied; startup-only settings
and secrets stay in appsettings/environment. Certificate issuance runs either
in-process (`HostedService` mode) or via a Service Bus-triggered Azure Function
(`AzureFunction` mode), selected by configuration. Logging runs through Serilog (console
sink; optional Seq sink via the `services/seq` compose fragment).

## Layout

```
Ghost.Proxy/
├── Ghost.Proxy.slnx
├── services/                    # Optional sidecar compose fragments (merged with -f)
│   └── seq/                     #   Seq log server (opt-in structured-log sink)
├── src/
│   ├── Ghost.Proxy/                 # Host (ASP.NET Core): YARP data plane + Blazor Server
│   │   │                            #   management UI + composition root / DI wiring
│   │   ├── Components/              #   Blazor UI: App / Routes / Layout + Pages
│   │   │                            #   (HostRules, Certificates, Settings)
│   │   ├── Middleware/              #   AcmeHttp01ChallengeMiddleware (serves /.well-known/acme-challenge/*)
│   │   └── wwwroot/                 #   static assets (app.css)
│   ├── Ghost.Proxy.Core/            # Domain model, mapper, dynamic YARP config, EF Core,
│   │   │                            #   rule/settings services, cert/DNS abstractions
│   │   ├── Certificates/            #   ManagedCertificate, CertificateStatus, AcmeServer
│   │   ├── Dns/                     #   IDnsProvider
│   │   ├── HostRules/               #   HostRule, mapper, service
│   │   ├── Persistence/             #   GhostProxyDbContext + AddGhostProxyPersistence
│   │   ├── Proxying/                #   ProxyConfigManager
│   │   └── Settings/                #   AppSettings entity + SettingsService (DB-backed overrides)
│   ├── Ghost.Proxy.Certificates/    # ACME cert lifecycle (Certes), challenge handlers,
│   │   │                            #   issuance orchestration, storage, execution modes
│   │   ├── Hosting/                 #   CertificateHostedService, work publisher service,
│   │   │                            #   SniCertificateSelector + TLS refresh service
│   │   ├── Issuance/                #   ICertificateIssuer, Certes issuer, challenge handlers
│   │   ├── ServiceBus/              #   work item/publisher (Null + Service Bus impls)
│   │   └── Storage/                 #   ICertificateStore, FileCertificateStore (PFX per host)
│   ├── Ghost.Proxy.Dns/             # DNS provider implementations
│   │   └── Technitium/              #   Technitium REST client (IDnsProvider)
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
| `Ghost.Proxy.Core` | `HostRule` model; `HostRuleMapper` (rules → YARP `RouteConfig`/`ClusterConfig`); `ProxyConfigManager` (dynamic config via YARP's `InMemoryConfigProvider`); `HostRuleService` (CRUD + reload); EF Core `GhostProxyDbContext` + `AddGhostProxyPersistence`; `ManagedCertificate` domain; `AcmeServer` enum; `IDnsProvider` abstraction; `AppSettings` + `SettingsService` (DB-backed runtime settings overrides). | `Yarp.ReverseProxy`, `Microsoft.EntityFrameworkCore(.Relational/.Sqlite)`, `Microsoft.Extensions.Logging.Abstractions` |
| `Ghost.Proxy.Dns` | `IDnsProvider` implementations; **Technitium** first (bearer-token REST client, TXT set/delete), designed to be pluggable. | `Core`, `Microsoft.Extensions.Http` |
| `Ghost.Proxy.Certificates` | ACME issuance/renewal via **Certes**: account-key persistence, order/authorization polling, HTTP-01 + DNS-01 challenge handlers (one abstraction, config-selected), `CertificateService` (CRUD + due/renewal state machine, live settings reads), `CertificateWorker`, `FileCertificateStore`, execution modes (`Disabled`/`HostedService`/`AzureFunction`), Service Bus work publisher, Kestrel SNI certificate selector. | `Core`, `Certes`, `Azure.Messaging.ServiceBus`, `Microsoft.Extensions.*` |
| `Ghost.Proxy.Functions` | Azure Functions **isolated worker** app: Service Bus queue trigger processes `CertificateWorkItem`s through the same issuance stack as the Host. | `Core`, `Certificates`, `Dns`, `Microsoft.Azure.Functions.Worker(.Sdk/.Extensions.ServiceBus)` |
| `Ghost.Proxy` (Host) | Composition root: hosts YARP, EF Core/SQLite, DI wiring, minimal management API (`/_ghost/rules`, `/_ghost/certificates`), Blazor Server management UI (host rules / certificates / settings pages), HTTP-01 challenge middleware, optional Kestrel HTTPS listener with SNI certificate selection, Serilog logging bootstrap. | `Core`, `Certificates`, `Dns`, `Microsoft.EntityFrameworkCore.Sqlite`, `Serilog.AspNetCore`, `Serilog.Sinks.Seq`, `System.Text.Json` (pinned) |

Dependency direction: `Host → {Core, Certificates, Dns}`, `Functions → {Core, Certificates,
Dns}`, `Certificates → Core`, `Dns → Core`. `Core` references no other Ghost project — it
is the domain/abstractions hub, so implementations depend on its contracts, not the other
way around.

## Data / request flow

- **Data plane (hot path):** client → YARP (in Host) → backend. Rules/clusters live in
  memory and YARP handles traffic; the management layer is **not** on this path (per the
  performance constraint in `context.md`).
- **Control plane (rules):** the management UI (Blazor) and the minimal API both call
  `HostRuleService` (singleton), which mutates host rules → persists via EF Core (SQLite,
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
- **Control plane (settings):** the `/settings` UI page CRUDs the single-row `AppSettings`
  table via `SettingsService`. A null field means "inherit": consumers resolve
  **DB override → appsettings/environment → code default** at the point of use
  (`CertificateService` renewal threshold, `CertificateHostedService` reconcile interval,
  `CertesCertificateIssuer` ACME server/directory/contact, `TechnitiumDnsProvider`
  DNS-01 zone/TTL), so changes hot-apply without a restart. Secrets and startup-only
  settings (execution mode, challenge type, TLS listener, storage paths, credentials)
  stay configuration-driven; the settings page shows them read-only. Because the app
  bootstraps with `EnsureCreated` (no migrations yet), the Host startup runs an explicit
  `CREATE TABLE IF NOT EXISTS "AppSettings"` guard so existing databases pick up the table.
- **TLS termination:** when `Certificates:Tls:Enabled`, Kestrel listens on
  `Certificates:Tls:Port` with `ServerCertificateSelector` backed by `SniCertificateSelector`
  — a snapshot of the cert store refreshed on a timer (and rate-limited on misses), so newly
  issued certs are served without a restart.

## External dependencies

| Package | Version | Used by | Why |
|---------|---------|---------|-----|
| `Yarp.ReverseProxy` | 2.3.0 | Core | Reverse-proxy engine (data plane) |
| `Microsoft.EntityFrameworkCore` | 10.0.16 | Core | Persistence abstractions |
| `Microsoft.EntityFrameworkCore.Relational` | 10.0.16 | Core | Relational mapping (tables/indexes); provider-agnostic |
| `Microsoft.EntityFrameworkCore.Sqlite` | 10.0.16 | Core, Host | SQLite provider |
| `Certes` | 4.1.0 | Certificates | ACME client (Let's Encrypt issuance/renewal) |
| `Azure.Messaging.ServiceBus` | 7.20.1 | Certificates | Work-item publisher for `AzureFunction` mode |
| `Microsoft.Azure.Functions.Worker` / `.Sdk` / `.Extensions.ServiceBus` | 2.1.0 / 2.0.5 / 5.24.0 | Functions | Isolated-worker runtime + Service Bus trigger |
| `Serilog.AspNetCore` | 11.0.1 | Host | Serilog logging pipeline + `UseSerilog` host integration |
| `Serilog.Sinks.Seq` | 9.2.0 | Host | Optional Seq sink (enabled by `Serilog:Seq:ServerUrl`) |
| `System.Text.Json` | 11.0.1 | Host (pinned) | Direct pin overriding the vulnerable transitive 11.0.0 (CVE-2026-128145 / CVE-2026-136570) |
| `Microsoft.Extensions.Logging.Abstractions` | 10.0.16 | Core, Certificates, Dns | `ILogger<T>` injection in services and middleware |
| Technitium DNS client | hand-rolled | Dns | No official NuGet client exists; REST client per Technitium APIDOCS.md |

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
  be kept in sync manually; revisit when moving to migrations.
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