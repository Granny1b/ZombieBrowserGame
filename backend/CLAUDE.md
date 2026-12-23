# backend/CLAUDE.md — ASP.NET Core API (VM)

The API is the **only** component that talks to PostgreSQL.

Implemented now:
- **Health (Phase 0):** `GET /api/health` (readiness: probes PostgreSQL, returns `HealthResponse` with 200 or 503) and `GET /api/health/live` (liveness: plain `ok`, used by the Docker healthcheck).
- **Versioned weapon content (Phase 3, ADR 005 W15):** anonymous `GET /api/content/versions` (list, newest first), `/versions/latest` and `/versions/{id}/weapons` (full snapshots); `POST /api/admin/content/weapons` publishes the whole catalog as a new version. Code in `backend/Api/Content`, tables `content_versions` and `item_definitions` (one `jsonb` row per weapon, ammo type and the combat rules; insert only). The game reads them since ADR 040: a game server its pinned version, a client the one its ticket names.
  - Publish answers: 201 new version; 200 with the existing version when the latest one has exactly this content (checked before the base, so a retry is safe); 409 when `baseVersionId` is not the latest version; 400 with every problem. Errors carry `ContentErrorResponse`.
  - The content hash is opaque here: stored and compared, never computed. It leaves out names, asset ids and the catalog order, so two versions can have the same hash: never use it alone to decide that nothing changed. `WeaponContentValidator` repeats the client's ranges (`client/Assets/Game/Scripts/Weapons/*Definition.cs`, `Validate`), not the balance rules: change both together.
  - `jsonb` keeps values, not key order: compare snapshots by value.
- **Admin auth for content publishing:** a static token, `Auth:ContentAdminToken` (`CONTENT_ADMIN_TOKEN`), sent as `Authorization: Bearer`. Missing, shorter than 32 characters or starting with `change-me` = every admin endpoint answers 503. Map admin endpoints only on the `admin` group in `ContentEndpoints` (it has `AdminTokenFilter`), and read the body inside the handler instead of binding it (filters run after binding, so a bound body would be parsed before the token check). The public HTTPS site has no admin access: the proxy answers 404 for `/api/admin`, and `AdminTokenFilter` answers 404 to every request the proxy marked `X-Public-Site: true`, because the proxy cannot block every spelling of the path. Keep both, also for `/api/gameserver`.
- **Persistence (Phase 5, ADR 010, read it before changing any of this):** accounts and logins (`Accounts/`, `Auth/`), characters and join tickets (`Characters/`, `GameServers/JoinService`), the stash from the menu (`Stash/`), runs of game servers and the item journal (`GameServers/`). The game server and the client use it since ADR 011; `Scripts/Persistence/` of the client is compiled into `Api.Tests`, so a change of the journal is tested against both halves there.
  - Map routes only on the groups in `Program.cs`: `open` and `player` (JWT), the game-server group (service token), or the dashboard's groups in `Ops/OpsEndpoints.cs`. Read bodies in the handler with `JsonBody`. Errors are `ApiErrors` with a code from `ApiErrorCodes`.
  - `JournalService` is the only writer of items while a character is in the world; `StashService` the only other one, and only when nobody of the account is. Lock order: server row, run row, ticket, account row; never two runs at once.
  - The rules of the journal are in `JournalReplay` (no database, so test them there). A new journal field or reason goes to the API before the game server: unknown fields are refused.
  - Trade (ADR 021 T6): `JournalReplay` lets an item go from one player to another only with the reason `trade`, between two characters of this run, and checks the ring of the traded items (`Related`), so half a trade is refused. Every other reason still refuses player to player. A new reason beyond the first ones also goes into `RunService.ExtraReasons`: the API lists it in the answer to starting a run (`StartRunResponse.reasons`) and in every journal answer (`JournalResponse.reasons`, also a refusal), and the game server uses only what the last answer listed. A new **kind** of entry goes the same way into `JournalService.ExtraKinds` (`kinds` in the same answers; `SaveLink.KnowsKind`), in the change that stores it.
  - Parts of a weapon (ADR 034): `attachments` = ids with commas; empty = none; null = the server does not know the field, what is stored stays. `JournalReplay` lets them change only with `fit` and `unfit`, compares them as a set and keeps the stored text (the order follows the places, which the content may change).
  - Survival needs (ADR 023 S8): `characters.food`, `water` (0 to 1000), `bleeding` and `needs_at` (the `state_at` they belong to). A checkpoint with `hasNeeds` writes them; one without keeps them; the join answer has `hasNeeds` only when `needs_at = state_at` (an older API after a rollback moves `state_at` without them); a death makes them full again.
  - Roll the API back only after stopping the game servers cleanly (`infra/README.md`, "Rolling the API back"): an older API refuses a reason it does not know, and a refused batch stops a game server.
  - The two unique constraints on item places are raw SQL in the `Persistence` migration (deferred, EF Core cannot describe them): `has-pending-model-changes` does not see them.
- **Friends, party, roles and moderation (ADR 019, API half: `docs/decisions/019-friends-party-lobby.md`; read it before changing any of this):** `Social/` (friends, blocks, the one answer `SocialResponse`), `Parties/`, `Moderation/`, `GameServers/StandingService` (what a game server hears about an account), `Auth/AccountCommands` (the `role`, `ban`, `unban`, `mute` and `unmute` commands, see `infra/README.md`).
  - Players see character names, never account names: those are half of a login.
  - Lock order: advisory lock on "the party of this player", party rows by id, account rows by id; never a run or a ticket. Every change of a party goes through `PartyService.ChangeAsync`.
  - A role changes only with the command on the machine. No route, no token.
  - `Presence` (who is online) and `PartyCalls` (who is to go in now) are in memory: the API is one process.
  - New characters cannot have the names in `Names.IsReserved`.
  - `StandingService` also tells which characters of the same run are apart by a block (`apartFrom`, both ways, one query for the whole run; ADR 042).
- **Developer dashboard (ADR 022, read it before changing any of this):** `Ops/`. A page embedded in `Api.dll` (`Ops/Page`, served with a strict Content-Security-Policy) and GET routes under `/api/admin/ops/data`, behind a fourth static secret `Auth:OpsToken` (`OPS_TOKEN`; `OpsTokenFilter`, same rules as the others and different from all of them). Both groups answer 404 to the public site.
  - Read only: every answer goes through `OpsReader.ReadAsync` (a `READ ONLY` transaction with a 3 s statement timeout; a timeout is a 503). Never add a route that writes: bans, mutes and roles stay commands.
  - Sort and cap in the query before projecting into the answer records (EF cannot sort on a record it built). Select the columns: no hash may reach an answer (the tests check every answer).
  - The answers are `Ops/OpsDtos.cs`, not contracts: only the page reads them. The route paths are in `shared/Contracts/Api/ApiRoutes.Ops.cs`.
  - All data goes into the page as text (`textContent`), never as HTML: names are typed by players.
  - Phase 2 (ADR 022 D6 to D8): `OpsHostReader` reads the snapshot files from `Ops:HostDir` (read-only mount), `OpsAlertRules` turns them and the database into alerts (pure, test every rule in `OpsAlertTests`), `OpsAlertSender` posts changes to `Ops:AlertWebhookUrl` (empty = never) once they lasted `AlertConfirmRounds` checks. Only an alert's title leaves the machine; its HTTP client logs nothing (the factory's log lines name the secret URL); no answer carries a player's position. Never let an exception escape the sender's loop: it would stop the API.
- **Server list and status (ADR 036):** `GET /api/servers` (JWT; open runs that are not lost, 3 s cache; name and places from `Servers:<id>:Name|Places`; never an address, a run id or a player's name) and `POST /api/gameserver/runs/{id}/status` (service token; `ServerStatusStore`, 24 h in memory, a point per 2 minutes with the worst value). A status is not a sign of life: only the journal keeps a run from being lost. `Ops/RequestTimes.cs` measures every answer per route pattern and the route's own method, never per address asked for. Both are in memory only and on the dashboard's server page, which draws SVG through `createElementNS`.
- **Invite code (ADR 036):** `Auth:RegistrationCode` (`REGISTRATION_CODE`), empty = nobody needs one. Checked in constant time before the name rules, only for new accounts, 30 tries per address and hour, never logged.

Planned:
- **Game servers** (service token): report kills.
- **Dev tools** (content admin token): publish item/loot/zombie definitions as new content versions.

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
- `dotnet test backend/Backend.sln` before every push. The integration tests use a throwaway PostgreSQL in Testcontainers, so Docker must be running. On a machine without Docker run `dotnet test backend/Backend.sln --filter "Category!=Docker"` and say in the PR that the Docker tests were not run locally (CI runs them). With `ZGZ_TEST_POSTGRES` set to the connection string of a throwaway server (a user that may create databases), the tests use that one instead of Docker; `HealthDatabaseOutageTests` still needs Docker.
- Add a migration (from the repo root): `dotnet tool restore`, then `dotnet ef migrations add <Name> --project backend/Api --output-dir Migrations`. Review the SQL with `dotnet ef migrations script --project backend/Api --idempotent`, and check nothing is missing with `dotnet ef migrations has-pending-model-changes --project backend/Api`. When you bump EF Core (`Microsoft.EntityFrameworkCore.*` in `backend/Directory.Packages.props`), set `dotnet-ef` in `.config/dotnet-tools.json` to the same version.
- Apply a new migration by rebuilding the API container: `cd infra && docker compose up -d --build api`. It migrates on startup (`API_MIGRATE_ON_STARTUP=true`), and `docker compose logs api` shows which migrations ran. Don't use `dotnet ef database update`: the compose PostgreSQL publishes no port.
- `dotnet run --project backend/Api` serves `http://localhost:5080` (Development) without a database, so `/api/health` returns 503. Use it only for work that needs no database; use the compose stack or the tests for anything that does.

## Before finishing a task
- Tests pass, migration included if the schema changed, and the PR notes any Unity-side follow-up under "Other side".
- A new setting has a default in `backend/Api/appsettings.json` (if it is not secret), a line in `infra/.env.example`, and a mapping in `infra/docker-compose.yml` under `api.environment` (`Section__Key: ${ENV_NAME}`). Compose does not pass `.env` to the container by itself.
