# ADR 025: More zombies on the server and the wire

| | |
|---|---|
| **Status** | Accepted |
| **State** | Built 2026-12-22 and 23 on a local branch, not online. The lead raised the limits that players notice from 40 per player and 8 new at a time to **60 and 12** on 2026-12-23, after the [common measurement](../next-wave.md); the table below was made with the old ones |
| **Date** | 2026-12-22 |
| **Deciders** | Project owner (wants many more zombies while the web client stays smooth). Built by Claude Code |
| **Roadmap item** | Next wave, thread 1 ([docs/next-wave.md](../next-wave.md)) |
| **Changes** | [ADR 006](006-zombies-limb-loss.md) Z5 and Z6: the 40 m rate limit, the channel, the byte layout, the respawn |

## Context

The live server keeps 150 zombies and sends each player at most 40. Dead ones came back one every 2 s for the whole server, so a fight emptied the map. The code allowed at most 500, and nobody knew what those would cost. It allows 1000 now.

## Decisions

The owner's rule for all of it: highly optimized, but not at the cost of how the game plays. A zombie that is after somebody, or near enough to see somebody, moves and reacts at the rate it always had, and hits are decided by the same numbers. Only idle, far and sleeping ones save.

### H1. The server says what the crowd costs

The stats line has the crowd's time per phase (mean, p99, max over the interval), the time of a shot's rewind and of a waiting shot's arrival, crowd bytes per client and second, how often the limit per client binds and how many it leaves out, ways that waited for their turn, the target and failed spawns. `-zombiesPerClient` and `-zombieEntersPerUpdate` are launch options (40 and 8). `tools/zombie-load.sh` runs a server with bots, `tools/zombie-load.py` makes the table below.

### H2. The crowd is refilled at a rate

`-zombieRefill N`, default 6 per second, at most one per tick, evenly. No store of missed turns, so there is no burst after a quiet time. The distance to players (45 m on a map) and the safe zones are as before. Because it happens more often now, a replacement on a map also never appears where a living or dead player has a free line of sight to it within 120 m, the farthest a client is sent zombies. `-zombieRespawn S` still works and means one every S seconds. The index space holds all corpses that can lie there at that rate.

### H3. The rewind blends only what a shot comes near

A fractional rewind blended all poses of the crowd and asked for each one whether the shooter's client had it. Now only feet and body are blended for all, the bounding sphere is tested first, then the filter is asked, then the rest of the pose is blended. The numbers are the same bit for bit (`ZombieRewindTests` compares with the plain way). A body that came or went no longer makes every body after it a search.

### H4. "Can it walk straight there?" is remembered

A wanderer keeps a yes for 30 ticks and a no for 6, and asks again when its goal changed or it no longer gets on. One that is after a player asks at every decision, as before.

### H5. One frame per tick for browsers

On WebSocket connections the crowd message goes on the unreliable channel, which is the same reliable and ordered socket, so it shares a frame with the player states. UDP connections keep the reliable channel: there a lost message would never be made up for.

### H6. Three shared rates

A zombie that is after somebody: every 3 ticks with a player within 40 m, every 6 beyond, as before. An idle one: every 3 ticks with a player within 40 m, every 6 beyond, both as before, and every 12 beyond 80 m (`Rare`). It takes only straight walks in long steps: a turn is always made in steps of 3 ticks, so a walk looks the same through a scope.

Two savings are built and left off, because they saved nothing that could be measured and make an idle zombie turn or run later after a hit (damage always counts at once): `-zombieFastRate 25` starts the 6-tick rate at 25 m (up to 0.17 s instead of 0.07 s), `-zombieRareRate 40` starts the 12-tick rate at 40 m (up to 0.37 s instead of 0.17 s). The rate stays the same for every client, because the server's history has one path per zombie. A long step is walked in two halves, so slopes and steps stay climbable.

### H7. A shorter wire format (version 3)

Members are sent in ascending order as gaps. A move is 4 to 5 B instead of 7: gap 1 B, flags with the form of the step 1 B, yaw only when it changed, a step of 0, 2 or 3 B. Leave 1 B, event and confirm 4 B. The tick stays 4 B: a shorter one needs a memory on both sides that can disagree, for 0.7 kbit/s.

### H8. Zombies nobody is near sleep

One without a target, a sound, a goal or an attack, that no client has, with no player and no client's place within 130 m for 5 s (a new one: 5 s after it appeared, so that two at one place step apart first), sleeps: no decisions, no pose in the history, not looked at for anybody's set. 130 m is more than the farthest a client is sent (84 m along each axis) and what a player runs until it looks up again (once a second). A sound, a hit or somebody near wakes it. One that woke is in the history from that tick on and can enter a set only after that, so there is never a drawn zombie that cannot be hit.

Zombies that push each other apart are found with a grid of 2 m cells instead of comparing everybody with everybody.

## Measured

Linux server and 20 bots on the owner's PC in WSL with nothing else running, 2026-12-23, map Alder Vale, 30 s each after 10 s, all 20 bots connected in every run. Bots walk and shoot by chance, so two runs of the same build differ by some tenths of a ms and 1 to 2 kbit/s: only large differences mean something.

All bots around one town (Alder Crossing, within 60 m):

| Build | Zombies | Per player | Tick p50 / p99 / worst, ms | Crowd mean / p99, ms | Shot mean / p99 | Crowd kbit/s mean / p99 | Segments/s | Limit binds | Ways that waited | Hits agreed |
|---|---|---|---|---|---|---|---|---|---|---|
| Before (step 1) | 150 | 40 | 2.21 / 3.65 / 5.23 | 0.57 / 1.35 | 41 / 116 us | 4.6 / 6.6 | 46 | 0% | 0 of 250 | 215 of 216 |
| Before | 291 | 40 | 3.25 / 5.00 / 6.00 | 1.51 / 3.02 | 69 / 247 us | 9.0 / 13.5 | 46 | 0% | 0 of 675 | 267 of 267 |
| Before | 493 | 40 | 4.85 / 6.75 / 8.37 | 3.17 / 4.69 | 128 / 361 us | 17.0 / 21.9 | 46 | 59% | 3 of 1163 | 319 of 320 |
| Before | 492 | 60 | 4.78 / 6.63 / 7.60 | 3.10 / 4.57 | 127 / 428 us | 20.2 / 27.1 | 46 | 12% | 5 of 1215 | 284 of 285 |
| Before | 486 | 80 | 4.90 / 7.15 / 8.35 | 3.22 / 4.92 | 137 / 370 us | 23.3 / 30.5 | 45 | 0% | 29 of 1550 | 306 of 306 |
| + H2 to H4: refill, shots | 500 | 40 | 4.74 / 6.91 / 8.05 | 3.09 / 4.69 | 106 / 297 us | 15.1 / 22.0 | 44 | 60% | 2 of 1037 | 286 of 287 |
| + H5: one frame | 500 | 40 | 4.77 / 6.61 / 7.47 | 3.15 / 4.60 | 105 / 388 us | 14.8 / 20.9 | 36 | 65% | 4 of 1002 | 278 of 278 |
| + H7: wire version 3 | 500 | 40 | 4.60 / 6.55 / 7.25 | 2.87 / 4.51 | 115 / 410 us | 11.6 / 15.7 | 37 | 64% | 7 of 1227 | 304 of 304 |
| + H8: sleep, grid | 500 | 40 | 2.25 / 3.01 / 5.30 | 0.61 / 0.82 | 44 / 96 us | 11.4 / 15.5 | 36 | 60% | 4 of 935 | 314 of 317 |
| After | 150 | 40 | 1.89 / 2.72 / 5.42 | 0.23 / 0.40 | 27 / 109 us | 4.0 / 5.4 | 36 | 0% | 0 of 180 | 188 of 189 |
| After | 300 | 40 | 1.96 / 2.77 / 4.79 | 0.32 / 0.47 | 31 / 129 us | 5.6 / 7.5 | 37 | 0% | 0 of 297 | 252 of 253 |
| After | 500 | 40 | 2.18 / 2.93 / 4.09 | 0.51 / 0.75 | 46 / 177 us | 10.1 / 13.7 | 36 | 38% | 0 of 520 | 212 of 212 |
| After, 6 ticks from 25 m (off) | 500 | 40 | 2.24 / 3.30 / 4.61 | 0.56 / 0.80 | 50 / 179 us | 10.8 / 14.7 | 36 | 68% | 0 of 606 | 366 of 366 |
| After, also 12 ticks from 40 m (off) | 500 | 40 | 2.21 / 3.66 / 4.81 | 0.60 / 0.84 | 47 / 187 us | 11.7 / 15.9 | 37 | 57% | 1 of 764 | 344 of 344 |
| After, 6 ticks from 25 m | 500 | 60 | 2.31 / 3.18 / 4.79 | 0.65 / 0.90 | 54 / 197 us | 14.1 / 20.9 | 35 | 48% | 0 of 854 | 169 of 169 |
| After, 6 ticks from 25 m | 500 | 80 | 2.21 / 3.88 / 4.35 | 0.55 / 2.10 | 43 / 152 us | 10.7 / 14.0 | 38 | 0% | 0 of 687 | 348 of 349 |
| After, 6 ticks from 25 m | 1000 | 40 | 2.68 / 3.62 / 5.46 | 0.98 / 1.39 | 74 / 284 us | 14.1 / 18.5 | 36 | 100% | 16 of 1389 | 257 of 257 |
| After, 6 ticks from 25 m | 1500 | 40 | 3.36 / 5.45 / 8.23 | 1.71 / 3.30 | 87 / 232 us | 15.5 / 20.8 | 36 | 100% | 969 of 4052 | 450 of 450 |

All bots spread over the island, the hard case for H8:

| Build | Zombies | Per player | Tick p50 / p99 / worst, ms | Crowd mean / p99, ms | Shot mean / p99 | Crowd kbit/s mean / p99 | Segments/s | Limit binds | Ways that waited | Hits agreed |
|---|---|---|---|---|---|---|---|---|---|---|
| Before | 494 | 40 | 4.45 / 6.21 / 7.76 | 3.02 / 4.67 | 55 / 137 us | 2.7 / 7.4 | 37 | 0% | 0 of 829 | 83 of 83 |
| After | 500 | 40 | 1.91 / 3.58 / 5.08 | 0.57 / 2.03 | 35 / 54 us | 2.5 / 5.2 | 32 | 0% | 1 of 631 | 95 of 95 |
| After | 1000 | 40 | 2.34 / 3.60 / 6.72 | 0.88 / 2.09 | 61 / 99 us | 3.4 / 8.0 | 32 | 2% | 0 of 738 | 132 of 132 |

What it shows:

- 500 zombies had a tick p99 under 10 ms on this PC before too. What the work gives is room: the crowd's share of a tick went from about 3.2 to 0.5 ms with everybody in one town.
- With the players spread out the saving is nearly the same: 187 of 500 and 384 of 1000 zombies are awake.
- The rows from "wire version 3" to "sleep, grid" had both savings on that are off now. The defaults of today (40 m, 80 m, at most 1000) were set after the runs, by constants only; the row "After, 500, 40" and the island rows ran with exactly these rates by launch option.
- H8 is by far the largest saving. Comparing everybody with everybody to push them apart was 1.9 of the 3.2 ms.
- The sending rates of H6 save nothing here that can be told from chance.
- Segments per second are counted on the PC's own loopback, without TLS and the proxy; on a real line TCP may already have joined some of the two frames, and H5 gives less.
- Not measured: the live server, whose processor is slower, with real browsers.


## Known limits

- A zombie woken by a respawn or a teleport appears up to 3 ticks (0.1 s) later than one that was awake.
- The map has 906 places for zombies. With more zombies than that, two start at the same place and walk apart.
- At 1500 zombies the tick still kept its time, but a quarter of the path requests had to wait for their turn, so 1000 is the most that is allowed.
- Replacing dead ones out of sight means that a cleared place refills from behind walls and hills, or from farther off, not in the open.
- A pack that chases one player costs the same as before: those never sleep.
