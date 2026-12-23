# ADR 042: Who plays oddly, and blocks that count in the game

| | |
|---|---|
| **Status** | Accepted (the plan's brief 11, `docs/wave-3.md`) |
| **State** | Built on `wave3/fair-play`. Not online |
| **Date** | 2026-12-23 |
| **Deciders** | Project owner. Draft by Claude Code |
| **Roadmap item** | Phase 10: anti-cheat; Phase 7: friends (blocks) |
| **Supersedes / superseded by** | Adds to [ADR 005](005-weapons-and-combat.md), [ADR 017](017-admin.md) and [ADR 021](021-trade.md). Ends "blocked players" under "Not in this round" of [ADR 016](016-chat.md) |

## Context

The server has always refused shots that break its rules, but it only counted them for everybody together: nobody could see who they came from. And a block set in the menu did nothing in the game: the blocked player's lines still arrived.

## Decision

1. **The server counts per account**, in memory, from its start: shots, refused shots by kind, hits on players, how many in the head and from how far, kills, and how long it was sent more movement than there was time for.
2. **It asks a person to look, and does nothing else.** A `[Suspect] look at this player` line in the log, at most once in ten minutes per account, and "look" beside the name in the admin panel. Nobody is thrown out, slowed down or told.
3. **An admin reads the numbers** of the player chosen in the panel.
4. **A block counts both ways** in the All and Near chat and for trade questions. Not in the party chat, not in fights, not on the map, not for names. Nobody is told.

## 1. The numbers

`ShooterRecord` (server only), kept by the hit validation; `IShooterRecords` is how the admin panel's server reads them. The rules for a hit did not change.

- **By account.** The first shot of a body looks up whose it is, and that is kept until the body is gone. So a shot that is decided after its player left still lands on the right one, and never on whoever gets its number next. A reconnect, a death or another character starts nothing over; only a restart of the server does.
- **A shot is one hit**, however many pellets arrive. Bullets in flight and swings count when they land. Zombies do not count.
- **A shot refused because its shooter had just died** is no refused shot here: that happens to everybody.

| Sign | Limit within ten minutes | Why it can be innocent |
|---|---|---|
| Would have hit where it was not looking | 8 shots | None known; honest programs never do it |
| Its gun did not fire, or had fired that shot already | 30 shots | Lost messages |
| Aimed at where the others were longer ago than its connection explains | 60 shots and 60 % of all | A connection that gets slower or loses packets |
| More movement than there was time for | 200 seconds | A bad connection: seconds at a time |
| Hits in the head | 30 hits on players, 70 % of them | A good player with a slow gun |

**A slow connection is no sign.** The hit rules cover at most 250 ms of delay, so they refuse nearly every shot of an honest player with a steady 400 ms. Such a shot counts as refused, and as "too long ago" only when it is older than the whole measured delay explains; never while the delay is not measured yet.

## 2. Blocks

- **The way:** the API adds the characters of the same run that are apart from this one (`apartFrom`) to what the game server reads every two seconds and at a join, with one question to the database for everybody. `PlayerDirectory.AreApart` answers for two players; one list of the two is enough. Without the API the last known blocks count.
- **Chat:** the server leaves the reader out. The writer sees its own line as always.
- **Trade:** the one who asks reads "waiting for an answer", and the question runs out after the usual time. The other one is shown nothing. So nobody learns of a block by asking. An open question disappears when a block comes. A trade that is under way goes on: both can cancel it.
- **A block does not count in the chat when one of the two is an admin**, in All and Near, both ways. Otherwise somebody could block the admin and then write insults that everybody reads but the admin, and an admin's words would not reach that player; neither would know. For trade questions a block counts for admins too.

## 3. What goes over the wire

Only the admin messages changed (`AdminCodec.Version` 2): a request "I look at this one", and 60 more bytes a second to an admin whose panel is open. Server and web page go online together, the API first.

## Measured

**What it costs the server.** 20 fighting bots, 300 zombies, 55 seconds, three runs each and then three more in the other order, with nothing else running. The step of the server, average of a run in ms:

| | Runs 1 to 3 | Runs 4 to 6, the other order | All |
|---|---|---|---|
| Before | 2.12, 2.12, 2.11 | 2.44, 2.34, 2.24 | 2.23 |
| With the numbers | 2.13, 2.18, 2.15 | 2.57, 2.20, 2.39 | 2.27 |

The difference (0.04 of the 33 ms a step may take) is smaller than that between two runs of the same build. Counting a shot allocates nothing (a test).

**Blocks while two bots play** in the safe zone, on a real server and API. They write every two seconds and trade all the time:

| | What the two heard and did |
|---|---|
| First blocks second | Neither heard another line of the other; the next one was due within four seconds |
| Unblocked | Both heard each other again within two seconds, and began to trade |
| Second blocks first | One line of each still came 1.8 seconds after it or less, then none for 50 seconds. The questions they asked ran out without an answer, and no trade began |
| Unblocked | They heard each other within four seconds and traded again |

A third bot heard both all the time. The server asks every two seconds.

**Ordinary bots and the limits.** 20 bots, 200 zombies, eleven minutes on each connection; on the poor one also a bot that plays at double speed. Most in one ordinary bot over the whole run (the limits look at ten minutes):

| Connection | Not where it looked | Its gun did not fire | Too long ago | Too much movement | Named |
|---|---|---|---|---|---|
| Limit | 8 | 30 | 60 shots and 60 % | 200 s | |
| Good | 0 | 4 | 8 shots, 1 % | 38 s | nobody |
| Slow (200 ms, 2 % lost) | 1 | 5 | 45 shots, 7 % | 47 s | nobody |
| Poor (120 ms, 2 % lost, three bots freeze now and then) | 2 | 17 | 45 shots, 8 % | 80 s | none of them |
| Very poor (300 ms, 5 % lost, the same) | 0 | 0 | 81 shots, 8 % | 39 s | nobody |
| The bot at double speed, poor connection | 0 | 171 | fewer than 31 shots | 503 s | yes |

The nearest an ordinary bot came to a limit was 17 of the 30 shots that its gun did not fire. Head shots were at most 27 % of the hits (limit 70 %).

An earlier run is the reason for the rule on late shots. There the limit was 30 shots and a fifth of all, and the server's cap of 250 ms decided what was too long ago: seven ordinary bots on the poor connection were named.

Bots are not people: how these limits fit real players shows only in play.

## Not in this round

Blocking a stranger from the chat or from a trade question, hiding who is behind a wall, any judgement of how somebody aims, numbers that outlive a restart.
