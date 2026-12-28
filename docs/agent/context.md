# Context

What Ghost.Proxy is, why it exists, and the boundaries around it.

## What is Ghost.Proxy?

Ghost.Proxy is a self-hosted **reverse-proxy management plane** built on top of
[YARP](https://microsoft.github.io/YARP/) (Yet Another Reverse Proxy). YARP is the
data-plane proxy engine that actually moves traffic; Ghost.Proxy wraps it with a
**management UI** (in the spirit of nginxproxymanager / IIS) and adds **dynamic,
runtime configuration** of the proxy — plus automated TLS via Let's Encrypt and
DNS-provider integration for DNS-01 challenges.

In short: **YARP does the proxying; Ghost.Proxy is the control plane you operate it
with.**

## Goals

- Wrap **YARP** as the proxy engine, with **dynamic configuration** — add/update/remove
  host rules at runtime without restarting the proxy.
- Provide a **management UI** (nginxproxymanager / IIS-like) to operate the proxy.
- Manage **host rules** (which hostname routes to which backend(s)).
- Automated **certificate management** via Let's Encrypt (ACME), including
  **staging** support.
- **DNS zone management** for DNS-01 challenge automation — start with **Technitium**,
  designed to be pluggable for more providers later.
- An **async certificate-management service** that issues/renews certificates.

## Non-goals

- Not a forward, MITM, or caching proxy — it is a **reverse** proxy / gateway.
- Not a raw **TCP** proxy. YARP is HTTP-focused, so HTTP/1.1, HTTP/2, HTTP/3, and
  WebSocket are in scope; raw TCP is out for now (revisit only if a real need arises).
- Not reinventing the proxy: YARP does the traffic work; Ghost.Proxy is the
  control/management layer and must stay out of the per-request hot path.

## Constraints

- Target framework: **.NET 10** (installed SDK `10.0.403`).
- Solution format: `.slnx` (XML solution).
- Cross-platform (developed on macOS; no OS-specific assumptions).
- **Performance:** host rules are loaded into memory and YARP handles traffic, so the
  management layer must not add per-request overhead.
- **Configuration is BYO:** appsettings, environment variables, or Docker. The
  management layer must not force a specific source for app-level settings.
- Deployment target assumed single-node first; multi-node / HA is _TBD_.

## Resolved decisions

- Proxy type: **reverse proxy**, engine = **YARP**.
- Protocols: HTTP/1.1, HTTP/2, HTTP/3, WebSocket (raw TCP out of scope for now).
- Deliverable: YARP wrapper + management UI + dynamic config + cert/DNS automation.
- Certificates: Let's Encrypt via ACME, with **staging** support; DNS-01 via a pluggable
  `IDnsProvider` — **Technitium** and **Cloudflare** implemented; the provider is selected
  and configured in the management UI (database-backed `DnsSettings`, credentials encrypted
  at rest with ASP.NET Core Data Protection).
- App config: BYO (appsettings / env / docker).

## Open questions

- [x] Project structure — **resolved:** modular `Core` / `Certificates` / `Dns` / `Host`
      (+ `Functions` executor).
- [x] Storage backend — **resolved:** everything relational lives in the same **MySQL** /
      EF Core database (host rules + `ManagedCertificates` + the single-row `AppSettings`
      runtime-settings overrides + the single-row `DnsSettings` provider config), so other
      apps in the compose stack can share the database. Issued certificates are stored as
      PFX files on disk (`Certificates:Storage:CertificateDirectory`). DNS-provider
      credentials are stored in the database **encrypted at rest** (ASP.NET Core Data
      Protection key ring — `Secrets:KeyRing:*`, FileSystem default or Azure Blob, optional
      Key Vault wrapping); other secrets (Service Bus connection string, PFX password) and
      startup-only settings stay configuration-driven (appsettings / env). Safe
      runtime-tunable values (renewal threshold, reconcile interval, ACME
      server/directory/contact) are DB-backed and hot-applied via the settings UI, as are
      DNS-provider changes (resolved at use time).
- [x] UI framework — **resolved:** Blazor Server (implemented).
- [x] ACME client library choice — **resolved:** **Certes 4.1.0** (Let's Encrypt + staging,
      HTTP-01 and DNS-01).
- [ ] Multi-node / HA requirements (if any).
- [x] First vertical slice — **resolved:** dynamic DB-backed host rules → YARP, plus the
      Blazor management UI.
