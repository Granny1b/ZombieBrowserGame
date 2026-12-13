# ADR 003: Third-person character: input/state model, posture, aim, fire origin and animation

| | |
|---|---|
| **Status** | Proposed. The owner's decisions D1-D8 (2026-12-13) are recorded below; the project owner sets `Accepted` (see [README.md](README.md)). |
| **Date** | 2026-12-13 |
| **Deciders** | Project owner (Sam). Research and draft by Claude Code. |
| **Roadmap item** | Phase 2: all four checkboxes (camera; movement; animator; camera vs. muzzle aim resolution) |
| **Supersedes / superseded by** | none. Player-vs-player collision is its own decision: [ADR 004](004-player-collision.md). |

**How to read this document.** Statements with a link are facts from that source, checked on 2026-12-13. Statements about our code refer to the `feat/player-third-person` branch. Statements marked **Judgement:** are opinion.

## Context

Phase 1 (ADR 001) built a predicted capsule: the owner simulates `PlayerMotorSimulation.Step` and FishNet reconciles `MotorState` from the server. Other clients draw remote players interpolated 3 ticks behind the newest received state, and the server rewinds analytic hitbox capsules to the exact view time a shot reports. Phase 2 turns that capsule into a third-person character that "feels good to move and aim in multiplayer" (roadmap milestone).

What exists today (code read 2026-12-13):

- `PlayerInput` = `Move` (Vector2), `Yaw` (float), `Buttons` (byte: Jump, Sprint, Fire). `MotorState` = `Position`, `Yaw`, `VerticalVelocity`, `Grounded`. Sprint works in any direction and costs nothing; speed changes are instant.
- `PlayerInputSampler` has a camera pitch, but pitch is not sent. The camera (`PlayerFollowCamera`) is one fixed offset with one sphere cast.
- The remote-state broadcast sends per player id u16 + feet (three 16-bit offsets, y packed) + yaw u16: **9 bytes on level ground, at most 11**, plus about 20 bytes per message (ADR 001 M3).
- Debug fire starts at feet + 1.6 m towards the camera's forward point, without a camera raycast. The server accepts a client origin within 3 m of the shooter's *current* eye and tests hitboxes only, never level geometry.
- The server replaces a missing input with "stand still, keep yaw" (`FishNetPredictedMotor.Simulate`).

Constraints:

- **Rule 1 (server authoritative):** the client sends requests (desired posture, buttons, pitch). The server's `Step` decides sprint permission, stamina, posture and the shot result.
- **Prediction:** every value that changes a later tick must be in `MotorState`, because FishNet reconciles that struct and replays the newer inputs from it ([FishNet: advanced controls](https://fish-networking.gitbook.io/docs/guides/features/prediction/creating-code/advanced-controls)).
- **Lag compensation:** client interpolation and server rewind must stay bit-identical for every field, as they are for feet and yaw now.
- **Rule 4 (paid assets):** the character art is Synty (D1). It must never enter git, and committed prefabs, scenes and code must not reference it.
- **Rule 5 (data-driven):** movement, hitbox and camera values live in definitions with a dev tool.
- **WebGL:** single-threaded wasm main thread; no new heavy runtime packages without measurement.

## Requirements

| # | Requirement | Weight |
|---|---|---|
| G1 | Server authoritative: the client never sends a result (position, hit, stamina, posture) | Gate |
| G2 | Deterministic replays: same build, same inputs and reconciled state give the same states | Gate |
| G3 | Client draw and server rewind agree exactly, for every replicated field | Gate |
| G4 | No paid asset in git or referenced from committed content | Gate |
| R1 | Feels good: acceleration, sprint rules, posture, responsive camera and aim | 5 |
| R2 | Shots behave the same for every player: no shooting from places the shooter's body cannot see from | 5 |
| R3 | Bandwidth per visible player stays small (zombies in Phase 6 share the budget) | 4 |
| R4 | No CPU cost on the dedicated server for visuals (no Animator, no bones) | 4 |
| R5 | WebGL frame time: little extra per remote player | 3 |
| R6 | Can be tuned with dev tools, without code changes | 3 |

## Options and decisions

Each question lists the options considered and the owner's decision of 2026-12-13.

### D1. Character art and animation source

- **A.** A CC0 placeholder humanoid with CC0 clips committed to git (for example Quaternius Universal Animation Library, licensed CC0 by its author: [UAL](https://quaternius.com/packs/universalanimationlibrary.html), [UAL 2](https://quaternius.com/packs/universalanimationlibrary2.html)).
- **B.** Mixamo or Unity Starter Assets, committed. Rejected: their terms do not clearly allow redistributing the raw files from a public repository. **Judgement:** treat them like paid assets.
- **C.** The Synty character (POLYGON Apocalypse) with the Synty Animation Base Locomotion pack, kept local, used only through asset IDs and a git-ignored local mapping. The committed placeholder stays the capsule.

**Decision: C.** In this round (S0-S3) nothing changes visually. In round 2 the character is wired up through asset IDs: committed code knows IDs such as `character.player` and the Animator parameter names; a git-ignored local mapping on the PC maps the IDs to the Synty prefab and clips (and to an Animator Controller generated locally from them). Clones, CI and the VM get the capsule. Synty files stay in `client/Assets/Synty/` (git-ignored); they are never copied into `Assets/Game/`, never referenced from committed prefabs, scenes or code, and never uploaded anywhere.

Consequences: there is no committed humanoid, so the animation driver must work without an Animator (capsule) and tests cannot depend on clips. Builds made on the PC contain the Synty character, builds made elsewhere the capsule.

### D2. Player-vs-player collision

Decided in [ADR 004](004-player-collision.md): soft separation, server-only push.

### D3. Camera

- **Own rig:** extend `PlayerFollowCamera` into pivot, shoulder, camera, with two sphere casts on the Level layer, fast-in/slow-out collision, a smoothed shoulder swap, aim zoom (distance and FOV) with sensitivity scaling, and a posture eye-height blend.
- **Cinemachine 3.1:** `CinemachineThirdPersonFollow` offers shoulder offset, camera side (0..1, so a swap can blend), distance, damping and built-in obstacle avoidance ([Third Person Follow](https://docs.unity3d.com/Packages/com.unity.cinemachine@3.1/manual/CinemachineThirdPersonFollow.html)); `CinemachineThirdPersonAim` finds the aim target ([Third Person Aim](https://docs.unity3d.com/Packages/com.unity.cinemachine@3.1/manual/CinemachineThirdPersonAim.html)). A Unity issue measured `CinemachineBrain.LateUpdate` at 1.2-2 ms on Android ([issue tracker](https://issuetracker.unity3d.com/issues/android-profiler-cinemachinebrain-dot-lateupdate-has-big-latency-when-using-simple-camera-setup-on-android-devices)); there is no WebGL measurement.

**Decision: own rig, no Cinemachine.** The aim resolution (camera ray, aim point, blocked check) must be our own code anyway, because the server cannot depend on a camera package. **Judgement:** about 200 lines; it keeps the frame order with the input sampler and the tick smoother, and adds no package to WebGL. Tunables in `ThirdPersonCameraDefinition` (client-only). The dedicated server boots the same scene, so the main camera with its rig exists there, but the component disables itself on the dedicated server (`GameInfo.IsDedicatedServer`) and the simulation never reads the camera asset.

Implemented in round 2 (step S6): `ThirdPersonCameraRig` (replaces `PlayerFollowCamera`) with the pure `CameraRigMath` (unit-tested with a fake sphere caster). Pivot = smoothed graphics position + the eye height the rig is given (smoothed; Stand for now, the posture's once crouch is simulated). Shoulder = pivot + `ShoulderOffset` (0.6, 0.3) rotated by yaw only, mirrored by the shoulder side (Q, SmoothDamp 0.15 s). Camera = shoulder + 4 m back along the look rotation. Aim (right mouse held) blends distance 4 -> 1.6 m, shoulder x 0.6 -> 0.45 and FOV 60 -> 45 over 0.15 s (smoothstep) and scales mouse look by tan(fov/2)/tan(60/2). Collision: sphere casts pivot -> shoulder and shoulder -> camera (r 0.2, `GameLayers.LevelMask`, triggers ignored); each gives a limit in metres along its segment (hit distance minus a 0.05 m skin, so the second cast never starts touching the wall the first stopped at, which a sphere cast may not report), pulled in at once, eased out (SmoothDamp 0.4 s) and dropped once nothing is in the way; the applied length is min(desired, limit). A first version limited a fraction of each segment, so aiming next to a wall (the desired distance falling from 4 to 1.6 m) dived the camera far closer than the wall required (0.85 m with a wall 2 m behind) and crept back over a second; metres keep what the wall allows while the aim blend and the shoulder swap keep their own timing. Never closer than 0.3 m to the shoulder, except that a final pivot -> camera cast pulls the camera in front of anything between pivot and camera (never inside geometry beats the minimum). Below 0.5 m from the pivot the local character's renderers are hidden. A crosshair dot marks the screen centre (client-only IMGUI). In this round aim is camera-only: it is not in `PlayerInput` (round 3 adds the Aim bit, which changes move speed); the shoulder side is never sent. Frame order: FishNet's TimeManager (ticks and the graphics smoother) in Update before everything, the input sampler's mouse look in Update, the rig in LateUpdate.

### D4. Prone

**Decision: out of the Phase 2 milestone.** `Posture.Prone = 2` is reserved in the enum and in the 2-bit wire field now, so the format does not change when it comes. A CharacterController capsule is always upright ([CharacterController.height](https://docs.unity3d.com/ScriptReference/CharacterController-height.html)), so prone needs a short controller plus yaw-dependent horizontal hitbox capsules; that is ticketed (plan step S14).

### D5. Fire origin

- **Eye centreline:** origin = the shooter's server-state feet + eye height of its posture, at the tick of its input. The camera only chooses the aim point.
- **Shoulder/muzzle:** origin offset to the camera's shoulder side; the shoulder side would have to go on the wire and be reproduced by the server.
- **Animated muzzle bone:** not reproducible on the dedicated server, which runs no Animator.

**Decision: eye centreline, rebuilt on the server.** "Fire from muzzle" in the roadmap means the visual tracer and muzzle flash only. Consequences: the shoulder side never goes on the wire. A shot that can reach someone also exposes the shooter's head to them (symmetry, **Judgement:**). Corner peeking resolves itself: the camera can see around a corner, but the eye-to-aim-point ray hits the corner, and the client shows a "blocked" marker. The same structure is described for third-person shooters by Forrest Smith ([Adventures with guns in a third person shooter](https://www.forrestthewoods.com/blog/adventures_with_guns_in_a_third_person_shooter/)), and Fortnite changed its peeking behaviour in v5.10 for the same reason ([PCGamesN](https://www.pcgamesn.com/fortnite/fortnite-ghost-peeking-fix); press coverage, not a primary source).

Server validation (plan step S10): `FireRequest` gains `InputTick` (the owner's tick of the Fire press). The server buffers the request until that replicate has run, rebuilds the origin from the shooter's own recorded pose at that tick, checks the direction against the input's yaw/pitch within `atan2(0.8 m, distance) + 3°` (camera parallax), clamps the range at the first level hit (a `Physics.Raycast` on the Level layer, no rewind needed for static geometry), then rewinds the hitboxes as today. The 3 m `MaxOriginOffset` check around the *current* feet goes away (it also caused honest rejections at 120 ms, ADR 001 section 11).

Client: the camera ray starts at the point on it closest to the shooter's eye (`t0 = max(0, dot(eye - camPos, camFwd))`), so geometry between camera and player is ignored; it is raycast against the Level layer and the drawn remote hitboxes to give the aim point P; direction = normalize(P - eye). A per-frame eye-to-P level raycast drives the blocked marker.

### D6. Upper-body aim pitch

- **Procedural:** spread pitch over Spine/Chest/UpperChest with `Animator.SetBoneLocalRotation` in `OnAnimatorIK` ([API](https://docs.unity3d.com/ScriptReference/Animator.SetBoneLocalRotation.html)).
- **Additive aim-pose blend tree:** needs aim up/neutral/down clips per weapon hold.
- **Animation Rigging (Multi-Aim, Two Bone IK):** a new package; its cost on the WebGL main thread is unmeasured.

**Decision: procedural** in Phase 2. Animation Rigging is reconsidered in Phase 3 for weapon hand IK, then culled by distance and visibility.

### D7. Acceleration

**Decision: short acceleration and deceleration (about 0.1-0.15 s), with `Vector2 HorizontalVelocity` in `MotorState`, reconciled.** **Judgement:** instant start and stop is the main reason a capsule does not feel good to move. Because the velocity is reconciled state, replays stay exact, and the owner's animation gets a clean, correction-free velocity.

### D8. Lost or late input on the server

- **Keep "stand still, keep yaw",** but carry the level-triggered fields (desired posture, pitch, aim, walk) from the last known input.
- **Repeat the last known input without its edge buttons** (Jump, Fire).

**Decision: repeat the last known input without edge buttons, after measuring it.** With posture, aim and stamina in the state, a default input would stand a crouched player up, drop the aim speed and regenerate stamina on the server for that tick, and the owner would get a correction. Repeating `Move` probably also removes some of the 0.15-0.23 m single-tick corrections ADR 001 saw at 120 ms (M5), which is unproven. Measure the `[Bot] correction` lines at 120 ms delay with the old and the new fallback before relying on it.

## The model

### Input (client to server, per tick)

| Field | Type | Meaning |
|---|---|---|
| `Move` | Vector2 | as today |
| `Yaw` | float | as today |
| `Pitch` | float | camera pitch, degrees; the server clamps it to the posture's limits |
| `Buttons` | ushort | Jump=1, Sprint=2, Fire=4 (as today), Walk=8, Aim=16; Jump and Fire are edges, the rest are held |
| `RequestedPosture` | byte | the **absolute** desired posture (0 Stand, 1 Crouch, 2 Prone reserved). The sampler turns a toggle key into this value; never a toggle edge, so a lost or repeated input cannot flip the posture twice |

`Sanitize` keeps the current pitch when the received one is not finite, clamps it, maps unknown postures to Stand and clears unknown buttons.

### Motor state (server to owner, reconciled)

Added to `MotorState`: `HorizontalVelocity` (Vector2, D7), `Pitch` (float), `Posture` (byte) and `PostureTicks` (byte, transition counter), `Stamina` (ushort, milli-units) and `RegenDelayTicks` (byte), and for the vault (step S12) `VaultTicksLeft` (byte), `VaultStart`, `VaultEnd` (Vector3).

**Integer timers and stamina.** Stamina, delays, posture transitions and vault progress are integers counted in ticks, so replays and the server agree exactly on the same build. **Judgement:** accumulated float timers would add to the existing WebGL (wasm) vs. Linux (Mono) float differences that reconcile already has to correct. Stamina is motor state for now; Phase 7 (survival) reuses the same value, and Phase 5 decides whether it is persisted.

### Rules in `Step` (steps S7, S8, S12)

- Gait: walk (Walk held), run (default), sprint. Sprint only when grounded, standing, moving mostly forward (move.y > 0.5, within about 45°), not aiming, and with stamina; restarting after exhaustion needs a threshold (hysteresis). Aim multiplies speed (about 0.6), backward and strafe too (about 0.75).
- Posture: going down is always allowed; standing up only if the taller capsule fits (`IMotorBody.CanOccupy`, a `Physics.CheckCapsule` on the Level layer only, never players); no posture change in the air. `Step` sets the controller shape from the state every tick, and `Reconcile` sets it before teleporting, so replays collide with the right capsule. The root stays at the feet (center = height / 2).
- Vault: on Jump with a low obstacle ahead (level probes only), the state stores start, end and ticks left, and the position is a pure function of them (Teleport, no Move), so a replay reproduces it.

### Remote-state broadcast (server to every observer, per tick)

| Field | Today | New |
|---|---|---|
| id, feet, yaw | 9 B level ground (max 11) | unchanged |
| `Pitch` u8 | - | -90..90° mapped to 0..255 (about 0.71° per step). Fixed range, so tuning cannot change the format |
| `Flags` u8 | - | posture 2 bits (Prone reserved), aiming 1, airborne 1, vaulting 1, sprinting 1, 2 spare. No shoulder bit (D5) |
| **Per player** | **9 B (max 11)** | **11 B (max 13)** |

At 30 Hz that is 270 to 330 B/s per visible player (+22%); with 19 others in view, the ADR 001 estimate of about 52 kbit/s for player states becomes about 63 kbit/s. `MaxEntryBytes` 11 -> 13 and `MinEntryBytes` 9 -> 11 (the MTU chunking and the corrupt-count guard use them). Locomotion speed and direction are not sent: the client derives them from the interpolated feet ((feet[t+1] - feet[t]) x 30, rotated by the interpolated yaw). No stamina, velocity or Animator parameters are sent.

### Other messages

| Message | Today | New |
|---|---|---|
| Input upload (`ReplicateData`, auto-serialized) | 13 B per tick (Vector2 8 + float 4 + byte 1) | 19 B (+ Pitch float 4, Buttons ushort +1, RequestedPosture +1), about +180 B/s per player before FishNet's input redundancy. An i16 pitch quantized *before* the owner simulates would give 17 B; not worth a custom serializer now |
| Reconcile (`MotorState`, owner only) | about 21 B | about 65 B with the vault block, about 41 B with a serializer that skips the vault block when idle (only if the owner's downstream matters) |
| `FireRequest` | Origin, Direction, Tick, Alpha | + `InputTick` u32 (4 B per shot). Origin stays for diagnostics only |

### Interpolation rule for every field (G3)

`PoseInterpolation` in `Game.Net` is the only place that blends two received states, and both the client (`PoseBuffer.TrySample`) and the server (`HitboxHistory.Blend`) call it, for every field:

- feet: component lerp (as today); yaw: shortest-arc lerp (as today); pitch: plain lerp of the dequantized values;
- **discrete fields** (posture, flags): `alpha < 0.5 ? from : to`, one function used by both sides.

The server records exactly the dequantized broadcast values in the hitbox history (as it does for feet and yaw), and `Rewind_*_MatchesTheClientPoseBufferExactly` gets cases with a posture change between two ticks at alpha 0.49 and 0.51. Hitboxes switch posture instantly at that rule; the drawn body blends over about 0.2 s. A deterministic posture-blend byte is added only if that mismatch is visible.

### Hitboxes per posture

`HitboxLayoutDefinition` holds head, torso and legs capsules plus the eye height per posture (stand: the Phase 1 values; crouch starting values: head 1.00-1.26 r 0.13, torso 0.50-1.06 r 0.26, legs 0.00-0.50 r 0.22, eye 1.10; the research draft had torso 0.55-1.00 r 0.27, which is shorter than its own diameter and fails the inspector's validation). Still three analytic vertical capsules per target, so the rewind cost is unchanged and the server needs no bones. Pitch is stored for the aim pose, not for capsules.

### Animation (round 2, D1 and D6)

The Animator is driven from replicated or predicted state, never replicated itself (no NetworkAnimator): the owner from its predicted state (HorizontalVelocity, posture, aim) and the sampler's per-frame pitch; remote players from the interpolated broadcast at the shared view time (velocity derived from two samples, posture and flags, pitch); host views from the recorded states. Jump, land and vault are edge-detected from the flags. Root motion off. A small `PlayerAnimationDriver` (Game.Player) writes stable parameter names (`MoveX`, `MoveZ`, `Speed`, `Posture`, `Grounded`, `Aiming`, `AimPitch`, `Vaulting`) and does the procedural spine pitch (D6). It does nothing without an Animator (the committed capsule), and the Animator is disabled on the dedicated server (`GameInfo.IsDedicatedServer`); hitboxes stay maths. Remote players use `AnimatorCullingMode.CullUpdateTransforms` ([API](https://docs.unity3d.com/ScriptReference/AnimatorCullingMode.html)).

Implemented in round 2 (step S11, first part; D1): an `AssetRegistry` (Game.Core) resolves `character.player`: the committed registry (`Assets/Game/Content/AssetRegistry.asset`) maps it to nothing, so clones, CI and the VM keep the capsule; the git-ignored local override (`Assets/AssetRegistry/Local/Resources/AssetRegistryLocal.asset`, created by `Tools > Setup > Create Local Asset Registry`) maps it to a trimmed local copy of POLYGON Apocalypse `SM_Chr_Hunter_Male_01` with an Animator Controller generated from Synty ANIMATION Base Locomotion clips (Polygon, masculine, in place). The override reaches client builds only through its `Resources` folder; the Linux server build moves that folder aside and fails if its build report contains any asset from the paid or local folders. `CharacterVisual` (Game.Player, on the graphics child, client only) instantiates the model and hides the capsule; `PlayerAnimationDriver` writes `MoveX`, `MoveZ`, `Speed`, `Grounded`, `Jump`, `Land` (triggers) and reserves `Posture` and `AimPitch`. Differences from the plan above, because S4/S5/S7 are not done yet: the owner's and host's velocity is the newest tick's step displacement (there is no `HorizontalVelocity` in `MotorState` yet), and remote players have no airborne flag yet, so the client estimates it from the received heights: falling faster than 12 m/s, or second differences over ticks two apart equal to gravity +-25 % in four windows in a row (two when the first rises faster than about 3.9 m/s, a jump's take-off). A single window, the first version, played a jump at every ramp crest for remote players: a crest is one kink in the height curve, which at sprint on the grey-box ramps gives one window that looks like gravity; a kink bends at most three neighbouring windows, unevenly, so it never passes four in a row, nor two above the take-off speed. Missing states give "unknown" and the last estimate is held, so lost or late states never land a jump in mid-air. Jump and land are edge-detected from that and from `MotorState.Grounded`. The driver's values and the remote falling speed are in a client-only `CharacterAnimationDefinition` (`PlayerAnimation.asset`). `Aiming` and `Vaulting` are not parameters yet; crouch states (S8) and the procedural spine pitch (D6) come in round 3. The controller's layer 0 is one 2D freeform directional tree (idle, walk ring at the clips' natural 1.46 m/s, run ring at `WalkSpeed` 4.5 m/s, sprint forward at `SprintSpeed` 7 m/s; clips play at placement / natural speed, clamped 0.5-2) plus Jump, Fall and Land states. Not playtested yet.

### Definitions and settings hash (step S3, done in this round)

- `CharacterMovementDefinition` (Game.Player, `Assets/Game/Content/Characters/PlayerMovement.asset`): the motor settings (baked to the plain `PlayerMotorSettings` struct the simulation uses), the controller capsule per posture, the CharacterController values and the soft-separation push values. Shared by server and clients. Every spawned player applies it to its CharacterController at start-up (`FishNetPredictedMotor.Awake`), so the hash describes what is simulated even when the prefab was saved with older values; only the placeholder body mesh is sized at prefab generation.
- `HitboxLayoutDefinition` (Game.Net, `PlayerHitboxes.asset`): hitboxes and eye heights per posture, installed by the bootstrap as `HitboxLayout.Active`, which the client and the type-name-created `HitValidationService` both read. Shared.
- `ThirdPersonCameraDefinition` (Game.Player, `PlayerCamera.asset`): client-only feel, not hashed. It is referenced from the boot scene, so it is also in the server build, where nothing reads it.
- `CharacterAnimationDefinition` (Game.Player, `PlayerAnimation.asset`, round 2): client-only animation feel (move smoothing, Jump/Land detection, remote falling speed), not hashed; referenced by the `NetPlayer` prefab's `PlayerAnimationDriver`.
- **Settings hash:** a stable FNV-1a hash over the exact bits of the shared values, logged as `[Defs] server: ...` when the server starts and `[Defs] client: ...` when a client connects. A browser-cached WebGL build with other values than the server shows up in the logs. A warning on mismatch (the server would have to send its hash) and content versions from the API (Phase 5) come later.
- Dev tool: custom inspectors for all four definitions with validation and reset, the first three with Scene-view gizmos (capsules, hitboxes, eye heights, push radius; camera pivot, position and collision radius), plus the hash for the two shared ones. A live "Character Tuning" window is ticketed (roadmap section 8).

## Comparison

**Judgement:** the decided option of each question against its main alternative, with the requirements that decide it.

| Question | Decided | Alternative | Why the decided option wins |
|---|---|---|---|
| D3 camera | own rig | Cinemachine | R5 (no Brain cost), aim code is ours anyway |
| D5 origin | eye, rebuilt on server | shoulder/muzzle | G1 and R2: server-known origin, no shoulder bit, corner peeking resolves |
| D6 aim pose | procedural | Animation Rigging | R5 and D1 (no rifle clips needed, works after retarget) |
| D7 accel | reconciled velocity | instant | R1 at no G2 cost |
| D8 fallback | repeat last input | stand still | fewer corrections with posture/aim/stamina (to be measured) |
| Wire | +2 B per player | velocity and animator parameters | R3: derive what can be derived |

## Consequences

- Positive: one consistent model for prediction, broadcast, rewind and animation; server stays free of visuals; shot validity no longer depends on a trusted client origin.
- Negative: the remote-state entry grows by 22%; the input and reconcile messages grow; the D8 fallback can mispredict when a player really stopped during a gap (corrected by reconcile).
- Risks: corner-peek shots and shots through walls stay possible until step S10 lands (do not give the shoulder camera to outside testers before it); a settings mismatch between a cached WebGL build and the server causes constant corrections (the hash makes it visible); the Synty character is only on the owner's PC, so only builds from that PC look final; the FireRequest buffer adds up to a few ticks of hit-decision latency and needs a timeout.
- Follow-up order (plan steps): S4 input/state widening and the D8 fallback, S5 broadcast format and a FishNet-free codec with tests, S6 camera rig, S7 gait/acceleration/stamina, S8 crouch, S9 posture hitboxes, S10 aim resolution and server checks, S11 animation driver and the local Synty mapping, S12 vault, S13 milestone measurements, S14 prone (ticket).
- Revisit when: WebGL frame time with 20 animated remote players is too high (then fewer bones, lower update rate, or impostors), or playtests ask for a shoulder-side origin.

## Validation

- Round 1 (S0-S3): EditMode tests for the layer setup, soft separation and the definitions (the committed assets bake to the Phase 1 values; the hash changes with any value); a local run with 8 bots and 150 dummies (results in the PR, and in [ADR 004](004-player-collision.md) for the collision part).
- Later steps each name their measurement (plan in the PR): F3 prediction error near zero for crouch under a ceiling, sprint to exhaustion and vault at 120 ms; confirmed hit rate stays at 100% for honest bots; `[Fire]` "blocked" agrees with the client's blocked marker; bandwidth +22% as computed; server tick p99 unchanged.

## Sources (accessed 2026-12-13)

- FishNet: [Prediction: advanced controls](https://fish-networking.gitbook.io/docs/guides/features/prediction/creating-code/advanced-controls) · [Prediction: controlling an object](https://fish-networking.gitbook.io/docs/guides/features/prediction/creating-code/controlling-an-object)
- Unity: [Cinemachine 3.1 Third Person Follow](https://docs.unity3d.com/Packages/com.unity.cinemachine@3.1/manual/CinemachineThirdPersonFollow.html) · [Cinemachine 3.1 Third Person Aim](https://docs.unity3d.com/Packages/com.unity.cinemachine@3.1/manual/CinemachineThirdPersonAim.html) · [CinemachineBrain cost issue (Android)](https://issuetracker.unity3d.com/issues/android-profiler-cinemachinebrain-dot-lateupdate-has-big-latency-when-using-simple-camera-setup-on-android-devices) · [CharacterController.height](https://docs.unity3d.com/ScriptReference/CharacterController-height.html) · [Animator.SetBoneLocalRotation](https://docs.unity3d.com/ScriptReference/Animator.SetBoneLocalRotation.html) · [AnimatorCullingMode](https://docs.unity3d.com/ScriptReference/AnimatorCullingMode.html)
- Aim and lag compensation: [Forrest Smith: Adventures with guns in a third person shooter](https://www.forrestthewoods.com/blog/adventures_with_guns_in_a_third_person_shooter/) · [Valve: Lag compensation](https://developer.valvesoftware.com/wiki/Lag_Compensation) · [Riot: Peeking into VALORANT's netcode](https://technology.riotgames.com/node/111) · [PCGamesN: Fortnite ghost-peeking fix](https://www.pcgamesn.com/fortnite/fortnite-ghost-peeking-fix) (press coverage)
- Animation sources considered for D1: [Quaternius UAL](https://quaternius.com/packs/universalanimationlibrary.html) · [Quaternius UAL 2](https://quaternius.com/packs/universalanimationlibrary2.html)
