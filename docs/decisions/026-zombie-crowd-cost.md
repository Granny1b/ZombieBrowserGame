# ADR 026: What a crowd of zombies may cost in the browser

| | |
|---|---|
| **Status** | Accepted |
| **Date** | 2026-12-22 |
| **Deciders** | Project owner (more zombies while the browser stays smooth). Design and implementation by Claude Code |
| **Roadmap item** | Next wave, plan steps 4 and 5 ([next-wave.md](../next-wave.md)) |
| **Supersedes / superseded by** | Replaces the frame-time measures of [ADR 006](006-zombies-limb-loss.md) round 3 (fixed count, own timers, shadows to 20 m) and the held gear of [ADR 015](015-limbs-helmets-armor.md) |

## Context

The browser skins every body on the processor, on one thread. ADR 006 therefore moves only the ten nearest zombies in full and draws the others as baked poses, 10 to 15 a second. Three costs were left:

- The Animator of a baked body still ran every frame, also behind the camera, although its picture changed only with a new pose.
- Nothing limited how many bodies were baked or changed over in one frame, and two bodies at the same distance could take turns.
- Every body used its finest mesh at every distance. The artist has since made three lighter levels of all 43 looks.

## Decision

1. **A baked body rests.** Its Animator is off. `ModularZombie.Rebake` moves it by hand to the present moment and takes the pose. A clip that starts in between starts at its own time, so attacks and deaths keep their timing. Out of view nothing is moved or baked. Sounds follow the clock of the clip instead of the Animator, so an unseen zombie is still heard. Gear simply hangs on the bones, which stand still between two poses.
2. **One plan for the whole crowd.** `ZombieDrawPlan` decides every frame, from numbers only: who moves in full, who casts a shadow, who takes a new pose, and which mesh level each has. Changes have slack: a body takes another's place only when it is 15% nearer, and at most two start and two stop moving in full in one frame. New poses are limited per frame; the most overdue go first.
   **What the player looks at comes first** (owner, 2026-12-22: "highly optimized but not too much cost of quality of game play"). A zombie this player hits moves in full with its finest mesh for 2.5 s at any distance, its fall included. One that attacks counts as half as far away.
   **Through a scope** (`CameraZoom`, ADR 031) full motion, shadows and blood go by the apparent distance: at 8x, one at 72 m gets what one at 9 m gets. What is beside the picture then counts like what is behind the camera. The mesh level already follows the field of view, so it is not scaled again.
3. **Shadows up to 20 m, for at most the 40 nearest.** A limit of ten was tried: it saved nothing that can be measured, and zombies in the middle distance visibly lost their shadow.
4. **Four mesh levels**, chosen by the depth in front of the camera times the tangent of half its field of view (12, 25 and 45 m at 50 degrees, so 9.7, 20 and 36 m in the normal view). Finer at once, so aiming brings the detail back; coarser only 10% farther out and after half a second. A baked body changes its mesh together with its next pose, never outside the limit.
5. **A change of the mesh changes nothing else.** `ModularZombie.SetDetail` writes all four styles, so a pooled body that comes back with another look has no old mesh. It does not touch lost limbs, helmet, motion or events, and never calls `Restore`.
6. **The mesh bank.** `ZombieLocalLook` copies the lighter meshes of the looks the game uses (four outfits and three soldiers) into one local asset per zombie type, in the `Data` field of its registry entry. The copies leave out tangents and second UVs, which the materials do not read, and hold only as many bones per vertex as the renderer uses at that level. The artist's prefabs are never referenced, so nothing else reaches a build. A body compares the bank with its own meshes first: with no bank, or the bank of another prefab (the owner can switch a type's prefab), the original mesh is drawn at every distance.
7. **All numbers are data**: `Content/Zombies/Resources/ZombieLook.asset`. They are looks only: not in a hash, and server and client need not agree on them.

## Consequences

- The number of zombies near the player no longer decides the frame time alone: ten are skinned, at most eight others take a pose per frame, and the rest are plain meshes.
- With very many bodies in view at a low frame rate the poses are shared out, so far zombies move in coarser steps instead of slowing the game down. A corpse's last pose gets more urgent the longer it waits, so it is not left standing.
- Bones of a baked body are where its picture is, not where the Animator would be now. Whatever reads a bone (gear, a dropped helmet, a detached limb) matches the picture. Hits do not use bones.
- `Animator.GetCurrentAnimatorStateInfo` is out of date on a baked body. Use `ModularZombie.ClipTime`.
- The controller must keep its rules: every state at speed 1, no transitions of its own.
- Two traps in Unity when an Animator is moved by hand: the first `Update` after a `CrossFade` only starts it and loses its time, so `Rebake` sends an empty one first; and one `Update` longer than the blend leaves the new clip at its start, so a body that was unseen for long goes straight to the right moment.
- A new outfit, soldier or special zombie must be listed in `ZombieLocalLook`, or it is drawn with its original mesh at every distance. Each look costs download (see below).
- The mesh bank is local, like all bought art. A PC that builds the web page must run `Tools > Setup > Apply All Local Looks` once after new meshes arrive. `Map Local Zombie Look` does the same for the setup's own four, but not for a zombie that was chosen in the Model Manager.

## Validation

**Common benchmark** (ADR 027, `tools/bench`): town of Alder Vale, 1920x1080, Chrome without a window, Ryzen 9 7950X and RTX 3090, quiet PC, median of three runs of 8 s, spread at most 3%. Before = commit 29d4a71, after = commit ec49631 with the benchmark, both compiled with BuildTimes. Work on the main thread per picture, in ms:

| Zombies | Processor | Mean before | Mean after | 95% before | 95% after | Pictures/s before | after |
|---|---|---|---|---|---|---|---|
| 40 | full speed | 6.93 | 5.93 | 9.80 | 6.89 | 60 | 60 |
| 80 | full speed | 10.30 | 7.44 | 12.75 | 8.25 | 60 | 60 |
| 40 | slowed 4 times | 42.42 | 31.01 | 50.79 | 36.85 | 23 | 31 |
| 80 | slowed 4 times | 104.19 | 34.20 | 111.28 | 39.01 | 9 | 28 |

The step from 40 to 80 zombies on the slowed processor cost 62 ms and costs 3 ms now.

**Download** (Brotli): data 80.78 to 82.02 MB, code 10.13 to 10.14 MB, together 1.25 MB more. The limit was 7 MB.

**Each step alone**, own short scene (100 fixed places on the map, page of 960x600, 4 s per run, median of three), processor slowed 4 times, mean ms:

| Build after, with | 40 zombies | 80 zombies |
|---|---|---|
| resting Animators only | 38.30 | 104.44 |
| and the limits per frame | 32.53 | 36.81 |
| and the lighter meshes (final) | 20.30 | 29.82 |
| final, shadows for 40 instead of 10 | 20.37 | 30.32 |

The limits matter most: without them a slow picture bakes more poses (54 at 80 zombies), which makes the next one slower still. The price is that far zombies on a slow computer move in coarser steps, about four poses a second at 28 pictures a second.

The common benchmark and the real run above and below were made with ShadowCount 10; the shipped value is 40.

**Pictures**: the same frozen instant with the lighter meshes and with the originals, 40 and 80 zombies, normal view and a 4x scope. At most 0.6% of the pixels change by more than 8 of 255, and enlarged there is nothing to see. These are still pictures at dusk, the map's fixed light.

**Real run**: this build in Chrome on a dedicated server with 300 zombies and six shooting bots for one minute, at most 27 zombies near the player: no exceptions, corpses and cut bodies lie as they should.

**Tests**: the plan, the mesh bank and the swap in EditMode; in PlayMode a resting body beside one that is always animated keeps its clip time within 0.02 s through walking, attacks, a cut leg, 1.5 s unseen, and death.

**Not checked**: a real weak laptop (the slowed processor only imitates one, and not its graphics), other browsers than Chrome, and 80 zombies on a real server.

## Considered and not done

- **Sharing the soldiers' limbs with the ordinary zombie** (`lod-5`): saves download, but the seams differ per outfit.
- **Animation on the graphics card**: later, only if the measurements ask for it.
- **One merged mesh per zombie** (`render-3`): a cut one needs its parts, and the lighter levels already cut most of the cost.
