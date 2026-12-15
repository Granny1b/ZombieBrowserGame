# ADR 005: Weapons and combat: predicted weapon state, server shot authority, damage, content pipeline and Weapon Creator

| | |
|---|---|
| **Status** | Proposed. The four blocking owner decisions were made on 2026-12-15 (W15 A, W18 A, W19 A, W20 A: all as recommended). The decisions marked **(non-blocking)** keep their stated defaults until the owner says otherwise. The project owner sets `Accepted` (see [README.md](README.md)). |
| **Date** | 2026-12-15 |
| **Deciders** | Project owner (Sam). Research and draft by Claude Code. |
| **Roadmap item** | Phase 3: all eight checkboxes and the milestone ("a 1v1 firefight in the browser, with a weapon tuned entirely through the Weapon Creator") |
| **Supersedes / superseded by** | none. Builds on [ADR 001](001-netcode-library.md) (FishNet, rewind), [ADR 002](002-backend-stack.md) (API + PostgreSQL) and [ADR 003](003-third-person-character.md) (input/state model, D5 eye origin, S10 shot checks, D8 fallback). |

**How to read this document.** Statements with a link are facts from that source, checked on 2026-12-15. Statements about our code refer to commit `b2a3d67` (Phase 2 done). Statements marked **Judgement:** are opinion. Byte counts are payload bytes, as in ADR 003 (no WebSocket/TLS/TCP headers).

## Context

Phase 2 ended with a character that "feels good" in the owner's browser playtest (2026-12-15), but the owner also said the frame rate in the browser is "a bit low". Phase 3 adds weapons. The roadmap asks for data-driven `WeaponDefinition`s, fire modes, reload and ammo types, lag-compensated server hit validation, hitscan pistols/shotgun/AR plus a sniper projectile with drop, a damage model with death and a kill feed, a starter set of 7 weapons, a Weapon Creator editor window that publishes versioned content to the API, and a firing range.

What exists today (code read 2026-12-15):

- **The S10 shot pipeline (ADR 003 D5) is complete and tested.** The owner fires on a `Fire` edge after the predicted step and sends `FireRequest {Origin (diagnostics), Direction, InputTick, Tick, Alpha}` plus a `FireClaim` through a reliable ServerRpc. The server records a `ShooterSnapshot` per received input (`Fire = Fire bit && !vault`). It buffers the request until that input ran (at most `MaxPendingShots` 8, `BufferTimeoutTicks` 20). It rebuilds the origin from the server eye, checks the direction against `asin(0.8/d) + 3°`, clamps at the first level hit, rewinds `HitboxHistory` (48-tick ring, max rewind 14 ticks, p99 72-88 µs) and raycasts with the `SentStateLog` target filter. S13 on the VM: 99.9-100% of client hits confirmed.
- **Nothing consumes the result.** `SubmitFire`'s result is discarded (`out _` in `FishNetDebugFire`). Buffered shots are only counted and logged, one `[Fire]` `Debug.Log` per shot. There is no health, damage, death, respawn, ammo, reload or kill feed. `Weapons/HitZone.cs` {Torso=0, Head=1, Limb=2} is an unused stub; the pipeline uses `Game.Net.HitboxRegion` {None, Head, Torso, Legs}.
- **`FishNetDebugFire` mixes production and debug code:** RTT ping/pong and view-time tracking (production) with bot aim, `System.Random` bot spread, the claim and the single `LineRenderer` tracer (debug).
- **Wire today.** Input 19 B per tick (`Buttons` ushort uses 5 of 16 bits: Jump=1, Sprint=2, Fire=4, Walk=8, Aim=16; Jump and Fire are edges). Reconcile (`MotorStateCodec`) 33 B on the ground, 37 B in the air, 66-70 B vaulting; flag bit 7 is reserved and must be 0. Broadcast 11 B per player on level ground; `PoseFlags` has two spare bits (64, 128). Player traffic at 20 players in S13: about 65.3 kbit/s per client against the 64 kbit/s budget.
- **FishNet server input queue.** S13 at 120 ms saw 12-15 inputs waiting. FishNet 4.7.5 caps the queue at `_maximumServerReplicates = 15`, drops the oldest above it, and consumes one input per tick (an extra one only with `DropExcessiveReplicates` off) (vendored source `PredictionManager.cs:343`, `NetworkBehaviour.Prediction.cs` ~620-690 and ~1110-1178; [FishNet PredictionManager docs](https://fish-networking.gitbook.io/docs/fishnet-building-blocks/components/managers/predictionmanager)).
- **Interest.** Players are only sent within `NetInterest.PlayerViewDistance` = 80 m (+10% hide margin), and a shot can only hit players the shooter was sent. Effective PvP range is about 88 m whatever `ShotRules.MaxRange` (300 m) says.
- **Assemblies.** `Game.Net.Server` references exactly {Game.Core, Game.Net}, pinned by `AsmdefRulesTests:123`, and is compiled only for the server and the editor (`UNITY_SERVER || UNITY_EDITOR`). Nothing references it: `NetServices.HitValidation` creates `HitValidationService` by type name behind the `IHitValidationService` interface in `Game.Net`. `Game.Weapons` references {Contracts, Core, Net}. `Game.Player`, `Game.Net.FishNet`, `Game.DevTools.Editor` and `Game.Tests.EditMode` do not reference `Game.Weapons` (`Game.DevTools` and `Game.UI` already do).
- **Two tick clocks in `FireRequest`.** `InputTick` is the owner's `TimeManager.LocalTick` (FishNet's replicate tick; on a client it starts at 0 on connect), while `Tick` (the view time) is the synchronized server tick. Their difference is an arbitrary offset, not a small delta (vendored `TimeManager.cs`: `LocalTick`, `LocalTickToTick`).
- **Shot limits are hashed character data.** `MaxPendingShots`, `BufferTimeoutTicks` and `MaxRange` are `ShotRules` fields in `PlayerHitboxes.asset` (shared, part of the character hash; `MaxPendingShots` is validated to 1..64).
- **Content.** Character definitions are ScriptableObjects with `Bake()` to a plain settings struct, `Validate()`, and `ComputeHash()` (FNV-1a over float bits). The hash is only logged (`[Defs]`), never compared. Inspectors are IMGUI; there is no EditorWindow yet.
- **Backend.** .NET 10 minimal API with `/api/health` only, one `content_versions` table (never written; `published_by` is required), no auth. `infra/.env.example` already carries unused Phase 5 secrets with `change-me-...` placeholders (`JWT_SECRET`, `GAMESERVER_SERVICE_TOKEN` -> `Auth__GameServerServiceToken`). Caddy's public HTTPS site and the owner-only `:8000` dev site both route `/api/*` to the API. Clients take the API base URL from the git-ignored `EnvironmentConfig` (`ApiRoutes` doc), which today has only a game-server URL per preset.
- **Builds, CI and test rigs.** CI (`.github/workflows/backend.yml`) builds and tests only the backend and the compose stack; there is no Unity CI, so Unity tests and all client/server builds run on the PC (`BuildTools`, batch mode). A WebGL client always connects to `/play/1` on the page's own origin (`NetEndpoint.TryFromPageUrl`), i.e. to the compose `gameserver-1`, never to an editor host. Local 120 ms runs in ADR 003 used a userspace TCP delay proxy (fixed delay, no jitter or loss: `inputFallbackTicks` stayed 0); jitter and loss were only reproduced with `tc netem` on the VM. WebGL player settings today: `webGLNameFilesAsHashes: 0`, `webGLDataCaching: 1`, `webGLTemplate: APPLICATION:Default`.
- **Art and animation.** About 270 `SM_Wep_*` weapon prefabs exist locally in POLYGON Apocalypse (local, git-ignored, used by asset ID only). None has muzzle or grip sockets. ANIMATION Base Locomotion has no armed clips (720 clip names searched for rifle/pistol/aim/reload/fire/shoot/melee/death: 0 matches). No owned Synty pack contains audio files. WebGL runs single-threaded (`webGLThreadsSupport: 0`).

Constraints: rules 1-6 of `CLAUDE.md` (server authority, API-only database access, item UUIDs, no paid assets in git, data-driven content, no secrets in git or builds); ADR 003's G1-G4 gates (server authority, deterministic replays, client draw equals server rewind, no paid assets); the 64 kbit/s per-client budget (roadmap section 3); and the Synty EULA (never upload Synty files, never feed them to generative AI).

## Requirements

| # | Requirement | Weight |
|---|---|---|
| G1 | Server authoritative: the client sends inputs and aim, never shots-fired, ammo, damage or hits | Gate |
| G2 | Deterministic replays: weapon state replays bit-identically on the same build (integer state only) | Gate |
| G3 | No paid asset or Synty GUID in git; no admin secret in git or a client build | Gate |
| G4 | Every tunable weapon value lives in a definition edited in the Weapon Creator | Gate |
| R1 | Firing feels instant: ammo, fire, reload and recoil predicted on the owner | 5 |
| R2 | Honest shots are never rejected; obvious cheats (rate, ammo, no-spread, no-recoil, backtracking) gain nothing or little | 5 |
| R3 | Bandwidth: weapon bytes are flagged or sent on change only; the overrun is measured and reported | 4 |
| R4 | WebGL frame time: no per-shot allocation, culled IK, one HUD canvas; no more than 10% worse than a measured baseline | 4 |
| R5 | Shortest credible path to the milestone; Phase 4 (items) and Phase 5 (persistence) can build on it without rework | 4 |
| R6 | Reuse the tested S10 pipeline instead of replacing it | 3 |

## Options and decisions

Each decision names the options, the choice, and why. The three design studies behind this ADR (authority-first, fastest-path, content-first) and two independent reviews are summarised in [the plan file referenced under Sources](#sources-accessed-2026-12-15); this ADR takes the fastest-path design as the base and grafts the strongest ideas of the other two.

### W1. Where weapon state lives

- **A. Server-only, owner sees results.** Adds a round trip to every trigger pull.
- **B. Predicted in the replicate, reconciled like the motor.** The industry pattern: Source predicts `m_flNextPrimaryAttack` and `m_iClip1` in the shared weapon code ([basecombatweapon_shared.cpp](https://github.com/ValveSoftware/source-sdk-2013/blob/master/src/game/shared/basecombatweapon_shared.cpp)); Netcode for Entities and Photon Fusion run the weapon in the predicted simulation and play one-shot effects only on the first prediction ([N4E server rewind](https://docs.unity3d.com/Packages/com.unity.netcode@1.7/manual/server-rewind.html), [Fusion BR200 weapons](https://doc.photonengine.com/fusion/v2/game-samples/br200/weapons)).

**Decision: B.** A pure `WeaponSimulation.Step(ref WeaponState, in WeaponInput, in WeaponSettings, in MotorContext)` runs inside `PlayerMotorSimulation`'s step, after the motor, on owner and server. `WeaponState` is part of `MotorState` and is reconciled (wire in [The model](#the-model)). It covers the active slot, fire mode, phase (ready, reloading, switching, melee swing), the active magazine, fire credit, burst, spray index and recovery, and the last-seen press counters.

**Not in the reconciled state (fixes a flaw of the base design, which hard-coded two magazines):** holstered magazines and reserve ammo. They change only while their weapon is active (holstered) or by server-side events (reserve), so they are server-owned values sent to the owner by a reliable `WeaponInventory {slot, mag, reserve}` message on change. Holstered magazines are kept per slot; **reserve is kept per ammo id** (two slots that load the same ammo share one reserve; the message reports the reserve of the slot's ammo), so Phase 4 can swap the counter for ammo item stacks, and a reload is a server-side transfer from that reserve into the magazine. **Ammo types in Phase 3:** each weapon loads one `ammoId` (its `AmmoDefinition` multipliers apply to every shot); `compatibleAmmoIds` is stored for Phase 4, and switching the loaded ammo type inside a weapon (for example buckshot to slug) is a Phase 4 inventory action (ticket). The owner predicts a switch-in or a reload with its last-known values; the reconciled active magazine corrects the rare mismatch. This keeps the reconcile small and works for any number of slots (Phase 4 primary/secondary/sidearm/melee). In-match ammo is per-life server state; rule 3 persistence (ammo on an `ItemInstance`) comes with Phase 4/5 at extract or death, never per shot.

### W2. Who decides that a shot happened

- **A. The `Fire` bit (today).**
- **B. The server's own weapon step.** `ShooterSnapshot.Fire` becomes "the server's `WeaponSimulation` produced a shot on this input tick" (plus the shot's kind, pellet count and recoil offset).
- **C. Put the aim block inside the replicate input and retire the RPC.** Atomic with its input and needs no buffer, but needs a custom variable-size input serializer whose interaction with FishNet's input redundancy and default data is unverified, and it retires the tested S10 buffer.

**Decision: B, keeping a separate slimmed `FireRequest` RPC paired by `InputTick`.** The existing S10 checks then enforce rate of fire, ammo, burst, reload, switch, fire mode and death by construction: a request for a tick the server simulated without a produced shot is `RejectedNotFired` (verdict exists today), a second one is `RejectedDuplicate`. A shot the server produced but for which no request arrives does no damage. `MaxPendingShots` rises from 8 to 24 (at least `BufferTimeoutTicks`; S13 already saw 12-15 ticks of buffering at 120 ms, which at 700 RPM is 5-6 pending shots). It is a `ShotRules` value in `PlayerHitboxes.asset`, so this is an asset edit in the hitbox inspector and the character hash changes once. **Judgement:** C is the cleaner end state; revisit it if the round 2 measurement shows overflow or buffering trouble.

`FireRequest` shrinks to about 12 B payload: `InputTick` u32 (owner `LocalTick` domain), direction as octahedral 2 x u16 (about 0.005° resolution), view tick as its low 16 bits (server-tick domain; the server unwraps it against the arrival tick, which is valid because the view time must lie inside the lag-compensation window of a few ticks), alpha u8, kind/flags u8. The view tick cannot be sent as a delta from `InputTick`: the two are on different FishNet clocks (Context). `Origin` and `FireClaim` are sent only with a debug flag (today about 60-70 B per shot together); the hit-confirmation measurements (Validation, rounds 2 and 5) run the bots with that flag on.

### W3. Input encoding

- **A. Edges** like today's Jump and Fire: a dropped input loses a press, a repeated one doubles it.
- **B. Held trigger, press counters and absolute values** (ADR 003's `RequestedPosture` rule).

**Decision: B.**
- `Buttons` value 4 is renamed from `Fire` (edge) to `Trigger` (held, latched: held at the tick or pressed at any time during it). Edges are then only Jump.
- One new `WeaponInput` byte: `RequestedSlot` 2 bits (absolute, 0-3 = primary, secondary, sidearm, melee), `RequestedFireMode` 2 bits (absolute), `TriggerSeq` 2 bits and `ReloadSeq` 2 bits (rolling press counters). The sampler increments a counter in `Update` on every press, so presses shorter than a frame survive the low browser frame rate, and several ticks per frame cannot duplicate them.
- The simulation keeps `seenTriggerSeq` / `seenReloadSeq` in the state; a difference is one press, consumed one per tick. A lost input is recovered by the next one (it carries the counter); a repeated one adds nothing.
- Semi and burst fire on a `TriggerSeq` press; auto fires while `Trigger` is held; a melee swing starts on a press.
- `KnownButtons`, `Sanitize` and the bots learn the new fields; `PlayerMotorSimulationTests` determinism covers them.
- **Fallback ticks (D8):** the weapon step does not run on a server fallback tick (no received input). `FallbackInput` strips `Trigger` and copies counters, slot and mode unchanged. Under every D8 mode the server therefore never fires or spends ammo on a tick the client never sent. A *late* input then reproduces the owner's weapon state exactly; a truly *lost* input leaves the server's weapon timers one tick behind, which one reconcile corrects. (The base design claimed "identical under repeat and hold"; that holds for the server state only.)

Cost: +1 B upload per tick (19 -> 20 B), before FishNet's redundancy. Upload is not in the downstream budget.

### W4. Fire timing at 30 Hz

At 30 Hz, whole-tick cooldowns only allow 1800/n RPM: 700 RPM (2.57 ticks per shot) would become 600 (-14%) or 900 (+29%). Source's machine gun keeps the remainder by advancing the next-fire time by the interval in a loop ([weapon_hl2mpbase_machinegun.cpp](https://github.com/ValveSoftware/source-sdk-2013/blob/master/src/game/shared/hl2mp/weapon_hl2mpbase_machinegun.cpp)).

**Decision: an integer credit accumulator.** Every tick adds the weapon's RPM; a shot costs 1800 and the remainder carries over; while the trigger is up the credit is clamped to 1800 (ready). 700 RPM is then exactly 700 shots per 1800 ticks, bit-identical on wasm and Linux. At most one shot per tick: `Validate` caps RPM at 1800, and semi-auto at 600 (anti-macro). No sub-tick fire timing beyond the view alpha `FireRequest` already carries. A shotgun shot is one shot with N pellets.

### W5. Recoil

- **A. View recoil:** the client kicks its own look and the player pulls down; the server sees only the resulting yaw/pitch. A no-recoil cheat is trivial.
- **B. Enforced aim recoil:** shot direction = look + `RecoilModel.Offset(settings, sprayIndex)`; the camera and crosshair show the same offset, so the crosshair follows the bullets; the spray index recovers over time (auto-recovery). Source does this with the simulated `m_vecPunchAngle` added to `EyeAngles()` ([baseplayer_shared.cpp](https://github.com/ValveSoftware/source-sdk-2013/blob/master/src/game/shared/baseplayer_shared.cpp)).

**Decision: B with a fixed, learnable pattern per weapon (pitch/yaw kick per shot index, the tail loops), an ADS multiplier, and cosmetic camera shake on top.** The spray index is one reconciled byte; bloom is a pure function of it, so it costs nothing extra. The direction check measures the client aim against look + offset (the snapshot records the offset), and `AimResolver` adds the same offset, through one shared pure function in `Game.Net/Combat` with a cross-test. **What this does and does not enforce (corrected from the base text, which said "never no recoil"):** the server still raycasts along the client's direction and only bounds it by asin(0.8/d) + 3° around look + offset (Context: S10). (1) A modified client that leaves the offset out passes as long as the accumulated offset stays inside that bound, e.g. at 30 m about 4.5°, which the carbine's pattern (0.45° per shot) reaches only after about 10 shots; beyond it the shot is `RejectedDirection` (hit) or evaluated as a miss. (2) A script that moves the look against the pattern ("perfect compensation") is undetectable, as with view recoil. So B makes long sprays honest and lets the server predict the honest direction; it does not stop compensation scripts. Tightening the bound for weapons with small patterns is a firing-range question, not a Phase 3 gate. (The base design chose A; both reviews named that its main authority weakness.) **Judgement:** whether the pattern should also auto-recover or force a pull-down is a feel question for the firing range; the recovery rate is a definition value, so either is data.

### W6. Spread and pellet randomness

- **A. Seed shared with the client** `hash(objectId, inputTick, pellet)`: predicted tracers match the server, but a cheat can pre-compensate spread and "shop" seeds by delaying semi-auto shots. CS2 changed its seed handling in a 2023-03-30 limited test against spread cheats and, per secondary reports, re-synchronised it in November 2023 ([WePC](https://www.wepc.com/news/valve-outrages-counter-strike-2-players-with-anti-cheat-change/), [Blix](https://blix.gg/?p=7341); secondary).
- **B. Server-secret seed:** cheat-resistant, but predicted tracers differ from the real pellets.
- **C. Hybrid:** shotgun pellets follow an authored pattern (shared, in the definition) scaled by the cone, plus a small server-secret jitter; rifle and pistol cone samples use a per-match server secret `hash(matchSecret, objectId, inputTick)`.

**Decision: C (non-blocking; the owner may switch to A after the firing range).** The client always sends the un-spread aim, so the direction bound is unaffected. Cone half-angle = hip or ADS base + moving penalty x speed + bloom(spray index), x0.8 crouched; no firing while sprinting or vaulting. **Judgement:** at hip fire the rifle cone is small at the crosshair, so the secret costs little visually, and the authored shotgun pattern keeps predicted pellet tracers within the jitter. A `SpreadSeedMode` server setting (Hybrid | Shared) keeps option A one switch away.

### W7. Hit types on one validation path

**Decision: one `HitValidationService.Evaluate` with shot kinds, reusing rewind, target filter and level clamp unchanged.**
- **Hitscan:** one ray; per-weapon `maxRange` replaces the global 300 m for hits.
- **Pellets:** N rays inside one rewind scope; damage summed per target.
- **Sniper projectile:** a `ServerProjectile` in the shooter's timeline, as in Fusion's lag-compensated projectiles ([Fusion projectiles](https://doc.photonengine.com/fusion/current/technical-samples/projectiles-essentials)). On validation it catches up the segments for the ticks already elapsed, then advances one straight chord per server tick tested against `HitboxHistory` at `viewTick + k` (constant rewind age, so the 48-tick ring suffices) and against the level at the current time. The chord error against the true parabola is at most g·dt²/8 = 1.4 mm at 30 Hz. Max flight 1 s. FishNet's own projectile guide does not lag-compensate against targets ([FishNet projectiles](https://fish-networking.gitbook.io/docs/guides/features/lag-compensation/projectiles)), so this is our code.
- **Melee:** the swing's windup/active/recovery phases are in `WeaponState`. The `FireRequest` of kind melee carries the view time of the swing start; on each active tick the server sweeps a segment of the weapon's reach from the eye along the look, against capsules inflated by the weapon's radius (`HitboxHistory`'s existing inflate parameter), at `viewTick + k`. First target hit ends the swing (one target per swing).
- Results go into a server-only `IShotResultSink` (replacing `out _`, also for buffered shots), which feeds `DamageService`. `DamageService` and `ServerProjectiles` live in the unreferenced `Game.Net.Server`, so they follow the `HitValidation` pattern: interfaces in `Game.Net/Combat`, instances created by type name through `NetServices`, the per-tick flush called by the FishNet adapter after the tick (`OnPostTick`), and results leaving through an output interface the adapter implements (health SyncVar, `HitConfirm`/`Damaged` TargetRpcs, `KillEvent`). The baked `WeaponSettings` reach them as plain structs from the adapter, never as `Game.Weapons` types.
- **View-time cross-check (from the authority-first design, softened):** Valve falls back to a latency-based view time when the client's claim is off by more than 0.2 s ([player_lagcompensation.cpp](https://github.com/ValveSoftware/source-sdk-2013/blob/master/src/game/server/player_lagcompensation.cpp)). We add the check as a counter only (`viewTimeSuspect`: claim more than 6 ticks older than serverTick - RTT/2 - interpolation) and enforce it only once the round 2 data shows honest shots never trip it.

### W8. Sniper range and bullet speed

Players beyond about 88 m are never sent, so they cannot be shot. A realistic 800 m/s bullet is effectively hitscan inside 88 m.

**Decision (data, Judgement): keep the 80 m interest radius; the starter sniper uses a game-scaled 450 m/s with normal gravity, zeroed at 50 m.** At 80 m: flight 0.18 s, about 0.15 m drop before zeroing, and about 0.8 m lead on a target running at 4.5 m/s, so drop and lead are visible. Velocity, gravity and zero are definition values, plotted as a drop curve in the Weapon Creator. A tiered interest radius for scoped weapons costs bandwidth that is already over budget and is revisited with the Phase 6 bandwidth work.

### W9. Damage model

**Decision:**
- One health pool of 100 HP (a `CombatRulesDefinition` value, W29), held as integer centi-HP (10000), server-owned, not in `MotorState`. PUBG/Rust/Hunt-style region multipliers rather than Tarkov's per-part HP ([Rust devblog 117](https://rust.facepunch.com/news/devblog-117), [PUBG data key](https://pubg.wiki.gg/wiki/Data_Key); community sources).
- Regions: head 2.0, torso 1.0, legs 0.7 by default (`CombatRulesDefinition`), each overridable per weapon (Rust uses per-weapon multipliers). "Limbs" = the existing Legs capsule; arms count as torso. No new capsules and no hitbox hash change in Phase 3.
- `Weapons/HitZone.cs` is deleted; `Game.Net.HitboxRegion` is the only region enum.
- Falloff: piecewise-linear keys (distance, multiplier), flat before the first and after the last key; per pellet; on travelled distance for projectiles.
- Damage = base x falloff x region x ammo multiplier x (1 - armor x (1 - penetration)), armor 0 in Phase 3. `armorPenetration` is stored and graphed against placeholder tiers 0/25/40/55% until the Phase 4 `ArmorDefinition`.
- `DamageEvent {attacker, victim, weaponDefId, ammoId, region, distance, raw, final, tick}` and `DeathEvent {victim, killer, weaponDefId, region, distanceCm, tick, position}` are raised for later subscribers (Phase 4 body container, Phase 5 `kills` table, Phase 7 bleeding). No bleeding in Phase 3.

### W10. Death, trades, respawn, kill feed

**Decision (agent defaults; feel values are data or server settings):**
- **Batched per tick (from the authority-first design).** `DamageService` collects hits during the server tick and applies them in `OnPostTick`, so the result does not depend on object order and same-tick mutual kills both count.
- **Trades.** A shot whose input tick ran before the shooter's death counts, even if its request is evaluated later (buffered). After death the shooter gets no weapon step, so it produces no shots; late requests are `RejectedDead` (new verdict). VALORANT rejects shots from players the server already killed ([Peeking into VALORANT's netcode](https://www.riotgames.com/en/news/peeking-valorants-netcode)); our rule is the same, keyed on the input tick.
- **Death.** Input locked, the player leaves hitbox recording and the target filter, no reconcile while dead, a procedural fall, a 5 s death screen naming killer and weapon.
- **Respawn.** The server despawns and spawns a fresh `NetPlayer` (the reconnect path, which already handles `SentStateLog` stop reports and `ForgetShooter`, and matches the Phase 4 lootable body) at the spawn point farthest from the killer, with the dev `StarterKitDefinition` loadout. New components go into the `NetSceneSetup` prefab generator. No death logic is tied to `OnStopNetwork` (combat logging stays a Phase 4/5 problem).
- **Kill feed.** A server setting `killFeedMode = Global | InvolvedOnly | Off`, `Global` for Phase 3 (1v1, range); the persistent world will likely use `InvolvedOnly` (**Judgement:** extraction games usually hide kills; no developer source found). Names are `Player <clientId>` until accounts exist.

### W11. Other players' shot effects on the wire

- **A. ObserversRpc per shot:** a header per message, and the shot shows about 100 ms before the interpolated pose that fired it. Over Bayou (WebSocket over TCP) every message is reliable and ordered anyway ([RFC 6455](https://www.rfc-editor.org/rfc/rfc6455)).
- **B. Flags in the existing per-tick broadcast.**

**Decision: B.** `PoseFlags` bit 6 = fired this tick, bit 7 = reloading: 0 extra bytes. One flag bit is enough because of the one-shot-per-tick cap (W4). Observers draw the muzzle flash and a pooled tracer along the drawn look (end point from a local level raycast; pellets and spread cosmetic) on their interpolation timeline, and a visual bullet for projectiles. The equipped weapon is a `SyncVar<byte>` catalog index, sent on change and on observer add; switching is shown from its change (the base design merged reload and switch into one "Busy" flag, which a reviewer flagged). Gunshot audibility beyond 80 m (noise radius) waits for Phase 6.

### W12. What the owner predicts

**Decision:** predicted, on the first prediction of a tick only (`Ticked && !Replayed` in FishNet; Source's `IsFirstTimePredicted`): muzzle flash, tracer, world sparks, ammo count, recoil, reload, dry-fire click, swing. Server-confirmed via reliable owner messages: hit marker (head/body/kill), health and damage direction for the victim, kill feed for everyone. No predicted blood or hit markers ([Hunt: hit registration update](https://huntshowdown.com/news/hit-registration-update) describes the cost of blood without a kill).

### W13. Assembly layout

- **A. Pure weapon code in a new or existing `Game.Weapons` referenced by the server.** Changes the `Game.Net.Server` pin to {Core, Net, Weapons}.
- **B. Pure weapon code in `Game.Net`, ScriptableObjects in `Game.Weapons`.** The server pin stays {Core, Net}.

**Decision: B, with all pure models in one place (fixes a reviewer's "split model" flaw).** `Game.Net/Combat` holds `WeaponSettings` (baked struct), `WeaponState`, `WeaponInput`, `WeaponSimulation`, `FireTiming`, `RecoilModel`, `SpreadModel`, `DamageModel`, `ProjectileModel`, `TtkModel` and the weapon part of `MotorStateCodec`, next to `MotorState`, `HitboxRegion` and the codecs. `Game.Weapons` (already references Contracts, Core, Net) holds `WeaponDefinition`, `AmmoDefinition`, `StarterKitDefinition`, `CombatRulesDefinition` (W29), `WeaponCatalog` + `ContentManifest`, `WeaponVisualDefinition` and the DTO mapper. `Game.Player`, `Game.Net.FishNet`, `Game.DevTools.Editor` and `Game.Tests.EditMode` add `Game.Weapons`. `DamageService` and `ServerProjectiles` go in `Game.Net.Server`. FishNet stays in `Game.Net.FishNet*`. The Weapon Creator's graphs call the same `Game.Net/Combat` models the server runs, so the graphs cannot disagree with the game (the content-first design's best idea).

### W14. Content units, hash and distribution

- **Source of truth:** committed `WeaponDefinition` ScriptableObjects baked into the client and server builds, like the character definitions. The API keeps immutable versioned snapshots (history and Pull). Runtime fetch and cache by version are Phase 5.
- **Units: integers in the asset and the DTO** (ms, permille, millidegrees, cm, cm/s, centi-HP, RPM). The Creator shows seconds, degrees and metres and snaps edits to the grid. JSON then round-trips exactly through `JsonUtility` and `System.Text.Json`, which format floats differently.
- **Hash:** `StableHash` over the integer gameplay fields of weapons and ammo (presentation ids excluded), sorted by id, computed in Unity only. It joins the `[Defs]` hash. The API stores the hash it is given (opaque) and checks structure and ranges, not balance; Pull re-verifies it. No hash code is duplicated in .NET.
- **Handshake:** after load the server sends `ContentHello {contentVersionId, weaponsHash, characterHash}`. A mismatching client is **refused with a "reload the page" screen in release builds**, warned only in the editor and Development builds (the base design only showed a banner, which lets a cached WebGL build play with diverging predicted values). Headless bots (`-bot`) only warn: range target bots (W17) are separate processes that would otherwise need a rebuild after every Creator edit. Cache-busting: "Name Files As Hashes" is **off today** (`webGLNameFilesAsHashes: 0`) and `webGLDataCaching: 1` keeps the data file in the browser's IndexedDB, so round 3 turns hashed names on and checks that `index.html` is revalidated (Caddy `file_server` sends ETag/Last-Modified; add `Cache-Control: no-cache` for `index.html` if a stale page is seen); an unpublished catalog is announced as version 0 "dirty" and the build script warns.
- `WeaponVisualDefinition` (grip, support hand, muzzle, ADS offsets and FOV, child names for slide/bolt/magazine) is committed, client-only and **not** hashed, so a visual tweak never changes the content hash. It is keyed by model asset id **and** the resolved prefab (placeholder, or the local override's prefab name), because a placeholder gun and a Synty mesh need different offsets: a fresh clone uses the placeholder entry, the owner's build the Synty entry. Only numbers and child-name strings are committed, never a Synty GUID or file.
- **Hot reload:** see W29 (editor host only in Phase 3).

### W15. Publish to API: scope and interim auth. Owner decision 2026-12-15: A (full versioned publish to the VM API, token-guarded)

The roadmap asks to "publish to API (versioned)". On the VM, Caddy's public HTTPS site routes `/api/*` to the API, so a publish endpoint is internet-reachable. `backend/CLAUDE.md` plans admin publishing for Phase 5 with an admin JWT.

- **A. Full versioned publish to the VM API now (recommended).** Migration: `content_versions` gains `content_hash`, `schema_version`, `base_version_id`; new `item_definitions (content_version_id FK, definition_id, type, data jsonb; PK (content_version_id, definition_id))`, insert-only, a full snapshot per version (the roadmap section 9 table name). `POST /api/admin/content/weapons` in one transaction: 401 without token, 400 with problems, 409 when `baseVersionId` is stale, the existing version when the hash equals latest. `GET /api/content/versions`, `/versions/latest`, `/versions/{id}/weapons`. Interim auth: a static `CONTENT_ADMIN_TOKEN` (in `infra/.env.example` and compose as `Content__AdminToken`, randomized by `setup-vm.sh`), constant-time Bearer check in an endpoint filter, and Caddy returns 404 for `/api/admin` on the public site, so the editor publishes through the SSH tunnel to `:8000`. The token lives in EditorPrefs or an environment variable, never under `Assets/`, in a build or in logs. Needs a `backend/CLAUDE.md` note. Details the base text missed: (a) `.env.example` must carry a placeholder because CI builds its `.env` from it, so **the API disables the admin endpoints (503) when the token is empty, shorter than 32 characters or starts with `change-me`**: a VM whose `.env` predates the variable can never accept the public placeholder; name the setting next to the existing `Auth__GameServerServiceToken` (for example `Auth__ContentAdminToken` / `CONTENT_ADMIN_TOKEN`). (b) `content_versions.published_by` is required; with no accounts it is a name the Creator sends (EditorPrefs), recorded but not authenticated. (c) PostgreSQL `jsonb` does not keep key order or whitespace, so a read-back snapshot is compared by value (re-baked hash), never byte-for-byte. (d) The table shape `(content_version_id, definition_id, type, data)` differs from the roadmap section 9 sketch `item_definitions (id, type, data jsonb, version)`; the close-out updates section 9. (e) The Creator takes the API base URL from the git-ignored `EnvironmentConfig` preset (new `ApiUrl` field, for example the SSH tunnel's `http://localhost:8001`), never from a committed asset (no VM address in git). The POST carries weapons and ammo in one snapshot.
- **B. Publish only to a local docker compose stack on the PC until Phase 5.** No internet-facing write path; the VM keeps no history, so "versioned" is local only.
- **C. No API publish in Phase 3.** The Creator saves assets and a committed manifest; the API part moves to Phase 5 with JWT. Smallest scope, but the roadmap checkbox stays open.

**Recommendation: A.** The milestone wording is only honest if the VM holds the versions, and the token plus Caddy block is defence in depth. The roadmap section 8 "content publish/version tool" (diff, rollback, cross-kind) stays in Phase 5; Phase 3 has publish, list and Pull only.

### W16. Weapon Creator UI

- **A. IMGUI EditorWindow** with `Handles.DrawAAPolyLine` plots: matches today's inspectors, least code.
- **B. UI Toolkit EditorWindow** bound to the `SerializedObject`, with custom `Painter2D` plot elements. Unity 6000.3.13f1 ships `Painter2D` via `generateVisualContent`, `MeshGenerationContext.DrawText`, `TabView`, `MultiColumnListView` and the binding extensions (checked in the editor's `UnityEngine.UIElementsModule.xml`). GraphView and Graph Toolkit are node-graph frameworks, not charts.

**Decision: B** (live binding, tabs, and plots that call the pure models). A catalog list with **create** (from a class template), **clone** (new id, copied values) and archive (an archived weapon stays in history but leaves the catalog). Tabs: Stats, Spread and recoil, Model/sound/FX (asset-ID pickers from `AssetRegistry` with missing-ID warnings, hold preview), Ammo, Starter kit, Combat rules (W29), Validate and publish. Plots: damage over range per region, TTK over range at placeholder armor tiers, shots-to-kill table, recoil pattern with spray-index scrub, spread cone vs distance, sniper drop curve, fire-timing strip. Validation: hitscan torso TTK at 10 m without armor at least 0.30 s; shots to kill at most the magazine within the definition's `effectiveRange` (an explicit field: without it the rule is undefined, e.g. the shotgun needs about 14 shells at 30 m; pellet weapons use the assumed pellet-hit fractions until the range measures them); one-shot headshot only for the sniper class unless overridden; falloff keys sorted with multipliers in (0, 1]; RPM at most 1800 (semi at most 600); ids in the item id space; asset ids registered. Wire-format limits (the codec cannot carry more): magazine at most 255, burst count at most 3 (`burstLeft` is 2 bits), every phase duration (reload, per-shell steps, equip/holster, melee) at most 255 ticks (8.5 s, `phaseTicks` u8), at most 3 fire modes, projectile flight at most 1 s. Publish and Pull use `System.Net.Http.HttpClient` in editor-only code (avoids the player's `insecureHttpOption: 0` for `http://localhost:8000`; to verify in round 3). An `IMGUIContainer` is the fallback for anything UI Toolkit makes hard.

### W17. Firing range

- **A. Server-recorded target dummies** (non-player ids in `HitboxHistory`, target filter extended).
- **B. Bots in "target" mode on marks** in a generated range zone.

**Decision: B.** It reuses spawn, hitbox history, the filter, damage and respawn without a new entity type. A generator adds a range zone to the grey box: marks at 5/10/25/50/80 m, cover, a crouch line. (The roadmap says "firing range scene"; a zone in the one generated scene avoids a second scene in the build list and a second server; **Judgement**.) Target bots stand, crouch or strafe on a mark and respawn at once (a range-only respawn rule in `CombatRulesDefinition`). Bots are separate headless client processes (`-bot`, a Windows or WSL Linux build) that connect to the editor host, so the range needs a one-click launcher (an editor menu item or script that starts N bots with `-bot -rangeTarget <mark>` and stops them on exit); bots only warn on a content mismatch (W14), so a Creator edit does not force a bot rebuild. A client range panel reads the `HitConfirm` stream: shots, hits by region, measured TTK and DPS, pellet hit fraction; plus a recoil-trace overlay (shot directions relative to the first shot). Measured values feed back into the Creator as an overlay on its TTK graph (from the content-first design), replacing the assumed shotgun pellet fractions.

### W18. Armed animation source. Owner decision 2026-12-15: A (procedural hand IK, no purchase)

- **A. Procedural (recommended).** Mecanim humanoid hand IK (`SetIKPosition/Rotation`, elbow hints) in the existing `OnAnimatorIK` pass, a committed self-made finger-grip muscle-pose clip on a hands-masked layer, procedural recoil kick, reload dip, slide/bolt/magazine motion and melee arc. Free, no package, lowest WebGL cost, about 2-4 days. Stiff up close in ADS. IK culled beyond about 25 m and off-screen.
- **B. Mixamo clips:** free with an Adobe ID, royalty-free in games, raw files may not be redistributed or used for ML ([Mixamo FAQ](https://helpx.adobe.com/creative-cloud/faq/mixamo-faq.html)). Local only, never upload the Synty character. Still needs hand IK for Synty proportions; more main-thread animation cost.
- **C. Buy a humanoid rifle/pistol mocap pack** (about US$5-50 in Asset Store search snippets, prices unverified), local under `Assets/ThirdParty`, still needs hand IK.
- **D. Animation Rigging package:** free, but adds Burst and animation jobs on the single WebGL main thread; a Quest 2 report calls it slow ([forum](https://discussions.unity.com/t/performance-of-animation-rigging-is-very-rough-on-quest-2/859595)). Not recommended.

No Synty firearm animation pack was found (Synty has Base Locomotion and Sword Combat among others; syntystore.com rate-limited the search, so a new pack may have been missed). **Recommendation: A** now; authored clips (B or C) in Phase 8, where "weapon hold poses / IK" is already listed. The hold-offset data authored for A is needed by B and C too, so nothing is lost. Server cost is zero for every option.

### W19. Melee in Phase 3. Owner decision 2026-12-15: A (fire axe with a procedural swing)

The roadmap's starter set includes one melee weapon.

- **A. Fire axe with a procedural swing (recommended).** `SM_Wep_FireAxe_01` and the metal bat have HUD icons; the machete does not. Swing 0.75 s, reach 2 m, radius 0.3 m, 45 damage, head x1.5 (research table).
- **B. Fire axe plus buying Synty ANIMATION Sword Combat** (105 clips per its store page; price unverified) for authored swings.
- **C. Defer melee to Phase 6/7** (zombies make melee matter): Phase 3 ships 6 weapons and the roadmap checkbox is amended.

**Recommendation: A.** The code path (swing phases, rewound sweep) is the same for A and B; C saves about 2 days in round 2 and some procedural animation work in round 4.

### W20. Time-to-kill band. Owner decision 2026-12-15: A (fast, re-tuned after the 1v1)

- **A. Fast (recommended to start):** AR torso TTK 0.35-0.5 s, pistols 0.45-0.9 s, a sniper headshot always kills without armor (table below).
- **B. Medium:** AR about 0.5-0.6 s (damage about -20%).
- **C. Slower, survival-style (DayZ/Infestation-like):** AR about 0.6-0.8 s. Also hides more of the "died behind cover" effect of 30 Hz plus interpolation.

**Recommendation: A, re-tuned after the 1v1.** All values are data; changing the band is a Creator edit and a publish, not code. The validation floor (0.30 s hitscan torso TTK at 10 m) applies to every band.

Starter table (original numbers from the research, no armor, 100 HP; TTK = (shots - 1) x 60 / RPM):

| ID | Modes | RPM | Damage | Head x | Falloff (m -> x) | Mag | Torso TTK 10 / 30 / 80 m (shots) |
|---|---|---|---|---|---|---|---|
| `weapon.pistol_light` | semi | 400 cap | 25 | 2.0 | 15 -> 1.0, 50 -> 0.6 | 15 | 0.45 (4) / 0.60 (5) / 0.90 (7) |
| `weapon.pistol_heavy` | semi | 200 cap | 40 | 2.0 | 20 -> 1.0, 60 -> 0.65 | 7 | 0.60 (3) / 0.60 (3) / 0.90 (4) |
| `weapon.shotgun_pump` | semi (pump) | 70 | 12 x 9 pellets | 1.25 | 8 -> 1.0, 35 -> 0.2 | 6 | 0.86 (2), one shot at 5 m or less; not viable at 30/80 m (assumed pellet fractions) |
| `weapon.ar_carbine` | semi / burst 3 / auto | 700 | 19 | 2.0 | 30 -> 1.0, 100 -> 0.7 | 30 | 0.43 (6) / 0.43 (6) / 0.51 (7) |
| `weapon.ar_battle` | semi / auto | 500 | 30 | 2.0 | 40 -> 1.0, 120 -> 0.75 | 30 | 0.36 (4) / 0.36 (4) / 0.36 (4), held back by recoil and bloom |
| `weapon.sniper_bolt` | semi (bolt) | 45 | 85 | 2.5 | 150 -> 1.0, 400 -> 0.85 | 5 | 1.33 (2) at all three; one-shot head |
| `weapon.melee_fireaxe` | swing | 80 | 45 | 1.5 | none, reach 2 m | - | 1.50 (3) at reach |

Ammo ids: `ammo.9mm`, `ammo.45acp`, `ammo.556`, `ammo.762`, `ammo.12g`. Damage stays on the weapon (one tuning surface); `AmmoDefinition` holds multipliers only (damage, penetration, pellet override, velocity). Noise radii (60-180 m, 8 m melee) are stored for Phase 6.

### W21. Weapon audio source (non-blocking)

No owned Synty pack has audio. **Default: CC0 sounds committed** (gunshot, dry fire, reload, impact, hit marker; licences checked per file; the owner approves each source before anything is downloaded) behind sound ids (`sfx.weapon.ar_carbine.fire`) in `AssetRegistry`, with local overrides like the models. The owner may instead choose a paid pack (local only, silent fallback for clones and CI) or placeholders until Phase 8.

### W22. FishNet server input queue

S13 saw 12-15 queued inputs at 120 ms. Under auto fire this risks late evaluation (up to about 500 ms), rewind ages past the 14-tick window, and lost inputs (now recovered by counters, W3, but still ammo/timer corrections). **Hypothesis, not a fact:** over TCP a loss releases inputs in bursts, the server drains one per tick, so depth ratchets up until the cap drops the oldest.

**Decision: measure first, patch only if the gate fails.** Round 1 adds a per-client queue-depth histogram and drop counter to the server-stats JSON. Round 2's gate: at 120 ms with jitter, 8 bots auto-firing, `RejectedOverflow` 0 and `RejectedInputOld`/too-old rewinds under 0.5%. If it fails: first config (client tick lead, `TimeManager`), then embed FishNet 4.7.5 under `Packages/` with a bounded catch-up consume (at most 1 extra per tick while depth > 3) **and a mandatory token bucket** (inputs consumed at most elapsed ticks + 4 over a 2 s window; Valve's analogue is `sv_maxusrcmdprocessticks`, [community source](https://totalcsgo.com/command/svmaxusrcmdprocessticks)), with a speedhack test (a client sending 2 inputs per tick is throttled). Turning `DropExcessiveReplicates` off without our own speed check is rejected: FishNet's docs say it "could enable speed hacking" ([configuring PredictionManager](https://fish-networking.gitbook.io/docs/guides/features/prediction/configuring-predictionmanager)).

### W23. Debug path and logging

**Decision:** split `FishNetDebugFire` into `NetRoundTrip` (ping, RTT, view time; production), `WeaponFireSender` and `BotAim`. `ShotTracer` becomes a pooled `TracerPool`. `HitValidationService.LogShots` is off by default on servers (sampled 1-in-N or rejections only under a flag), with per-verdict counters in `FireStats`. Bots stop adding `System.Random` spread to the sent direction (the server applies spread now). `FireVerdict.RejectedOrigin` stays (its doc says it keeps the other numbers stable).

### W24. Browser frame rate

The owner's playtest note is the user's only open concern from Phase 2. **Decision: a time-boxed (1-2 day) WebGL profiling spike opens round 1**: a Development WebGL build against the VM, frame time with 1/5/10/19 visible players (10 is the round 4 gate scene), the top 5 profiler costs, written into this ADR's Validation section. To make the later gates comparable, the baseline fixes the method: the owner's PC and browser (version recorded), window size, the same camera spot and path in the grey box, bots from the VM `bots` profile, 60 s per scene, median and p95 frame time. `FrameStatsOverlay` shows only a smoothed fps/ms value today, so the spike adds a small frame-time recorder to it (Development builds only: a key starts a 60 s capture and logs median, p95 and max to the browser console). Fixes are tickets unless trivial; the spike sets the baseline for the R4/R5 gate (armed players no more than 10% worse on median and p95 in the same scene). Combat code obeys from the start: no per-shot `GameObject`, `LineRenderer` or allocation (pools: 16 tracers, 8 muzzle flashes, 32 impact decals, pooled audio sources), one UGUI HUD canvas (no new IMGUI), hand IK culled by distance and visibility.

### W25. Browser key bindings (non-blocking)

Bindings: R reload, B fire mode, 1-4 slots, mouse wheel cycles slots; mouse buttons 4/5 are never bound (browser back/forward). **Default: in WebGL builds crouch is C only** (Left Ctrl dropped: Ctrl+W, Ctrl+T and Ctrl+digit can close or switch the tab), Left Ctrl stays on desktop, and a custom WebGL template adds a `beforeunload` guard. The owner may keep Left Ctrl.

### W26. Bandwidth (non-blocking)

The weapon core adds +0.72 kbit/s per client always, +1.2 kbit/s while firing (wire budget in [The model](#the-model)): about 66.0 kbit/s idle and about 67.2-67.7 kbit/s with events, against 64. **Default: accept for Phase 3 and measure in rounds 2 and 5.** The ADR 003 lever (owner reconcile at 15 Hz while input is unchanged and the weapon timer block is absent) would bring idle to about 61.7 kbit/s; it is an optional round 2 step if the owner approves. Fights stay about 67-68 kbit/s, because the look changes every tick.

### W27. D8 fallback default (still pending from ADR 003)

Weapons no longer force it: the weapon step is frozen on fallback ticks under every mode (W3). `hold` remains the candidate from the S13 runs; the owner decides after the longer rerun, as before.

### W28. Which machine does the backend work

**Decision: follow the `CLAUDE.md` convention.** The PC writes contracts (`shared/Contracts/Content`), the mapper and wire-name tests in round 1; the VM writes the migration, endpoints, filter, compose/`.env.example` and Caddy changes in round 3, listed under "Other side". The backend slice is small and runs in parallel with PC work. **(non-blocking)** The owner may allow backend work on the PC (dotnet 9/10 and Testcontainers verified working there on 2026-12-15), which would need a `CLAUDE.md` update.

### W29. Every new tunable and the tool that edits it (Definition of done)

`CLAUDE.md` requires a dev tool for every new tunable, and roadmap section 8 adds "versioned, and hot-reloadable on a dev server". Phase 3 values outside `WeaponDefinition` (the base design left several as code constants):

| Value | Lives in | Edited in |
|---|---|---|
| Weapon stats, presentation ids (W14, [fields](#weapondefinition-fields)) | `WeaponDefinition` | Weapon Creator, Stats / Spread and recoil / Model, sound and FX tabs |
| Ammo multipliers | `AmmoDefinition` | Weapon Creator, Ammo tab (published in the same snapshot as the weapons) |
| Hold offsets per model | `WeaponVisualDefinition` | Weapon Creator, Model tab (hold preview) |
| Max health, default region multipliers, death-screen and respawn delay, spawn rule, `killFeedMode`, `SpreadSeedMode`, armor preview tiers for the TTK graph, the validation floors (0.30 s TTK, semi 600 RPM) | new `CombatRulesDefinition` (committed, in `Game.Weapons`) | Weapon Creator, Combat rules tab |
| Dev loadout (slots, starting reserve per ammo id) | `StarterKitDefinition` | Weapon Creator, Starter kit tab |
| `MaxPendingShots`, view-time cross-check threshold (6 ticks) | `ShotRules` in `PlayerHitboxes.asset` | existing hitbox inspector |
| Hand-IK cull distance (25 m) | `PlayerAnimation.asset` | existing animation inspector |
| Log sampling, `FireClaim` debug flag, zero-spread measurement switch | `LaunchOptions` (operational, not design data) | command line / env |

**Hot reload (deviation, ticketed):** Phase 3 hot-reloads only in an editor host session (W14 live mode); hot reload on the VM dev server needs runtime content fetch and is a Phase 5 ticket, together with the API-served content.

### W30. Milestone opponent (non-blocking)

"A 1v1 firefight in the browser" needs a second player. Two browser tabs on one PC do not work (a background tab throttles its frame loop, so its inputs stop and the server falls back, D8). **Default: a second person in a browser on another machine against the VM**; fallback: the owner against a combat bot (round 2) while a second human is not available. The owner may pick either.

## The model

### Input (client to server, per tick)

| Field | Type | Change |
|---|---|---|
| `Move`, `Yaw`, `Pitch`, `RequestedPosture` | as ADR 003 | unchanged |
| `Buttons` | ushort | value 4 renamed `Fire` -> `Trigger`, held and latched; Jump is the only edge |
| `WeaponInput` | byte, new | `RequestedSlot` 2 b (absolute) · `RequestedFireMode` 2 b (absolute) · `TriggerSeq` 2 b · `ReloadSeq` 2 b (rolling counters) |
| **Total** | | **19 -> 20 B per tick** (+0.24 kbit/s before FishNet redundancy) |

### Weapon state (server to owner, reconciled; `MotorStateCodec` flag bit 7 = weapon block follows)

Present whenever a weapon is equipped and the player is alive.

| Part | Bytes | Layout | When |
|---|---|---|---|
| Core | 3 | B0: slot 2 b · fireMode 2 b · phase 2 b (ready / reloading / switching / swing) · timersFollow 1 b · spare 1 b (must be 0). B1: active magazine u8. B2: seenTriggerSeq 2 b · seenReloadSeq 2 b · spare 4 b (must be 0) | always with a weapon |
| Timer block | 5 | phaseTicks u8 · fire credit u16 (1/1800-shot units) · sprayIndex u8 · recovery sub-counter 6 b + burstLeft 2 b | whenever any of these differs from its rest value: credit != 1800, phaseTicks > 0, sprayIndex > 0, sub-counter > 0 or burstLeft > 0 |

The block is omitted only when every timer field is at its rest value (credit exactly 1800, all others 0), and the reader restores exactly those values. (The base text said "while credit < 1800", which is not lossless: with the trigger held the credit can sit between 1800 and 1800 + RPM, for example on an empty magazine, and would be read back as 1800, a replay mismatch.) Lossless and integer-only (G2); the untrusted reader rejects set spare bits, `ImpliedSize` covers both blocks, `Verify` gets weapon samples, and the `MotorStateCodecTests` size pins become: ground 36 B idle / 41 B active (was 33), air 40 / 45 (was 37), vaulting +3 / +8 on 66-70. Bloom and recoil offset are pure functions of `sprayIndex` and the definition. Holstered magazines and reserve are server-owned (W1). Health is not in the reconcile.

### Broadcast (server to every observer, per tick)

`PoseFlags` bit 6 = fired this tick, bit 7 = reloading. **+0 B per player per tick.** `PlayerStateCodecTests` cover the bits.

### Other messages

| Message | Direction | Payload | Rate |
|---|---|---|---|
| `FireRequest` (slim) | owner -> server, reliable RPC | InputTick u32, dir 2 x u16, view tick low 16 bits, alpha u8, kind u8 = about 12 B | per shot (was about 60-70 B with origin and claim) |
| `EquippedIndex` | `SyncVar<byte>`, observers | 1 B | on switch, on observer add |
| `Health` | `SyncVar<ushort>`, owner only | centi-HP | on damage |
| `WeaponInventory` | server -> owner, reliable | slot, mag, reserve u16 = about 4 B | on change |
| `HitConfirm` | server -> shooter, TargetRpc | target, region, damage, killed = about 6 B | per hit |
| `Damaged` | server -> victim, TargetRpc | amount, from-yaw = about 3 B | per hit |
| `KillEvent` | server -> per `killFeedMode` | killer u16, victim u16, weapon index u8, region u8, distance dm u16 = about 8 B | per kill |
| `ContentHello` | server -> client, reliable | versionId, weapons hash, character hash | once per connect |

### Wire budget (downstream per client; baseline S13 about 65.3 kbit/s at 20 players, budget 64)

| Item | kbit/s |
|---|---|
| Weapon core, 3 B x 30 Hz | +0.72 always |
| Timer block, 5 B x 30 Hz | +1.2 while the owner fires, reloads or recovers |
| Broadcast flags | +0 |
| Events (hit, damage, kill, inventory, equip) | under 0.2 in a 1v1, under 0.5 in a 20-player brawl (estimate) |
| **Total** | **about 66.0 idle, about 67.2-67.7 in a fight**; with the optional 15 Hz idle lever about 61.7 idle |

Upstream (not budgeted): +1 B per tick input; per shot about 12 B instead of about 60-70 B, so firing is upload-neutral or better. Server CPU: at most one rewind per produced shot (p99 72-88 µs today), N raycasts inside it for pellets, one segment raycast per tick per projectile in flight (about 6 ticks to 80 m at 450 m/s).

### WeaponDefinition fields

The roadmap's first checkbox is this field list (the base design named the asset but not its fields). Integer units in the asset and the DTO (W14); the Creator shows friendly units. Starting values per weapon are in the W20 table and the research notes.

| Group | Fields | Roadmap term |
|---|---|---|
| Identity | `id` (`weapon.*`, item id space), `displayName`, `weaponClass` (Pistol, Shotgun, AssaultRifle, Sniper, Melee), `slot` (Primary, Secondary, Sidearm, Melee) | class |
| Fire | `fireModes` (flags Semi, Burst, Auto; pump and bolt are Semi with a low RPM), `defaultFireMode`, `rpm`, `burstCount`, `burstRpm`, `burstCooldownMs` (how the cooldown fits the timer block, credit debt or `phaseTicks`, is settled in round 1) | fire modes, RPM |
| Damage | `damageCentiHp` (per bullet or pellet), `pelletCount`, `headMultiplierPermille`, optional torso/legs overrides (defaults from `CombatRulesDefinition`), `falloff[] {distanceCm, multiplierPermille}`, `armorPenetrationPermille`, `maxRangeCm`, `effectiveRangeCm` | damage, falloff curve, headshot multiplier |
| Ammo and reload | `ammoId`, `compatibleAmmoIds[]` (Phase 4), `magazineSize`, `reloadTacticalMs`, `reloadEmptyMs`, `perShellReload` with `reloadStartMs`, `reloadPerRoundMs`, `reloadEndMs`, `equipMs`, `holsterMs` | magazine, reload times |
| Spread | `spreadHipMillideg`, `spreadAdsMillideg`, `spreadMovingMillidegPerMps`, `crouchSpreadPermille` (800), `bloomPerShotMillideg`, `bloomMaxMillideg`, `pelletPattern[]` (shotgun, W6) | spread (hip/ADS/moving) |
| Recoil | `recoilPattern[] {pitchMillideg, yawMillideg}`, `recoilLoopStart`, `recoveryPerSecond` (spray-index units), `adsRecoilPermille` | recoil pattern |
| Projectile | `projectile`, `muzzleVelocityCmPerS`, `gravityPermille`, `zeroDistanceCm`, `maxFlightMs` (at most 1000) | bullet velocity/drop |
| Melee | `windupMs`, `activeMs`, `recoveryMs`, `reachCm`, `sweepRadiusCm` | (melee) |
| World | `noiseRadiusCm` (stored, consumed in Phase 6), `attachmentSlots` (flags: Optic, Muzzle, Grip, Magazine, Stock; **data only in Phase 3**, no gameplay or visual effect; attachments with visuals are a backlog item, the Synty modular kit fits later) | noise radius, attachment slots |
| Presentation (excluded from the hash) | `modelId`, `iconId`, `fireSoundId`, `dryFireSoundId`, `reloadSoundId`, `muzzleFlashFxId`, `tracerFxId`, `impactFxId` | model ID / sounds / FX |

`AmmoDefinition`: `id` (`ammo.*`), `damagePermille`, `penetrationPermille`, `pelletCountOverride`, `velocityPermille`, `modelId`.

### Rules in `WeaponSimulation.Step` (pure, integer)

- No weapon step while dead, on a fallback tick, or during a vault; no firing while sprinting; Trigger held cancels sprint (a motor change: `PlayerMotorSimulation` treats Sprint as released while Trigger is held, as it already does for Aim, so the motor and weapon steps agree in the same tick).
- Slot change: `RequestedSlot` differs from the active slot -> holster (ms -> ticks) then equip; a reload is cancelled by a switch.
- Fire mode: `RequestedFireMode` taken if the weapon supports it, when ready.
- Fire: credit += RPM per tick (clamped to 1800 + RPM; to 1800 while Trigger is up). A shot needs credit >= 1800, a magazine > 0, phase ready, and for semi/burst a pending `TriggerSeq` press; burst sets burstLeft. A shot costs 1800 credit and one round and increments `sprayIndex`; an empty magazine produces a dry-fire event (no auto reload).
- Reload: on a pending `ReloadSeq` press, ready and magazine below capacity and reserve (owner: last known) > 0. Tactical vs empty times; shotgun per shell (start, per-round, end), interruptible by Trigger.
- Melee: windup, active (sweep ticks), recovery.
- Recovery: `sprayIndex` decays by the definition's recovery rate when no shot fired (sub-counter for fractional rates).

## Comparison

**Judgement:** the decided option against the main alternative.

| Question | Decided | Alternative | Why |
|---|---|---|---|
| W1 state | predicted, reconciled | server-only | R1 at no G1 cost; industry pattern |
| W2 shot authority | server's own step + slim RPC | aim block in replicate | same guarantee, reuses tested S10 buffer (R6), no custom input serializer |
| W3 input | held trigger + counters + absolutes | edges | dropped or repeated inputs cannot lose or double presses |
| W4 timing | credit accumulator | whole-tick cooldowns | exact RPM, integer, deterministic |
| W5 recoil | enforced pattern | view-only | R2: offsets larger than the direction bound are enforced, one byte (compensation scripts stay possible either way) |
| W6 spread | hybrid seed | shared seed | R2 with honest shotgun tracers |
| W13 assemblies | pure code in `Game.Net/Combat` | server pin change | no pin change; one model for Creator and server |
| W16 Creator | UI Toolkit + Painter2D | IMGUI | live binding; graphs call the server's models |
| W17 range | bots on marks | server dummies | no new entity type for a dev scene |
| W22 queue | measure, gated patch | patch first | S13 already confirms 99.9-100%; avoid carrying a vendored patch without need |

## Consequences

- **Positive.** Rate of fire, ammo, reload, switch, mode and death are enforced by the server's own step with no new validation code. The owner gets instant fire feedback. Server-side spread defeats no-spread cheats, and recoil beyond the direction bound is enforced (W5 lists what is not). One shot path covers four hit types. The Creator's graphs are the game's own math. Content versions are honest (immutable, optimistic concurrency) and a mismatching client is refused. Weapon definitions and runtime state are shaped for Phase 4 (item ids, slot names, state keyed later by `ItemInstance` UUID) and Phase 5 (events for the `kills` table).
- **Negative.** Bandwidth stays 2-4 kbit/s over the 64 kbit/s budget in fights. Every tuning iteration needs a rebuild and deploy for browser tests (hot reload only in an editor host session; VM hot reload is Phase 5). Integer units need careful conversion in the Creator. Procedural animation will look stiff up close (W18 A). Hold offsets for every Synty weapon mesh must be hand-tuned and checked visually (unknown pivots, no sockets).
- **Risks.** (1) The FishNet queue may force an embedded, patched FishNet (maintenance on upgrades). (2) The codec change is subtle; a non-lossless field corrupts replays (mitigated by round-trip, size-pin, corrupt-skip and replay-matrix tests). (3) Enforced recoil requires the client and server to use the identical offset function (shared pure code plus a cross-test). (4) The secret seed makes predicted rifle tracers cosmetic. (5) The publish endpoint is a new write path on the owner's VM (token and Caddy block). (6) TTK numbers and shotgun pellet fractions are untested until the range. (7) Browser fps may fall further with armed remote players; round 4's gate can force cutting IK on remote players. (8) A shared hash mismatch can lock out players with a cached old build (hashed file names, clear message). (9) Combat logging (disconnect despawns at once) stays open until Phase 4/5.
- **Follow-up tickets.** Aim block in the replicate (W2 C) if buffering hurts; tiered interest for scopes; enforced view-time cross-check; authored armed clips (Phase 8); armor (Phase 4); in-weapon ammo-type switching (Phase 4); attachment gameplay and visuals (backlog); runtime content fetch and VM hot reload (Phase 5, deviation from the section 8 rule, W29); content diff/rollback tool (Phase 5); kills table (Phase 5); noise events (Phase 6); Unity CI for EditMode tests and builds (needs a licence secret); a dev proxy route so a WebGL client can join an editor host (optional).
- **Revisit when** the round 2 measurement fails the queue gate, the firing range shows recoil or spread feel wrong, or the fps gate fails.

## Validation plan

Pass/fail criteria per round (details in the rounds below; results are appended here).

- **Round 1 (foundations, weapon core).** WebGL baseline recorded. EditMode: 600/700/900 RPM exact over 1800 ticks; semi taps shorter than a tick and two taps in consecutive ticks both fire; burst-3; reload full/partial/interrupted by switch; empty magazine dry fire; switch timing; melee phases; spray index and recovery; replays bit-identical across lost, late and fallback inputs under repeat/hold/stand; codec round trip, size pins (36/41, 40/45), spare bits rejected, corrupt-skip; definition pins and every `Validate` rule; `AsmdefRulesTests` green (server pin unchanged). Linux server build in WSL + 1 client at 0 ms and at 120 ms through the userspace delay proxy of ADR 003 (fixed delay; netem is not available for an editor host on Windows): a 2-minute spray test with zero weapon-field corrections, counted by a new per-field comparison of the owner's predicted `WeaponState` against each reconcile (prediction stats); every `FireRequest` the client sent ends `Evaluated` (0 `RejectedNotFired`, duplicate, overflow or timeout); reconcile measured at 36 B idle and at most 41 B firing, both on the ground. Server log has no per-shot lines by default.
- **Round 2 (kill loop).** EditMode: pellet count and seed determinism (shared part); recoil offset shared by `AimResolver` and the server check; falloff and region math; melee sweep hit/miss and once per swing; projectile hits a target crossing segments with constant rewind age; dead shooter's later inputs produce no shot; a trade inside the buffer counts; same-tick mutual kill; `KillEvent` fields; **cheat harness**: trigger faster than RPM, shots with an empty magazine, a request for a tick without a produced shot, direction without the recoil offset (accepted while the offset is inside the direction bound, `RejectedDirection` or evaluated as a miss once it is outside, W5), stale/future view tick, a fallback tick with Trigger, two inputs per tick: no extra shot or a rejected verdict. **Queue gate (W22), on the VM:** jitter and loss cannot be produced by the local delay proxy, so the gate runs with `tc netem` (120 ms with jitter, and a loss run) with each bot on its own queue (separate containers, or WSL bots with netem on the server's egress; ADR 003 found one shared bots queue correlates the jitter): 8 bots auto-firing, `RejectedOverflow` 0, too-old under 0.5%, queue depth p99 reported, per-client kbit/s reported against W26. **Hit confirmation** (client claim vs server result) is measured with the `FireClaim` debug flag on and spread set to zero for the run (a debug server launch option, W29), because server-side spread makes claim and result differ by design: at least 99% confirmed at 0 and 120 ms. Kill loop by hand: a Linux server build in the PC's compose stack (profile `gameserver`) with an editor client and a WebGL client through the PC proxy (`http://localhost:8000`) kill each other with every starter weapon (a WebGL client cannot join an editor host, Context); no per-shot allocation in the profiler.
- **Round 3 (Creator, publish, range).** Contracts wire-name tests; SO <-> DTO <-> JSON round trip byte-identical via JsonUtility and System.Text.Json; backend Release build 0 warnings and Testcontainers tests for 401, 400, 409, 503 with a placeholder or short token, idempotent same-hash publish and snapshot read-back (compared by value, `jsonb` reorders keys); VM: public HTTPS `/api/admin` returns 404; a Creator publish through the tunnel creates version N, Pull restores N-1 with the same hash; a build with a different weapon value is refused at connect (release) and warned (Development). Range readouts (hits to kill, torso, standing target) agree with the Creator's predicted shots-to-kill within one hit at 10 and 25 m for every starter weapon; WebGL build with hashed file names loads a new build after a deploy without a manual cache clear.
- **Round 4 (visuals).** WebGL Development build against the VM: both players hold, aim, fire, reload and swing visibly; clean clones show placeholder guns without errors; frame time with 10 visible players (2 fighting players and 8 armed bots) no more than 10% worse, median and p95, than the round 1 baseline's 10-player scene, measured with the same method (W24).
- **Round 5 (milestone).** VM run, 20 bots on mixed weapons auto-firing plus 150 dummies, 0 and 120 ms (tick and CPU verdicts from WSL bots, as in ADR 003 S13): at least 99% hits confirmed (zero-spread run with `FireClaim` on, as in round 2), tick p99 within the Phase 2 envelope, bytes split into broadcast/reconcile/events against the wire budget, corrections per player-minute under 1 outside loss, log volume. WebGL fps in a firefight against the baseline. Milestone: the owner tunes one weapon only in the Weapon Creator, checks it in the range, publishes (version N), commits the asset and manifest, builds WebGL and the Linux server **on the PC** (`BuildTools`; there is no Unity CI, and builds with real art are made on the owner's machine anyway), deploys (`deploy-gameserver.ps1`, WebGL copied to `infra/webgl/`), both sides show version N in `ContentHello`, and the owner plays and signs off a browser 1v1 against the VM (opponent per W30). Unity EditMode tests run locally before the push and their result goes in the PR; a Unity CI job (needs a Unity licence secret) is a follow-up ticket.

## Sources (accessed 2026-12-15)

Secondary sources and community wikis are marked; they are genre context only.

- FishNet: [PredictionManager](https://fish-networking.gitbook.io/docs/fishnet-building-blocks/components/managers/predictionmanager) · [Configuring PredictionManager](https://fish-networking.gitbook.io/docs/guides/features/prediction/configuring-predictionmanager) · [Advanced controls](https://fish-networking.gitbook.io/docs/guides/features/prediction/creating-code/advanced-controls) · [Lag compensation: projectiles](https://fish-networking.gitbook.io/docs/guides/features/lag-compensation/projectiles) · [Lag compensation: raycast](https://fish-networking.gitbook.io/docs/guides/features/lag-compensation/raycast) · [Broadcasts](https://fish-networking.gitbook.io/docs/guides/features/network-communication/broadcasts) · vendored 4.7.5 source in `client/Library/PackageCache/com.firstgeargames.fishnet@52c3f869cc59` (`PredictionManager.cs`, `NetworkBehaviour.Prediction.cs`, `TimeManager.cs`)
- Valve Source SDK 2013: [weapon_hl2mpbase_machinegun.cpp](https://github.com/ValveSoftware/source-sdk-2013/blob/master/src/game/shared/hl2mp/weapon_hl2mpbase_machinegun.cpp) · [basecombatweapon_shared.cpp](https://github.com/ValveSoftware/source-sdk-2013/blob/master/src/game/shared/basecombatweapon_shared.cpp) · [baseentity_shared.cpp](https://github.com/ValveSoftware/source-sdk-2013/blob/master/src/game/shared/baseentity_shared.cpp) · [baseplayer_shared.cpp](https://github.com/ValveSoftware/source-sdk-2013/blob/master/src/game/shared/baseplayer_shared.cpp) · [player_lagcompensation.cpp](https://github.com/ValveSoftware/source-sdk-2013/blob/master/src/game/server/player_lagcompensation.cpp) · [Valve wiki: Lag compensation](https://developer.valvesoftware.com/wiki/Lag_Compensation) (403 to automated fetch; search snippet only)
- Riot: [Peeking into VALORANT's netcode](https://www.riotgames.com/en/news/peeking-valorants-netcode) (2020-07-28) · [The state of hit registration](https://playvalorant.com/en-us/news/dev/the-state-of-hit-registration/) (2020-08-06)
- Unity: [Netcode for Entities 1.7 server rewind](https://docs.unity3d.com/Packages/com.unity.netcode@1.7/manual/server-rewind.html) · [Web multithreading and Burst](https://docs.unity3d.com/Manual/web-multithreading-burst.html) · [Animation Rigging on Quest 2 (forum)](https://discussions.unity.com/t/performance-of-animation-rigging-is-very-rough-on-quest-2/859595) · `UnityEngine.UIElementsModule.xml` of editor 6000.3.13f1 (Painter2D, TabView, MultiColumnListView)
- Photon Fusion: [Lag compensation](https://doc.photonengine.com/fusion/current/manual/lag-compensation) · [Projectiles essentials](https://doc.photonengine.com/fusion/current/technical-samples/projectiles-essentials) · [Projectiles advanced](https://doc.photonengine.com/fusion/v2/technical-samples/projectiles-advanced/projectiles) · [BR200 weapons](https://doc.photonengine.com/fusion/v2/game-samples/br200/weapons)
- Overwatch and Halo talks (secondary write-ups; talks are members-only): [Tim Ford, GDC 2017](https://gdcvault.com/play/1024001) · [Dan Reed, GDC 2017](https://gdcvault.com/play/1024653/Networking-Scripted-Weapons-and-Abilities) · [Edgegap on Overwatch](https://edgegap.com/blog/game-backend-deep-dive-overwatch-2016-netcode-architecture-rollback)
- Other netcode: [Hunt: Showdown hit registration update](https://huntshowdown.com/news/hit-registration-update) (2021-06-30) · [MechWarrior Online lag-compensated weapons](https://www.gamedeveloper.com/programming/why-making-multiplayer-games-is-hard-lag-compensating-weapons-in-mechwarrior-online) · [Gambetta: lag compensation](https://www.gabrielgambetta.com/lag-compensation.html) · [RFC 6455 (WebSocket)](https://www.rfc-editor.org/rfc/rfc6455) · [sv_maxusrcmdprocessticks](https://totalcsgo.com/command/svmaxusrcmdprocessticks) (secondary) · CS2 seed changes: [WePC](https://www.wepc.com/news/valve-outrages-counter-strike-2-players-with-anti-cheat-change/), [Blix](https://blix.gg/?p=7341) (secondary)
- Damage and design (community sources): [Rust devblog 117](https://rust.facepunch.com/news/devblog-117) · [PUBG data key](https://pubg.wiki.gg/wiki/Data_Key) · [PUBG weapons info](https://www.gamepressure.com/playerunknowns-battlegrounds/general-information-about-weapons/z9a22d) · [Hunt weapons wiki](https://huntshowdown.fandom.com/wiki/Weapons) · [Tarkov health](https://www.gamepressure.com/escape-from-tarkov/health-and-injuries/z1cf2f) · [DayZ weapons](https://dayz.gamepedia.com/Weapons,_damage_and_armor) · [R6 Siege recoil patterns (PC Gamer)](https://www.pcgamer.com/rainbow-six-siege-is-switching-to-csgo-style-recoil-patterns) · [CS2 spray patterns](https://turbosmurfs.gg/article/cs2-spray-patterns) · [Muzzle velocity](https://wikipedia.com/wiki/Muzzle_speed)
- Animation and assets: [Mixamo FAQ](https://helpx.adobe.com/creative-cloud/faq/mixamo-faq.html) · [Mixamo licensing FAQ (community)](https://community.adobe.com/t5/mixamo-discussions/mixamo-faq-licensing-royalties-ownership-eula-and-tos/td-p/13234775) · [Quaternius UAL](https://quaternius.com/packs/universalanimationlibrary.html) · [Synty Base Locomotion](https://syntystore.com/products/animation-base-locomotion) · [Synty Sword Combat](https://assetstore.unity.com/packages/3d/animations/synty-animation-sword-combat-291806) · [3rd Person Shooter Animation Toolbox](https://assetstore.unity.com/packages/3d/animations/the-3rd-person-shooter-animation-toolbox-158282) · [Rifle Animset Pro](https://assetstore.unity.com/packages/3d/animations/rifle-animset-pro-15098)
- Our own: ADR 001, 002, 003, 004; `docs/roadmap.md` (Phase 3, sections 3, 8, 9); the Phase 3 research notes and the TTK calculator (`ttk_calc.py`) from the design session of 2026-12-15 (not committed).
