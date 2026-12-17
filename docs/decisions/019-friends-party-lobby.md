# ADR 019: Friends, party, lobby and moderation in the API

| | |
|---|---|
| **Status** | Proposed. The API half is built and tested; the game half is P7's (last section) |
| **Date** | 2026-12-17 |
| **Deciders** | Project owner. Draft and implementation by Claude Code. |
| **Package** | B of `docs/master-plan.md` (F12, P5 and the API part of P3) |
| **Builds on** | [ADR 010](010-persistence.md) (accounts, runs, tickets), [ADR 011](011-saved-characters-in-the-game.md) (the join) |
| **Changes** | ADR 013 M3 "There are no groups": with a party there are. P7 adds how |

## Context

Players want to find each other, gather before the game starts, and go in together. An admin has to be able to mute and ban from inside the game. Who is whose friend, who is in which party and who may do what must be true in the menu, in the game and after a restart. So it lives in the database, and only the API changes it.

There is real player data on the server. Nothing here may put it at risk.

## Decisions

### S1. One migration that only adds

`SocialAndModeration`: two columns on `accounts` (`role`, default `player`; `muted_until`, empty) and five tables (`account_relations`, `parties`, `party_members`, `party_invites`, `moderation_log`). No existing row is rewritten and no column changes.

- **Going back** means the previous program on the new tables, never a migration down (that would delete friends and parties). The previous version never mentions the new columns, so they have a default or may be empty; a test keeps it that way.
- `party_members` has the account as its key: PostgreSQL itself makes sure that nobody is in two parties.

### S2. Players see characters, never accounts

The account name is half of a login. So people are found by, and shown as, **characters**; the other half of what is sent is the account id, a random UUID.

| Who | Name shown | Online / in the world |
|---|---|---|
| Friends and the party | the character in the world, else the one selected in the menu | yes |
| Requests, sent, blocked, the sender of an invitation | the selected one | never told |

- Finding somebody needs the whole name of a character. There is no search and no list of players.
- Who asks needs a character too (`unknown_character`): else nobody could see who is asking.
- **Accepted:** somebody who asks several characters can notice that two of them belong to the same account.

### S3. Friends and blocks

- A friendship is two rows, one each way. A request and a block are one row, from who did it.
- Two requests that cross are a friendship. Asking twice, answering twice and removing twice are answered as if it was the first time: an answer can get lost on the way.
- A block ends the friendship, the requests and the invitations between the two. Each has an own block: one of them taking theirs away does not touch the other's. Removing a friend is not unblocking.
- Who is blocked learns it only by trying (`blocked`); no list shows it.
- Limits: 100 friends, 50 requests without an answer, 500 blocks, 20 requests a minute (`RateLimits:FriendRequestPerMinute`). Of the requests that came in, the newest 50 are shown.
- Blocking or ending a friendship does not end a common party. Either can leave it.

### S4. The party

- At most 4. The leader invites, and only friends. Inviting without a party makes one.
- An invitation lasts 5 minutes. Saying yes leaves the old party. Putting somebody out also takes back an invitation without an answer. When somebody leaves, the invitations they sent go too.
- The leader can hand over. When the leader leaves, who has been there longest leads. With the last one the party is gone.
- A party is not tied to a match: it is still there tomorrow.

### S5. Ready and start

- `ready` counts only while that member is online. Who closed the page without a word would miss the start.
- **Start** is for the leader, with everybody ready (the leader too) and the server running. It raises `startNo`, stores the server, and nobody is ready any more. So pressing twice is one start; the second gets `not_ready`.
- A start lets nobody in. Each member gets an own ticket, and everything of ADR 010 P5 applies: the ban, the character, one character per account in the world.

### S6. Online

Online = any request with a valid login in the last 30 seconds, or a character in the world on a server that is not lost. The first half is kept in memory: after an API restart everybody is offline until their next request, seconds later. `pollSeconds` tells the page when to ask again: 3 in the menu, 5 in the world.

### S7. What the game server hears

`PlayerStandingDto`: role, party, mute, ban. `StandingService` makes it for the answer to a ticket (also a repeated one) and for `GET /api/gameserver/runs/{id}/players`, so the two cannot differ. That list holds everybody in the world of the run, also who is banned by now: the server has to put them out.

- It is **not** a sign of life of the run. Only the journal is, because only the journal shows that the server can still save.
- A mute or ban that has passed is left out, so no clock of a game server decides.
- A run that nobody knows is 404 and one that has ended 409, both `run_ended`.

### S8. Roles

`player` or `admin`. A role changes only through a command on the machine itself:

`docker compose exec api dotnet Api.dll role <account name> admin` (or `player`)

It starts no web server and migrates nothing. It ends with 0 when the account has the role now, 1 when there is no such account or no database, 2 when it was called wrongly. The role is in no token and no player's answer, and there is no route that changes it.

### S9. Mute and ban

`POST /api/gameserver/runs/{id}/moderation`, for game servers only. The API believes the game server about who pressed the button, but checks for itself, under the locks of both accounts, that

1. the actor is an admin, is not banned and is in the world of this very run;
2. the target exists and is not an admin.

So a fault in the game server's own check does not make a player an admin, and admins cannot ban each other; the role command comes first.

- 0 minutes ends it, at most 10 years. The reason has at most 200 characters and no control characters.
- Every change is written to `moderation_log` in the same transaction, with who, whom, until when and why. The table has no foreign keys: it outlives what it talks about. A role change is in it too, without an actor.
- A ban works at once for everything: each player request and each ticket checks it (ADR 010 P2). The ban removes no one from a party.

### S10. Locks

Two people can do things to each other at the same moment. Order: **party rows by id, then account rows by id; never a run or a ticket.** Moderation and the role command lock accounts only.

- The own party has to be looked up before it can be locked, so it is looked up again afterwards; if it changed, everything starts again (at most five times).
- The accounts are locked with `FOR NO KEY UPDATE`: other transactions can go on pointing at them, and a join (`FOR UPDATE`) waits.
- The answer is read in one snapshot (`REPEATABLE READ`): else it could show a leader who is not a member.

### S11. Errors

| Status | Code | When |
|---|---|---|
| 400 | `invalid_request` | an id or body that cannot be one |
| 403 | `not_allowed` | not a friend, no invitation, a limit, oneself; not an admin |
| 403 | `not_leader` | only the leader may |
| 404 | `unknown_player` | no such character or account; a request that was taken back |
| 404 | `unknown_character` | who asks has no character yet |
| 409 | `blocked`, `party_full`, `not_ready`, `server_offline` | what the name says |
| 429 | `too_many_requests` | too fast |

## Checked

- The whole API test suite, with the tests of this package: friends, party, moderation, access, races.
- **The upgrade:** a database made by the previous migration, with logins, characters, items and a running match in it, is the same afterwards, the passwords work, and the running server goes on saving.
- **The way back:** the previous version's own test suite, unchanged, run with its program on databases that already had the new tables. All passed but one, which only asserts that a fresh database is empty.
- **Races**, repeated many times: crossing requests, a block against a request, an invitation and an answer, two first invitations, the last place, two parties accepted at once, start against leaving, all leaving, a ban against a promotion, and everything at random by several players with the rules checked afterwards. No deadlock in the database's log.

Not checked: on PostgreSQL 18, which the server runs (locally it was 16; CI uses 18), with the real game, and under load.

## What P7 still has to do

The draft of the game half is `019-party-in-the-game.md` on `feat/party`. What it can rely on and has to mind:

1. **`startNo` belongs to one party.** The first value a page sees of a party id is only its baseline; another party has an own number.
2. **The page should say "not ready" when it opens**, or `ready` from before a reload still counts.
3. **The page says so when somebody is offline** rather than only "not ready": both make the start impossible.
4. **Protection** goes by `standing.partyId`. Empty is never the same party as empty.
5. A leader who is banned or away cannot be voted out. The others leave and make a new party.
6. **Blocking needs an account id**, so it works from the lists, not for a stranger met in the game.
7. Poll by `pollSeconds`, and expect 429 on a friend request.
8. Missions for a party (the change to ADR 013 M3).
