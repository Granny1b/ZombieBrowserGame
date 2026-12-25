# ADR 032: Painted zombie zones and the Zombie Spawn Editor

| | |
|---|---|
| **Status** | Accepted |
| **State** | Online since 2026-12-24. Its numbers and the empty country between the zones were replaced by [ADR 047](047-zombies-by-danger-and-safe-starts.md) |
| **Date** | 2026-12-23 |
| **Deciders** | Project owner (wants better tools in Unity). Built by Claude Code |
| **Roadmap item** | Phase 6 "Zombie Spawn Editor", wave 3 thread `zombie-zones` ([docs/wave-3.md](../wave-3.md)) |
| **Builds on** | [ADR 025](025-more-zombies.md) (refill, out of sight), [ADR 012](012-content-editors.md) (the tools), [ADR 008](008-playable-maps.md) (the map is generated and not in git) |

## Context

The server took a random one of the map's 906 ground points for every zombie. So how many live somewhere followed from the number of points the map generator had made there, nobody could change it without code, and a place that players had emptied filled up anywhere on the island.

## Decisions

### Z1. One file per map, outside its scene

`Content/Zombies/Maps/<map>.asset` (`ZombieZoneLayout`): the zones (id, name, colour, number alive, how many come back per minute, kinds with weights), a painted grid of 8 m cells with one zone per cell, and the checked places where a zombie can appear, about one per cell. The cell under a place says which zone it belongs to, so painting a cell with another zone needs no new place. Names and numbers only: it can be in git although the map cannot.

### Z2. A place is good when a zombie has walked away from it

A place needs ground, room for the body, height above the water, no safe zone, 45 m to every player start, and a way on the map's paths to one of the three nearest player starts. Then the editor puts a real zombie there (the server's own code) and calls it along that way: it must get 5 m away. That last step found 6 of 5279 places that had passed all the others. `ZombieZoneMapTests` walks from every place again, to other goals.

### Z3. The tool: Tools > Zombie Spawn Editor

A brush in the Scene view (Ctrl rubs out, Esc stops), the list of zones, the fields of one zone, a heat map (zombies one can expect within 40 m of a place, for a chosen total) and a list of problems in words. Every change is saved at once and Ctrl+Z takes it back, as in the Loot Editor. "Start from today's zones" fills it from the zones the map has itself: the same circles and kinds, 150 zombies spread by tier times size, at least one each. The committed file was made that way and nothing in it was tuned by hand.

From high up the island's fog would hide it, so the window switches off the fog of the Scene views while it is open. The map's paths are loaded only while places are being checked, because Unity draws loaded paths over the whole view.

### Z4. The total stays with the server, the zones share it

`GAMESERVER_ZOMBIES` is the number, as before. Each zone gets the share its number has of the layout's sum, to whole zombies that add up exactly. A zone whose places are all blocked leaves its share to the others.

### Z5. A zone comes back at its own rate

A dead zombie leaves a gap in the zone it was made for, wherever it died. Once per tick at most one zombie appears: in the zone that misses most, of those whose own rate says it is time. The rate grows with the total, so a cleared zone is full again after the same time on every server. There is no store of missed turns. The server's own limits still count: `-zombieRefill` (6 per second), and the total, which also counts zombies of no zone, for instance ones that a mission called.

**The default is 5 minutes from empty to full.** Before, the map refilled at up to 6 per second, but anywhere. The same speed inside one zone would fill a town again within half a minute of being cleared.

### Z6. The rules for appearing are unchanged

Not within 45 m of a player, not where a living or dead one could see it within 120 m, not in a safe zone. A zone that is short of zombies and finds no place because of players says "waiting" in the statistics and tries again after a second at the earliest.

The server has only 6 turns a second for all zones, and each try looks along the eyes of all players. So each turn first looks at one zone whose last try failed, the one tried longest ago, and when that fails again the same turn goes to the zone that misses most of the others: two tries at most. Otherwise six large zones with players in them would use up every turn, and no other zone would come back (found in the review; `ManyBlockedZones_LeaveTheServersTurnsToAFreeOne`).

### Z7. Only servers have it

It says where zombies are. `ZombieZoneSceneProcessor` puts it into the scene of a server build and of play mode, and takes it out of a client's. `ZombieZoneBuildCheck` looks at what was packed and fails a client build that holds one. The check of a place is in the server's assembly, behind `IZombieServer.CanStand`: a client build that asks Unity's navigation anything would carry that whole module in its download. A broken layout stops a server build, like broken loot.

### Z8. A map that changed

The file remembers a fingerprint of the map: every solid thing, the terrain, the zones and the player starts. The window says when it is another one, and "Check the places" tries every place again and replaces the bad ones. A server does not stop: when it starts it looks at every place (ground, room, paths, safe zone), leaves out the blocked ones and says how many.

### Z9. The way back

A map without a layout plays exactly as before: the old way of choosing a place is still there. `-zombieZones 0` in `GAMESERVER_ARGS` does the same on a server that has one, without a build.

## Statistics

The crowd's part of the stats line has `zonesMissing` and `zonesWaiting` in every line and once a minute `zones`: `{"alder-crossing":[34,35],"freight":[2,7,"waiting"],...}` (living, wanted). `-zombieZoneStats S` changes the minute. `tools/zombie-load.py --zones` prints them.

## Measured

Linux server build in WSL on the owner's PC, 20 bots, the same build with the zones and without them (`-zombieZones 0`), one run of about half a minute each where nothing else is said, with nothing else running on the PC. Differences of this size between single runs are chance, not a gain.

| Players | Zombies | Zones | Alive at the end | Whole tick, ms, p50 / p99 / worst | Zombies' part, ms, mean / p99 |
|---|---|---|---|---|---|
| in Alder Crossing | 500 | off | 500 | 2.17 / 3.56 / 5.41 | 0.57 / 1.80 |
| in Alder Crossing | 500 | on | 483 | 2.20 / 3.08 / 4.93 | 0.53 / 0.74 |
| over the island | 500 | off | 500 | 1.96 / 3.63 / 5.82 | 0.57 / 2.08 |
| over the island | 500 | on | 492 | 1.92 / 3.41 / 4.79 | 0.50 / 1.89 |
| in open country (Western pasture), 60 s | 500 | off | 500 | 1.94 / 3.19 / 10.60 | 0.32 / 0.53 |
| the same | 500 | on | 484 | 1.91 / 3.06 / 12.92 | 0.30 / 0.65 |
| the same, again | 500 | on | 481 | 2.03 / 3.33 / 15.95 | 0.28 / 0.48 |
| in Alder Crossing, 90 s | 150 | on | 148 | 1.86 / 2.60 / 5.95 | 0.21 / 0.34 |

- The limit was a p99 below 10 ms with 500 zombies: the highest is 3.6 ms. Single worst ticks of 11 to 16 ms were there in open country, with the zones and without.
- In both runs listed zone by zone (players in Alder Crossing, 500 and 150 zombies) all 30 zones began with exactly their share, and the 29 without players kept it. Alder Crossing went from 117 to 98 and from 35 to 30: players killed faster than its five minutes allow.
- Before, every gap was closed at once somewhere on the island, so the total stood at 500. Now it is a little lower while players fight. That is Z5 at work.
- With all 20 players in the open Western pasture that zone said "waiting" in 10 and 11 of the lists of the two runs, and went from 13 to 1 and 2 zombies.
- A first run there, while the PC was also doing other work, had a p99 of 84 ms and 28.7 ticks a second. The three quiet runs above did not repeat it, so it is taken as the PC's load and not the zones'.
- Real builds: the server's holds the layout, the Windows client's does not. The check looked at 7 packed files there, and a search of the finished client for the layout's fingerprint found nothing. No browser build was made for this.
- The places: 5279 in 5462 painted cells. Of the map's own 906 ground points 895 pass the same checks.
- Expected zombies within 40 m, at 150: 3.9 at the most, in the heat map.
- A brush stroke with its checks and saving takes 0.17 to 0.24 s.

## Known limits

- Nobody has played it. How dangerous each district should be and how fast it comes back is for the owner to say; the file has defaults.
- A zombie belongs to its zone also after it followed a player somewhere else. Until it dies its zone counts it.
- With the players in one town and everything there dead, fewer zombies live on the island than the server is set to, until they leave or go out of sight.
- One place per 8 m cell: a stair or a small room may have none.
- The tool was used through scripts and looked at in pictures; nobody painted with a real mouse yet.
