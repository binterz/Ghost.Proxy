# Tasks

Backlog and working agreements. Keep this current; move completed items to **Done**.
Agents: pick up the next agreed item unless told otherwise, and update this file when
you finish or discover work.

## Now

- [x] Scaffold agent-agnostic instructions (`AGENTS.md` + `docs/agent/`).
- [x] Scaffold modular solution (`Core` / `Certificates` / `Dns` / `Host` + tests);
      `dotnet build` green.
- [x] **First vertical slice:** `HostRule` model + EF Core (SQLite) persistence +
      dynamic YARP config (`ProxyConfigManager` over YARP's `InMemoryConfigProvider`) +
      Host wiring + minimal management API (`/_ghost/rules`). Build green; mapper tests pass.
- [x] Prove dynamic reload: added a rule at runtime → YARP matched the new route and
      forwarded to the configured target (confirmed in host logs; `404` → route matched,
      no restart). A full `200` from a throwaway backend is blocked by the sandbox's
      cross-process loopback policy — re-verify against a real backend outside the sandbox.
- [x] **Management UI (Blazor Server):** host-rules page (`/`) with list / add /
      enable-disable / delete; per-page `@rendermode InteractiveServer`; `HostRuleService`
      refactored to `IDbContextFactory<GhostProxyDbContext>` (one context per operation) and
      registered singleton so it is safe to inject into circuit-scoped components. Build +
      format green; verified end-to-end (prerendered page, static assets, `/_framework`
      scripts, and full CRUD reflected in the UI).
- [x] **Certificates subsystem (ACME):** `CertesCertificateIssuer` (Certes 4.1.0) with
      account-key persistence, HTTP-01 + DNS-01 challenge handlers behind one abstraction,
      `CertificateService` (CRUD + due/renewal queries), `CertificateWorker`,
      `FileCertificateStore` (PFX per hostname), config-driven execution modes
      (`Disabled` / `HostedService` / `AzureFunction`), Service Bus work publisher,
      management API (`/_ghost/certificates`), HTTP-01 challenge middleware, and Kestrel
      SNI termination (`ServerCertificateSelector` over a refreshed certificate snapshot).
      Let's Encrypt **staging** is the default ACME server.
- [x] **Dns:** Technitium DNS-01 provider (hand-rolled REST client against the documented
      Technitium HTTP API: bearer-token auth with user/password fallback, TXT record
      add-with-overwrite / delete-by-value), behind the pluggable `IDnsProvider` abstraction.
- [x] **Azure Functions executor:** `Ghost.Proxy.Functions` (isolated worker, net10.0) with
      a Service Bus queue trigger that processes certificate work items using the same
      issuance stack; `local.settings.sample.json` documents the shared config.
- [x] **Management UI — full CRUD:** host-rules page gained **edit** (`HostRuleService.UpdateAsync`
      + `PUT /_ghost/rules/{id}`); new **certificates page** (`/certificates`: list with status /
      issued / expires / last error, request, renew, delete, disabled-mode notice); new
      **settings page** (`/settings`); nav in the layout.
- [x] **Database-backed settings:** `AppSettings` (single-row, nullable overrides) +
      `SettingsService` in Core; resolution is **DB override → appsettings → defaults** at the
      point of use, so renewal threshold, reconcile interval, ACME server/directory/contact and
      DNS-01 zone/TTL **hot-apply**; secrets + startup-only settings stay in config and are
      shown read-only. `EnsureCreated` + `CREATE TABLE IF NOT EXISTS` guard keeps existing DBs
      upgradeable. Build + tests + format green; verified end-to-end against a pre-existing DB.
- [x] **Serilog structured logging + optional Seq:** `UseSerilog` in the composition root
      (console sink + conditional Seq sink); `ILogger<T>` through the rule/settings/certificate
      services, HTTP-01 middleware and UI pages; `services/seq/compose.yaml` opt-in fragment
      (localhost-only dev instance, overridable host ports, `ghost-proxy`-prefixed names);
      `System.Text.Json` pinned to 11.0.1 (transitive 11.0.0 is vulnerable). Build + tests +
      format green; verified end-to-end in Docker — structured events land in Seq.
- [x] **ACME failure diagnostics:** terminal-authorization errors now carry the CA's reason from
      the challenge resource (`Certes` drops the ACME error object on `Authorization`); the
      DNS-01 handler logs the challenge record name it writes/removes (TXT value at Debug).
- [x] **Forced certificate retry:** status-aware certificates-page action (Renew/Retry) +
      `CertificateService.ForceRetryAsync` + `POST /_ghost/certificates/{id}/retry` — resets
      `Failed` / `Issued` / stale-`Renewing` rows to `Pending` and re-publishes the work item;
      in-progress issuance refused. Build + tests + format green.
- [x] **Cloudflare DNS provider + selection:** `Dns:Cloudflare` (scoped API token; zone by
      name — resolved once and cached — or `ZoneId`; TXT set = list + transactional
      `dns_records/batch` replace, delete = value match) behind `IDnsProvider`; the settings
      page shows the active provider. Build + tests + format green; not yet exercised against
      a live zone.
- [x] **MySQL-only persistence + database-backed DNS settings + encrypted secrets:** EF Core
      moved from SQLite to MySQL (`UseMySQL`); `ConnectionStrings:GhostProxy` required
      (fail-fast). New `DnsSettings` table + `DnsSettingsService`; `ConfiguredDnsProvider`
      resolves the provider (Technitium/Cloudflare) from the DB at use time with a snapshot
      cache — hot-applies, no restart. Settings page gains a DNS section (write-only secret
      fields, clear action); `AppSettings.Dns01Zone/Dns01TtlSeconds` removed. Secrets
      encrypted with ASP.NET Core Data Protection; key ring storage configurable
      (`Secrets:KeyRing:*`: FileSystem default / AzureBlob / optional Key Vault wrapping;
      app name `Ghost.Proxy` shared by Host + Functions). `Dns:*` config and env vars removed;
      `AddGhostProxyDns()` is config-free. Compose stack gains `ghost-proxy-db` (mysql:8.4,
       healthcheck, `ghost-db-data` volume, `MYSQL_*` env). Tests keep an embedded SQLite
       stand-in; production has no SQLite. Build + tests (107) + format green; **compose smoke
       test pending** (Docker credentials unavailable in this environment).
- [x] **OpenTelemetry metrics + Prometheus/Grafana dashboard:** `AddOpenTelemetry().WithMetrics(...)`
       in the Host (ASP.NET Core / `HttpClient` / .NET runtime instrumentation) + app-defined
       `GhostProxyMetrics` (cert-issuance counter by outcome, host-rule-count gauge) in Core,
       registered via `AddGhostCertificateIssuance` (both composition roots). OTLP export gated by
       `Observability:Otlp:Endpoint` (empty = collect-only). `services/observability/compose.yaml`
       opt-in fragment: OTel Collector (OTLP → remote-write) + Prometheus
       (`--web.enable-remote-write-receiver`, 15-day retention) + Grafana (provisioned datasource +
        Ghost.Proxy dashboard). Build + tests (107) + format green; **not yet Docker-smoke-tested**
        (no Docker credentials in this environment).
- [x] **EF Core migrations (replaces `EnsureCreated`):** schema evolution now uses migrations —
      `InitialCreate` (baselines HostRules / ManagedCertificates / AppSettings / DnsSettings) +
      `AddCertificateEventHistory` (new `CertificateEvents` table); the Host applies pending
      migrations at startup (`MigrateAsync`). Adds `Microsoft.EntityFrameworkCore.Design` +
      design-time `GhostProxyDbContextFactory` to Core for `dotnet ef` tooling. Verified:
      `dotnet ef migrations script` emits the full schema + history inserts. Tests still use
      `EnsureCreated` on SQLite. Build + tests (114) + format green.
- [x] **Certificate request/issuance history:** `CertificateEvent`/`CertificateEventType` in Core
      (`CertificateEvents` table; no FK on `CertificateId`, hostname denormalised — history
      survives certificate deletion); best-effort writes via `CertificateHistoryService` from
      `CertificateService` (requested / retry-forced / deleted) and `CertificateWorker`
      (processing / issued / failed); new `/certificate-history` UI page + expandable History rows
      on `/certificates`; API `GET /_ghost/certificate-history` +
      `GET /_ghost/certificates/{id}/history`. 7 new tests (114 total). Build + tests + format green.
- [x] **DNS-01 propagation retries:** verify the expected TXT record through public DNS before ACME
      validation; retry DNS/TXT-related invalid authorizations with fresh orders and exponential
      backoff while retaining all challenge values, then clean them up after completion/failure.
      Expanded certificate history emphasizes the full failure diagnostic.
- [x] **DNS record editor:** `/dns-records` lists and manages common records for the configured
      Technitium or Cloudflare zone. Add/edit/delete A, AAAA, CNAME, TXT and MX records; unsupported
      types are read-only, Cloudflare mutations use individual IDs, and Technitium requires an
      explicit configured zone. Provider HTTP-contract tests cover pagination, CRUD and errors.

## Next

- **Smoke-test the new compose stack end-to-end** (pending — the agent's shell has no Docker
  credentials; `docker compose config -q` passes, runtime not yet verified): `up`, MySQL schema
  creation **via the new EF Core migrations** (`__EFMigrationsHistory` + all five tables),
  Settings → DNS save → encrypted at rest → decrypt round-trip, key ring persistence across
  container recreate, then `down`/`up` and re-check.
- **Smoke-test the observability stack** (`services/observability` fragment, pending — the
  agent's shell has no Docker credentials): merge it with the main stack, confirm the Host's OTLP
  metrics reach the Collector → Prometheus (check `http://localhost:9090` targets + a few metric
  names) and render in the Grafana dashboard (`http://localhost:3000`). Adjust any dashboard
  PromQL whose metric name/unit suffix differs from the collector's OTel→Prometheus conversion.
  (Fixed 2026-12-21: the fragment's bind-mount sources resolve against the **project directory**,
  not the fragment dir — all four now carry the `services/observability/` prefix; sanity-check
  with `docker compose config`.)
- Verify the full ACME flow against Let's Encrypt **staging** — partially done 2026-12-19:
  Technitium TXT add/delete verified against a **live server** (HTTP 200 during issuance
  attempts) and the ACME order/authorization flow runs; issuance currently fails with
  `No TXT record found` because the test zone is not **publicly delegated** (LE validates
  from the internet). The blocker is public DNS: point DNS-01 at a **Cloudflare-hosted zone**
  (configure the Cloudflare provider in Settings → DNS) and re-verify end-to-end, or delegate
  the Technitium zone publicly — README → Certificate issuance. Re-verify also after the move
  to database-backed DNS settings (the live check predates it).
- Run the Functions project against a real (or emulator) Service Bus queue and a shared
  MySQL DB + cert directory + Data Protection key ring with the Host; confirm work-item
  round-trip.
- Verify HTTPS termination end-to-end (issue a cert for a local hostname, confirm Kestrel
  serves it via SNI).

## Later / ideas

- Container healthcheck: add a `/healthz` endpoint to the Host and wire it into
  `compose.yaml` (the runtime image has no curl/wget, so a healthcheck needs an endpoint).
- MySQL integration-test pass: unit tests currently run on an embedded SQLite stand-in; add a
  Testcontainers-backed (or similar) MySQL suite for provider/persistence behaviour that
  differs between providers.
- Certificate history retention: `CertificateEvents` is append-only with no pruning — consider
  capping rows (e.g. newest N per certificate, or delete events older than X days) as it grows.
- Revisit containerizing the Functions executor if/when the upstream `dotnet-isolated`
  image ships an arm64 manifest (or provide an amd64-only compose profile for x86 hosts).
- Additional DNS providers beyond Technitium/Cloudflare (e.g. Route53, GoDaddy).
- Timer-triggered reconciliation in the Functions executor (today, AzureFunction mode
  relies on the Host publishing `reconcile`/`issue` work items).
- Auto-provision `ManagedCertificate` rows from `HostRule` entries (certificates are
  currently requested explicitly and independent of host rules).
- Multi-node / HA (only if a real need arises).
- Polish: input validation, authn/z on the management UI, audit logging.
- Harden the bundled Seq fragment for anything beyond localhost (API key / authentication,
  TLS), or drop it in favour of `SEQ_SERVER_URL` against a managed instance.
- Observability follow-ups (candidates): OpenTelemetry **traces** exporter (metrics are done —
  see Now), request correlation IDs flowing through YARP, and the `/healthz` endpoint listed
  above.
- More DB-backed settings (e.g. per-rule advanced options: timeouts, headers, load
  balancing) as the domain grows.

## Done

- [x] Scaffold agent-agnostic instructions (`AGENTS.md` + `docs/agent/`).
- [x] Decide scope: YARP-based reverse-proxy **management plane** (see `context.md`).
- [x] Decide structure: modular (Core/Certificates/Dns/Host), SQLite/EF Core, Blazor Server.
- [x] Scaffold 7 projects, wire references + packages, build green.