# ADR 002: Backend stack (ASP.NET Core API + PostgreSQL)

| | |
|---|---|
| **Status** | Proposed. Implemented in Phase 0 and merged to main (PR #1, 2026-12-13); the project owner sets `Accepted` (see [docs/decisions/README.md](README.md)). |
| **Date** | 2026-12-13 |
| **Deciders** | Project owner (Sam). Draft and implementation by Claude Code. |
| **Roadmap item** | Phase 0: "Docker Compose: PostgreSQL + empty ASP.NET API + health endpoint" and "CI (GitHub Actions): API build + tests" |
| **Supersedes / superseded by** | none |

## Context

Before this ADR, the roadmap (section 2) locked "ASP.NET Core (.NET 8+) REST API" (now updated to point here) and "PostgreSQL, accessed only through the backend API". The root `CLAUDE.md` requires that only the API touches PostgreSQL, that config and secrets come from the environment, and that `shared/Contracts` (netstandard2.1) is used by both the API and Unity. Phase 0 needs a running API with a health endpoint, a migrated database and CI. This ADR pins the details that the roadmap leaves open, so later phases build on one consistent base.

## Requirements

| # | Requirement | Weight |
|---|---|---|
| R1 | Supported .NET release for the whole development period (to the alpha and beyond) | Gate |
| R2 | References `shared/Contracts` directly (ProjectReference), with the same JSON as Unity's `JsonUtility` | Gate |
| R3 | Schema changes are versioned, reviewable and applied the same way on every machine | Gate |
| R4 | Health endpoint that reports database reachability, plus a liveness probe that does not | 4 |
| R5 | Integration tests against a real PostgreSQL, also in CI | 4 |
| R6 | Little ceremony; easy for Claude Code to extend consistently | 3 |

## Options

Each open question had a small set of realistic options. Facts link to Sources (checked 2026-12-13); the rest is marked **Judgement:**.

### Q1: Runtime
- **1A .NET 10 (LTS).** Released 2025-11-11, supported until 2028-11-14 ([.NET support policy](https://dotnet.microsoft.com/platform/support/policy/dotnet-core)).
- **1B .NET 11 (STS).** Released 2026-11-10, also supported until 2028-11-14 (same source). Newer, but its support does not last any longer than .NET 10's, and the PC has only the .NET 10 SDK (10.0.402).
- **1C .NET 8 (LTS).** The roadmap's original floor ("8+"), but its support ended on 2026-11-10 (same source), so it fails the R1 gate.

### Q2: HTTP style
- **2A Minimal APIs** on one route group. **Judgement:** least ceremony for a small JSON API; one file per area maps its routes.
- **2B MVC controllers.** **Judgement:** more structure and attribute routing, but more boilerplate, and the JSON `IncludeFields` setting has to be configured separately (see `shared/Contracts/README.md`).

### Q3: Schema management
- **3A EF Core migrations** (code-first, generated C# + reviewable SQL via `dotnet ef migrations script`) ([Applying migrations](https://learn.microsoft.com/ef/core/managing-schemas/migrations/applying)).
- **3B Hand-written SQL files with DbUp (or similar) + Dapper.** **Judgement:** full control of SQL, but every table change is written twice (SQL and C# mapping) and nothing checks that they match.

### Q4: Where migrations live
- **4A In the API project** (`backend/Api/Migrations`, the EF Core default).
- **4B A separate `backend/Migrations` project** (as originally sketched in roadmap section 4). Needs its own design-time setup and a second assembly reference.

### Q5: How migrations are applied
- **5A At API startup** (`MigrateAsync`). EF Core 9+ takes a database-wide lock while migrating, so concurrent instances do not corrupt the schema; Microsoft still prefers a separate step when review, least privilege or high availability matter (same source).
- **5B A migration bundle or SQL script** run as a one-shot deployment step (same source). Needs a deploy pipeline that does not exist yet in Phase 0.

## Comparison

Scores are **Judgement:** (0 = fails, 1 = weak, 2 = good, 3 = best), except the R1 support dates, which are facts. Gates must not be 0. A dash means the requirement does not separate the options.

| Option | R1 Gate | R2 Gate | R3 Gate | R4 (4) | R5 (4) | R6 (3) | Notes |
|---|---|---|---|---|---|---|---|
| 1A .NET 10 | 3 | 3 | - | - | - | 3 | LTS to 2028-11-14 |
| 1B .NET 11 | 2 | 3 | - | - | - | 2 | STS, same end date, SDK not installed |
| 1C .NET 8 | 0 | 3 | - | - | - | 3 | out of support since 2026-11-10 |
| 2A Minimal APIs | - | 3 | - | 3 | 3 | 3 | |
| 2B Controllers | - | 3 | - | 3 | 3 | 2 | more boilerplate |
| 3A EF Core migrations | - | 3 | 3 | - | 3 | 3 | CI can check `has-pending-model-changes` |
| 3B SQL + DbUp | - | 3 | 2 | - | 3 | 1 | mapping drift is not detected |
| 4A Migrations in API | - | - | 3 | - | 3 | 3 | |
| 4B Separate project | - | - | 3 | - | 3 | 1 | extra project for one `DbContext` |
| 5A Migrate on startup | - | - | 2 | - | 3 | 3 | fine for one instance |
| 5B Bundle / script step | - | - | 3 | - | 2 | 1 | needs a deploy pipeline (Phase 9) |

Result: 1A, 2A, 3A, 4A, and 5A for dev (behind a flag that defaults to off), with 5B as the planned production path.

## Decision

1. **Runtime: .NET 10 (LTS), `net10.0`.** .NET 10 is a Long Term Support release (three years of support, until November 2028) ([.NET support policy](https://dotnet.microsoft.com/platform/support/policy/dotnet-core)). .NET 11 (STS) is not used. The SDK on the PC is 10.0.402; CI uses `setup-dotnet` with `10.0.x`.
2. **ASP.NET Core minimal APIs**, not controllers. Every route is mapped on one route group with the prefix `ApiRoutes.Prefix` (`/api`) from `shared/Contracts`. The reverse proxy forwards `/api` and `/api/*` to the API **unchanged**, so the API owns the full path and the same URLs work with and without the proxy.
3. **JSON:** `System.Text.Json` with `IncludeFields = true` (set in `Program.cs` through `ConfigureHttpJsonOptions`). The contracts are `[Serializable]` classes with public camelCase fields, which is what Unity's `JsonUtility` needs. Without `IncludeFields`, every DTO would serialize as `{}`. A test asserts the exact field names on the wire.
4. **Data access: EF Core 10 + Npgsql** (`Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.x) with **snake_case** names from `EFCore.NamingConventions` (`UseSnakeCaseNamingConvention()`), so the tables and columns match roadmap section 9 (`content_versions.published_at`, ...). The migrations history table is `__ef_migrations_history`. Package versions are pinned centrally in `backend/Directory.Packages.props`. The versions were checked with `dotnet package search` on 2026-12-13.
5. **Migrations live in `backend/Api/Migrations`** (the EF Core default folder of the API project), not in a separate `backend/Migrations` project. **Judgement:** a separate project adds a second startup/design-time setup for no benefit while there is one API and one `DbContext`. `dotnet-ef` is a local tool (`.config/dotnet-tools.json`, `dotnet tool restore`). A design-time factory (`Data/DesignTimeDbContextFactory.cs`) means that generating a migration needs no database and no running app. CI runs `dotnet ef migrations has-pending-model-changes`, so a model change without a migration fails the build.
6. **Applying migrations:** the API applies pending migrations at startup when `Database:MigrateOnStartup` is `true`. The default is `false` (`appsettings.json`). The dev compose stack sets it to `true` (`API_MIGRATE_ON_STARTUP`). Startup retries a bounded number of times (`Database:MigrateMaxAttempts`, `Database:MigrateRetryDelaySeconds`) and then exits, so the container restart policy takes over. The API logs whether it skips migrations, finds none pending, or applies them (and which ones). A missing connection string is a configuration error and fails at once, without retries. EF Core 9+ holds a database-wide lock while migrating ([Applying migrations](https://learn.microsoft.com/ef/core/managing-schemas/migrations/applying)), so two instances starting together do not corrupt the schema. For production (Phase 9) this can be switched to an explicit `dotnet ef migrations bundle` / SQL script step without code changes (leave `MigrateOnStartup` false).
7. **Configuration only from appsettings + environment.** The connection string is `ConnectionStrings__Default`. Compose builds it from `POSTGRES_*` in `infra/.env`. No connection string or secret is committed. The connection string is read when it is needed, not at registration. What a missing or wrong value does depends on `Database:MigrateOnStartup`:
   - `false` (the app default): the API starts, and `GET /api/health` reports `database = false` with 503.
   - `true` (the dev compose default): startup fails. A missing connection string fails immediately; an unreachable database fails after `MigrateMaxAttempts` retries. The process exits non-zero and the container restart policy (`restart: unless-stopped`) starts it again.
8. **Health design:**
   - `GET /api/health` (`ApiRoutes.Health`) is the readiness check. It opens a fresh, **unpooled** connection with the API's connection string and runs `SELECT 1`, with a timeout (`Database:HealthCheckTimeoutSeconds`, default 3 s). Unpooled on purpose: an idle pooled connection can be a socket that PostgreSQL already closed, so opening one proves nothing. It returns the `HealthResponse` contract: **200** with `status = "ok"` and `database = true` when PostgreSQL is reachable, otherwise **503** with `status = "degraded"` and `database = false`. It is anonymous and returns no connection details. Since 2026-12-24 all callers share one probe, at most one a second (`DatabaseProbe`), so nobody can use up the database's connections through it.
   - `GET /api/health/live` (`ApiRoutes.HealthLive`) is the liveness check. It returns `200 ok` and never touches the database. The Docker healthcheck uses it, so a database outage makes `/api/health` report 503 but does not cause the API container to be restarted in a loop.
9. **Container:** `backend/Api/Dockerfile` is a multi-stage build (`dotnet/sdk:10.0` → `dotnet/aspnet:10.0`) that runs as the image's non-root `app` user on port 8080. The build context is the repo root (the API needs `shared/Contracts`), and the root `.dockerignore` keeps `client/`, build output, `.git` and secrets out of the context. In compose, `postgres` (`postgres:18`) and `api` publish no ports. Only `proxy` (`caddy:2`) publishes HTTP on `PROXY_HTTP_PORT` (default 8000, because 8080 is used by Unity MCP on the dev PC). The API runs with `ASPNETCORE_ENVIRONMENT=Production` in compose (`API_ENVIRONMENT`), because in `Development` ASP.NET Core enables the developer exception page, which shows stack traces ([Handle errors in ASP.NET Core](https://learn.microsoft.com/aspnet/core/fundamentals/error-handling)), and the proxy port is reachable from the network. `Development` is used only by local `dotnet run` (`launchSettings.json`).
10. **Tests:** xUnit v3 + `WebApplicationFactory<Program>` + Testcontainers (`postgres:18`, the same major version as compose). Each test gets its own freshly created database. Tests that do not need a database (unreachable DB, missing connection string, liveness, startup failures) run without Docker. One Docker test stops its own PostgreSQL container while the API runs and expects 503. The Docker-backed tests carry `[Trait("Category", "Docker")]`, so `dotnet test --filter "Category!=Docker"` works on a machine without Docker. The `xunit.v3.mtp-off` package keeps the classic VSTest runner, so plain `dotnet test backend/Backend.sln` works from any folder without a repo-root `global.json`.

## Consequences

- Positive: one project to extend. Contracts are reused directly. Schema changes are reviewable C# plus generated SQL (`dotnet ef migrations script`). Health tells you clearly whether the API or the DB is the problem.
- Negative: migrate-on-startup is convenient for dev but racy if several API replicas start at once. Revisit before running more than one API instance (Phase 9).
- The roadmap's layout sketch (section 4) originally showed `backend/Migrations/`; it was updated to `backend/Api/Migrations/` with this ADR. `backend/CLAUDE.md` has the migration commands.
- `/api/health` is public. If it ever reports more than reachability (versions of dependencies, timings), split a detailed internal endpoint off.

## Validation

- `dotnet build backend/Backend.sln` with warnings as errors, and `dotnet test backend/Backend.sln` (integration tests against PostgreSQL 18 in Testcontainers).
- CI (`.github/workflows/backend.yml`): build, pending-model-changes check, tests. A second job runs `docker compose config`, builds the API image, starts the stack with `--wait`, and checks `GET /api/health` through the proxy plus the `content_versions` table.

**Results (2026-12-13):** PR #1: both CI jobs passed (API build + tests; Docker Compose stack). On the VM (Ubuntu 26.04.1) the compose stack ran, `GET /api/health` returned 200 through the proxy, and `InitialCreate` was applied on startup.

## Sources

All links were opened and checked on 2026-12-13.

- .NET support policy (LTS/STS dates): https://dotnet.microsoft.com/platform/support/policy/dotnet-core
- Npgsql EF Core provider: https://www.npgsql.org/efcore/
- EFCore.NamingConventions: https://github.com/efcore/EFCore.NamingConventions
- EF Core migrations, applying at runtime vs. bundles/scripts: https://learn.microsoft.com/ef/core/managing-schemas/migrations/applying
- Integration tests with `WebApplicationFactory`: https://learn.microsoft.com/aspnet/core/test/integration-tests
- Testcontainers for .NET, PostgreSQL module: https://dotnet.testcontainers.org/modules/postgres/
- PostgreSQL 18+ image `PGDATA` / volume location: https://hub.docker.com/_/postgres
- Developer exception page enabled by default in `Development`: https://learn.microsoft.com/aspnet/core/fundamentals/error-handling

Package versions were checked with `dotnet package search` on 2026-12-13.
