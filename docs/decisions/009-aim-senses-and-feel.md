# ADR 009: Shots go to the crosshair, zombies hear and find the way, and the game gets sound and effects

| | |
|---|---|
| **Status** | Proposed |
| **Date** | 2026-12-16 |
| **Deciders** | Project owner (the rules in "Asked for"). Design and implementation by Claude Code. |
| **Roadmap item** | Phase 6 perception and path-finding, Phase 8 "Audio pass", parts of Phase 3 |
| **Supersedes / superseded by** | Changes ADR 005 W16 (one-shot headshots only for snipers) and W20 (spread values), ADR 008 "Zombies walk straight at a player" |

## Asked for

After playing on Alder Vale Island the owner asked for: zombies that walk around walls; headshots that always kill; shots that go where the crosshair is; damage at point-blank range; zombies that come to gunfire fairly close; G to throw a weapon; loot that is easy to see; sounds for all weapons and zombies; post-processing in the browser; and above all punch.

## Decision

1. **Headshots kill.** `CombatRules.HeadshotsKill` (shared, hashed, in the publish contract): one bullet or pellet in the head takes all health, whatever the gun, distance or armour. Off again = the old multipliers and the old validation rule.
2. **No random spread for single bullets.** All guns with one bullet have a spread of 0, hip and aimed, standing and running. What moves a shot is the recoil the player sees in the camera. The shotgun keeps its authored pellet pattern. The sniper's bullet no longer drops.
3. **Point blank.** A body closer than the point where the camera's line and the eye's line meet could stand under the crosshair and be missed. `AimResolver.PointBlank` now searches the space between both lines and aims at the zombie that stands there. Never at a player: a friend beside the shooter would be shot. The server checks the direction as before; nothing new is trusted.
4. **The camera shows recoil, the aim does not feel the shake.** The aim line follows the recoil the server also applies. `CameraFeel` (kick back, roll, zoom punch, steps, landing, pain) never parts picture and aim: kick and roll go along and about the look, and where the camera dips, the shot is aimed from the lowered camera.
5. **Zombies find the way.** The map's walkable surface is baked into the generated scene for the server (a NavMesh of the level shapes; the grey box builds one at start). A zombie walks straight when nothing is in between and asks for a path otherwise: at most 6 paths per tick for all, 0.4 s between two of one zombie, and 1 s after a search that found nothing. It still moves with its own motor on the grid, so clients draw what the server has.
6. **Zombies hear.** Each weapon has a noise radius. A shot alerts zombies within 40% of it, through walls too (24 m for the light pistol, 44 m for the carbine, 72 m for the sniper), after a short delay, and they walk to where the shot was. It comes from shots the server accepted, so a modified client cannot shout. A zombie that loses sight follows for 3 s and gives up after 10 s; one that is hit turns on the shooter.
   *Added 2026-12-24:* the 40% is for weapons only. Everything else that is loud (glass, ADR 024; mission steps, ADR 013) is given in the metres at which a normal zombie really hears it; `ZombieServer.MakeNoise` converts it. Kinds with better ears hear both half again as far. Of several players who sprint near a zombie it goes to the nearest, and more noise while it turns its head no longer makes it react sooner. One that is hit turns on the shooter also when it sees somebody else (ADR 006 Z5, changed the same day).
7. **G throws.** The server puts the weapon 2.6 m ahead, or in front of a wall, and the next best weapon comes out. The client only draws the arc.
8. **Loot has a light.** A beam and a ring in the colour of the kind, gone at 45 m. The server says of a crate whether it is empty, so an empty one is dark. What is inside stays secret.
9. **Sound without a mixer.** Browsers have no mixer effects and no distance curves, so `GameAudio` has a fixed pool of 28 voices and works out distance, walls, ducking and the delay of sound itself. The sounds are made from bought packs by `tools/audio/build_sounds.py` and live only on the owner's PC, reached by ID. Without them the game is silent and works.
10. **Effects are one set for all players** (`CombatFx`), so 20 players firing have the same upper limit as one. One small committed shader draws all of it.
11. **Post-processing runs in the browser** on top of the map's own colours (`ScreenLook.asset`): bloom for what is brighter than white, contrast, cold shadows and warm light, vignette, fine grain. Pain, little health, shots and kills move it. `?post=off` in the address switches it off.

## Consequences

- With headshots that kill and no spread, aiming decides fights more than the choice of gun. Time-to-kill values for the body are unchanged.
- `weapons`, `zombies` and character hashes changed: server and browser game must be deployed together.
- The server build contains the island's walkable surface (derived from its collision shapes, ADR 008).

## Not chosen

- **Aim from the camera instead of the eye.** Simple and exact, but then players can shoot over walls their character cannot see over.
- **Zombies as NavMeshAgents.** Their movement would not be on the grid that server and clients share.
- **Unity's audio mixer.** Not available in browsers.

## Results (2026-12-16, owner's PC)

| | |
|---|---|
| Browser build | 73 MB (71 MB before the sounds) |
| Frame time with and without post-processing, 1920 x 1080 headless Chrome, 150 zombies on the map | no difference that can be measured (95% of frames under 5 ms of main-thread work both ways) |
| Memory | 735 MB WebAssembly heap, as before |
| Sound recorded in the browser | peak 0.72 of full scale in a fight, no clipping |
| Server, 8 bots and 150 zombies on the island, 80 ms round trip | tick p50 1.7 ms, p99 3.9 ms |

Not measured: slower computers. Nobody but the owner can judge the sounds.
