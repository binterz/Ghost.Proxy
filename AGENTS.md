# AGENTS.md

Guidance for AI coding agents working in this repository.

This file is the **single source of truth** for agents and follows the
[agents.md](https://agents.md) convention. It is intentionally **tool-agnostic**:
anything that reads `AGENTS.md` (OpenAI Codex, opencode, Cursor, Zed, Google Jules,
Amp, Devin, etc.) gets the same instructions. Do not create vendor-specific
instruction files (e.g. `CLAUDE.md`, `.cursorrules`) unless explicitly requested —
add or update this file instead.

> **Status:** the solution is implemented through the certificates subsystem (8 projects
> under `src/` and `tests/`): dynamic DB-backed host rules → YARP (**MySQL** persistence,
> one shareable database across the compose stack; schema managed with **EF Core migrations**
> applied at startup), the Blazor Server management UI with
> **full CRUD** (host rules, certificates, DNS records at `/dns-records`, **certificate
> request/issuance history** at `/certificate-history` + per-certificate rows, and two
> database-backed settings stores with
> hot-apply overrides — certificate settings and **DNS-provider settings with credentials
> encrypted at rest** via an ASP.NET Core Data Protection key ring, `Secrets:KeyRing:*`),
> ACME certificate issuance/renewal (HTTP-01 + DNS-01, HostedService and Azure Function
> execution modes, Kestrel SNI TLS termination), **Serilog structured logging**
> (console + optional Seq sink via `services/seq/`), and **OpenTelemetry metrics** exported
> over OTLP to an optional Collector → Prometheus → Grafana stack (`services/observability/`,
> not yet Docker-smoke-tested). `dotnet build` and `dotnet format` pass; focused DNS provider
> HTTP-contract tests pass (35 tests). The full suite defines 138 tests but currently fails during
> Windows test teardown when temporary SQLite files remain locked. The Technitium provider and ACME flow were verified
> against a live Technitium server and Let's Encrypt staging **before** the move to
> database-backed DNS settings; the Cloudflare provider is implemented and unit-tested.
> Full DNS-01 issuance additionally requires public DNS for the challenge zone, and the
> MySQL + key ring + migrations + observability compose stack needs one end-to-end smoke test
> (the agent shell has no Docker credentials — run it from a terminal with `MYSQL_PASSWORD` /
> `MYSQL_ROOT_PASSWORD` set) — see `docs/agent/tasks.md`. Keep this file current;
> stale guidance is worse than none.

## Project overview

**Ghost.Proxy** is a .NET 10 solution: a **management plane for a YARP-based reverse
proxy**. YARP is the data-plane proxy engine; Ghost.Proxy wraps it with a management UI
(Blazor Server), dynamic runtime configuration of host rules, and automated TLS via
Let's Encrypt + DNS-01 challenges. Full scope and rationale live in
[`docs/agent/context.md`](docs/agent/context.md) — read that first to understand *what*
is being built and *why* before making changes.

## Repository layout

```
Ghost.Proxy/
├── AGENTS.md               # This file — agent instructions (source of truth)
├── README.md               # Project overview + setup (for humans and agents)
├── CHANGELOG.md            # Notable changes per milestone/release (keep current)
├── compose.yaml            # Docker Compose stack (Host + ghost-data volume)
├── .env.example            # Docker environment variable template (copy to .env)
├── .dockerignore           # Build-context exclusions (secrets, DBs, certs, tests)
├── services/               # Optional sidecar compose fragments (merged with -f)
│   ├── seq/                #   Seq log server (opt-in structured-log sink)
│   └── observability/      #   OTel Collector + Prometheus + Grafana metrics stack
├── Ghost.Proxy.slnx        # .NET solution file (new XML solution format)
├── docs/
│   └── agent/              # Supporting context for agents (see below)
│       ├── context.md      # What/why: goals, scope, non-goals
│       ├── architecture.md # How it's structured
│       ├── conventions.md  # Coding style and patterns
│       └── tasks.md        # Backlog / working agreements
├── src/
│   ├── Ghost.Proxy/                 # Host: YARP data plane + Blazor Server UI + DI wiring + Dockerfile
│   ├── Ghost.Proxy.Core/            # Domain, abstractions, EF Core, dynamic YARP config
│   ├── Ghost.Proxy.Certificates/    # ACME cert lifecycle (Let's Encrypt + staging), DNS-01
│   ├── Ghost.Proxy.Dns/             # DNS providers (Technitium, Cloudflare)
│   └── Ghost.Proxy.Functions/       # Azure Functions: Service Bus cert-work executor
└── tests/
    ├── Ghost.Proxy.Core.Tests/
    ├── Ghost.Proxy.Certificates.Tests/
    └── Ghost.Proxy.Dns.Tests/
```

Each project may get its own nested `AGENTS.md` if it needs project-specific rules;
agents should read the **nearest** `AGENTS.md` in the directory tree.

## Agent context files

Deeper context lives in [`docs/agent/`](docs/agent/). Consult the relevant file
before starting work:

| File | Use it for |
|------|------------|
| `docs/agent/context.md` | Understanding goals, scope, and constraints |
| `docs/agent/architecture.md` | How components fit together |
| `docs/agent/conventions.md` | Naming, style, and structural conventions |
| `docs/agent/tasks.md` | Current backlog and agreed next steps |

## Setup & build

Requires the **.NET 10 SDK** (`dotnet --version` to confirm). Commands assume you
are at the repository root.

```bash
dotnet restore                 # restore dependencies
dotnet build                   # build the solution
dotnet test                    # run all tests
dotnet format --verify-no-changes   # check formatting (CI-friendly)
dotnet format                  # apply formatting fixes
```

> These operate on `Ghost.Proxy.slnx`. Projects live under `src/` and `tests/`; you can
> also target them directly, e.g.
> `dotnet build src/Ghost.Proxy.Core/Ghost.Proxy.Core.csproj`.
>
> **Note:** in sandboxed environments the .NET template engine cache (`~/.templateengine`)
> may be unwritable. If `dotnet new` fails with a permissions error, set
> `DOTNET_CLI_HOME` to a writable directory first.

## Development workflow

1. **Read before writing.** Skim `docs/agent/context.md` and any nested `AGENTS.md`.
2. **Make focused changes.** Prefer small, reviewable diffs over sweeping rewrites.
3. **Match existing conventions.** Follow `docs/agent/conventions.md` and the style of
   surrounding code.
4. **Verify.** Run `dotnet build` and `dotnet test` (and `dotnet format`) before
   considering a change done. Never assume a command works — run it.
5. **Update docs.** If you change structure, conventions, or add a project, update the
   relevant `docs/agent/` file and this `AGENTS.md` in the same change.
6. **Keep `README.md` current.** The root `README.md` is the public-facing overview and
   setup guide — it **must be updated in the same change** whenever user-visible behaviour
   or setup changes: features, management UI pages, configuration keys/defaults, execution
   modes, API endpoints, runtime behaviour (e.g. hot-applied settings), or status/
   limitations. Stale setup instructions are worse than none. Changes to configuration
   keys, ports, or volumes must also be reflected in `compose.yaml` / `.env.example`.
7. **Keep `CHANGELOG.md` current.** Every user-visible change — features, fixes,
   behavioural changes, config key changes, removals — gets an entry under
   `## [Unreleased]` in the same change, using Keep a Changelog categories
   (`Added` / `Changed` / `Fixed` / `Removed` / …), phrased for operators rather than
   implementers. When a release is cut, date and version the Unreleased section (the
   project is pre-1.0; see the header note in `CHANGELOG.md`). Purely internal refactors
   that change no behaviour need no entry.

## Code style

Summary here; full detail in [`docs/agent/conventions.md`](docs/agent/conventions.md).

- C# with nullable reference types enabled; `ImplicitUsings` as configured per project.
- Follow .NET naming: `PascalCase` for types/members, `_camelCase` for private fields,
  `camelCase` for locals/parameters.
- Prefer `async/await` end-to-end for I/O-bound work; avoid `.Result`/`.Wait()`.
- Keep dependencies explicit via constructor injection; avoid service-locator patterns.

## Testing

- Test projects live under `tests/` (one per production project). Use xUnit.
- Name tests descriptively (`Method_Scenario_ExpectedResult`).
- Run the full suite with `dotnet test` before finishing any change.

## Security & hygiene

- **Never commit secrets** (keys, tokens, connection strings). Use user-secrets,
  environment variables, or a committed-but-ignored configuration scheme.
- Do not add dependencies casually; justify new NuGet packages in the PR/commit.
- Respect `.gitignore` — do not force-add ignored files (e.g. `bin/`, `obj/`,
  `.idea/`, `opencode.json`).

## Working agreements for agents

- When intent is ambiguous, ask a focused question rather than guessing at scope.
- Leave the repo in a building, passing state.
- Prefer editing existing files over creating new ones.
- Do not introduce comments explaining *what* code does unless asked; keep code
  self-explanatory and reserve comments for *why*.
- **Docker hygiene:** operate only on the `ghost-proxy` compose project, and never run
  destructive commands (`down -v`, volume/network/container pruning) without explicit
  confirmation — a Docker host may run unrelated stacks that must not be touched.
  Keep Ghost.Proxy service/container names `ghost-proxy`-prefixed so they never collide
  with or get confused with them.
