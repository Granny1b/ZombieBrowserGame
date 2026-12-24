# ADR 036: The server protects itself, has a number of places, and says how it is

| | |
|---|---|
| **Status** | Accepted (the plan's brief 5, `docs/wave-3.md`) |
| **State** | Built and measured 2026-12-23 on `wave3/server-ops`. Not online |
| **Date** | 2026-12-23 |
| **Deciders** | Project owner. Draft by Claude Code |
| **Roadmap item** | Phase 9: protection, server list, logs and metrics |
| **Supersedes / superseded by** | Adds to [ADR 010](010-persistence.md), [ADR 011](011-saved-characters-in-the-game.md) and [ADR 022](022-developer-dashboard.md) |

## Context

Until now one broken or bad program could send the game server as many messages as it liked, any number of people could come in, anybody who found the page could make an account, and nobody could see how the server had been an hour ago.

## Decision

1. **A client that floods the server is cut off.** More than 300 messages or 64 KB a second, in three checks in a row, one second apart, or on average over 20 seconds.
2. **At most 10 connections from one address, and 24 players** on a server.
3. **An invite code** for new accounts, off until it is set.
4. **A list of servers** for logged-in players.
5. **The game server reports its own numbers** every 15 seconds. The API keeps a day of them, and how long its own answers take, and the dashboard draws both.

## 1. The guard

`FishNetGuard` (server only) with the pure rules in `FloodRule`, `JoinLimits` and `GuardOptions`.

**What an honest player sends**, measured first: 20 fighting bots on Alder Vale with 200 zombies, per client.

| Connection | Messages/s: usual, 99 %, worst second | Bytes/s: usual, worst second | Worst 3 seconds in a row |
|---|---|---|---|
| Good | 34, 44, 46 | 2,367, 3,060 | 43 messages, 2,805 B |
| 60 ± 15 ms each way, 2 % lost | 33, 52, 65 | 2,366, 4,613 | 38, 2,792 B |
| 150 ± 50 ms each way, 5 % lost | 32, 78, 130 | 2,296, 9,196 | 39, 2,869 B |
| Three bots frozen for 2, 5 and 10 s again and again | 33, 42, 44 | 2,349, 3,004 | 38, 2,669 B |
| Frozen, and 2 % lost | 34, 52, 62 | 2,361, 4,497 | 40, 2,838 B |
| UDP | 34, 45, 48 | 2,378, 3,055 | 42, 2,681 B |

- **Three seconds in a row** is what protects honest players. A bad connection that comes back delivers everything it held in one second (130 messages was the worst seen), and that is one bad second. Over any three seconds nobody was above 43, a seventh of the limit.
- **The average over 20 seconds** stops who floods for two seconds, pauses for one and begins again. It allows 6,000 messages in 20 seconds. The worst honest burst, a connection that comes back just before the 60 seconds after which it is dropped, is about 2,600.
- A check that comes late (the server stood still) uses the average over the time since the last one, so a pause of the server makes nobody a flooder.
- **At most 10 connections per address** (an IPv6 network of 64 bits counts as one address). Private addresses have no limit: everybody behind our own proxy or in a container would share one. The proxy hands on the real address. Who is refused for this is told `NotReady`, not that the server is full, and tries again within seconds: after a lost line the old connections still count for a while, and the refused one may be a player whose body stands in the world.
- **24 places.** Admins and a character whose body still stands in the world always get in. The question is asked at the very end of joining, so somebody who is still joining is not counted twice. Who is refused reads that the server is full and is let in by itself once there is room.
- Every limit is an option and 0 switches it off: `-maxPlayers` (or `GAMESERVER_MAX_PLAYERS`), `-guardMessages`, `-guardKilobytes`, `-guardSeconds`, `-guardPerAddress`. A value that cannot be read leaves the normal one and gives a warning.
- `[Guard]` lines say who was cut off and why, with the client's number, never an address. Refusals of a full server are told at most every 10 s. Counters are in the stats line under `guard`.

**Runs against the real server** (the first six done twice, the second time with the finished code; same result):

| Run | Result |
|---|---|
| 20 bots and one flooder (1,000 extra messages a second), 40 s | The flooder was cut off 4 times, once after every new connection. All 20 bots stayed |
| The same with 60 ± 15 ms and 2 % lost | The same: 4 times the flooder, nobody else |
| 20 bots, 150 ± 50 ms, 5 % lost, three of them frozen for up to 10 s | Nobody was cut off |
| 5 bots and one that sends few but large messages (131 KB/s) | Cut off twice, the bots stayed |
| 8 bots on a server with 5 places | 5 played, 3 were told that it is full and kept asking |
| 13 bots from one public address | 10 played, 3 were refused |
| 8 bots with accounts, 6 places, saving to a local API | 6 played; all 851 changes stored, no session left open; status, list and answer times arrived |

**What it does not do.** Who was cut off may connect again and is cut off again three seconds later; there is no list of blocked addresses. Connections that never finish the WebSocket handshake are the proxy's business. In the three seconds the server reads and handles what comes in. Whoever waits for a place asks again every 15 seconds (`ClientJoin.FullServerSeconds`, added when merging; it was 5), and each time the API opens and closes a session before the server says no: a row in the database per try. The server cannot say no any earlier, because only the ticket tells whether it is an admin or somebody whose body still stands.

## 2. The invite code

`REGISTRATION_CODE` in `infra/.env`. With one, making an account needs it (`invite_needed`, `invite_wrong`); logging in never does, so nobody is locked out when it is set or changed. It is compared in constant time, never logged and stored nowhere. Thirty tries per address and hour, counted before the comparison, so the answer after that says nothing about the code. A `change-me` value lets nobody in, because the example file is public.

The code is one for everybody and does not say who invited whom. To stop people who have it, change it.

## 3. The list of servers

`GET /api/servers`, for logged-in players: the runs that are open and not lost, with id, name, map, players and places. Never an address, a run id or a player's name. The API reads the database at most once in three seconds for it. Name and places are settings (`GAMESERVER_NAME`, `GAMESERVER_MAX_PLAYERS`), so the database did not change.

## 4. The server's own numbers

- **One collector, two readers.** `FishNetServerStats` measures every tick once and gives the sample to the log line and to the status, each with its own window. The status never reads a counter that starts over when read, so the log line stays right.
- `POST /api/gameserver/runs/{id}/status` every 15 s over `PlayerServices.RunApi`: players, places, zombies alive, ticks per second, work per tick (middle, 99 %, longest), traffic, memory, saves waiting. **Never over the save journal.** One that is lost is not repeated, and only one is under way at a time. It does not count as a sign of life either: only the journal keeps a run from being lost.
- The API keeps 24 hours in memory, a point for two minutes. A point holds the **worst** of its two minutes, so a short trouble stays visible; traffic is the mean. After a restart of the API the curves begin again: that costs no migration and no disk.
- **How long answers take**, per route as it is written in the code, never the address or the method as it was asked for (an address has ids in it, and strangers could fill the memory with new ones). Middle, 99 % and slowest, for the last hour and the last day, and how many failed. A caller who gave up after 5 s or more (a bug report: 55 s, because a picture on a slow line takes that long) counts as failed, with the time it took. One who hung up sooner, for example by closing the page, is left out. Until 2026-12-24 both were left out, so a hanging database did not show here.
- The dashboard shows both on the page "Server", also while the database is away. A game server from before this ADR sends no status: its stats line is shown as before. An API from before it answers 404: the game server says so once and plays on.
- **Cost per tick: none that can be measured.** 20 bots with accounts, 200 zombies, saving to a local API, three runs each, alternating, with the PC to itself: mean 2.06 ms before (1.95 to 2.25) and 2.01 ms after (1.94 to 2.09), 99 % 3.4 and 3.3 ms, 30 ticks per second in every run. Both builds differ more from run to run than from each other.

## What was left out

Restarting or deploying by a button, bans from the dashboard, a second server, alerts for the new numbers. **The owner decides where alerts go** and enters that address on the VM, because it is a secret (`ALERT_WEBHOOK_URL`, ADR 022).

## How it goes online

API first, then the game server. Neither needs the other to be new, and the web page needs neither. More than 24 bots need `GAMESERVER_MAX_PLAYERS=0` (or `-maxPlayers 0`).
