# Performance report (2026-12-16)

**Showing the weapons costs 0.17 ms per frame with 10 other players: 6% of the frame, limit 10% (ADR 005, round 4).** The first version cost
0.32 ms (13%) and did not pass.

## How it was measured
Web build, Chrome on the owner's PC (Ryzen 9 7950X, RTX 3090), 1920x1080, frame limit off, server and 10 armed bots on the same PC. Uncapped
times; at 60 Hz the whole frame is a sixth of what is available.

A test build (not committed) switched every weapon off and on again every 5 seconds in the same running game, for 2 minutes. Each stretch is
compared with its two neighbours, so it hardly matters how many players happen to be in view. Off means: no weapon models, no arm or
finger motion, no turned chest. The planted feet stay on; they take 0.7% of the frame (profiler).

| 10 bots | weapons on | off | difference |
|---|---|---|---|
| First version: mean / p50 / p95 ms | 2.50 / 2.41 / 3.32 | 2.21 / 2.11 / 3.01 | +13% / +14% / +10% |
| Now: mean / p50 / p95 ms | 2.98 / 2.90 / 3.78 | 2.81 / 2.72 / 3.56 | +6.2% / +6.7% / +6.2% |

Between neighbours the difference is 0.17 ms with a standard error of 0.03. The two rows are two sessions with other fights in view: compare on
with off in a row, not one row with the other.

**Why not the old build against the new one.** That was tried first: old 390 to 478 frames a second in five runs, new 360 to 367 in three (first
version, or with only the shadows saved). The old build alone differs by 20% from run to run, because the bots walk other ways.

## Where the time goes (Chrome profiler, 10 bots, before the last saving)
| Part | Share of the frame |
|---|---|
| Skinning the bodies on the CPU (a web limit, in the old build too) | 32% |
| URP rendering | 35% |
| Animator | 11% |
| `PlayerWeaponView.Show` (pose, two arms, fingers, all players) | 2.9% |
| `FootPlanter` | 0.7% |

## What was done
- A carried or far weapon is drawn as **one mesh** instead of two or three (`LocalWeaponSetup` bakes it, child `Whole`).
- Only the weapon in the hands casts a shadow.
- Weapons on the hip are drawn up to 15 m from the camera, those on the back up to 35 m, the one in the hands always.
- Arms and fingers are skipped for a body that is not visible. Nothing is sent over the network for any of this.

## Not measured
- Weaker PCs and other browsers. Phase 8 has the web frame rate as a whole; skinning is the first thing to look at.
- Memory per shot in the running client with a profiler. Tests check that the pose model and the weapon view allocate nothing per frame and shot
  (`WeaponPoseModelTests`, `WeaponViewPlayTests`).
