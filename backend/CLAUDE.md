# backend/CLAUDE.md — ASP.NET Core API (VM)

The API is the **only** component that talks to PostgreSQL.

Implemented now (Phase 0): `GET /api/health` (readiness: probes PostgreSQL, returns `HealthResponse` with 200 or 503) and `GET /api/health/live` (liveness: plain `ok`, used by the Docker healthcheck). No auth exists yet.

Planned (Phase 5 and later), it will serve:
- **Clients** (JWT): login, characters, stash, server list, content versions.
- **Game servers** (service token): load/save character, commit inventory changes, report kills, checkpoints, heartbeat.
- **Dev tools** (admin JWT): publish weapon/item/loot/zombie definitions as new content versions.

## Stack
- .NET 10 (`net10.0`), ASP.NET Core minimal APIs on the `/api` route group (`ApiRoutes.Prefix`), see `docs/decisions/002-backend-stack.md`. Route paths come from `shared/Contracts/Api/ApiRoutes.cs`.
- EF Core with Npgsql (snake_case names), migrations in `backend/Api/Migrations`. Never change the schema by hand in the database.
- Contracts come from `shared/Contracts`. Don't duplicate DTOs here.

## Rules
- **Item ownership changes are transactional.** Each move: check the current owner, update `item_instances`, insert `item_audit`, all in one transaction. Reject if the owner doesn't match (anti-dupe).
- Game-server endpoints require the service token and are not reachable from the public internet except via the proxy's internal routes.
- Hash passwords with Argon2id or bcrypt. JWTs are short-lived, with refresh tokens.
- Validate every request. Never trust IDs or counts from clients.
- Content definitions are versioned and immutable once published. A change means a new version.
- Config and secrets come from environment variables (`infra/.env`), never from committed files.

## Running
- Dev stack: `cd infra && cp -n .env.example .env && docker compose up -d --build`. Only the proxy publishes a port, so the API is at `http://localhost:${PROXY_HTTP_PORT:-8000}/api/health` (starting only `postgres api` leaves the API unreachable from the host). Stop with `docker compose down`, never `down -v` without an explicit OK (it deletes the database volume).
- `dotnet test backend/Backend.sln` before every push. The integration tests use a throwaway PostgreSQL in Testcontainers, so Docker must be running. On a machine without Docker run `dotnet test backend/Backend.sln --filter "Category!=Docker"` and say in the PR that the Docker tests were not run locally (CI runs them).
- Add a migration (from the repo root): `dotnet tool restore`, then `dotnet ef migrations add <Name> --project backend/Api --output-dir Migrations`. Review the SQL with `dotnet ef migrations script --project backend/Api --idempotent`, and check nothing is missing with `dotnet ef migrations has-pending-model-changes --project backend/Api`. When you bump EF Core (`Microsoft.EntityFrameworkCore.*` in `backend/Directory.Packages.props`), set `dotnet-ef` in `.config/dotnet-tools.json` to the same version.
- Apply a new migration by rebuilding the API container: `cd infra && docker compose up -d --build api`. It migrates on startup (`API_MIGRATE_ON_STARTUP=true`), and `docker compose logs api` shows which migrations ran. Don't use `dotnet ef database update`: the compose PostgreSQL publishes no port.
- `dotnet run --project backend/Api` serves `http://localhost:5080` (Development) without a database, so `/api/health` returns 503. Use it only for work that needs no database; use the compose stack or the tests for anything that does.

## Before finishing a task
- Tests pass, migration included if the schema changed, and the PR notes any Unity-side follow-up under "Other side".
- A new setting has a default in `backend/Api/appsettings.json` (if it is not secret), a line in `infra/.env.example`, and a mapping in `infra/docker-compose.yml` under `api.environment` (`Section__Key: ${ENV_NAME}`). Compose does not pass `.env` to the container by itself.
