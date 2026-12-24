# ADR 038: Guards for missions, and far sight through a scope

| | |
|---|---|
| **Status** | Accepted |
| **State** | Built 2026-12-23 on a local branch, not online |
| **Date** | 2026-12-23 |
| **Deciders** | Project owner (wants dangerous missions to feel dangerous, and scopes that are worth finding). Built by Claude Code |
| **Roadmap item** | Wave 3 thread `special-zombies` ([docs/wave-3.md](../wave-3.md)) |
| **Builds on** | [ADR 006](006-zombies-limb-loss.md) (which zombies a client gets), [ADR 025](025-more-zombies.md) (sleep, 60 per player), [ADR 031](031-weapon-customization.md) and [ADR 034](034-weapon-parts.md) (scopes), [ADR 033](033-thirty-missions.md) |

## Context

A mission could not ask for a zombie of its own, and could not tell whether the one it had asked for was still the same. The artist has finished 30 characters, one per mission place, that nothing used. And a scope of 8x showed an empty field: the server sends players up to 80 m away and zombies up to 40 to 80 m, so whoever stood 150 m away was not there.

## Decisions

### G1. A guard is asked for by the mission's server code and answered with a handle

`ICrowdServer.TrySpawnGuard` finds a place in a ring around the mission's station: ground, room, a real way to the station on the map's paths, at least 20 m from every player, and not where a player could see it appear. It walks to the station and then stands and wanders there like any other. The answer is a `CrowdHandle`: the place in the server's list and the number of that life. Numbers are never used again, so `Lives` cannot take a later zombie in the same place for the guard.

A guard counts in the server's total, up to 32 may go above it, and no zone (ADR 032) refills it. Asking costs a bounded amount per tick (24 looks, 4 ways, for all who ask together); when nothing is found the mission asks again next tick.

### G2. The characters differ in values only, and never appear by themselves

Each is a `ZombieDefinition` with `SpawnWeight` 0 at the end of the catalog: a little more health, a little faster or with better ears. No new behaviour. Their helmets and caps are part of the body, so nothing has to be shot off first: a shot in the head is a shot in the head.

The first ones are those of the missions with the highest risk. Fort Kestrel already has its soldiers.

| Id | Mission (risk) | Health | Armor on the body | Runs | Hears |
|---|---|---|---|---|---|
| `zombie.watch_commander` | Last Dispatch, T01 (5) | 120 | 25 % | 2.7 m/s | half again as far |
| `zombie.cordon_marshal` | The Wrong Lane, 07 (5) | 120 | 25 % | 2.7 m/s | as usual |
| `zombie.floor_manager` | Shutter Time, 24 (5) | 140 | none | 2.8 m/s | half again as far |
| `zombie.freight_auditor` | Bonded Cargo, 06 (4) | 120 | none | 2.4 m/s | half again as far |
| `zombie.bridge_guard` | No Through Road, 14 (4) | 120 | 20 % | 2.4 m/s | as usual |
| `zombie.isolation_orderly` | Cold Chain, 18 (4) | 120 | none | 2.8 m/s | as usual |
| `zombie.flashover` | Black Start, 23 (4) | 130 | 15 % | 2.4 m/s | as usual |
| `zombie.salvage_diver` | Salvage Rights, 25 (4) | 160 | none | 2.2 m/s | as usual |
| for comparison: `zombie.infected` | everywhere | 100 | none | 2.4 m/s | as usual |

### G3. The look is a plain local copy

The artist's characters use a blood shader with a second texture and a second set of UVs, for which the page would have to load both. `ZombieGuardLook` makes a local copy with the ordinary Lit material and the same picture, and with meshes that hold only what that draws. All characters share one material. The copy is in `Assets/AssetRegistry/Local`, like all bought art outside git; without it the grey-box zombie is drawn. **They have no blood on their clothes any more.** Blood from hits is something else and is still there.

### S1. Far sight is one rule for players and zombies

While a living player aims with a sight that magnifies 4 times or more, the server also sends who stands up to 160 m away and up to 12 degrees to each side of where the player looks, measured from above. Whoever was seen is still sent for 3 s after leaving that. `Net/ScopeSight.cs` holds the rule and nothing else does; `SightZoom` is the one place that asks how much the sight on a weapon magnifies, whether it came with the weapon or was fitted. It keeps nothing, so weapon numbers that are exchanged when a server starts (ADR 040) count at once. The server takes weapon, parts and aiming from its own state of the player, never from a message. Today that is the long scope only (4x and 8x, standard on the sniper rifle); the 2.5x one stays as it was.

12 degrees is more than the round picture of a 4x scope shows (about 8), so a slow turn never makes somebody pop up inside it.

**The direction is the server's own** (`Net/ScopeView.cs`). What a client sends as its look can jump in every tick, and a changed client could have looked round in a full circle while its picture stood still. So the server turns a direction of its own after the player's look:

| | |
|---|---|
| opens after | 10 ticks (0.33 s) of aiming with a steady look |
| follows while aiming | 60 degrees per second; a sprinting player 80 m away crosses at 5 |
| follows while not aiming | 180 degrees per second, so that somebody who turns round and then aims does not wait |
| closes when | the look is more than 4 degrees ahead (12 minus the 8 of the picture); opens again 10 ticks after it caught up |
| opens at once | in the last two directions in which it was open, for 3 s: who looks away for a moment and back loses nobody |
| players held only by the 3 s | at most 4 |

A quick move onto somebody in the picture closes it for about half a second; the 3 s keep them there.

### S2. Zombies: at most 20 of the client's 60 places

Those only the scope sees get up to 20 places and never more than a third of them, the ones it looks at now first, then the nearest. The nearest around the player keep the other 40. Sleeping zombies in the cone are woken first; they sleep again when nobody has them. No new zombie and no guard appears where an open scope looks with a free line, also beyond the 120 m that count without one (`ZombieSpawnRules.InView`).

### S3. Players: a new observer condition

`PlayerSightCondition` is FishNet's distance condition plus the rule. It sits in the same asset, so no prefab and no scene changed. FishNet asks about twice a second, so a player far away shows up within about half a second.

### S4. Hit rules stay

Only what a client was sent can be hit, checked by the server as before.

### S5. Without a scope nothing changes

No message, no field and no version changed. A client without a scope gets the same bytes as before (`WithoutAnybodyInIt_NotOneByteChanges`).

## Statistics

The crowd's part of the stats line has `guards`, `guardsNoPlace` and `scoped` (zombies sent because of a scope, summed over `setUpdates`).

## Measured

**The page** (Brotli, everything a browser downloads for the island, before the merge with the rest of round 2):

| | Bytes | More than before |
|---|---|---|
| before | 89,461,617 | |
| with the Watch Commander | 90,028,127 | 0.57 MB |
| with all eight | 92,662,848 | 3.20 MB (4 were allowed) |

**Speed** (`tools/bench`, 1920 x 1080, 3 rounds, milliseconds per picture; two runs of the same page differ by up to 5 %):

| | before | one | eight |
|---|---|---|---|
| town, no zombies | 2.55 | 2.55 | 2.61 |
| town, 40 | 5.41 | 5.34 | 5.26 |
| town, 80 | 7.23 | 7.34 | 7.00 |
| mall, 40 | 6.78 | 6.86 | 6.71 |
| open field, 40 | 6.88 | 7.07 | 6.77 |

No difference that can be measured. The page uses 13 to 15 MB more memory (645 to 658 MB with 80 zombies in the town).

**Far sight at a round trip of 60 ms** (WSL, a network of its own with 30 ms each way; bots that stand still, aim and shoot only at players that the scope brought; two runs, 9 minutes):

| | |
|---|---|
| shots at players 94 to 153 m away | 23 |
| a hit on the shooter's screen and on the server | 22; in the last one another bot had killed the target while the bullet flew |
| of those at a player who had just appeared (first 3 ticks) | 15 of 15 |
| looked 90 degrees away for 2 s and back: the player was there all the time | 12 of 12 |
| looked away for 5 s: the player was gone after | 1.0 to 3.3 s |

**Load** (1000 zombies, 20 bots in the open country, 150 s, two runs each, the PC quiet, no delay):

| | nobody aims from afar | 5 of 20 aim |
|---|---|---|
| server tick, middle / 99 % | 2.10 / 3.52 ms | 2.06 / 3.50 ms |
| working out who gets which zombie, mean / 99 % | 0.064 / 0.106 ms | 0.077 / 0.155 ms |
| sent to each player, mean | 55 kbit/s | 58 kbit/s |
| zombies in a sniper's set only because of the scope, mean | | about 2.5 |

The difference in kbit/s is as large as that between two runs of the same kind (54 and 57).

**Guards** (all 75 steps of the missions on the island): each got a guard, after 0.03 s of asking in the middle; the slowest question took 2.8 ms; it walked for 34 s in the middle and 110 s at most, and all arrived.

## Known limits

- Walls do not count: a changed client that aims gets who stands behind a hill or a house in front of it, up to 160 m away, as it always got everybody within 80 m. It can turn that at 60 degrees per second like anybody, so in 3 s it has looked at up to 150 degrees, with at most 4 players it no longer looks at. Jumping from one direction to the next shows it one cone at most. It cannot shoot through walls with that.
- Idle zombies beyond 80 m move in long steps (ADR 025). One that is hit from afar shows the hit at once, but turns or runs up to 0.4 s later.
- Each of the eight missions in G2 calls its own guard once, when only its last step is left (ADR 039 G13), so that it can be at the last place before the player. It walks 34 s in the middle and up to 110 s, so a quick player may be done first.
- Nobody has played it: how strong each guard is, and whether 160 m is right, is for the owner to say.
- The sniper's bullet needs a third of a second for 150 m. The run above has targets that stand still; bots do not aim ahead of a moving one, so nothing was measured for that. In the load runs most shots of the bots at walking players missed.
- With 1000 zombies in the open country a scope brought two or three more, so the 20 places were never needed there; a test fills them.
- The sizes and speeds of the page were measured before the merge with the rest of round 2.
