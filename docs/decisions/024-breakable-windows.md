# ADR 024: Breakable windows

| | |
|---|---|
| **Status** | Accepted |
| **State** | Built 2026-12-20 on `feat/breakable-glass` (steps 2-8). Not online yet. Where the build differs from the plan below: "As built" |
| **Date** | 2026-12-18 |
| **Deciders** | Project owner. Draft by Claude Code (six readers, a designer and an adversarial check over the code) |
| **Roadmap item** | Phase 7 world feel; no roadmap line yet |
| **Supersedes / superseded by** | Adds a connection point to [ADR 014](014-connection-points.md) (`ShotPasses`), uses [ADR 008](008-playable-maps.md) map steps and [ADR 005](005-weapons-and-combat.md) hit validation |

## Context

ChatGPT made the art for one breakable shop window, `ShopDouble_01`. The window is whole until hit, then it plays a 1.2 s shatter, then a chipped rim and floor shards remain. The art is local (git-ignored) in `client/Assets/ThirdParty/GrandZ/FieldArt/Glass/`. It is cut from the Synty wall `SM_Bld_Base_Wall_Window_Double_01`. Its notes ask Claude for the behaviour: who decides a break, the network, the reset and the map placement.

The island has eight such walls at Pacific Mall. Today their glass renderers are switched off after batching, but each wall keeps a full-width invisible box (layer Default, 2.5 x 3.006 x 0.225 m). Players see an open frame they can neither shoot nor walk through.

What the code does today (checked, with lines):
- The server's level test is `ILevelRaycaster`. It returns a distance only; the collider is dropped (`AimResolver.cs:63-79`). `LevelMask` = Level (6) | Default (0) (`GameLayers.cs:29`).
- A hitscan shot stops at the first level surface, per pellet, and the level is never rewound (`HitValidationService.cs:18-19, 719-796`). Projectile chords and melee sweeps are clamped at the level "as it is now" (`ServerProjectiles.cs:214-261`, `ServerMelee.cs:173-204`).
- `IShotResultSink` has no level-hit callback (`CombatServices.cs:49-56`). `HitValidation.ResultSink` is replaced by `FishNetZombies` at server start (`FishNetZombies.cs:192, 219`), so a feature cannot rely on wrapping it.
- A miss outside the direction tolerance is still `Evaluated`, only flagged `OutsideTolerance` (`HitValidationService.cs:816-830`).
- The owner predicts movement against local physics. A level collider that changes at different ticks on server and client causes corrections.

## For the owner: decisions

Q1 to Q4 answered by the owner on 2026-12-18. Q5 to Q8 are defaults the owner did not change. Q9 waits for the owner's listening.

| # | Question | Answer |
|---|---|---|
| Q1 | Does the bullet that breaks a window go on and hit someone behind it? | **Yes.** The window shatters and the bullet carries on. (Today the invisible box stops every bullet into the eight shops.) |
| Q2 | Do broken windows come back? | **Yes, 15 minutes after breaking, but only while nobody is within 60 m** (like loot). A server restart also makes them whole |
| Q3 | Can zombies see you through an unbroken window? | **No.** Whole glass hides you and stops their blows. Once broken they see and reach in |
| Q4 | Does breaking glass draw zombies? | **Yes, a medium noise** (about 15 m). A number in the window settings |
| Q5 | What breaks a window? | **Every gun and the axe.** Zombies breaking glass is a later round |
| Q6 | Who takes the old glass out of the island? | **ChatGPT**, in the island scene, the careful staged way it added the fort |
| Q7 | Does the window burst at once on the shooter's screen? | **When the server confirms it** (about one ping later). Never a break that then undoes itself |
| Q8 | Can players climb through a broken window? | **Not this window.** Its opening is 9 cm too low for a vault. A taller, climbable variant is a later round |
| Q9 | Which sound? | **The owner picks** from the eight "glass breaking" sounds of the Survival Sound Kit; one of the chosen plays at random |

## Design

### W1. Glass is its own layer, and movement never sees it

The pane's collider is on a new layer, **Glass = 9** (`GameLayers.Glass`, `GlassMask`). It is not in `LevelMask`. So the motor, `CanOccupy`, every vault probe, the stand-up check, the zombie motor (`ZombieLevel.cs:23-37`), spawn checks and the NavMesh bake (`LocalMapGenerator.cs:429`) never see a pane, whole or broken. A break never changes how anyone moves, so prediction stays exact without rollback.

One line in `ProjectSettings/TagManager.asset` names index 9 "Glass". The collision matrix is **not** changed: the frame stops the capsule before it reaches the pane (W2). `LayerSetupTests` and `NetSceneSetup.CheckLayers` learn the name and check that `LevelMask` excludes Glass. This is a deliberate ProjectSettings commit, approved by this ADR.

### W2. The opening must not be passable

The pane no longer blocks movement, so the frame and the floor must.

For `ShopDouble_01` on flat floor (numbers from `PlayerMovement.asset` and the prefab):
- **Walking:** fails, because the 0.68 m sill is above the 0.35 m step.
- **Standing:** fails, because the 1.8 m capsule is taller than the 1.293 m opening.
- **Crouched jump:** fails, because a crouched jump is a stand-up request.
- **Vault:** fails at the apex check, 0.088 m short. A vault through would need lintel ≥ sill + 1.381 m.
- **Zombies:** fail, because the sill is above their 0.34 m climb and 0.35 m step.

But the crouched capsule (1.2 m + 2 x 0.04 m skin = 1.28 m) fits the 1.293 m opening. A crouched player standing on something within 0.35 m of the sill could step in. So:
- `WindowMapStep` probes both sides of every placement (1.5 m deep) for walkable `LevelMask` surfaces higher than sill - step. If it finds one, generation fails and names the window.
- An EditMode test runs the real `PlayerMotorSimulation` against the variant's frame boxes, from flat floor and from a raised block. It covers walk, crouch, jump and vault.
- A variant whose opening is passable stays out until a later round gives it rollback-aware collision.

### W3. Glass never stops an attack. The attack that crosses it breaks it

`PhysicsLevelRaycaster` stays on `LevelMask`. So the client's aim, the server's hitscan clamp, `HitboxHistory.Occluded`, projectile chords and melee reach all pass through panes, on both sides alike. The breaking bullet goes on and can hit a player behind the window (Q1).

A pane's state therefore never changes a damage result. Rewinds, buffered requests, late sniper chords and several shots in one tick all give the same hits as before; no glass needs rewinding. A break is idempotent: crossing an already broken pane does nothing.

### W4. New connection point: `ShotPasses`

A new static class `ShotPasses` in `Game.Net/Combat` holds `IShotPassSink Sink` (null = nothing happens). It is reset at `SubsystemRegistration`. It is a separate slot from `HitValidation.ResultSink`, so `FishNetZombies` cannot remove it.

The sink receives `ShotPass { Origin, Direction, Distance, Radius, ShooterId, ShooterClientId, Kind, Tick }`: a stretch of air that a server-confirmed attack crossed.
- **`HitValidationService.Evaluate`**: one pass per pellet, only for `Evaluated` results that are **not** `OutsideTolerance`. A modified client cannot sweep glass with shots it did not aim. Distance = min(pellet level distance, weapon range, the hit in front). About 10 lines, plus a reused pellet-sized buffer: no allocation per shot.
- **`ServerProjectiles.Advance`**: one pass per chord, ending at the level, the player hit or the chord end. About 3 lines.
- **`ServerMelee.Step`**: one pass per active sweep, with Radius = the weapon's sweep radius, so the glass test matches the hit test. About 3 lines.

These are core ADR 005 files, not on the closed list. The lead session makes this one change and adds the row "An attack crossed the air from A to B (server): `ShotPasses.Sink`" to the ADR 014 table.

### W5. The server breaks the pane

`GlassPassSink` (`Game.Windows.Server`) casts each pass against `GlassMask`: `RaycastNonAlloc`, or `SphereCastNonAlloc` when it has a radius. It maps each hit collider to a window index and calls `WindowService.Break(index, shooter, tick)`. One bullet through two windows breaks both. The cost is one cast per pellet against eight boxes: negligible.

While a server runs, **the `WindowService` alone** switches pane colliders (`enabled`, never a move). Client views only touch renderers there. On a pure client the view switches the collider from the server's bits, so the loot prompt agrees with the server. Host mode has a test for this.

### W6. Checks that whole glass should block

These checks move from `LevelMask` to `SightMask = LevelMask | GlassMask`, so whole glass blocks them and a broken pane opens them:
- zombie sight and blows (`ZombieLevel.Blocked`)
- loot reach, client and server (`InventoryReach.InReach`)
- drop scatter (`InventoryServer.Ground`)
- mission sight (`MissionStation.IsInSight`)
- party start placement (`PartyStart.TryFindBeside`)
- admin "beside" placement (`FishNetAdmin.cs:226`)

These stay on `LevelMask`, by choice:
- the camera
- blood stains
- audio occlusion
- bot sight
- shot impacts (the cosmetic impact lands on the wall behind; accepted)
- `FishNetPlayerSpawner.cs:504` (closed; follow-up for the lead, low risk: nobody stands-again inside a mall shop)

### W7. Where windows come from: layout, catalog, map step

Content data:
- `WindowDefinition` (one per variant) holds:
  - ids: `LookId`, `FxId`, `SoundId`
  - the pane box and the four frame boxes
  - the noise radius and whether Scatter is allowed

  It is kept in a `WindowCatalog` under a `Resources` folder, like `ZombieCatalog`, so server and client load it by variant id.
- `WindowRules` holds the repair time (900 s) and the keep-away distance (60 m). It has an inspector, because tunables are data (rule 5).
- `WindowLayout` (`Content/Windows/Maps/aldervale.asset`) has one entry per window: a stable id (`mall.w01`..`mall.w08`), the variant, the wall pivot in whole cm and the yaw. It is sorted and saved like `LootLayout`. A "Capture from island" button proposes the entries; ids are then fixed in git.

`WindowMapStep : IMapStep` builds a root object "Windows" in the generated map. Each child gets a committed `BreakableWindow` component, four frame boxes on Level and one pane box on Glass.
- **Order:** it runs before the NavMesh bake (so the sills are baked as walls) and before `Physics.SyncTransforms`.
- **Survives the server build:** nothing goes under `World`, so `MapSceneProcessor.Strip` leaves it alone.
- **Clean build:** no renderers and no paid references, so `LocalAssetBuildRules` is satisfied.
- **Old box check:** it fails with "patch the island first" if an old wall box still overlaps a pane. The test box is shrunk 2 cm so the window's own frame never counts.
- **Build check:** a `WindowSceneProcessor` (callbackOrder 3, after the safe zone's 2) fails a build whose windows differ from the layout.

No closed file is touched.

### W8. The island patch is ChatGPT's (Q6)

The old panes are baked into one retail batch, `World/Optimization/0 0 / PolygonShops_Glass_01 / 5`, with about 200 other glass pieces. Only the island's own tools can rebuild it safely. Our code never copies the paid Merge logic.

ChatGPT patches the source island the staged way `Fort.cs` does (stage, patch, review, publish only if the source is unchanged; back up first; never "Rebuild island"):
1. Rebuild only that batch without the eight Double_01 panes.
2. Remove the eight full-width boxes.
3. Make a panes-only prefab `GZ_Panes_ShopDouble_01` (children Intact, Broken, Scatter; no frame, no colliders, no Synty materials).
4. Set the FX to layer Default with motion vectors off.
5. Report the floor height on both sides of each window and which side is the shop.
6. Update `BREAKABLE_GLASS.md`.

### W9. What the player sees

`GlassLocalLook` (in `Game.Windows.Editor`; an `ILocalLook`) maps `glass.shop_double_01` to the panes-only prefab and `fx.glass.shop_double_01` to the shatter FX.

`WindowViews` (client only):
- **Look:** builds each window's look and removes any collider it has. On a clean clone it builds a pale code-made quad on the existing `Game/FX Sprite` shader instead, so no new shader variants.
- **Fresh break:** Intact goes off, Broken goes on, and a pooled FX plays (cap 3, oldest reused, replayed with Stop / Play / Sample). After 1.2 s the FX returns to the pool and Scatter turns on where the layout allows it. `sfx.glass.break` plays at the pane.
- **Late join, reconnect:** Broken and Scatter are shown directly, without FX or sound.
- **Repair:** Intact comes back.

The break shows when the server's message arrives (Q7).

### W10. Network: `Game.Net.FishNet.Windows`

`FishNetWindows` installs itself next to `FishNetSession` like `FishNetSurvival`.
- **Join hash:** a part `windows` = hash of the codec version, `GlassMask`, and each window's id, variant, position, yaw and boxes. A server and a page that disagree tell the player to reload.
- **Wire:** `WindowBroadcast` with an engine-free `WindowCodec`: version, count, broken bits, fresh bits. That is 5 bytes for eight windows. It is reliable and goes to authenticated clients only.
  - **When:** it is sent on change, and to any client whose last message is older; that is how a late joiner gets the full state. "Fresh" means broken since that client's last message, so only a fresh break plays the shatter.
  - **Bad data:** corrupt data is rejected without reading past the end.
  - **No garbage:** reused buffers, so no allocation per tick.
- **Server stats:** a `windows` section with `broken`, `breaks` (by kind), `repairs` and `passes`.

### W11. Reset, options, zombies, sound

- **State:** in server memory only. A restart makes every pane whole.
- **Repair:** after `WindowRules.RepairS`, only while no player is within `KeepAwayM`. It is checked in a small slice per tick, like `LootSpots.Tick`.
- **Launch options** (`WindowLaunchOptions`; `LaunchOptions` stays closed):
  - `-windowRepair S`: test value; repairs even with players near.
  - `-windows off`: nothing breaks.
- **Zombies:** they cannot break or climb windows this round. A break calls `CrowdServices.Server.MakeNoise` at the window's foot with the breaker's entity id and the variant's noise radius (Q4). An axe break makes noise this way too.
  *Corrected 2026-12-24:* the 15 m were taken like a weapon's noise radius, so a normal zombie heard the glass at 6 m only. Now it hears it at 15 m, as decided in Q4. Mostly the axe is louder by it: a shot is heard at 24 m or more anyway.
- **Sound:** a `build_sounds.py` recipe from the chosen "glass breaking" sounds (Q9), trimmed under 1.5 s. A `LocalSoundSetup.Defaults` entry sets far 60 m and 3 voices. On clean clones it is silent.

### W12. Assemblies

| Assembly | What it holds |
|---|---|
| `Game.Windows` | `BreakableWindow`, `WindowDefinition`, `WindowCatalog`, `WindowRules`, `WindowCodec`, `WindowViews` |
| `Game.Windows.Server` | `WindowService`, `GlassPassSink` (server and editor only, made by type name) |
| `Game.Windows.Editor` | `WindowLayout`, `WindowMapStep`, `WindowSceneProcessor`, the inspectors, `GlassLocalLook` |
| `Game.Net.FishNet.Windows` | `FishNetWindows`, the broadcast. The only one with FishNet |

Tests go in `Tests/Windows` (engine-free) and `Tests/FishNet.Windows`.

## As built (2026-12-20)

The plan above holds except for these points. Where they disagree, this section wins.

- **B1 (W1): Player x Glass is off in the collision matrix.** The plan left the matrix alone and relied on the frame. Now no player capsule touches a pane at all, whatever stands next to the window. `LayerSetupTests.PlayersDoNotCollideWithGlass` guards it; `NetSceneSetup.CheckLayers` warns if it is switched on. Zombies never collided with panes (they are not moved by physics).
- **B2 (W2): no surroundings probe; the frame is narrower instead.** The island has a kitchen table (+1.01 m) beside one upstairs window and a cafe chair (+0.86 m) beside another, so the probe would have failed the map. Instead the movement frame is raised 5 cm at the sill and lowered 7 cm at the lintel: the opening is 1.173 m, lower than the 1.2 m crouched capsule, so nobody passes from anywhere. `WindowCatalog.Validate` refuses any variant whose opening is 1.2 m or more. `WindowFrameMotorTests` runs the real motor and CharacterController against the frame with the pane gone, from the floor and from blocks of 0.33-1.0 m, walking, crouching, jumping, sprinting and vaulting. Trade-off: a shot through the lowest 5 cm or top 7 cm of the glass hits the invisible strip like a wall and does not break the pane.
- **B3 (W8, Q6): our map step patches the generated map, not ChatGPT the island.** ChatGPT's 2026-12-20 revision ("Grounded") did not patch the island. `WindowBuilder` (run by `WindowMapStep`, Order 50) works on the generated copy only; the island source is never changed:
  - it removes each wall's full-width box (a BoxCollider within 2 cm of the pivot, yaw within 1°, containing the pane centre);
  - it cuts the old glass triangles out of the batched glass mesh: only glass-material submeshes, centroid inside the pane (±2/2/4 cm), facing through the wall. The cut copy is saved as `Assets/AssetRegistry/Local/Maps/aldervale_windows_N.asset` (local, git-ignored); 4 triangles per window;
  - it fails generation if any island collider is already on layer 9, or if level geometry still overlaps a pane (shrunk 2 cm).
  The WebGL map compaction (`ValeWeb.Compact`) only remaps materials and keeps the collider count, so it is safe after this patch.
- **B4 (W7): rules in the catalog.** `RepairSeconds` (900) and `KeepAwayM` (60) are on `WindowCatalog.Rules` (its inspector), not a separate asset. Variant data is `WindowVariant` inside the catalog, not one asset per variant. Content: `Tools > Setup > Create Window Content` (batch `Game.Windows.Editor.WindowContentGenerator.CreateFromCommandLine`), layout capture `WindowBuilder.CaptureFromCommandLine`.
- **B5 (W5): no separate `GlassPassSink`.** `WindowService` itself implements `IShotPassSink`.
- **B6 (W9): the panes-only look is made by us.** `GlassLocalLook` saves ChatGPT's `GZ_Window_ShopDouble_01` without its Frame and colliders as the local prefab `Assets/AssetRegistry/Local/Windows/glass.shop_double_01.prefab` and maps `fx.glass.shop_double_01` to `FX_Glass_ShopDouble_01`. The clean-clone fallback is `Content/Windows/WindowPane.mat`.
- **B7 (W10): 4 bytes for eight windows** (version, count u8, broken and fresh bits; at most 64 windows).
- **B8 (Q9): placeholder sound.** `sfx.glass.break` is made from four of the kit's "glass breaking" takes (1, 3, 5, 7) with a short crack in front; the owner can pick others in `tools/audio/build_sounds.py` (`glass_break`).
- **Scatter** (floor shards) is per window in the layout: captured as "yes" only where the floor is within 6 cm of the window's foot on both sides (the three ground-floor windows and the kitchen one; not the four upper ones whose outside has no floor).

## Steps

| # | Step | Done when |
|---|---|---|
| 1 | ChatGPT's island patch and panes-only prefab (W8) | Published in the owner's checkout; eight boxes gone; batch without the eight panes |
| 2 | Layer and `ShotPasses` (W1, W4) with tests | EditMode green; a shot outside tolerance gives no pass; melee pass has the radius |
| 3 | Content, layout, map step, scene check (W2, W7) | The generated map has eight windows; the probe and the variant motor test pass; NavMesh rebaked with sills |
| 4 | Server: `WindowService`, `GlassPassSink`, repair, noise, stats, options (W5, W11) | Unit tests for break, idempotence, repair keep-away, host-mode collider ownership |
| 5 | Network and client view (W9, W10) | Codec tests (round trip, corrupt data); a late joiner sees broken panes without FX |
| 6 | Sight checks (W6) | Zombies do not see through whole glass, do through broken; loot not reachable through glass |
| 7 | Sound recipe and local looks (W9, W11) | Owner picked the sounds; Apply All Local Looks maps both ids |
| 8 | WSL bots and a local playtest | Bots shoot through the mall windows; `windows.breaks` counts; no corrections from windows |
| 9 | Build server and web page from one map, back up, deploy together | Owner's yes |

## Consequences

- Shots into the eight mall shops now pass the glass. Today an invisible box stops them.
- The join hash changes, so the server and the web page go online together.
- Committed: one ProjectSettings line (the layer name) and a connection point in three core combat files (about 16 lines together).
- Not this round:
  - other variants
  - zombies breaking glass
  - climbable windows
  - glass that stops a bullet or takes several hits
  - an instant break on the shooter's screen
  - an admin "repair windows" button
  - keeping broken glass across restarts
  - a test window in the grey box
  - glass-specific impacts on hits

## Validation

2026-12-20, on `feat/breakable-glass` (local, before any deploy):

- **EditMode:** 2041 tests, all window, shot-pass, combat and layer tests green. The full run had two GC-allocation failures in the chat tests (`ChatServerTests.ALine_AllocatesNothing`, `ChatPartTests.AFrameWithoutNews_AllocatesNothing`); both pass on their own and are not touched by this change.
- **Frame test** (`WindowFrameMotorTests`): from the floor and from blocks of 0.33-1.0 m, five plans (crouched walk, crouched with jumps, standing with vault presses, sprint and jump, crouched diagonal) reach the frame and never pass it. A first version without the walls beside the frame let the diagonal plan walk round its end; the island's windows always sit in a wall.
- **Map:** generation removed 8 old wall boxes and cut 32 glass triangles (4 per window) from the island's glass batch; 8 windows built, the NavMesh baked with the sills.
- **Server build** with `-map aldervale`: OK. `[Map] aldervale: 16505 colliders`.
- **Bots** (WSL, 40 zombies, three bots started beside the ground-floor windows, carbine, pump shotgun and the kit, `-windowRepair 25`, 150 s): 4 breaks (2 bullet, 2 pellet passes), 3 repairs, about 600 passes, no exceptions, every bot joined with the `windows` hash part. Movement corrections were the same order with `-windows off` (340 against 442 over three bots, 15 lives each in a crowd of zombies), so they come from the scenario, not from the glass.
- **Review:** four reviewers with adversarial checks. Fixed: the melee sweep counted a pane it started in twice in `glassHits`; "Capture from island" now asks to save open scenes and restores them; generation stops when a layout window has no island wall at its place; look clones disable their colliders at once. Accepted as designed: party and admin placement can pick a spot through a broken window (W6).
- **Pictures** of the ground-floor and kitchen windows, whole and broken, rendered from the generated map (local only).
