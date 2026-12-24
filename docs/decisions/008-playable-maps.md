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

## Addition 2026-12-24: the browser build carries less

A look at the build found four kinds of ballast: about 350 MB of merged shapes that stay in main memory after the graphics card has them, about 68 MB of tangents and texture coordinates their material never reads, eleven pictures at 4096, and 23 characters nobody ever sees. (Calculated from the files.) Now committed build code takes them out, for every map and only for the browser. The server, the Windows client and the bought files stay as they are.

1. **Shapes** (`WebMeshes`, run by `WebSceneProcessor` after the map's own pass). A readable mesh that is only drawn is replaced in the build's scene by a copy that is not readable. What a collider, a particle system or a script in the scene uses stays readable: colliders are cooked in the browser.
2. **Tangents, vertex colours and further texture coordinates** go only where we know that nothing reads them. The code looks through the shader graph itself: a node it does not know, or another texture channel, and the mesh keeps everything (the log names the shader). Tangents also stay where the normal map shows anywhere on the mesh, by the same check the bodies have (`SlimMesh`, [ADR 028](028-the-hunters-look.md)).
3. **Pictures** (`WebTextures`). One larger than 2048 gets a copy in `Assets/AssetRegistry/Local/Web`: 2048 for colour, 1024 for normal maps and glow. In the scene the copies are put in while it is built, in every group of the map, so also in one that `ValeWeb.cs` does not name. The local registry (weapons, soldiers, chest) has no scene. While a browser build runs, a copy of it stands in its place, with copies of the prefabs and materials that show such a picture. Afterwards the copy is deleted and the registry moved back, also when the build fails; after a crash the next start of the editor does it.
4. **People.** `Tools > Setup > Map Local Safe Zone Look` saves the quest giver without the other characters of his pack. The people in the camp lose theirs while the scene is built, but only where no script and no animation could switch one on.

Every step writes one line that starts with `[Browser build]`. After the build `BuildTools` warns about any picture above 2048, and about any file with 2 MB or more of readable meshes that nobody needs.

**Not chosen:** smaller import settings on the bought pictures themselves (simple, but it changes files that are not ours and gets lost when a pack is imported again), and Unity's own "Optimize Mesh Data" (it goes by what a shader could read, and this one can always read a normal map).

**Measured** with `tools/bench` (Chrome, 1920x1080, three runs each, 2026-12-24), against the build before:

| | before | now |
|---|---|---|
| Browser memory in the town, without zombies | 609 MB | 212 MB |
| In the mall and the field, 40 zombies | 634 and 637 MB | 237 and 240 MB |
| Download (measuring build) | 92.9 MB | 83.9 MB |
| Work per picture, draws, triangles | 2.4 to 5.0 ms | the same |

From the build's own log: 1730 shapes (384.8 MB) no longer stay in main memory, 97 still do. The eleven pictures take about 23 instead of 149 MB on the graphics card. The pictures of the three places are the same to the eye.

## Consequences

- CI and clean clones cannot build the map. Only the owner's PC can make a build for the live server.
- Server and browser game must be built from the same generated scene and deployed together.
- Zombies walked straight at a player and stopped at walls (changed by [ADR 009](009-aim-senses-and-feel.md)). Waking only the zones near players is later work.
- The whole map is one download. Streaming parts of it (Addressables) is only needed if it grows.

## Not chosen

- **Load the map as a second scene.** FishNet would have to keep scenes in step, and the parts that look for the session once at start would have to change. Nothing is gained while one server runs one map.
- **Simple boxes for the server.** They would differ from what players see and touch.
- **The whole map on the server.** Simpler, but it puts the art itself on the VM and uses more memory.
