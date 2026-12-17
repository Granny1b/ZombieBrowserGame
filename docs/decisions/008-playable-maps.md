# ADR 008: Playable maps made from paid packs: a generated local scene, collision-only on the server

| | |
|---|---|
| **Status** | Proposed |
| **Date** | 2026-12-16 |
| **Deciders** | Project owner. Draft and implementation by Claude Code. |
| **Roadmap item** | Phase 7 "Grey-box map", Phase 8 "Map art pass with Synty modular buildings" |
| **Supersedes / superseded by** | Changes one rule of `client/CLAUDE.md`: a server build may now contain the collision shapes of a local map. |

## Context

Alder Vale Island is a finished map: 1.6 x 1.6 km with five towns, a mall, an airfield and a harbour, built from Synty packs. It exists only on the owner's PC, in the git-ignored `Assets/ThirdParty/`. The game ran in the committed grey box. Server and clients must have the same colliders, or every step is corrected. Root rule 4 keeps paid assets out of git, and until now no paid asset was allowed in a server build.

## Decision

1. **The game's scene is generated.** `LocalMapGenerator` copies the map's scene to `Assets/AssetRegistry/Local/Maps/<id>.unity` (git-ignored) and adds what the grey box has: NetworkManager, camera, player starts, loot spots. The source scene is never saved. Code knows the map by path and marker name only. Without the map everything still builds and runs in the grey box.
2. **One scene per build.** `-map aldervale` builds the local map alone; without it the grey box is built. No scene is loaded over the network.
3. **The server gets shapes, not looks.** While a server is built, `MapSceneProcessor` removes everything except active colliders and swaps the terrain for a copy that holds only heights. `LocalAssetBuildRules` then accepts meshes, terrain data, physics materials and the scene itself, and only in a map build. Textures, materials, prefabs and sounds still fail the build. The build also fails when the number of colliders changes. **This is a trade-off for the owner:** the server build on the private VM holds collision geometry made from paid packs. It is not offered for download.
4. **Places come from the map's markers.** 22 arrivals become player starts, 104 search markers become loot spots (`LocalMapGenerator.LootFor`), 31 population zones become about 900 checked places for zombies (`MapInfo.GroundPoints`, server only): on the ground, with room to stand, on a path to the zone's centre, at least 45 m from a player start. Since [ADR 012](012-content-editors.md) E3 loot spots are placed by hand and kept in a layout file; the markers count only while a map has no such file.
5. **Rules the grey box did not need:** a player whose feet are more than 1.7 m under the sea for 3 s drowns; players come back at a random start instead of the one farthest from the killer; zombies appear at least 45 m from players.
6. **The player follows slopes downhill.** On the ground the motor now pushes down as fast as the player moves forward. Before, a sprint down a slope of 20 degrees was in the air for 54 of 80 ticks, where a player can neither jump nor start to sprint. Leaving an edge still starts a fall from rest.

## The map's own scripts (local, not in git)

Two scripts in the map's folder had to be changed on the owner's PC. Copying the map again undoes this:

- `ValeWalk.cs` must implement all of `IMotorBody` (`SetShape`, `CanOccupy`, `Raycast`, `Teleport`), or the project does not compile.
- `Editor/ValeWeb.cs`, the map's size pass for the browser, must also accept the generated scene, and its list of scenery groups must name every group of the map with fixed models (last added: `Water`, `District stations`); a group it does not know packs its textures a second time in full size. `BuildTools` fails a browser build of the map in which that pass did not run, or that is larger than 150 MB.

## Results (2026-12-16, owner's PC)

| | |
|---|---|
| Browser build | 71 MB (target: under 100 MB), running after about 5 s from a local server |
| Browser memory | 735 MB WebAssembly heap and about 145 MB JavaScript (target: under 1.5 GB) |
| Browser frame, 1920 x 1080 headless Chrome | 95% of frames under 6 ms of main-thread work in town and mall, with 150 zombies on the map |
| Server start and memory | 3 s, 193 MB |
| Server tick, 20 bots in one town, 150 zombies, 120 ms round trip | p50 2.1 ms, p99 2.9 ms, worst 5.2 ms of 33 ms |
| Traffic, same run | 68 kbit/s per client (target 64; all 20 players in one town) |
| Same colliders | 16,061 on the server and in the browser |
| Steps on the map | 36,000 steps at random places: 33 differ when repeated, all at one place, by 1 mm (`MapWalkTests`) |

**Update 2026-12-17**, island with mission stations and Fort Kestrel: browser build 75.6 MB, 16,410 colliders on both sides, 104 loot spots, 906 zombie places; 1 of 36,000 repeated steps differs; 12 bots and 150 zombies on the owner's PC: worst p99 4.65 ms, corrections only at deaths. The stations are models only: their missions are not in the game.

Corrections in the bot runs come from bots pushing each other and from deaths, as in the grey box. Eight bots far apart had none in 65 s.

Not measured: slower computers, real players, and the VM under 20 players.

## Consequences

- CI and clean clones cannot build the map. Only the owner's PC can make a build for the live server.
- Server and browser game must be built from the same generated scene and deployed together.
- Zombies walked straight at a player and stopped at walls (changed by [ADR 009](009-aim-senses-and-feel.md)). Waking only the zones near players is later work.
- The whole map is one download. Streaming parts of it (Addressables) is only needed if it grows.

## Not chosen

- **Load the map as a second scene.** FishNet would have to keep scenes in step, and the parts that look for the session once at start would have to change. Nothing is gained while one server runs one map.
- **Simple boxes for the server.** They would differ from what players see and touch.
- **The whole map on the server.** Simpler, but it puts the art itself on the VM and uses more memory.
