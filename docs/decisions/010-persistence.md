# ADR 010: Persistence: accounts, characters, stash, join flow, the item journal and crash safety

| | |
|---|---|
| **Status** | Proposed. The backend half is implemented with this ADR; the game server and the client do not use it yet ("Other side"). The project owner sets `Accepted` (see [README.md](README.md)). |
| **Date** | 2026-12-16 |
| **Deciders** | Project owner. Draft and implementation by Claude Code. |
| **Roadmap item** | Phase 5, "Persistence (PostgreSQL)": accounts, characters, stash, join flow, save strategy, anti-dupe, crash safety. Not "Content definitions served from the API" (weapons only, ADR 005 W15). |
| **Supersedes / superseded by** | none. Builds on [ADR 002](002-backend-stack.md) (API) and [ADR 007](007-inventory-and-loot.md) I1, I2, I4, I10 (items and the journal). |
| **Changed by** | [ADR 021](021-trade.md) T6 (P6: the reason `trade` may move an item from one character to another); [ADR 020](020-safe-zone-stash-quest-giver.md) Z3 (P8: repairs in the stash) |

**How to read this document.** Statements about our code refer to commit `7b0938b`, read on 2026-12-16. **Judgement:** marks opinion.

## Context

The game is playable but forgets everything: each connect makes a new character with a new UUID, and what it carries is destroyed when it leaves (`InventoryServer.AddPlayer`, `RemovePlayer`). ADR 007 already decided the hard part: the game server owns the items during play and sends every change to the API in one ordered journal. This ADR decides the tables, who may call what, how a character gets into and out of the world, and what happens when something fails.

## Requirements

| # | Requirement | Weight |
|---|---|---|
| G1 | No crash, retry, race or double login puts an item in two places | Gate |
| G2 | One owner per item is enforced by the database, not only by code | Gate |
| G3 | Every ownership change has an `item_audit` row, written in the same transaction | Gate |
| G4 | A player can only reach their own account, characters and stash; only game servers can write the world | Gate |
| G5 | Passwords and tokens are useless to somebody who reads the database | Gate |
| R1 | A crash costs seconds of play, not a session | 5 |
| R2 | The game loop never waits for the API | 5 |
| R3 | The way players sign in can change later without touching characters and items | 4 |
| R4 | A refused batch has a defined, boring outcome | 4 |

## Owner decisions

Each has a default that is built and works. All are easy to change later.

| # | Question | Default chosen | Why, and what changing it means |
|---|---|---|---|
| Q1 | **How do players sign in?** | Own user name and password, **no e-mail** | Nothing personal is stored and no mail server is needed. The price: a forgotten password cannot be reset by the player. E-mail or "sign in with Discord/Google" can be added later next to it |
| Q2 | **May anyone make an account?** | **Yes**, at a limited rate per address | Friends can just start. `REGISTRATION_OPEN=false` closes it at once |
| Q3 | **How many characters per account?** | **3**, and one in the world at a time | More characters means more free starter kits (Q6). `CHARACTERS_PER_ACCOUNT` |
| Q4 | **How big is the stash?** | **200 slots**, a stack is one slot | Room for months of loot, still a list you can read. `STASH_SLOTS` |
| Q5 | **What is lost when you die?** | Everything you carry. The character keeps its name, gets a new starter kit and a new start position | As in ADR 007 Q3 and the roadmap. The other way, a dead character is gone for good, is a small change |
| Q6 | **Starter kits can be farmed:** join, stash the kit, die, repeat | **Allowed** | The kit is an axe, a light pistol and 30 rounds. If it becomes a problem: kit items that cannot be stashed |
| Q7 | **What happens if the game server finds an error in its item records?** | The server restarts and everybody goes back a few seconds | The alternative, guessing which items are right, is how duplicated items are made |

## Design

### P1. Who may call what

| Caller | Proof | Routes |
|---|---|---|
| Anyone | none | register, log in, refresh; content versions and health (as before) |
| Player | access token (JWT) | `/api/characters*`, `/api/stash*`, log out |
| Game server | service token | `/api/gameserver/*` |
| Dev tools | admin token (ADR 005 W15) | `/api/admin/*` |

The proofs are not interchangeable: the service token is a random string that is compared, never parsed, and a JWT is never accepted where the service token is expected. If two of the three secrets are equal, or one is missing, short or still `change-me`, the routes that need it answer 503 and the rest works. `/api/gameserver` is hidden on the public site like `/api/admin`: by the proxy, and again by the API (`X-Public-Site`), because the proxy cannot recognise every spelling of a path.

One service token is shared by our game servers. A server names itself; the token does not prove which one it is. **Judgement:** fine while we run them all on one machine, and the place to change first if somebody else ever hosts one.

### P2. Accounts and tokens

- **Password:** Argon2id with 19 MiB, 2 passes, 1 lane, the minimum that [OWASP](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html) lists. The stored text names its own parameters, so they can be raised later and old hashes are renewed at the next login. .NET has no Argon2 of its own; the package is `Konscious.Security.Cryptography.Argon2` (MIT), and a test checks it against the published RFC 9106 value. At least 10 characters, at most 128; no rules about digits and symbols.
- **Access token:** a JWT signed with `JWT_SECRET` (HS256), valid 15 minutes, holding the account id and the login id and nothing else. Every request also checks that the login still exists and the account is not banned. **Judgement:** one indexed read per request is nothing at our size, and it makes log out and a ban work at once instead of after 15 minutes.
- **Refresh token:** random, valid 30 days, replaced at every use. The database stores only its SHA-256. Using an old one ends that login: either a thief or the player has a copy, and we cannot tell which. *Changed with ADR 011:* the next token is made from the one before it and `JWT_SECRET`, and for one minute the last used one still gets the same next one. Every page load renews the login, so a lost answer, a reload at the wrong moment or a second tab would log players out all the time otherwise.
- **Rate limits,** in memory: per address for register, log in and refresh; per name and address for log in, and ten times as many per name from everywhere together, so that many addresses cannot guess at one account; and at most 4 password hashes at a time, so that log-ins cannot use up the memory. The address comes from the last `X-Forwarded-For` entry, and only when the request came from a private network (our proxy). One person who keeps trying wrong passwords cannot keep a player from logging in; somebody with more than ten addresses can, for a quarter of an hour at a time. Players who are logged in do not notice.
- An unknown name costs as much time as a wrong password and gets the same answer. Registration does tell that a name is taken; that cannot be avoided.

### P3. Tables

| Table | Holds |
|---|---|
| `accounts` | name, password hash, ban, selected character |
| `login_sessions` | one per device: hash of the current refresh token. Deleted = logged out |
| `characters` | account, name, saved position with its map, health, `kit_due`, deaths |
| `game_servers` | one per server id |
| `game_server_runs` | **one per server start**: last journal number, last contact, ended or not |
| `world_sessions` | who is in the world, on which run. The "lease" of P4 |
| `join_tickets` | hash, character, server, expiry, who used it |
| `item_instances` | one row per living item |
| `item_audit` | one row per change of an item; never updated |
| `journal_refusals` | batches the API refused, for finding the bug |

What the database itself refuses, whatever the code does:

- **Two owners:** the item's id is the primary key, so it has one row. The owner is one of three foreign keys (`character_id`, `stash_account_id`, `world_run_id`) and a check demands exactly one. The roadmap's `owner_type` + `owner_id` would allow an owner that does not exist.
- **Two items in one slot:** unique constraints on (character, container, slot) and (stash, slot). They are deferred to the end of the transaction, because a swap passes through a state where both items have the same place ([PostgreSQL](https://www.postgresql.org/docs/16/sql-set-constraints.html)).
- **An item that comes back:** an item's first `item_audit` row is marked, and only one such row may exist per id. An id that was used up or destroyed can never be born again.
- **One account in two places:** at most one open `world_sessions` row per account.
- **Two current runs of one server:** at most one open run per server id.

### P4. Runs and the lease

ADR 007 says "one journal per game server". The numbers start at 1 again when the process restarts, so the journal really belongs to a **run**: one start of one server. The server registers a run before it lets anybody in. Registering ends the server's previous run, which closes its sessions and removes what lay on its ground. An old process that is still alive is then refused with `run_ended`.

Entering the world opens a `world_sessions` row. While it is open, that run is the only writer of **the character and the whole stash of the account**. There is never a moment with two writers, so a stash move in the world is an ordinary journal entry, and the main menu can only change the stash when nobody of the account is in the world.

If a server dies and does not come back, its players would be locked in. A run without contact for 120 s counts as lost. It is ended when one of its players wants to use their items or join somewhere, not before. Only time in which the server could have been heard counts: the clock starts again when the API starts and whenever PostgreSQL cannot be reached, so an outage does not condemn every server. Servers send something at least every 15 s; an empty batch is enough.

### P5. Joining and leaving

1. The client asks the API for a **join ticket** for a character and a server: random, valid 60 s, bound to both.
2. The client connects to the game server and hands over the ticket. No password or JWT ever reaches a game server.
3. The server redeems the ticket and gets the character: state, items, stash, and whether a starter kit is due. Redeeming opens the session, in the same transaction.

Details that matter:

- **Once only.** A ticket is used up by the first redemption. The server sends a random `requestId` with it, so that repeating the same call after a lost answer gives the same character, while the same ticket from somebody else is refused.
- **Everything before the join counts.** The server sends its last journal number with the request. If the API does not have it yet, it answers `journal_behind` and the ticket stays good. Without this, a player who leaves and returns could be loaded from before the leaving was stored.
- **Returning within the 15 s** (ADR 007 Q7): the session is still open on the same run. The answer says `resumed`, and the server gives the player the character that is still standing there. If it has no such character, an earlier answer got lost on the way: it builds the character from this one.
- **An abandoned join.** If the player is gone before the answer arrives, the API may have opened the session already, and the character stays "in the world". The server repeats the request until it has an answer, and then sends `left`.
- **In the world on another server:** refused with `in_world`.
- **Leaving** is a journal entry (`left`). It closes the session after everything before it is stored, and only then can the character join again elsewhere.

### P6. The journal

`POST /api/gameserver/runs/{runId}/journal` with the number of the first entry and a list. One route saves everything, and the order in the list is the order in which it happened:

| Entry | Meaning |
|---|---|
| `item` | one `ItemChange`: the item before and after, with owner, place and amounts, the reason, the related item |
| `state` | a character's checkpoint: position, direction, health |
| `died` | the character died: it must own nothing now, its state is cleared, a starter kit is due |
| `left` | the character left the world |

**Why checkpoints go through the journal** and not through a route of their own: a checkpoint that arrives late, after the death it came before, would bring the dead character back to where it died. In one list that cannot happen, and there is one thing to retry instead of two.

**Order.** Entries are numbered without gaps from 1 per run. The API stores the last number it has.

| The batch | Answer |
|---|---|
| continues exactly where the API is | applied; 200 |
| lies completely before it | nothing happens; 200 (a retry after a lost answer) |
| anything else | nothing happens; 409 `journal_order` |

All three answers contain `lastSeq`. So the server has one rule: forget everything up to `lastSeq`, send what comes after.

**One transaction.** The run's row is locked first, so batches of one server are handled one at a time. Then all entries are checked against the stored items in memory, and only if every entry is right are the items, the audit rows, the characters, the sessions and the new number written together.

**What is checked** for each item change:

- The item is now exactly as the entry says it was before: same owner, place, amount, rounds, wear.
- Both owners are in this run: its own ground, a character with an open session here, or the stash of such a character's account. Nothing goes directly from one character to another, or into somebody else's stash, except with the reason `trade`, between two characters of this run ([ADR 021](021-trade.md) T6, added 2026-12-18).
- The reason allows the change. Only a starter kit creates something on a character, and only when one is due. Only firing and using lower an amount. Loot appears only in the world. One thing is allowed under every reason: an item moves to another slot of the same backpack, because every operation of the game also tidies a backpack that has become too small.
- **The books balance:** for every item type, pickups, drops, moves, splits, loading, unloading and death together neither create nor destroy anything within a batch. This repeats the game server's own check (ADR 007 I4). It also proves that an operation was not cut in half by the end of a batch, which is the way a crash could duplicate something. Therefore: **an operation is never split over two batches.**

**Loot nobody touched** costs no write: a change between the world and the world of an item the API does not know is checked and forgotten. The first time a character takes it, it gets a row, with "from: world" in the audit.

**Carry limits, stack sizes and what fits where are not checked.** The API has no item definitions except weapons and ammo. The game server checked them already.

### P7. When something goes wrong

| What | Result |
|---|---|
| **Game server crashes** | Everything after the last stored batch is lost, for everyone at the same point: about a second of looting, and position and health up to a minute old. The next start ends the old run. No item is in two places |
| **The API or database is gone for a while** | Play goes on and the journal waits. The server repeats the same batch with growing pauses. After 30 s without an answer it stops letting people in, and a player who leaves stays stored as "in the world" until the journal gets through |
| **The answer got lost** | The server sends the same batch again; it is recognised by its number |
| **The batch is refused** (400 or 409 `journal_invalid`) | A bug, in the server or the API. Nothing of it is applied, and the same batch will never be accepted. The server must not skip it: what comes after builds on it. It stops saving, tells the players, and restarts. Everyone is back at the last good batch. The API keeps the refused batch in `journal_refusals` with the reason, so the bug can be found |
| **`run_ended`** | Another process took over this server id, or the run counted as lost. The server stops |

**Judgement:** taking out only the players involved in a refused batch sounds kinder, but it means deciding what happened to every item they touched since. A restart that costs everyone a few seconds is worse for a moment and never wrong.

A `state` entry with impossible numbers is skipped and counted instead of refused: nobody should lose items over a bad position.

### P8. The stash

- **In the world** (safe zone, Phase 7): the game server has the stash since the join. Deposit and withdraw are `move` entries between character and stash. Built by [ADR 020](020-safe-zone-stash-quest-giver.md) (Z3, added 2026-12-18): repairs in the stash after a content change also write `unloaded`, `split` and `worn` entries, and what a character's own repair cannot place goes to a free slot of its own stash first, the ground only after that.
- **In the main menu:** `POST /api/stash/deposit` and `/withdraw`, with the player's token, only when no character of the account is in the world. Whole items and stacks; splitting is for the game.
- Repeating the same move is safe: if the item already is where it should go, the answer is the same 200.
- Withdrawn items go into the backpack slots every character has (8). The API does not know how big a worn backpack is, or what things weigh, until the Item Editor publishes items (ADR 007 round 4). **So the menu does not check weight yet**, and a character can start too heavy: it can then do everything except pick up more (ADR 007 I3). A worn backpack cannot be stashed while something is in the extra slots.

### P9. What is kept, and for how long

`item_audit` grows with every change and is never pruned here. **Judgement:** at 20 players it is perhaps a few hundred thousand rows a day, which PostgreSQL does not notice for a long time; decide about old rows in Phase 9 together with the backups. The "an item is born once" rule needs the first row of each item, so that one must stay. Used tickets are removed a day later, ended logins when the account logs in again.

## Consequences

- **Positive.** The worst case of any failure is a few lost seconds. The database refuses a duplicate even if the code has a bug. One list to send and one rule to repeat it keep the game-server side small.
- **Negative.** Every join waits for the journal to be stored (one round trip). A bug in the item bookkeeping now stops a server instead of passing unnoticed. A new field in a journal entry must reach the API before the game server, because the API refuses fields it does not know.
- **Risks.** (1) The wrong `GAMESERVER_ID` on a second server throws the first one out. (2) If a healthy server cannot reach the API for more than two minutes while players and PostgreSQL can, that server can be declared lost and loses that time. (3) Rate limits are in memory: they reset with the API and would not work across several APIs.
- **Revisit** when several servers share one world, when somebody else hosts a server (P1), when items get published (P8), or when e-mail or an external sign-in is wanted (Q1).

## Validation

| # | Check | Pass |
|---|---|---|
| V1 | The game's own rules (`InventoryWorld`, compiled into the tests) play at random; every batch goes to the API; answers get lost, batches are repeated, the server crashes and restarts | No batch is refused; after every restart each item is in one place; the stored items equal the game's items at the last stored batch |
| V2 | The audit alone, replayed | gives exactly the stored items |
| V3 | Two servers redeem for the same character at the same time; one ticket twice; two menu moves of one item; a move against a join | Exactly one succeeds |
| V4 | Broken batches: wrong before, half an operation, an item from nothing, a foreign character, a foreign stash, a used id, a slot taken | Refused, and the database is unchanged |
| V5 | Expired, forged, unsigned and foreign tokens; the service token as a player and the other way round | 401 |
| V6 | The constraints of P3, written to directly with SQL | The database refuses each |
| V7 | V1 on the journal rules alone, without API and database | as V1 |

Results are added at the end of this file.

## Other side (not in this change)

**Game server (Unity):** register a run at start; redeem the ticket in the connect handshake; build the character in `InventoryWorld` from the answer without journaling it, give the kit only when `kitDue`; loading must not be refused by carry limits (P8), and must put every item exactly where the answer says, also into slots above today's limit: the backpack container needs room for them, and tidying them away while the journal is off would make the next batch wrong; turn `ItemChange` into `item` entries and send them about every second, at once for a death or a leaving; add `state`, `died` and `left` (JSON has no NaN: leave a checkpoint with one out); the stash as a container; the rules of P7. On leaving, the items are taken out of `InventoryWorld` without destroying them: the API still has them.

**Client:** register, log in, refresh, character list, stash screen, ticket, then connect.

**Hosting:** `GAMESERVER_SERVICE_TOKEN` and the API address for `gameserver-1` when its build uses them.

## Sources

- OWASP Password Storage Cheat Sheet, <https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html>, read 2026-12-16.
- PostgreSQL 16, SET CONSTRAINTS, <https://www.postgresql.org/docs/16/sql-set-constraints.html>, read 2026-12-16.
- Konscious.Security.Cryptography.Argon2 1.3.1 on NuGet, <https://www.nuget.org/packages/Konscious.Security.Cryptography.Argon2/1.3.1>, licence read 2026-12-16.

## Results

**2026-12-17, on the development PC, the whole backend suite against a real PostgreSQL 16.16** (a throwaway server, through `ZGZ_TEST_POSTGRES`): **242 passed, 0 failed, 1 skipped**, three times in a row. V1 to V4 and V6 pass.

- **Skipped:** `HealthDatabaseOutageTests` stops its own container and so needs Docker. It, and the suite on the `postgres:18` image that Testcontainers and production use, have not run yet for this change: CI does both.
- **Races (V3):** the race tests were run 20 times, all passed, without a deadlock or a lock wait of more than a second in the server's log. To see that they notice anything, each `FOR UPDATE` was taken out in turn: five of the seven make a test fail, in three runs out of three. One of those five, making characters, had no race test before this run and got one. The other two change nothing the tests can see, because another lock already covers them: the join ticket (its server's only open run is locked first) and the old run at a restart (ending it updates the same row). They stay, as a second safeguard.
- **Game rules (V1):** besides the 6 random games in the suite, 60 others were played once through the API and compared with the database: no difference.
- **Upgrade:** a database with the previous schema and published content went up, down and up again with its content unchanged.
- The database found no bug in the API.

**2026-12-16, without a database.**

- V5 and V7 pass, and so do the rules of V4 in memory. V7: 20 random games of 1,500 steps with the game's own item rules, including lost answers, repeated batches, crashes and a lowered backpack limit. No batch was refused and no item was doubled or lost.
- An independent review of the change found no way to duplicate or steal an item. It found 11 other things, all fixed. The two that mattered: a healthy server could be declared lost after a database outage, and a lowered backpack limit made ordinary shooting or healing look like a broken batch, which would have stopped the server.
