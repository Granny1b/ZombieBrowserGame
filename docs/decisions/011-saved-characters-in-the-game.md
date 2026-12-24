# ADR 011: The game uses the saved characters

| | |
|---|---|
| **Status** | Proposed |
| **Date** | 2026-12-17 |
| **Deciders** | Project owner. Draft and implementation by Claude Code. |
| **Roadmap item** | Phase 5: accounts, characters, stash, join flow, save strategy, crash safety: the game-server and client half of [ADR 010](010-persistence.md) |
| **Supersedes / superseded by** | none. Replaces "until Phase 5 the items of a player who leaves go with them" of [ADR 007](007-inventory-and-loot.md) Q7 |

## Context

ADR 010 built the API half. The game still makes a new character for each connect. This ADR connects the two: the game server registers a run, redeems tickets, loads characters, sends the journal; the client logs in, shows characters and the stash, and gets a ticket before each connect.

The rules of ADR 010 (P4 to P7) are the contract. What is decided here is how the game keeps them while players connect, drop out, come back, die and take over each other's tabs.

## Design

### S1. Saving is switched on by one setting

`GAMESERVER_API_URL` (for example `http://api:8080`) with `GAMESERVER_SERVICE_TOKEN`. The token is read from the environment only, never from the command line, and never logged. With an address and without a usable token the server does not start. Without an address the server plays as before: everybody gets a throw-away character and nothing is saved. Tests, the editor and load tests use that. There are no guests on a server that saves.

### S2. Where the code is

| Assembly | Holds | In |
|---|---|---|
| `Game.Persistence` (`Scripts/Persistence/`, no engine) | `SaveLink`: run, numbering, batches, retries, redeeming. `JournalEntries`: `ItemChange` to contract | server, editor, **and compiled into `backend/Api.Tests`**, where it talks to the real API and PostgreSQL |
| `Game.Persistence` | also `SaveSessions`: which character is in the world and who plays it | server, editor |
| `Game.Inventory.Match` | `InventoryServer.Saves`, `HttpSaveApi`: ties both to the items of the match | server, editor |
| `Game.Net` | `ClientJoin`: ticket, connection and the server's yes as one attempt, with the pauses between them | client, bots |
| `Game.Net.FishNet` | `FishNetJoin`: the authenticator; spawning | all |
| `Game.Core` | `ApiHttp`: JSON over HTTP, `HttpClient` everywhere but WebGL, `UnityWebRequest` there | all |
| `Game.Account` (`Scripts/Account/`) | login, characters, stash, tickets. No UI | client, bots |
| `Game.UI` | the menu | client |

### S3. The journal of a match

- `SaveLink` is the world's `IItemJournal`. Each commit of `InventoryWorld` becomes one **group** of entries; `state`, `died` and `left` are groups too. `died` joins the group of the death, and is one of its own when the dead carried nothing. After `died` no `state` may follow before the next life has begun with its kit. A batch is whole groups, at most 250 entries while people play (ADR 043: 2,000 made one tick of 28 ms) and 2,000 when the server stops; when more waits, the next batch follows the answer at once.
- Numbering starts at 1 and includes everything since the world began, also loot that appeared before the run was registered.
- One request is in the air at a time. A batch goes out after 1 s, at once for a death, a leaving or a waiting join, and an empty one after 10 s of silence. After an answer everything up to `lastSeq` is dropped. No answer or a 5xx: the same again after 1, 2, 4, 8, then every 10 s.
- 30 s without a good answer: `Stalled`; nobody is let in. `journal_invalid`, a 400, or `run_ended`: `Failed`; the server tells the players, disconnects them and exits, and the container starts it again (in the editor it only stops).
- An entry whose item is the same before and after in the contract's terms (world to world) is left out.

### S4. Getting in

FishNet's authenticator, so an unauthenticated client cannot load the scene or spawn.

1. The client always sends `JoinBroadcast { protocol, content, page, isAutomatic, ticket }` first; the ticket may be empty. `protocol` is read before anything else, so an old client gets an answer it understands. `content` is one hash over every shared definition and the map (`SharedContent`): another one is refused as `OtherVersion`, and the page asks to be loaded again. `page` is a random number of this page or program.
2. A server that does not save accepts everyone. One that saves refuses an empty ticket (`LoginNeeded`), and everybody while it is not `Ready`.
3. Redeeming is done one at a time, in order, after the journal is stored up to the last entry. `journal_behind` sends the journal again. The same `requestId` is used until there is an answer, **also when the client has gone or was told after 20 s that it takes too long**.
4. With a character the connection is authenticated; the player is spawned when the client has loaded the scene.

The whole join has 10 s. Refusals are told with `JoinRefusedBroadcast { reason }` before the disconnect. The client starts its pauses anew only when it was let in, not when the socket opened: else a server that refuses would be asked every second.

### S5. A character in the world

`MatchSaves` has one **session** per character the API gave to this run. A session has a client or none, and a character in `InventoryWorld` or none yet, and that one has an object or none ("parked").

| What happens | Then |
|---|---|
| Redeemed, no session here | New session with the data of the answer, also when it says `resumed` |
| Redeemed, session here | The answer's data is ignored. Another client that has it is sent away (`TakenOver`); the new client gets the session. Except when the new one comes back **by itself from another page**: then it is refused, else two open tabs would take the character from each other for ever. Play pressed by hand always wins |
| Spawning, nothing loaded yet | Load the items without a journal, repair (S6), give the kit if due, place at the saved position or a spawn point |
| Spawning, the character has an object | Take over: position, health and items as they are now; the old object goes, the new one appears in the same place |
| Spawning, parked | Put the object back where it was |
| The client is gone, object alive | It stands there for 15 s (ADR 007 Q7), then its object goes and it is parked |
| Died | Items to the body and `died` in one group. The next life of the session gets the kit |
| **Session without client and without object, and no redeem under way** | `state` if it is alive, its items are taken out of the world without a journal, `left`, session over |

**The last line is the only place that ends a session.** The reason for "no redeem under way": a redeem that the API already answered with `resumed` must still find the character. If `left` were written in between, the character would be built from old data and everything it did would be refused.

### S6. Loading

`InventoryWorld.LoadCharacter` puts each item exactly where the answer says, ignoring weight and slot limits. An item that is not in this build's catalog cannot be loaded or ignored (its slot would be used twice): the join is refused with `UnknownItems` and logged.

A designer may have lowered a limit since. After loading, ordinary journaled operations repair what is no longer valid: rounds above the magazine are lost (`fired`), condition above the maximum is lowered (`worn`), a stack that is too big is split, what no longer fits its equipment slot goes to the backpack or the ground.

The kit of a new life ignores the weight limit in the same way: what finds no free slot is left out, and nobody is refused for it.

The saved position is used when a standing player fits there or within 2 m of it and there is ground below; else a spawn point.

### S7. Checkpoints

`state` every 60 s per character, spread out, and when a session ends. On a normal stop of the server (`SIGTERM`) all of them and the rest of the journal are sent, for at most 8 s of the container's 15: everybody is sent away first, then no more returns are waited for. When saving has failed for good, the server sends everybody away, waits 1 s for the message to arrive, and exits.

**At a reboot** (2026-12-24): the order "game server before API" holds only for `docker compose stop` and `down`. When the machine or Docker goes down, all containers are stopped at once, and players could not be stored. So `gameserver-release.sh before-reboot` stops the game server first and `after-boot` starts it again, run by the systemd unit of `setup-vm.sh --reboot-service`.

### S8. The client

- A web page is played through its own host: the API is `https://<host>/api`, the server id comes from the endpoint (`/play/<id>`). Desktop: `-api <url>`, or derived from a `/play/<id>` address.
- A browser only sends a password over https; a desktop client refuses a plain http API too, except on the same machine.
- The page first asks whether accounts are on (a player route without a token: 401 = on, 503 `disabled` or no API = off). With a stored login the menu opens. Without one it connects at once and without a ticket, as before: a server that saves answers `LoginNeeded` and the menu opens, one that does not save lets everybody in, so emptying `GAMESERVER_API_URL` really is a game without accounts.
- Login and register, characters (make, select, play), stash (click moves a whole item), log out. Letting go of the mouse in the game (Esc in a browser) opens a pause menu with "Leave to the menu".
- **The refresh token changes with every use**, and the tabs of one browser share it in `localStorage`. It is read again right before every refresh, and the answer is written only when the store still holds the token that was sent. For one minute the API gives the same new token for a used one, so two tabs that refresh at once, or a page that was reloaded before the answer came, stay logged in (ADR 010 P2). Access tokens and passwords are never stored.
- Every connect needs a fresh ticket, also every automatic reconnect. 5xx, no answer and a refused ticket: try again with the known pauses. `server_offline` or 503 means that no server has registered: the client tries without a ticket, because a server that does not save never registers; when that one wants a ticket after all, it is just not ready yet. `TakenOver`, `Banned`, `UnknownItems`, `OtherVersion`: stop and say so in the menu.
- `in_world` (another character of the account still stands in the world) is a state to wait in, not an error: the menu asks again every 3 s, the stash and the other characters are closed meanwhile, and Play for the character that is in the world takes it back at once.
- The HUD counts as connected when the server has let the player in, not when the socket is open.
- Bots: `-account <name>` with the password in `ZGZ_PASSWORD` makes or uses an account and a character of that name.

### S9. Not in this round

The stash in the world (needs the safe zone, Phase 7), names above heads, per-character spawn choice, published item definitions.

### S10. Found on the way

- Bayou closed a **new** connection with data of the old one: `_client_onData` now checks its own connection (patch (e), `4.1.5-zgz.3`).
- `JsonUtility` is the only one that writes the contract fields, so `Assets/Game/link.xml` keeps `Game.Contracts` whole in WebGL builds.

## Validation

| # | Check | Pass |
|---|---|---|
| V1 | `SaveLink` and `InventoryWorld` against the real API and PostgreSQL in CI: random play, lost answers, joins, leaving, deaths, restarts | no batch refused; the API's items equal the game's after every join |
| V2 | Every line of S5 in EditMode tests with a fake API, with the redeem answer arriving before, during and after each event | one session, one object, no `left` too early |
| V3 | A real server, API and database on this PC: play, leave, return; die, return; kill the server, return; two tabs | items, place and health are right each time |
| V4 | The existing suites, bots on a server that does not save | unchanged |
