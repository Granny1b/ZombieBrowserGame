# ADR 022: The developer dashboard

| | |
|---|---|
| **Status** | Proposed |
| **State** | Phase 1 built on `feat/api-ops-dashboard` (2026-12-18), not merged and not live |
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

## Phases after this one

| Phase | Contents | Needs |
|---|---|---|
| 2 | A script on the VM writes a snapshot once a minute (backups and their age, current and previous release, container states, disk, the newest server stats line) to a folder mounted read-only into the API. The same script sends alerts (backup older than 26 h, a new refusal, a stalled save, a silent run, disk under 15 %) to a place the owner picks. A weekly test restore into a scratch database | The owner's choice of alert channel. Never `docker.sock`, never `.env` |
| 3 | Indexes for audit search, the moderation log and `world_sessions (account_id, started_at)` for the account page (back up first; measure the tables, which the overview now shows). Optional ban, mute and "end all logins" by HTTP | An amendment to ADR 019 for the HTTP part |
| 4 | A status report from the game server to the API (players, zombies, tick time) instead of reading logs; a few switched-off-by-default host actions through an allow-list | A game-server change, deployed API first |

Never: a route on the public site, `docker.sock`, a restore button, role changes by HTTP.

## Consequences

- Every change to the dashboard is an API release. A restart of the API stalls joins for a few seconds, so ship it when nobody plays.
- The overview counts rows of a few tables on every refresh. The tables are small now; the timeout protects the game when they are not, and phase 3 adds indexes when the sizes say so.
- "Logged in" counts logins whose refresh token is still valid (30 days), not people online. An online count needs a filtered `Presence` count (later).
- One more secret to keep: `OPS_TOKEN` in `infra/.env`. `setup-vm.sh` generates it for a new `.env`; an existing one needs the line added once.

## Validation

- `Api.Tests/Ops/OpsAccessTests.cs` (no database): the page and its policy, 404 through the public site for the page and every data route even with the key, 401 without or with a wrong key (also the other secrets), 503 without a usable key or with a key shared with another secret, only GET.
- `Api.Tests/Ops/OpsDataTests.cs` (PostgreSQL): a player who plays, picks up an item, gets a refused batch and the admin role is visible on every page with the right numbers and names; lists page by key without overlap; the reader cannot write (SQLSTATE 25006) and a slow query is stopped (57014); no answer contains a hash.
- On the VM after deploy: the overview loads through the tunnel and shows the running server; `https://<PUBLIC_HOST>/api/admin/ops` answers 404.
