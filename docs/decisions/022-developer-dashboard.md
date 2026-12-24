# ADR 022: The developer dashboard

| | |
|---|---|
| **Status** | Proposed |
| **State** | Phase 1 merged to `main` (PR 21, 2026-12-18), not live yet. Phase 2 (D6 to D8) built on `feat/ops-dashboard-phase2` (2026-12-18), not merged |
| **Date** | 2026-12-18 |
| **Deciders** | Project owner. Plan, draft and implementation by Claude Code (three designs compared and reviewed, see "Options") |
| **Roadmap item** | Phase 9 "Logs + metrics" and Phase 10 "Web admin panel" (first part of each) |
| **Supersedes / superseded by** | Adds a fourth static secret beside [ADR 005](005-weapons-and-combat.md) W15 and [ADR 010](010-persistence.md). Keeps [ADR 017](017-admin.md) and [ADR 019](019-friends-party-lobby.md): the role stays a command on the machine |

## Context

The owner asked for "a developer dashboard that I can host on my VM as well". Until now every look at the live game was an SSH session: `docker compose logs`, `psql` by hand, or the `role`, `ban` and `mute` commands. The game has real players since 2026-12-17, so these lookups need to be quick and must not be able to change anything by mistake.

What the API already had, and lacked:

- `/api/admin*` and `/api/gameserver*` answer 404 on the public HTTPS site, in the proxy and again in the API (`X-Public-Site`). They are reached on the plain-HTTP `:8000` site, which the cloud firewall opens to the owner's address only, normally through an SSH tunnel.
- The only `/api/admin` route was content publishing, behind the static `CONTENT_ADMIN_TOKEN`. There were no read routes for accounts, runs, items, the audit or the moderation log.
- The player token carries no role (ADR 019: the role "is in no token and no player's answer").

## Options

Three designs were drawn up independently and then checked against the code and the rules by a reviewer (2026-12-18):

| Option | Score | Why not, or why |
|---|---|---|
| **A. Inside the API** under `/api/admin/ops`, own key, page embedded in `Api.dll` | 8/10 | Reuses the 404 on the public site, the database access and the tests. No new container, port or proxy route |
| B. A separate web app (React + Node) that only calls the API | 4/10 | A second tool chain for one developer, built on the live VM; needs a new top-level folder, a new proxy site, and the role in a player's answer |
| C. Grafana, Prometheus, Loki and Uptime Kuma, plus a small admin page | 5/10 | About 1 GB of RAM and several GB of disk; the log collector would read every container's secrets; the admin page still needs the same new API routes |

The reviewer's best points from B and C are kept for later phases: alerts and a backup check (C), a status report from the game server instead of reading its logs (B).

## Decision

### D1. Where it lives

The dashboard is part of the API: three files (`backend/Api/Ops/Page`, embedded in `Api.dll`) and read-only JSON routes. All are under `/api/admin/ops`, so the public site already answers 404, and both filters answer 404 to anything the proxy marked public. It is opened through the SSH tunnel at `http://localhost:8001/api/admin/ops` (infra/README.md, 2.3). No proxy, port or compose service changes.

### D2. Who may see it

- A fourth static secret, `OPS_TOKEN` (`Auth:OpsToken`), sent as `Authorization: Bearer`. Same rules as the other three: at least 32 characters, not a `change-me` placeholder, and different from every other secret, or the data answers 503 (a key equal to another secret switches off both route groups, so `JWT_SECRET` reused here would take the player routes down too). Optional in compose, so CI and a fresh PC still start.
- The page itself needs no key: it holds no data. The browser keeps the key in `sessionStorage` (this tab only, no cookie, so no cross-site request can use it).
- **One shared key, not a per-person login.** The owner is the only user. A login with the admin role would put the role into a token or an answer, which ADR 019 rules out. Revisit when a second person needs it; the plan for that is a filter after `PlayerFilter` that checks `accounts.role`, used only on the `:8000` site, with `moderation_log.actor_account_id` filled in.

### D3. What it does: read only

Phase 1 changes nothing. Every answer is one `READ ONLY`, `REPEATABLE READ` transaction (all its queries see the same moment) with `statement_timeout` 3 s, so a slow query is stopped by PostgreSQL and answered with 503 instead of holding the game up. Lists are capped (50 a page, 500 items, 500 audit rows, 200 sessions) and paged by key. Every query names the columns it returns, so no password, refresh or ticket hash can leave the database through here; a test fails on any answer that contains "hash".

| Page | Shows |
|---|---|
| Overview (refreshes every 10 s) | Open runs per server with "lost" by the API's own rule, players in the world, active logins, parties, bans and mutes now, save refusals in the last 24 h, the newest content version, table sizes |
| Runs, one run | Every start of a game server; who was in it, its refusals, what lies in its world |
| Refusals, one refusal | Refused journal batches with the error and the stored request |
| Players, one account | Search by account or character name (start of it) or id; characters with their last checkpoint and items, stash, recent sessions, party, friends and blocks, moderation, logins |
| Items, one item | What a character, stash or world holds; one item's whole `item_audit` history with names |
| Moderation | Roles, bans and mutes, newest first |
| Content | The published content versions |

Bans, mutes and roles are shown as **commands to copy** for the machine, not buttons.

### D4. The page

Plain HTML, CSS and JavaScript, no libraries and no build step. All data is set as text, never as HTML (names are typed by players). Content-Security-Policy `default-src 'none'`, scripts and styles only from the page's own files, no frames, no forms, `no-referrer`; data answers are `no-store`.

### D5. Contracts

The route paths are in `shared/Contracts/Api/ApiRoutes.Ops.cs` (backend rule: routes come from there). The answers are the API's own types (`backend/Api/Ops/OpsDtos.cs`), not contracts: only the page the API serves reads them, and Unity never will. This is a deliberate exception to "Contracts come from shared/Contracts".

### D6. Phase 2: the server's own facts

`infra/scripts/ops-snapshot.sh` runs on the VM once a minute (cron, `setup-vm.sh --ops-cron`) and writes `infra/ops-host/host.json`: uptime, load, memory, the disks of `/`, Docker's data and the backups, every container of the compose project with its state and health, the current and previous game-server release, the backup files, and the newest stats line of each running game server. It only reads (`/proc`, `df`, `docker compose ps`, `docker compose logs --since 5m`), never `.env`, and writes the file next to itself and renames it, so the API never reads half a file (a lock taken before the first slow call keeps a late run from overwriting a newer file, and bytes that are not UTF-8 are dropped, because the API refuses a whole file for one). The stats line is read without `--timestamps`, because Docker joins a line longer than 16 KB again only then, and its `perClient` part (every player's position) is cut out before the line is written: positions stay in the container log, readable only by the docker group.

The API sees that folder read-only at `/run/zgz-ops` (`Ops:HostDir`) and nothing else of the machine: no `docker.sock`, no `.env`. `OpsHostReader` reads `host.json` and `restore-test.json` on every request (each at most 1 MB, version 1, anything else is shown as a problem, not an error). From a stats line it keeps only the numbers (players, clients, dummies, objects, ticks per second, tick time, bytes per second, memory), and no answer carries a position even if one got into the file (a test checks it). Entries that are null or have no name are left out, so one bad entry cannot take the page down. New page "Server" (`/api/admin/ops/data/host`), refreshed every 30 s.

The obvious alternative, the API asking Docker itself, needs `docker.sock`, which is root on the machine: never. Reading the game server's numbers from its log is a stopgap until phase 4 has the game server report them.

### D7. Phase 2: alerts

The rules are C# in the API (`OpsAlertRules`, tested without a database), from the snapshot and the database:

| Alert | Level |
|---|---|
| A save batch refused in the last 24 h (that game server stopped saving) | critical |
| An open run is lost (silent for `ServerLostAfterSeconds`) | critical |
| No backup, or the newest is older than 26 h | critical |
| A disk with less than 15 % free | critical |
| `postgres`, `api` or `proxy` missing, not running or unhealthy; a game-server container not running or unhealthy | critical |
| The last restore test failed | critical |
| The snapshot is older than 5 min (the cron job stopped; containers and game servers are then not judged from it); no snapshot | warning |
| The snapshot has no containers (`docker compose ps` failed): one warning instead of "every container missing" | warning |
| A running game server wrote no stats line for 3 min, or runs fewer than 25 ticks a second | warning |
| Less than 10 % of the memory available | warning |
| No restore test, or the last is older than 8 days | warning |
| The snapshot is not set up (`Ops:HostDir` empty) | info (never sent) |

They are shown on the overview and the server page as they are now. `OpsAlertSender` checks them every minute and posts what started and what ended to `ALERT_WEBHOOK_URL`, once a change has lasted two checks in a row (`AlertConfirmRounds`), so a value hovering at a limit does not flood the channel. A refusal is an event: it is sent once and never as ended. The format is plain text (ntfy), or JSON for Discord or Slack (`ALERT_WEBHOOK_FORMAT`). Empty = nothing is sent; that is the default until the owner picks a channel. Only the titles leave the machine, never a player's name or an error text; only https URLs are used, and the URL is never logged (the HTTP client's own log lines are switched off, because they name the URL; a test checks it). An exception in a round is logged and the next round runs: a background service that throws would stop the whole API. The files are judged without the database: when it cannot be read, that is an alert of its own (`api-database`), and the server page still works. What a check cannot judge (runs and refusals without the database; containers and game servers from an old snapshot or one without containers; everything of a missing snapshot) is not sent as ended: an alert sent under it stays open until it can be judged again. A game server's stats line is judged against the snapshot's time, so a late snapshot does not make every game server look hung. The settings are checked when the API starts (`[Range]`), so a wrong value stops it with the reason instead of breaking the alerts later. What was sent is kept in memory, so after an API restart the open problems are sent once more.

### D8. Phase 2: the weekly restore test

`infra/scripts/restore-test.sh` (Sundays 04:30, after the nightly backup at 03:30) runs `restore-db.sh latest`, which restores the newest backup into the scratch database `zgz_restore_scratch` and drops it again; the real database is never touched. It writes the result (worked or not, which backup, tables, last migration, and on failure the last lines of restore-db.sh's own log and the first line of each psql `ERROR`, with every quoted value replaced by `[...]` and each line cut at 200 characters: psql quotes the backup's values, and they are players' data) to `infra/ops-host/restore-test.json`, and the dashboard alerts when it failed or is older than 8 days. This finishes the roadmap item "nightly backups + restore test".

## Phases after this one

| Phase | Contents | Needs |
|---|---|---|
| ~~2~~ | Built: D6 to D8 | |
| 3 | Indexes for audit search, the moderation log and `world_sessions (account_id, started_at)` for the account page (back up first; measure the tables, which the overview now shows). Optional ban, mute and "end all logins" by HTTP | An amendment to ADR 019 for the HTTP part |
| 4 | A status report from the game server to the API (players, zombies, tick time) instead of reading logs; a few switched-off-by-default host actions through an allow-list | A game-server change, deployed API first |

Never: a route on the public site, `docker.sock`, a restore button, role changes by HTTP, players' positions.

## Consequences

- Every change to the dashboard is an API release. A restart of the API stalls joins for a few seconds, so ship it when nobody plays.
- The overview counts rows of a few tables on every refresh. The tables are small now; the timeout protects the game when they are not, and phase 3 adds indexes when the sizes say so.
- "Logged in" counts logins whose refresh token is still valid (30 days), not people online. An online count needs a filtered `Presence` count (later).
- One more secret to keep: `OPS_TOKEN` in `infra/.env`. `setup-vm.sh` generates it for a new `.env`; an existing one needs the line added once. With alerts on, `ALERT_WEBHOOK_URL` is a second one.
- Nothing alerts when the API itself or the whole machine is down: the alerts come from the API. That needs a check from outside (an uptime service polling `https://<PUBLIC_HOST>/api/health`), the owner's choice.
- The snapshot and the restore test run as cron jobs of the owner's user. When cron stops, the dashboard says so within 5 minutes (snapshot) or 8 days (restore test).

## Validation

- `Api.Tests/Ops/OpsAccessTests.cs` (no database): the page and its policy, 404 through the public site for the page and every data route even with the key, 401 without or with a wrong key (also the other secrets), 503 without a usable key or with a key shared with another secret, only GET.
- `Api.Tests/Ops/OpsDataTests.cs` (PostgreSQL): a player who plays, picks up an item, gets a refused batch and the admin role is visible on every page with the right numbers and names; lists page by key without overlap; the reader cannot write (SQLSTATE 25006) and a slow query is stopped (57014); no answer contains a hash.
- `Api.Tests/Ops/OpsAlertTests.cs` (no database): every alert rule alone and a healthy server with none, an old snapshot and one without containers; the files read and their problems (missing, not JSON, wrong version, too big, null entries); only the numbers of a stats line kept, no position; the webhook gets what started and what ended once, after two checks, never an info, a detail or a refusal as ended, JSON for Discord and Slack, retries after a failure, only https, a database it cannot read as an alert of its own, and the URL in no log line.
- `OpsDataTests.TheServerPage_ShowsTheSnapshot_AndTheAlerts_WithoutPositions` (PostgreSQL): the server page and the overview show the same alerts, a refused batch among them; no position in the answer.
- The two scripts and the cron block of `setup-vm.sh` were run in WSL against a fake `docker`, `restore-db.sh` and `crontab` (2026-12-18): valid JSON, positions cut out, a missing Docker named in `errors`, a failed restore exits 1 and its message and cron log carry none of the backup's values (tested with a value in `ERROR`, `DETAIL` over two lines and `CONTEXT`), a letter cut in half still leaves valid JSON, a held lock means no write, an empty restore log still writes the file, a second run adds no cron line and a commented-out job stays paused. Two independent reviews (API code; scripts and setup) found ten problems, and a second round with three lenses (privacy, logic, scripts and docs), each finding checked by a skeptic, found eleven more; all are fixed above.
- On the VM after deploy: the overview loads through the tunnel and shows the running server; `https://<PUBLIC_HOST>/api/admin/ops` answers 404; after `--ops-cron` the server page shows a snapshot younger than a minute; `bash infra/scripts/restore-test.sh` once by hand shows "worked".

## Addition of 2026-12-24: a game server that crashed

Docker starts a crashed game server again at once. The container is then "running", its log still has a fresh stats line, and the next start closes the old run within seconds, so none of the alerts of D7 saw a server that crashed once an hour. Two more facts:

| Alert | Level |
|---|---|
| A run of the last 24 h that the next start of its server had to close (`replaced`) with players still in it. After a clean end (a deploy, a planned restart, `docker compose stop`) everybody has left before | critical |
| Docker has started a game server's container again in the last 24 h, and its last words before were not "everything is stored; the server ends". Finds the crashes that threw nobody out | warning |

- **The first needs only the database.** The second comes from `ops-snapshot.sh`: for a game server with a `RestartCount` above 0 and a start in the last day, the container gets `restarts`, `startedAt` and `endedWell` in `host.json` (still version 1: an older API ignores them, and an older script means that only the first alert works). Docker counts a planned restart (ADR 045) too, because the process ends by itself; that is what `endedWell` is for. A new container, `docker compose restart` and a restart of the machine begin at 0.
- **An event, like a refusal:** sent once, never as ended. The key is `crash:<server>:<hour>`, so a server that crashes every minute is one message an hour, and both facts about the same crash are one alert. A crash without players has a key of its own (`crash-empty:`), so that one with players later in the same hour is still sent. The script judges a restart once and remembers it (`ops-host/.restart-<service>`): a busy day pushes the server's last words out of Docker's log.
- **The log line is now a contract** between `FishNetJoin.RunStop`, `ops-snapshot.sh` and `keep-logs.sh`'s tests: whoever changes its words changes all of them, or every planned restart raises a warning.
- Not seen: a clean end followed by a crash in the first 15 seconds (the crash after that one is seen), and only the last restart of a container is judged.
- A machine that lost its power also gives the first alert. That is right: the players were thrown out.

Tests: every rule in `OpsAlertTests`, the query in `OpsDataTests.AGameServerThatCrashedWithPlayers_IsAnAlert_ACleanRestartIsNot` (PostgreSQL), the script in `infra/tests/test_scripts.py` (`OpsSnapshot`).
