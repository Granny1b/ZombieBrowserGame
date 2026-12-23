# ADR 027: Speed in the browser: one benchmark, compiler settings and render settings

| | |
|---|---|
| **Status** | Accepted |
| **State** | Built and measured 2026-12-22 and 2026-12-23 on `claude/web-speed-1972bb`. Not online |
| **Date** | 2026-12-23 |
| **Deciders** | Project owner. Draft by Claude Code |
| **Roadmap item** | Phase 8, performance; plan steps 1, 4a and the render settings of `docs/next-wave.md` |
| **Supersedes / superseded by** | Changes where [ADR 008](008-playable-maps.md)'s maps get their browser render settings |

## Context

The owner wants many more zombies while the game stays smooth in the browser. The browser runs our game on one processor thread, and 60 pictures per second leave 16.7 ms of work per picture. Until now nobody could say how much of that is used: at 60 pictures per second, 3 ms and 15 ms of work look the same.

## Decision

1. **One benchmark for every session** (`tools/bench`, how-to in its [README](../../tools/bench/README.md)).
2. **The compiler setting stays as it is.** Unity's "Runtime Speed" brings nothing we can measure.
3. **"WebAssembly 2023" is worth switching on, and the owner decides,** because it ends support for older browsers.
4. **The browser gets its own quality level, "Web",** with render settings from git, on every map.

## 1. The benchmark

`BuildWebGL -bench` makes a release build with the measuring tools in it. The page address says what to show, for example `?bench=town:40,mall:80:4` (place, zombies, players). It works without a server, an account or a network.

- **Same picture every time.** Three fixed places on Alder Vale, and a crowd that always does the same: every fifth zombie is a soldier, some have lost limbs, some are dead, one in five stands still and strikes or is hit, the rest walk. It goes through the game's own zombie code, fed with made-up server messages. Only the four types that zones spawn count (`BenchCrowd.OrdinaryTypes`): with the eight guards of ADR 038 among the soldiers the crowd was a lighter one (711 instead of 784 draw calls in town:80), so numbers of 2026-12-23 between 7d3efbfe and this change cannot be compared with others.
- **What is measured.** The main thread's work per picture, from the first to the last thing Unity does: mean, 95 % and 99 %. Also draw calls, triangles and memory. The zombie counters of `CrowdDrawStats` stay empty (`-`) until the branch that counts them (`zombie-looks`) is merged. The page measures the same work with its own clock; the two agree within about 0.1 ms, and 0.4 ms on the slowed processor.
- **A slow computer.** Chrome can slow its processor 4 times. That imitates a weak laptop's processor, not its graphics card. Below 60 pictures per second the milliseconds of two builds no longer compare exactly: some work belongs to the second and not to the picture, so a slower build does more of it in each picture. For "how much faster" use the rows at full speed.
- **How exact.** On a quiet PC the runs of a case lie 0 to 7 % apart, mostly 1 to 2 % (once 14 %, or 0.35 ms, in an empty town). On a busy PC the numbers are worthless (once 79 ms instead of 7), so a run always uses `unity-slot.sh --alone`.
- **What it leaves out.** Network messages, prediction, the HUD and sound. A real game costs more than the table says.
- **In normal play** a Development or benchmark build writes the same numbers to the console every 10 seconds (`[Frame]`). In a release build all of it is switched off.

## 2. and 3. The compiler

All on the owner's PC (Ryzen 9 7950X, RTX 3090, Chrome, 1920x1080), Alder Vale's town, median of three runs. ms = main-thread work per picture.

| Zombies | Processor | Today | Runtime Speed | Runtime Speed + WebAssembly 2023 |
|---|---|---|---|---|
| 0 | full | 2.45 | 2.44 | **2.19** (-11 %) |
| 40 | full | 6.82 | 6.81 | **5.65** (-17 %) |
| 80 | full | 10.38 | 10.34 | **8.50** (-18 %) |
| 0 | slowed 4x | 12.17 | 12.20 | **10.93** (-10 %) |
| 40 | slowed 4x | 40.25 (24 pictures/s) | 40.16 (24) | **30.19** (32) (-25 %) |
| 80 | slowed 4x | 104.98 (9 pictures/s) | 104.27 (9) | **71.95** (14) (-31 %) |

So WebAssembly 2023 makes the same work 8 to 20 % faster (this table and the one below). On a slow computer the player gains more, because the pictures then also share less leftover work.

The jump from 40 to 80 zombies on the slowed processor (40 to 105 ms) is much steeper than at full speed (6.8 to 10.4 ms). Part of the reason is in the code: far zombies get new poses by the clock, so slow pictures carry more of them and get slower still. How big that part is was not measured. `zombie-looks` works on it.

| | Today | Runtime Speed | Runtime Speed + WebAssembly 2023 |
|---|---|---|---|
| Whole build folder | 86.84 MB | 87.36 MB | 87.11 MB |
| Program part of it | 10.13 MB | 10.67 MB | 10.41 MB |
| Build time, one run each | 13.5 min | 16 min | 13 min |

- **Runtime Speed** compiles our code exactly as today (`-O3`); only the last step over the finished program gets a stronger setting (`-O3` instead of `-O2`). It is not faster, takes longer and is bigger. So `BuildTools` keeps "Shorter Build Time". `-code <name>` chooses another one for a trial.
- **WebAssembly 2023** draws the same picture (an empty town is the same to the last pixel; with zombies under 1 % of the pixels differ). **Switched on by the lead on 2026-12-23**: every browser build has it; `-oldWasm` builds without it, into its own folder.

  The table above has it together with Runtime Speed. This is the final code of this branch, with the new render settings and Unity's default compiler setting, without and with WebAssembly 2023 (two runs each; 84.05 and 83.71 MB). So this is what switching it on would bring:

  | Case | Full: without | with | Slowed 4x: without | with |
  |---|---|---|---|---|
  | Town, 0 zombies | 2.37 ms | **2.19** (-8 %) | 11.82 ms, 60 pictures/s | **10.92**, 60 |
  | Town, 40 zombies | 6.74 ms | **5.59** (-17 %) | 39.62 ms, 25 | **29.65**, 33 |
  | Mall, 40 zombies | 7.05 ms | **5.91** (-16 %) | 40.59 ms, 24 | **30.94**, 31 |
  | Town, 40 zombies and 4 players | 8.26 ms | **6.63** (-20 %) | 45.31 ms, 22 | **34.72**, 28 |

  It also joined the local server with bots and played without an error in the browser.
- **Link-time optimisation** was not tried: an earlier trial was stopped after 34 minutes with memory nearly full (`MAP_PERFORMANCE.md`).

**What WebAssembly 2023 costs.** [Unity's list](https://docs.unity.com/en-us/engine/6000.3/manual/platform-specific/webgl/develop/webassembly-2023/wasm-2023-prereq) (checked 2026-12-22) asks for these browsers. In an older one the game does not start.

| Browser | Needed | From |
|---|---|---|
| Chrome and Edge | 91 | May 2021 |
| Firefox | 89 | June 2021 |
| Safari (Mac, iPhone, iPad) | 16.4 | March 2023 |

In an older browser the page says what is missing (Unity's loader checks it). A build without it (`-oldWasm`) runs in much older ones, as long as they have WebGL 2 (Safari from 15). Nobody has counted which browsers our players use. Only Chrome was tested.

## 4. The browser's own render settings

**Before.** The browser used the quality level "PC". Alder Vale then swapped in lighter render settings while its scene was loaded (`ScenePipelineOverride`). Those lay in a folder that is not in git, and every other map ran with the heavy PC settings.

**Now.** `ProjectSettings/QualitySettings.asset` has a third level, "Web", with `Assets/Settings/WebGL_RPAsset.asset`: one shadow cascade, no soft shadows, a 2048 shadow map up to 64 m, 0.8 render scale. These are the values Alder Vale had. The rest of "Web" is a copy of "PC". The component and its lines in `LocalMapGenerator` are gone. `MapSceneProcessor` removes the leftover from maps made earlier, so the map does not have to be made again.

- "Web" is the last level, because platforms name their level by its position (Server 0, Standalone 1, WebGL 2). `WebSettingsTests` checks the positions, and that the settings need nothing that is not in git.
- "Web" is left out of Windows builds, "PC" and "Mobile" out of browser builds, so their shader versions are not downloaded.

| | Before | Now |
|---|---|---|
| Whole build folder | 86.84 MB | **84.05 MB** |
| Memory, town without zombies | 630 MB | **581 MB** |
| Town, 0 zombies: full / slowed 4x | 2.46 / 12.18 ms | 2.43 / 12.11 ms |
| Town, 40 zombies | 6.82 / 40.93 ms | 6.89 / 40.16 ms |
| Mall, 40 zombies | 7.20 / 42.79 ms | 7.22 / 41.64 ms |
| Field, 40 zombies | 6.90 / 38.34 ms | 6.99 / 38.20 ms |

The pictures of all four cases are the same to the eye. No shader is missing, and the console has no error it did not have before.

The known trap did not appear: `Mobile_RPAsset` once drew no lit shapes in the browser (`GL_INVALID_OPERATION`). With the new settings both Alder Vale and the grey box draw lit shapes with shadows, without that error.

Real run on 2026-12-23: a local server with 150 zombies and six bots, and this build in Chrome. The browser joined, walked for two and a half minutes and fired. No error on the browser's side.

## 5. Shadow distance and detail bias: not changed

Tried on the new build with the runner's `--switches`, two runs each, right after the three runs of the first column. ms = full / slowed 4x.

| | Today: 64 m, bias 2 | Shadows to 40 m | Detail bias 1.5 |
|---|---|---|---|
| Town, 0 zombies | 2.43 / 12.11 | 2.43 / 12.07 | **2.12 / 10.56** |
| Town, 40 zombies | 6.89 / 40.16 | 6.77 / 39.99 | 6.46 / 39.42 |
| Mall, 40 zombies | 7.22 / 41.64 | 7.18 / 41.63 | 6.92 / 40.11 |
| Field, 40 zombies | 6.99 / 38.20 | 6.89 / 39.41 | 6.87 / 37.79 |
| Draw calls, town, 0 zombies | 405 | 380 | 294 |

- **Shadow distance stays 64 m.** 40 m gains nothing we can measure, and sunlight then falls through the mall's walls further away than that.
- **Detail bias stays 2 until the owner has seen the pictures.** 1.5 saves 0.1 to 0.4 ms, or 0.4 to 1.5 ms on the slowed processor. In return small things vanish closer to the player: in the mall the hanging lamps and some flowers are gone at once. It is one number (`lodBias` of "Web").

## 6. Looked at, not changed

**Physics the client does not use.** On Alder Vale one physics step costs 0.085 ms, or 0.40 ms on the slowed processor. A client takes 30 a second plus one for each replayed tick, by estimate 120 to 150 a second. That makes about 0.2 to 0.25 ms per picture at 60 pictures per second, or 1 to 2.5 ms on the slowed processor (the more, the fewer pictures it manages). Worth a small task of its own later, because it touches prediction. The number of steps is an estimate from the code, not a measurement.

**Occlusion culling** (not drawing what is behind walls). The roadmap has it ticked, but no map has the data for it. A trial with one setting (walls from 4 m, holes from 0.4 m; five minutes to compute) made everything slower:

| | Without | With |
|---|---|---|
| Town, 0 zombies: full / slowed 4x | 2.58 / 12.02 ms | 2.82 / 13.58 ms |
| Town, 40 zombies | 6.78 / 40.39 ms | 7.30 / 42.26 ms |
| Mall, 40 zombies | 7.20 / 41.61 ms | 7.79 / 44.78 ms |
| Field, 40 zombies | 6.92 / 37.99 ms | 7.51 / 40.74 ms |
| Draw calls, mall | 529 | 524 |
| Whole build folder | 84.05 MB | 88.11 MB |

The map draws its walls in big joined pieces, so little can be left out, and the check itself costs time. Not worth it. The roadmap's tick should go.

## Consequences

- Every session can say what a change costs in the browser, with the same places and the same crowd.
- The browser's render settings can be tuned without touching Windows, and a fresh clone has them.
- "Web" must stay the last quality level, and a new level goes behind it, not before it.
- Nothing here has run on a real laptop. The benchmark's README says how; its network mode was tried on the same PC only.
