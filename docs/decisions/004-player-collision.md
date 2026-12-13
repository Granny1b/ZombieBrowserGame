# ADR 004: Player-vs-player collision: soft separation, pushed on the server

| | |
|---|---|
| **Status** | Proposed. The owner chose option (c) on 2026-12-13 (decision D2 of [ADR 003](003-third-person-character.md)); the project owner sets `Accepted` (see [README.md](README.md)). |
| **Date** | 2026-12-13 |
| **Deciders** | Project owner (Sam). Research and draft by Claude Code. |
| **Roadmap item** | Phase 2 (third-person character); roadmap section 10 risk "Corrections when players touch" |
| **Supersedes / superseded by** | none |

**How to read this document.** Statements with a link are facts from that source, checked on 2026-12-13. Several sources about other games are community docs, forum threads and press coverage; they are marked **(anecdotal)** and only show what players and developers report, not how those games are built. Statements marked **Judgement:** are opinion.

## Context

ADR 001 (spike M5) found that every touch between two players causes a correction: the owner's CharacterController collides with remote players drawn about 3 ticks (100 ms) plus half the round trip in the past, while the server collides with their current positions. In the 20-player run, 47 of 48 logged corrections over 5 cm had another player within 3 m, up to 0.83 m. The result also depends on the order in which the server simulates players, because `CharacterController.Move` runs one player after another. ADR 001 section 11 asked for a decision in Phase 2.

The game is a persistent, Infestation-style looter shooter: strangers meet at spawns, safe zones, doors and loot rooms (roadmap section 1).

## Requirements

| # | Requirement | Weight |
|---|---|---|
| G1 | Server authoritative: the client never decides where another player blocks it | Gate |
| R1 | Few and small corrections when players touch (prediction quality) | 5 |
| R2 | No griefing by body-blocking doors, corridors or safe-zone exits | 4 |
| R3 | Players do not stand inside each other for long (readability, hitbox ambiguity) | 3 |
| R4 | Cheap on the server (20 players, later 150+ zombies) | 3 |
| R5 | Reusable for player x zombie later | 2 |

## Options

### (a) No player collision

Players are on a `Player` layer and Player x Player is turned off in the layer collision matrix. Unity documents that ignoring a layer pair makes the physics system ignore all collisions between colliders on those layers ([Physics.IgnoreLayerCollision](https://docs.unity3d.com/ScriptReference/Physics.IgnoreLayerCollision.html)); a forum answer reports that it stops CharacterController-vs-CharacterController blocking ([Unity Discussions](https://discussions.unity.com/t/how-to-get-a-character-controller-to-not-collide-with-certain-objects/86489), **(anecdotal)**). Prediction is then exact with respect to other players, but players can stand inside each other indefinitely. Large online games are reported to reduce or remove player collision to stop crowding at entrances: The Division's safe-house body-blocking ([TweakTown](https://www.tweaktown.com/news/50935/division-huge-problem-player-crowding/index.html), [Gameranx](https://gameranx.com/updates/id/42804/article/frustrated-by-body-collision-issues-in-the-division-heres-a-fix/), both **(anecdotal)**), and Fortnite Creative exposes a "disable player collision" setting ([Epic docs](https://dev.epicgames.com/documentation/en-us/fortnite/player-settings-in-fortnite-creative)).

### (b) Hard collision on the server only, not predicted

The client ignores remote players and the server resolves contact. Every touch becomes a correction at least as big as today, because the client never expects the block, and the result still depends on the server's processing order. It keeps body-blocking. **Judgement:** worse than (d) for feel, with no benefit.

### (c) Soft separation

Hard collision is off as in (a). Instead, a speed-capped horizontal push away from nearby players is added to the displacement before `CharacterController.Move`, so a push can never move anyone through level geometry. The push is computed from every player's position at the start of the tick, so it is symmetric and independent of the processing order. Step 1 runs it on the server only; the owner is then corrected by at most about push speed x round trip (1.2 m/s x 0.1 s = 12 cm, hidden by the tick smoother). Step 2 (optional) predicts it from the remote poses the client draws. Valve's Source engine replaces hard collision between players and moving physics objects with a distance-based push for the same prediction reasons ([Alternate Multiplayer Physics](https://developer.valvesoftware.com/wiki/Alternate_Multiplayer_Physics)); forum threads describe the same idea for characters in Unreal and Panda3D ([Unreal forum](https://forums.unrealengine.com/t/making-character-collision-force-based-rather-than-collision-based/66997), [Panda3D forum](https://discourse.panda3d.org/t/soft-collisions-for-characters-bullet-physics/13142), both **(anecdotal)**).

### (d) Hard collision on both sides (today)

Contact always mispredicts (ADR 001 M5), and the result depends on server order. It allows full body-blocking. Round-based shooters keep solid players: Counter-Strike's teammates are solid by default (`mp_solid_teammates`, [community command reference](https://totalcsgo.com/commands/mpsolidteammates), **(anecdotal)**), and players ask for less collision even there (Valorant, XDefiant, CoD Vanguard: [FandomWire](https://fandomwire.com/?p=728874), [CharlieIntel](https://charlieintel.com/xdefiant/xdefiant-players-call-for-common-sense-change-to-infuriating-collision-system-328089), [Upcomer](https://upcomer.com/vanguard-players-are-asking-sledgehammer-to-remove-player-collision/), all **(anecdotal)**).

No primary source was found on how PUBG, DayZ, Fortnite Battle Royale, Overwatch or Halo implement networked player collision; this ADR makes no claim about them.

## Comparison

Scores are **Judgement:** (0 = fails, 3 = best).

| Option | G1 | R1 (5) | R2 (4) | R3 (3) | R4 (3) | R5 (2) | Weighted |
|---|---|---|---|---|---|---|---|
| (a) none | 3 | 3 | 3 | 0 | 3 | 1 | 15+12+0+9+2 = 38 |
| (b) server only, hard | 3 | 0 | 0 | 3 | 2 | 1 | 0+0+9+6+2 = 17 |
| (c) soft separation | 3 | 2 | 3 | 2 | 3 | 3 | 10+12+6+9+6 = 43 |
| (d) hard, both sides | 3 | 0 | 0 | 3 | 2 | 1 | 0+0+9+6+2 = 17 |

## Decision

**(c) Soft separation, step 1: server-only push, not predicted.**

- Layers (`ProjectSettings/TagManager.asset`, `Game.Net.GameLayers`): 6 `Level`, 7 `Player`, 8 `Zombie` (reserved; the load dummies use it now). The player prefab is on `Player`; grey-box level geometry is on `Level`.
- Layer matrix (`ProjectSettings/DynamicsManager.asset`): Player x Player **off**; every other pair stays on. `LayerSetupTests` fails if that changes.
- Level probes use `GameLayers.LevelMask` (Level, plus Default during the transition) with `QueryTriggerInteraction.Ignore`: the camera sphere cast now, the stand-up, vault and shot-occlusion probes later. They never see players.
- Push (`Game.Player.SoftSeparation.Compute`, pure): for each other player within `PushRadius` horizontally (and within `PushHeightRange` vertically), push straight away from it with weight `1 - distance / PushRadius`; the sum times `MaxPushSpeed` is capped at `MaxPushSpeed`. Two stacked players (distance under 1 mm) separate in a fixed direction per pair of ids. Values in `CharacterMovementDefinition`: `PushRadius` 0.9 m, `MaxPushSpeed` 1.2 m/s, `PushHeightRange` 1.8 m.
- Server (`FishNetPredictedMotor`): before each player's step, the neighbours are the other players' poses recorded after the previous tick (the same quantized feet that go into the hitbox history and the broadcast), sorted by id, so neither the simulation order nor the spawn order matters. The push is added to the walk velocity inside `PlayerMotorSimulation.Step`, before `body.Move`. The owner passes zero.

## Consequences

- **Griefing:** nobody can permanently block a door, corridor or safe-zone exit; a player standing in a doorway is pushed aside at 1.2 m/s at most. **Judgement:** if holding a door is wanted later, make it a mechanic (a barricade item), not player collision.
- **Corrections:** the up-to-0.8 m contact corrections should disappear; what remains is at most about push speed x round trip. The existing `[Bot] correction ... nearest other player` lines measure it.
- **Overlap:** two players walking into each other at run speed (4.5 m/s) pass through each other; the push only separates them once they slow down or stop. That is accepted.
- **Hit validation** is unaffected: hitboxes are analytic capsules, not the CharacterController. Briefly overlapping players are both hittable; the first capsule along the ray wins.
- **Camera** no longer pops in when someone walks behind you (players are not in `LevelMask`).
- **Server cost:** one pass over the spawned players per player per tick (about 400 distance checks at 20 players); no physics queries.
- **Zombies (Phase 6):** **Judgement:** turn off Player x Zombie hard collision too and reuse the push with per-pair weights (zombies push players harder than the reverse), so a horde still slows and corners you without unpredictable snaps. Zombie-zombie spacing belongs to agent avoidance.
- **Doors (later):** a closing door cannot rely on CharacterController contact with players; door logic must check the doorway on the server.
- **Step 2** (predicting the push from the drawn remote poses, stored per tick so replays use the same neighbours) is done only if playtests show visible corrections.

## Validation

- EditMode: `LayerSetupTests` (layer names, Player x Player off, every other pair on, `LevelMask` without players); `SoftSeparationTests` (exactly opposite pushes for two players, linear weight, nothing at or beyond the radius or across `PushHeightRange`, cap, neighbour order, player order with a start-of-tick snapshot, stacked players separate the same way every run and end up apart within a second, a push does not pass a wall, a zero push changes nothing bit for bit).
- Local run (WSL, Linux server build, 8 bots incl. one strafing, 150 dummies, 60 s): results appended below.
- Later, on the VM at 100-150 ms: 3 bots and a client crowd in one spot; contact corrections drop to the no-contact baseline; the camera does not pop when a bot walks behind.

### Results

**Round 1, 2026-12-13, local (WSL 2 on the PC, Linux server build, Mono).** Server with 150 load dummies and 8 bots (bot 1 strafes), 60 s each. Bot inputs are seeded per client id, so the bots get the same input sequences as in the Phase 1 runs of ADR 001 M5/M6 with the same setup (where they meet also depends on spawn points and timing).

| Run | Corrections (all bots) | Largest correction | Confirmed hits | Server tick p50 / p99 (8 players, 150 dummies) |
|---|---|---|---|---|
| Phase 1, same setup, three runs of 120 s (before this ADR) | 21, 20 and 19, in bursts; where the log has distances (two of the three runs), another player was 0.70-0.87 m away | 0.28, 0.60 and 0.44 m | 100% | about 1.2 / 1.6-1.8 ms |
| Round 1, 60 s, no added delay (RTT 13-40 ms) | **6** (bots 4 and 6, 3 each, in the same 5 s window in which they crossed paths: the server's push) | **0.033 m** (none over 5 cm) | 107 of 107 (100%) | 1.18-1.23 / 1.58-1.83 ms |
| Round 1, 60 s, 150 ms delay proxy (RTT 153-180 ms) | 0 (no contact in this run) | 0 | 102 of 102 (100%) | 1.14-1.21 / 1.50-1.81 ms |

The bot log only reports the nearest-player distance for corrections over 5 cm, so the 0.033 m corrections have no distance line; their timing (both bots, same status interval) and the two bots' logged positions (crossing paths around (70-77, 10-12)) show the contact. In the Phase 1 runs, the r9 contact at the same point of the run (server ticks 1524-1533) cost two bots 11 and 8 corrections up to 0.44 m. Server tick cost is unchanged within noise. A crowd test at 100-150 ms with a human client (camera check) is still open.

## Sources (accessed 2026-12-13)

- Unity: [Physics.IgnoreLayerCollision](https://docs.unity3d.com/ScriptReference/Physics.IgnoreLayerCollision.html) · [Unity Discussions: CharacterController not colliding with certain objects](https://discussions.unity.com/t/how-to-get-a-character-controller-to-not-collide-with-certain-objects/86489) (anecdotal)
- Valve: [Alternate Multiplayer Physics](https://developer.valvesoftware.com/wiki/Alternate_Multiplayer_Physics) · [Source Multiplayer Networking](https://developer.valvesoftware.com/wiki/Source_Multiplayer_Networking) · [Latency Compensating Methods](https://developer.valvesoftware.com/wiki/Latency_Compensating_Methods_in_Client/Server_In-game_Protocol_Design_and_Optimization)
- Epic: [Networked movement in the Character Movement Component](https://dev.epicgames.com/documentation/en-us/unreal-engine/understanding-networked-movement-in-the-character-movement-component-for-unreal-engine) · [Fortnite Creative player settings](https://dev.epicgames.com/documentation/en-us/fortnite/player-settings-in-fortnite-creative)
- Anecdotal (community, forums, press): [Counter-Strike mp_solid_teammates](https://totalcsgo.com/commands/mpsolidteammates) · [Valorant team collision (FandomWire)](https://fandomwire.com/?p=728874) · [XDefiant collision (CharlieIntel)](https://charlieintel.com/xdefiant/xdefiant-players-call-for-common-sense-change-to-infuriating-collision-system-328089) · [CoD Vanguard collision (Upcomer)](https://upcomer.com/vanguard-players-are-asking-sledgehammer-to-remove-player-collision/) · [The Division crowding (TweakTown)](https://www.tweaktown.com/news/50935/division-huge-problem-player-crowding/index.html) · [The Division body collision (Gameranx)](https://gameranx.com/updates/id/42804/article/frustrated-by-body-collision-issues-in-the-division-heres-a-fix/) · [DayZ: bodies blocking doors (T133376)](https://feedback.bistudio.com/T133376) · [Unreal forum: force-based character collision](https://forums.unrealengine.com/t/making-character-collision-force-based-rather-than-collision-based/66997) · [Panda3D forum: soft character collisions](https://discourse.panda3d.org/t/soft-collisions-for-characters-bullet-physics/13142)
