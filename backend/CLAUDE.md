# backend/CLAUDE.md — ASP.NET Core API (VM)

The API is the **only** component that talks to PostgreSQL. It serves:
- **Clients** (JWT): login, characters, stash, server list, content versions.
- **Game servers** (service token): load/save character, commit inventory changes, report kills, checkpoints, heartbeat.
- **Dev tools** (admin JWT): publish weapon/item/loot/zombie definitions as new content versions.

## Stack
- .NET 8+, ASP.NET Core minimal APIs or controllers (stay consistent with what exists).
- EF Core with Npgsql, migrations in `backend/Migrations`. Never change the schema by hand in the database.
- Contracts come from `shared/Contracts`. Don't duplicate DTOs here.

## Rules
- **Item ownership changes are transactional.** Each move: check the current owner, update `item_instances`, insert `item_audit`, all in one transaction. Reject if the owner doesn't match (anti-dupe).
- Game-server endpoints require the service token and are not reachable from the public internet except via the proxy's internal routes.
- Hash passwords with Argon2id or bcrypt. JWTs are short-lived, with refresh tokens.
- Validate every request. Never trust IDs or counts from clients.
- Content definitions are versioned and immutable once published. A change means a new version.
- Config and secrets come from environment variables (`infra/.env`), never from committed files.

## Running
- `cd infra && docker compose up -d postgres api` for the dev stack.
- `dotnet test backend/Api.Tests` before every push. Integration tests use a throwaway Postgres (Testcontainers or the compose DB with a test database).
- Add a migration: `dotnet ef migrations add <Name> -p backend/Api -o ../Migrations` (adjust to the real layout), then review the generated SQL.

## Before finishing a task
- Tests pass, migration included if the schema changed, `.env.example` updated for new settings, and the PR notes any Unity-side follow-up under "Other side".
