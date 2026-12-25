# ADR 047: Zombies by danger, lone ones in the woods, safe starts

| | |
|---|---|
| **Status** | Accepted |
| **State** | Built 2026-12-25, not online yet |
| **Date** | 2026-12-25 |
| **Deciders** | Project owner ("higher density in risky areas and less to rare zombies outside points of interest, like in the woods every now and then there is a zombie that scares the players. I want respawns to be at fairly safe spots"). The numbers are Claude Code's |
| **Roadmap item** | Phase 6 spawning by zone |
| **Builds on** | [ADR 032](032-zombie-zones.md) (painted zones; its numbers are replaced), [ADR 008](008-playable-maps.md) (the map's player starts) |

## Context

The zones of ADR 032 had the numbers that the map's own circles gave them, and nobody had tuned them:

- Small quiet places were as crowded as Alder Crossing: 12 zombies per hectare at a lone cabin, 13 in the town centre.
- The three pieces of country with a zone (North wood, East wood, Western pasture) held a crowd. All other country had no zombie at all.
- A player who died came back at any of the 22 starts, whoever or whatever stood there. Four of them lay 42 to 45 m from a crowded wood.

## Decisions

### D1. The danger of a place says how crowded it is

"Spread by danger" in the Zombie Spawn Editor gives every zone its numbers from the tier the map has for it:

| Tier | Zombies per hectare | At least | Full again after |
|---|---|---|---|
| 5 | 17 | 12 | 4 min |
| 4 | 15 | 6 | 4 min |
| 3 | 7.5 | 4 | 5 min |
| 2 | 3.5 | 2 | 7 min |
| 1 | 0.6 | 1 | 10 min |
| woods | 0.6 | 1 | 12 min |
| open country | 0.2 | 1 | 12 min |

Then all are brought to 340 together. A server with another total keeps the shares, as before (Z4); with 300 the dangerous places get about an eighth less than here. The table is only where the button starts from. What counts is what stands in the map's file, and every number there can be changed by hand as before.

### D2. Two zones for all the country between the places

"The woods" (five trees or more within 20 m) and "Open country" cover every walkable cell that had no zone. Not within 90 m of a player start, and not within 40 m of a safe zone's edge. The three old pieces of country keep their zones and get the same treatment. The button paints these two zones anew each time, and says so first.

### D3. Lone ones stay alone

A zone can have a distance (`ApartM`). A new zombie then appears only that far from every other one: 50 m in woods, 70 m in the open. Such a zone needs few places, so the editor looks for one every 20 to 28 m and not for one per cell.

### D4. In the woods they stand beside a tree and wait

A zone can say `Lurks`: its places are right beside a trunk where there is one with room, and its zombies do not wander until they notice somebody for the first time. They notice by the same senses as all others. After that they behave like any other. A client is told nothing about it: it sees a zombie that stands.

### D5. A fairly safe start

On a map with rules (`MapInfo.RandomRespawn`) every start of a life goes through `SafeStarts`: the first one, a respawn, and a saved character whose place is gone. Each of the map's starts gets a number, 1 when everything that is unwanted is far enough away, and less the nearer the worst of it is. One of the best is drawn at random, so nobody can wait at the one they know will come.

| Kept away | Distance |
|---|---|
| a living zombie | 60 m (it sees 25 m) |
| another living player | 90 m |
| the player who killed them | 250 m |
| the edge of a place of tier 3 or more | 90 m |

When no start has all of that, it is the least bad one, never none. The numbers are in `Content/Map/Resources/StartRules.asset`.

Unchanged: a party still begins together (ADR 019), a saved character comes back where it stood, `-spawnNear` for tests, and maps without rules.

## Measured

Random routes from a start to a place of interest, 2400 in a script, straight and at 5 m/s, with the zombies in the open country and in the woods:

| | Zones of ADR 032 | Now |
|---|---|---|
| One comes within 25 m of a zombie | every 2.9 min | every 4.2 min |
| Zombies there | in three crowds, the rest empty | single, at least 50 m apart |

A first version with half as many was one per 8.3 min and too empty.

The file: 5722 places on 32 zones, each tried by a zombie that walked away from it. 920 of the 1068 places in the woods are beside a tree. Using the button twice gives the same file. 17 of the 22 starts are away from every place of tier 3 or more; the other five are used when nothing better is free.

A Linux server in WSL with 340 zombies and 16 bots, 3.5 minutes, 6 of the bots on missions in the dangerous places: 340 of 340 zombies at the start, 33 lives begun, 17 of them respawns. The least safe start had 92 of 100, and the nearest zombie to any of them was 96 m away.

The server's cost, 20 bots in Alder Crossing, 45 s, two runs each on a quiet PC. "Before" is the build of 24 December, one version older than what this replaces:

| | Zombies | Whole tick, ms, p50 / p99 / worst | Data per player, all, kbit/s |
|---|---|---|---|
| before | 300 | 1.98 / 2.71 / 4.76 and 2.17 / 3.72 / 6.50 | 69 and 66 |
| now | 340 | 2.19 / 3.27 / 5.76 and 2.00 / 3.25 / 5.82 | 73 and 77 |

Tests: EditMode 3252 passed, PlayMode 24 passed, none failed. In a browser the new web build joined the new server, began 107 m from the nearest zombie and walked into the woods without errors; it met none on that walk.

## Known limits

- Nobody has played it. Whether one meeting in the woods is a fright or a bore is for a person to say.
- A saved character comes back where it stood, also in the middle of a town.
- A lurking zombie breathes like any other and can be heard from about 30 m.
- Zones the map does not know (somebody painted them) keep their numbers when the button is used, but the total is shared with them.
