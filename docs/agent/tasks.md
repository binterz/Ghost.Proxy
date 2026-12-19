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

## Next

- Verify the full ACME flow against Let's Encrypt **staging** — partially done 2026-12-19:
  Technitium TXT add/delete verified against a **live server** (HTTP 200 during issuance
  attempts) and the ACME order/authorization flow runs; issuance currently fails with
  `No TXT record found` because the test zone is not **publicly delegated** (LE validates
  from the internet). Blocked on public DNS — documented in README → Certificate issuance;
  re-verify once the zone is publicly resolvable.
- Run the Functions project against a real (or emulator) Service Bus queue and a shared
  SQLite DB + cert directory with the Host; confirm work-item round-trip.
- Verify HTTPS termination end-to-end (issue a cert for a local hostname, confirm Kestrel
  serves it via SNI).
- Replace `EnsureCreated` + table guard with proper **EF Core migrations** (schema evolution
  for `AppSettings` and anything after it).

## Later / ideas

- Container healthcheck: add a `/healthz` endpoint to the Host and wire it into
  `compose.yaml` (the runtime image has no curl/wget, so a healthcheck needs an endpoint).
- Persist ASP.NET **Data Protection keys** in Docker (currently ephemeral under
  `/app/.aspnet/DataProtection-Keys` — antiforgery tokens invalidate across recreations;
  surface a `/data`-backed key directory).
- Revisit containerizing the Functions executor if/when the upstream `dotnet-isolated`
  image ships an arm64 manifest (or provide an amd64-only compose profile for x86 hosts).
- Additional DNS providers beyond Technitium.
- Timer-triggered reconciliation in the Functions executor (today, AzureFunction mode
  relies on the Host publishing `reconcile`/`issue` work items).
- Auto-provision `ManagedCertificate` rows from `HostRule` entries (certificates are
  currently requested explicitly and independent of host rules).
- Multi-node / HA (only if a real need arises).
- Polish: input validation, authn/z on the management UI, audit logging.
- Harden the bundled Seq fragment for anything beyond localhost (API key / authentication,
  TLS), or drop it in favour of `SEQ_SERVER_URL` against a managed instance.
- Observability follow-ups (candidates, not started): OpenTelemetry exporter for
  metrics/traces against a self-hosted stack (e.g. Grafana/Prometheus), request correlation
  IDs flowing through YARP, and the `/healthz` endpoint listed above.
- More DB-backed settings (e.g. per-rule advanced options: timeouts, headers, load
  balancing) as the domain grows.

## Done

- [x] Scaffold agent-agnostic instructions (`AGENTS.md` + `docs/agent/`).
- [x] Decide scope: YARP-based reverse-proxy **management plane** (see `context.md`).
- [x] Decide structure: modular (Core/Certificates/Dns/Host), SQLite/EF Core, Blazor Server.
- [x] Scaffold 7 projects, wire references + packages, build green.