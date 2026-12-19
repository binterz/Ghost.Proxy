# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

> **Pre-1.0:** the project has no tagged releases yet. The versions below are retroactive
> labels for development milestones (dates are the commits they capture); the first tagged
> release will formalise them. Every change since must add an entry under **Unreleased**
> (see `AGENTS.md` → Development workflow).

**Current state (2026-12-19):** solution builds green, 75 unit tests pass, `dotnet format`
clean. The management UI offers full CRUD for host rules, certificates and database-backed
settings (hot-applied). A Docker Compose stack runs the Host in a single container with a
persistent `/data` volume (verified end-to-end). The Technitium provider and the full ACME
flow are built from documented APIs but not yet exercised against live servers; the management
UI has no authentication yet; schema bootstraps with `EnsureCreated` (no EF migrations yet).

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