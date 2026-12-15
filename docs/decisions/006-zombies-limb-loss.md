# ADR 006: Zombies with limb loss: server-owned crowd, per-limb health, lag-compensated limb hits, crowd replication and presentation

| | |
|---|---|
| **Status** | Proposed. The four blocking [owner decisions](#owner-decisions) were made on 2026-12-15 (Z-Q1 to Z-Q4: all as recommended); the others keep their stated defaults until the owner says otherwise. Implementation in rounds, see [Results](#results). The project owner sets `Accepted` (see [README.md](README.md)). |
| **Date** | 2026-12-15 |
| **Deciders** | Project owner (Sam). Research and draft by Claude Code. |
| **Roadmap item** | Phase 6, brought forward in part: a first server zombie with a small state machine, compressed relevancy-filtered zombie state, and the first `ZombieDefinition`. NavMesh AI, noise, variants, hordes and the Spawn Editor stay in Phase 6. |
| **Supersedes / superseded by** | none. Builds on [ADR 001](001-netcode-library.md) (FishNet, interest, rewind), [ADR 003](003-third-person-character.md) (layers, view time, pose interpolation), [ADR 004](004-player-collision.md) (soft push) and [ADR 005](005-weapons-and-combat.md) (shots, damage, kill feed). |

**How to read this document.** Statements about our code refer to commit `5abfe7b` plus the zombie files on this branch, read on 2026-12-15. "Measured" means measured for this ADR on that date. Statements marked **Judgement:** are opinion; unmarked numbers under "Budgets" and "Starting values" are targets, not results. Byte counts are payload bytes (no WebSocket/TLS/TCP headers).

## Context

The owner made a modular zombie outside this repo's workflow: 14 body parts in four styles, 156 animation states, limb loss with matching standing, crawling and dragging animations, and original blood decals and bursts. It is presentation only. No server spawns a zombie, nothing can hurt one, and nothing sends one over the network.

What the game already has, and this design reuses:

- **One shot pipeline.** `HitValidationService` rewinds `HitboxHistory` (48 ticks) to the view time the shooter drew, tests analytic capsules, and hands each hit to `IHitValidationService.ResultSink` (settable). Bullets, pellets, projectiles and melee all end there.
- **One interpolation.** `PoseInterpolation` is used by the client to draw and by the server to rewind, so both see the same pose.
- **Interest for crowds.** `NetInterest.CrowdGridCellSize` = 40 m; a client sees the 3 x 3 cells around it (40-80 m).
- **Assets by ID**, with a git-ignored local override.
- **A measured crowd baseline.** 150 load dummies run on the server with a tick p99 of 1.42 ms next to 8 firing bots (ADR 005). They use `NetworkTransform` at about 244 B/s each in view, which the roadmap already calls too expensive for zombies.
- **A full player budget.** Player states take about 65 kbit/s per client at 20 players (ADR 005), already at the 64 kbit/s budget before any zombie.

## Requirements

| # | Requirement | Weight |
|---|---|---|
| G1 | Server authoritative: position, health, limb loss, attacks and death are decided on the server. Clients only draw them | Gate |
| G2 | The limb a client aims at is the limb the server tests: same shapes, same pose, same view time | Gate |
| G3 | No paid asset, paid GUID or local path in git; a clean clone shows working placeholder zombies, missing limbs included | Gate |
| G4 | Every tunable value lives in a `ZombieDefinition` with an inspector | Gate |
| R1 | Late joiners and players who walk into range see the right limbs and no replayed gore | 5 |
| R2 | Crowd traffic stays inside its own measured budget | 5 |
| R3 | The frame rate in the browser (already "a bit low" for the owner) survives a crowd | 5 |
| R4 | 150 active zombies on one server without breaking the 30 Hz tick | 4 |
| R5 | Phase 6 (NavMesh, noise, variants, spawn editor) builds on this without rework | 4 |
| R6 | Little change to shared combat code | 3 |

## Options and decisions

### Z1. What a zombie is on the network

- **A. One `NetworkObject` per zombie** with `GridCondition`, like the load dummies. Least new code: FishNet handles spawn, despawn and late join. Costs a full GameObject, observer checks and spawn message per zombie per client, and its state still needs a custom message to be cheap.
- **B. A crowd without network objects.** The server owns a plain array of `ZombieInstance` in a `ZombieServer`; a single adapter keeps the set of zombies each client may see and sends batched messages.

**Decision: B.** Interest is the same 40 m grid, calculated once per cell. Nothing needs a per-zombie RPC, owner or prediction. **Judgement:** A is faster to a first demo, but the state codec, snapshots and lag compensation are the larger part of the work and are the same in both; B avoids replacing A in Phase 6.

Identity: a zombie's wire id is a 16-bit index; its entity id in the hitbox history and damage events is `65536 + index`, so it can never equal a FishNet object id. An index is reused only after the longest rewind (48 ticks).

### Z2. `ZombieDefinition`

A ScriptableObject in `Assets/Game/Content/Zombies/`, baked to a plain `ZombieSettings` (integers: centi-HP, ms, cm, permille) with `Validate()`, an inspector and a stable hash, as weapons have. It holds:

- body health, health per part, the share of limb damage that also hurts the body, limb damage multiplier per `ShotKind`;
- speeds: walk, run, crawl with two hands, crawl with one hand, drag; turn rate; time lost dropping to a crawl;
- sight range and angle, lose-target time, wander radius;
- attack: windup, damage, reach, arc, cooldown, for standing and crawling;
- hit capsules per stance (Z4);
- look: asset ID, allowed outfits; corpse, debris and stain lifetimes.

The hit capsules are used by both client and server, so their hash joins a `[Defs]`-style log line. `ZombieAnatomy` (which part hangs on which, what still crawls) stays code: it is a rule, not a tunable.

### Z3. Limb health, limb loss and death

**Decision.** The server keeps body health plus one health value per part.

1. A hit on the torso damages the body.
2. A hit on a limb damages that limb by the full amount and the body by `LimbBodyShare`.
3. A limb at 0 is severed with `ZombieAnatomy.Sever`, which also removes everything below it. Surplus damage does not carry over to another part.
4. The head has its own health. At 0 it is severed, and that is death, whatever the body has left.
5. The body at 0 is death with the remaining limbs attached.
6. Losing any leg segment makes it crawl. With no hands and no feet it cannot travel but can still bite.
7. A validated hit on a limb that is already gone by the time damage is applied (two shooters, same moment) gives only the body share.

Loss only ever grows within a life. No client message can set it.

### Z4. Hitting limbs (lag compensated)

**Decision: extend the existing pipeline, no second one.**

- `HitboxPose` gets a body kind (player, zombie standing, zombie running, zombie crawling) and the loss mask. `HitboxHit` and `ShotHit` get a part index. The default values mean "player", so player code and tests keep their behaviour.
- `HitboxLayout.Raycast/Sweep` picks the shapes by body kind: players keep their three vertical capsules; a zombie has 14 capsules turned by its yaw, behind one cheap bounding test, and skips missing parts. `HitMath.RaycastCapsule` already accepts capsules at any angle.
- `HitboxHistory` records zombies like players. The loss mask and stance blend by the existing rule for discrete fields.
- The result sink becomes a small router: victims with a zombie id go to the zombie server, everything else to `DamageService`, unchanged.
- The target filter accepts a zombie only for the view times at which it was in that client's set. No acknowledgements are needed (unlike players): membership and movement travel on the reliable, ordered channel.
- On the client, `WeaponFireSender`'s aim and claim queries also test drawn zombies. Without that the crosshair ray would pass through a zombie and aim at the wall behind it.

**How exact are limbs?** The server has no Animator, so shapes are either fixed per stance or sampled from the animations. We measured how far the animated joints leave their average place (source: the joint traces exported with the animations). Share of animation time the joint stays within 15 cm of a fixed position:

| | Head, front / side | Hands, front / side | Feet, front / side |
|---|---|---|---|
| Idle | 99% / 98% | 69-91% / 66-75% | 100% / 100% |
| Walk (with limps) | 91% / 100% | 42-80% / 51-66% | 100% / 27-30% |
| Run | 100% / 100% | 23-61% / 23-32% | 83-100% / 21-26% |
| Standing attacks | 92% / 76% | 23-38% / 23-33% | 100% / 96% |
| Crawl | 100% / 100% | 99% / 44-45% | 98% / 97% |

So fixed shapes fit the head well almost always, and the legs of a zombie that comes straight at you. They are poor for hands and forearms, and for the feet of a zombie that walks past.

- **A. Fixed capsules per stance**, somewhat thicker for forearms, hands, shins and feet. Simple, cheap, the same on both sides. A swinging hand can be missed, or hit slightly beside the model.
- **B. Capsules sampled from the animation** (a baked table per gait, about 8-16 poses per cycle), with the animation phase derived from server state. Close to the picture. Needs the client's animation tied to that phase, and a new bake whenever the local animations change.

**Decision: A first, with B as a planned upgrade** if limb shots feel unfair in the playtest (Z-Q3). The shapes sit behind one lookup, so B replaces data, not the pipeline.

### Z5. Movement and the minimal AI

**Decision.** A pure, server-only motor steps each zombie with level casts on `GameLayers.LevelMask`: move, slide along walls, snap to the ground, small steps only. It has no collider.

`ZombieAnatomy` sets what the motor may do: `CanMove` false stops travel, `Crawling` picks the crawl speed by the number of hands left, and losing a leg stops movement for `DropToCrawlMs` (the animation takes 1.20 s). Speeds start from the animations' own travel speed so feet do not slide.

Decisions are made every 3rd tick, and each sets the position 3 ticks ahead. **The true position is defined as the straight line between those keyframes.** Server history and client drawing use the same line, so they agree exactly. The price is 0.1 s of reaction delay.

States: idle, wander, chase the nearest visible living player, attack, dead. Sight is distance, angle and one level ray. An attack starts with a windup the player can see; at the impact tick the server checks reach, arc, level and that the target is alive, so stepping back dodges it. There is no path-finding: a zombie slides along walls and can get stuck behind them. NavMesh is Phase 6.

**Zombies and players do not block each other.** Clients predict their own movement and draw zombies in the past, so a solid zombie would cause corrections (the problem ADR 004 solved for players). The zombie keeps its distance on its own side; zombies also keep apart from each other.

### Z6. Replication

| Message | Channel | When | Content |
|---|---|---|---|
| Enter | reliable | a zombie enters the client's set (spawn, or the player walks into range) | id, definition, outfit (28 bits), loss mask, dead, current keyframes. 14-32 B, typically about 24 |
| Leave | reliable | it leaves the set | id |
| Move | reliable | each zombie every 3rd tick, a third of the crowd per tick | only zombies whose keyframe changed: id 2 B, state 1 B, yaw 1 B, step from the last keyframe 3 B = 7 B |
| Event | reliable | severed part, attack start, hit burst, death | id, kind, part, direction, variant. 5 B (its tick is the message's) |
| Confirm | reliable | to the shooter: its shot hurt a zombie | id, region, killed, damage. 5 B |

- **Snapshot or event.** Enter uses `ModularZombie.Restore`: right limbs at once, no debris, no burst, no sound. An Event uses `Sever`/`Die` with effects and plays when the client's view time reaches its tick. The channel is ordered and a dead index is announced as a Leave before it is reused, so no revision number is needed.
- **Absent means unchanged**, so a standing horde costs almost nothing. This needs the reliable channel. On WebSocket everything is reliable already.
- **Rate by distance**, the same for every client: a zombie with no player within 40 m gets a keyframe every 6 ticks. The rate must be the same for everyone, because server history has one path per zombie.
- **View clock.** Today only player messages feed `RemoteViewClock`, so a player alone on the server would have a standing clock and frozen zombies. Crowd messages must feed it too, and `NetRoundTrip.CurrentViewTime` must count a drawn zombie as something drawn. A 10 Hz feed could be uneven, so a client that has zombies gets one message every tick, and the crowd is split in three groups that take turns. That also spreads the server's work evenly.

**Bandwidth.** Calculated: 30 messages per second cost about 3-5 kbit/s before anything moves, and each moving zombie adds 0.56 kbit/s (7 B, 10 times per second). Measured in round 1 through the real codec, with 150 zombies chasing one player: **25.3 kbit/s** with 37 of the 40 in view moving, counting FishNet's broadcast header but not WebSocket or TCP headers. For comparison, 30 load dummies take about 59 kbit/s.

This comes **on top of** about 65 kbit/s for 20 players in one place. The 64 kbit/s budget cannot hold both, so this ADR proposes a separate crowd budget of 32 kbit/s and a cap of 40 zombies per client, nearest first with hysteresis (Z-Q4).

### Z7. Presentation

- `ZombieView` per drawn zombie, pooled, resolved by asset ID `zombie.infected`. The local override maps it to a licensed prefab on this PC; the committed fallback is a grey-box body of 14 capsules generated from the hit layout. It hides missing parts and lies down when crawling, so a clean clone shows exactly what can be hit.
- A dedicated server creates no views.
- `ModularZombie` needs these changes before a crowd can use it: pooled debris with a cap instead of baking new meshes per cut without limit; debris that lands on the level, not on a flat plane at root height; lifetimes from the definition; no per-frame retry when an Animator state is missing; Animator culling on (the prefabs are saved as `AlwaysAnimate`).
- By distance: full animation and shadows near; no shadows beyond about 20 m; animation at a reduced rate beyond about 25 m, and for all but the 10 nearest (round 3).

### Z8. Blood

`BloodFx`, client only, pooled, driven by the events in Z6 and never by damage guesses:

| | Cap | Rule |
|---|---|---|
| Bursts (graze, hit, sever, dribble, splash) | 16 alive | oldest reused; none beyond 40 m or off screen |
| Stains on the level | 64 alive | oldest reused; fade after the definition's lifetime; placed by one level ray, skipped at edges |
| Debris parts | 12 alive | oldest reused |

The shooter sees a small puff immediately when its own aim query hits a zombie, and the matching server burst is then skipped. A limb only ever comes off on the server's word. Stains use flat alpha-tested quads rather than URP decal projectors.

### Z9. Damage to players, kill feed

A zombie attack enters `DamageService` as an ordinary hit with a baked "zombie attack" weapon, so health, the damage direction indicator, death and respawn work unchanged. Its attacker has no client and no player object; the hit confirm and the respawn choice already cope with that, two other places do not:

- `KillFeed.ToWire` turns a missing client into client 0, so a zombie kill would be credited to a real player. Zombies get their own id (-2, on the wire 65534), shown as "Zombie".
- The hit confirm sent to a shooter carries a 16-bit victim id, which a zombie's entity id exceeds. Zombie hits are confirmed by the crowd adapter's own message and raise the same `ClientCombatEvents` hit marker.

### Z10. Code layout

| Assembly | Content |
|---|---|
| `Game.Zombies` (exists) | `ZombieAnatomy`, `ZombieDefinition`/`ZombieSettings`, wire codec, client views, `BloodFx` |
| `Game.Zombies.Server` (new, `UNITY_SERVER \|\| UNITY_EDITOR`) | `ZombieServer` (facade), `ZombieBrain`, `ZombieMotor`, `ZombieDamage`, `ZombieInterest` |
| `Game.Net.FishNet.Zombies` (new) | interest sets, messages, start and stop with the session |

Zombies start themselves at runtime, like the HUD does, so no scene or prefab has to be regenerated while another branch edits them. Launch options (`-zombies N`, test commands) get their own parser file. Shared files that need small additive changes: `Hitboxes.cs`, `HitboxHistory.cs`, `CombatServices.cs`, `HitValidationService.cs` (pass the part on), `WeaponFireSender.cs`, `NetRoundTrip.cs`, `FishNetSession.cs`, `NetServices.cs`, `FishNetServerStats.cs`.

## Starting values

**Judgement:** a first set to tune in the playtest. Weapon damage is ADR 005's.

| Part | Health | Carbine (19) | Light pistol (25) | Fire axe (45) | Shotgun (9 x 12) |
|---|---|---|---|---|---|
| Body | 100 | 6 hits | 4 hits | 3 hits | 9 pellets |
| Head (x2; axe x1.5; shotgun x1.25) | 50 | 2 | 1 | 1 | 4 pellets |
| Upper arm | 40 | 3 | 2 | 1 | 4 pellets |
| Forearm | 30 | 2 | 2 | 1 | 3 pellets |
| Hand | 15 | 1 | 1 | 1 | 2 pellets |
| Thigh | 60 | 4 | 3 | 2 | 5 pellets |
| Shin | 45 | 3 | 2 | 1 | 4 pellets |
| Foot | 30 | 2 | 2 | 1 | 3 pellets |

35% of limb damage also hurts the body: taking a leg off with the carbine (4 hits) costs the body about 27 of 100. Speeds: walk 1.1, run 2.4, crawl 0.44 (two hands), 0.39 (one hand), drag 0.25 m/s. Players walk at 2.0 and run at 4.5 m/s, so one zombie is easy to escape and a group is not. Attack: 15 damage, 0.5 s windup, 1.2 m reach, 1.5 s cooldown. Corpse 20 s, debris 10 s, stains 30 s.

## Budgets

| What | Budget | How it is checked |
|---|---|---|
| Server tick | p99 at most 1.5 ms more with 150 zombies and 8 firing bots | server stats, local WSL run |
| One rewind | p99 at most 150 us with 150 zombies and 20 players | EditMode timing and server stats |
| Crowd traffic | 32 kbit/s per client, 40 zombies per client | server stats, own counters |
| Allocation | none per tick on the server or per hit on the client after warm-up | EditMode and PlayMode tests |
| Browser frame time | at most 4 ms more with 30 zombies in view, 10 of them cut | WebGL build, before and after on the same machine |
| WebGL download | at most 15 MB more, compressed | build report. The animation file is 48 MB as source and must be measured early |

Facts behind the client numbers: the clean prefabs have 4.7k-6.1k triangles, the weathered ones 7.9k-9.8k. An intact single-outfit zombie draws as one skinned mesh; a mixed or cut one as up to 14. There are no LOD meshes. If the frame budget fails, the order is: fewer animated zombies, merging the remaining parts after a cut, then LOD meshes.

## Owner decisions

**Blocking. Decided by the owner on 2026-12-15: all four as recommended.**

| # | Question | Decision |
|---|---|---|
| **Z-Q1** | Do zombies hurt players in this step, or only take damage? | **They hurt players**, with one simple attack. Without it limb loss has no purpose: taking the arms or legs off should make a zombie less dangerous. |
| **Z-Q2** | How tough are limbs and zombies? | **The starting values above**: a destroyed head always kills, limbs come off in 1-4 rifle hits, legs off means crawling and not dying. |
| **Z-Q3** | How exact must limb hits be? | **Fixed shapes per stance first** (option A in Z4). Animation-exact shapes later if the playtest feels unfair. |
| **Z-Q4** | May zombies use network traffic beyond the 64 kbit/s budget? | **Yes: a separate 32 kbit/s**, at most 40 zombies sent to each player. Total about 97 kbit/s in the worst case. |

**Not blocking** (the default is used until the owner says otherwise):

| # | Question | Default |
|---|---|---|
| **Z-Q5** | Clean or weathered zombie look? | Clean until the browser frame rate is measured. It is one ID in the local registry. |
| **Z-Q6** | Do zombies block players? | No. They keep their own distance. |
| **Z-Q7** | Kill feed | "Zombie killed X" is shown. Killing a zombie is not. |
| **Z-Q8** | How long do corpses, debris and stains stay? | 20, 10 and 30 s, with the caps in Z8. |
| **Z-Q9** | Commit the infected audio (100 WAV files, about 7.1 MB)? | Not yet. The notes say it is built from two CC0 packs and local synthesis, but a public repo keeps it forever, so first confirm the licence pages and convert to a smaller format. |

## Consequences

- **Good:** one hit pipeline for players and zombies; limb loss that cannot be faked; cheap standing hordes; the same shapes in aiming, validation and placeholders; room for Phase 6.
- **Costs:** shared combat structs grow by a few bytes; a new message set that FishNet does not manage for us; a 0.1 s AI delay; limb hits that do not follow swinging hands.
- **Risks:** browser frame time with cut zombies (up to 14 skinned meshes each); the animation download size; an uneven view clock for a lone player; `HitboxHistory.Record` searches linearly, so 170 recorded bodies per tick need an append path.
- **Revisit when:** crowds need more than 40 zombies per player, or zombies must push or block players.

## Validation plan

Rounds, each ending with green tests and a local commit:

1. **Server core, no network.** Definition and inspector, `ZombieServer`, motor, AI, limb damage, hit shapes and history. EditMode tests: every limb reachable and skipped once missing; all 8,192 loss masks give a legal speed and stance; damage rules 1-7 in Z3; a shot at a moving and crawling zombie rewound to the drawn pose; the router never sends a zombie to the player service; player hit tests unchanged.
2. **Network and placeholder.** Codec round trips including corrupt data; enter, leave and late join; events applied at their tick; no shot at a zombie outside the client's set; launch options; grey-box zombies. Then Linux server build and local WSL run with bots that shoot limbs off, with traffic and tick cost measured.
3. **Real look.** `ModularZombie` on the crowd, pooled blood and debris, distance rules. PlayMode tests for pooling and caps; WebGL build with size and frame time before and after.
4. **Owner playtest**, tuning, review fixes.

Pass: the gates hold, every budget is met or its miss is reported here with a number, and the owner is content with how limb shots feel. The owner's playtest notes go here.

## Results

### Round 1: server core (2026-12-15)

Built: definition, inspector and generator; the server crowd (motor, AI, limb damage, attacks, who sees what); the message codec; the client's crowd model; and the small additions to the shared hit code. Nothing of it is connected to the network library yet.

Details decided while building:

- The hit capsules were measured from the animations (average joint places per stance), not guessed.
- A head hit does not also take its share from the body; a destroyed head kills anyway.
- Limb damage uses the weapon's torso multiplier. The weapon's leg multiplier is meant for players and would make zombie legs tougher than intended.
- A zombie without hands bites for less (6 instead of 15 damage).
- Attack events carry a variant number, so every player sees the same attack animation.
- `Game.Zombies.Server` references `Game.Net.Server`; both exist only in server builds and the editor.

Measured in the editor (Mono, this PC), 150 zombies chasing: one server step including one client's message takes 0.29 ms (p99 0.39 ms); one rewind and ray over all of them 23 us (p99 36 us); no allocation per tick.

Tests (with the local prefabs present): EditMode 591 passed, 2 skipped; PlayMode 1 passed, 1 skipped; no failures. The skips need the sound bank (Z-Q9). New assembly `Game.Tests.Zombies`. The central test compares, for 12 zombies over 30 seconds of walking, running, crawling and losing limbs, the pose the client draws with the pose the server rewinds to: bit for bit equal.

### Round 2: network, grey-box zombies, local bot runs (2026-12-15)

Built: the FishNet adapter, the launch options `-zombies N`, `-zombieArea M` and `-zombieRespawn S`, the editor menu Tools > Zombies, grey-box bodies, the crowd in aim, claims, bots, kill feed and server stats.

Setup: release Linux server build in WSL 2 on this PC, 8 headless bots of the same build with mixed weapons, 100 s per run (70 s for the baseline), no load dummies. 120 ms is a fixed delay of 60 ms each way, without jitter or loss. Medians of the 5 s intervals with all bots connected.

| | No zombies | 150 zombies, 0 ms | 150 zombies, 120 ms | Budget |
|---|---|---|---|---|
| Server tick p50 / p99 | 0.97 / 1.25 ms | 1.46 / 1.89 ms | 1.46 / 1.95 ms | p99 +1.5 ms: **+0.64 / +0.70** |
| Traffic to each client, mean | 28.9 kbit/s | 52.5 kbit/s | 53.2 kbit/s | +32 kbit/s: **+23.6 / +24.3** |
| One rewind, mean | 11 us | 57 us | 57 us | p99 150 us (only mean and maximum are logged) |
| Limbs cut off / zombies killed | | 162 / 75 | 171 / 73 | |
| Zombie attacks started / landed | | 321 / 104 | 465 / 115 | |

**Hit agreement**, in two more runs with the random bullet spread off (`-zeroSpread`; with it on, a client cannot know where a bullet goes): the server confirmed **579 of 579** client hits at 0 ms and **539 of 540** at 120 ms. It never found another target than the client had claimed. Players and zombies are counted together. The counter compares the target, not the limb; that the limbs agree rests on the pose test from round 1.

No errors or unreadable messages, apart from one closed-socket message while a server was shutting down.

### Round 3: real look, blood, debris (2026-12-15)

Built: `ModularZombieView` (the local prefab on the crowd), `BloodFx`, the menu Tools > Setup > Map Local Zombie Look, and the `ModularZombie` changes from Z7.

Different from the plan:

- Debris is capped at 12 but not pooled: each piece is a newly baked mesh, freed when it goes. Cuts are rare enough.
- Stains do not use GPU instancing. Their material works with URP's SRP batcher, which takes precedence over it.
- Slowing the animation down was needed, and more of it than planned; see the frame times below.
- Losing any limb breaks off the attack that was winding up.

**Download size** (Brotli): 15.5 MB with grey-box zombies, 25.7 MB with the licensed zombie: **+10.2 MB**. The committed blood textures are in both builds. They can add at most 3.7 MB, all asset data of the grey-box build together, so the total stays under the budget of 15 MB.

**Frame time.** Release WebGL build in headless Chrome, 1920 x 1080, no frame limit, desktop PC with an RTX 3090, 60 s per run, server in WSL. Milliseconds per frame:

| Scene | Median | 95% | 99% |
|---|---|---|---|
| No zombies | 0.8 | 1.4 | 1.8 |
| 40 idle zombies 30 m away, first version | 9.1 | 11.0 | 11.4 |
| The same, final | 1.1 | 1.6 | 2.1 |
| 150 zombies on the server (40 sent), many attacking the player, first version | 19.1 | 34.3 | 35.3 |
| The same, final (two runs) | 3.9 / 4.2 | 5.4 / 5.4 | 6.5 / 6.2 |

The final version adds **3.1 to 3.4 ms at the median and 4.0 ms at the 95th percentile**; the budget is 4 ms. At the 99th percentile it adds 4.4 to 4.7 ms. Limits of this measurement: the number of cut zombies in view was not counted (the budget says 10 of 30), and the PC is fast. The cost is processor time, so a slower laptop pays more; nobody has measured one.

The first version was far over budget because WebGL skins every body on the processor, about 0.2 ms per body and frame. What changed:

- Only the 10 living zombies nearest to the camera animate at the full frame rate (`ZombieViews.FullMotionCount`). Others within 25 m get 15 poses a second, farther ones 10. Between poses they are drawn as plain baked meshes; their position still moves every frame.
- A corpse is baked once when it lies still, and its Animator stops.
- Baked bodies out of view get no new poses.

**Seen in the browser** (screenshots of the final build): zombies walk, attack and kill the player; the death screen and the kill feed name the zombie; the browser client's own shots cut off limbs, with closed stumps, the limb on the ground and blood stains. The only console errors are three URP shaders that WebGL does not support; the grey-box build logs a shader error as well.

**Server again, final code**, same setup as round 2: tick p99 1.85 ms at 0 ms and 1.79 ms at 120 ms (+0.60 / +0.54), 55.0 and 53.2 kbit/s per client. With the random spread off, the server confirmed **636 of 636** client hits at 0 ms and **725 of 726** at 120 ms, and never another target. The server build is 85.6 MB and contains no paid assets.

**Review.** Two independent read-only reviews, one of the client and one of the server, before the frame time work; that work was tested but not reviewed separately. They found no exploit and no crash. Fixed: long attack animations swallowed the next attack; zombies did not respawn after a host restart; a zombie already dead at the shooter's view time absorbed a waiting shot; corpses took places in the 40-zombie cap; zombies came and went along a grid line; blood and debris stayed after a reconnect.

Known limits, not fixed:

- On the desktop transport (UDP), a lost crowd message lets the shared view clock run past the crowd for a moment: zombies stand still and hits can miss. The browser transport does not lose messages. Possible fix: hold the view at the newest crowd tick.
- A zombie that leaves a player's set vanishes about 3 ticks (0.1 s) early, at 40 m or more.
- The server remembers only a zombie's latest stay in a player's set, so a shot at one that left and came back within the view delay can be refused.
- After an unreadable crowd message the client does not recover until it reconnects. This takes mismatched builds.

Tests: EditMode 608 passed, 2 skipped; PlayMode 4 passed, 1 skipped; no failures. The skips need the sound bank. With the paid assets and the local registry moved away, like a clean clone: EditMode 607 passed, 3 skipped; PlayMode 1 passed, 4 skipped; no failures. The PlayMode tests of the licensed body also skip while the active build target is the dedicated server.

### Round 4: owner playtest

Not done yet. The owner's notes go here.

## Audit of the existing zombie work (2026-12-15)

The source was uncommitted in the main checkout.

**Kept as it was** (copied to the same paths): the seven runtime scripts in `Scripts/Zombies` and their editor, the blood art (9 decals, 5 bursts, 12 materials, 12 textures, about 6.2 MB), the anatomy and play tests.

- Authority: none of it decides gameplay. `ZombieAnatomy` is pure and usable on the server. `ZombieHitRegion` offers optional trigger boxes on a client; it is kept because the local prefabs refer to it, and must never be used for hits.
- References: no file refers to a paid or local-only GUID.
- The blood textures are original: they are modelled and baked by a script in the local production folder, and none is identical to any of the 1,439 paid textures on this PC.

**Changed:**

- `ZombieAudioPlayTests` named a path inside `Assets/ThirdParty` (rule break). It now finds the prefab by name and skips when the prefab or sound bank is missing.
- `ZombieSoundBankTests` failed without the sound bank. It now skips.
- `Game.Tests.EditMode.asmdef` references `Game.Zombies`.

**Left out:** the audio files (Z-Q9); everything derived from paid packs; the HUD art, player animation and prop changes, production folder and documentation pointers, which are not part of this task.

**To fix in round 3:** the `ModularZombie` points in Z7, and lifetimes stored in prefabs instead of a definition (rule 5).

### Test results

Unity 6000.3.13f1 in batch mode on this branch, 2026-12-15. No failures.

| Run | EditMode | PlayMode |
|---|---|---|
| Clean clone (no paid assets) | 560 passed, 3 skipped | 2 skipped (no prefab) |
| With the local zombie prefabs in the ignored folder | 561 passed, 2 skipped | 1 passed, 1 skipped |

The remaining skips need the sound bank (Z-Q9), so the two sound bank tests and the audio play test have not run on this branch. `AssetRulesTests` passes against the zombie prefabs' GUIDs; a separate check of the copied files against 9,520 paid GUIDs, Synty included, also found nothing. No player build has been made and nothing has run over a network.

## Doc updates at merge

`client/CLAUDE.md`, the roadmap and ADR 005 are being edited on another branch, so their text waits here.

**`client/CLAUDE.md`**, in "Assets by ID", extend the list of IDs: "`zombie.infected` (a prefab with `ModularZombie`, local override only; the committed fallback is the grey-box capsule zombie)".

**`client/CLAUDE.md`**, new section "Zombies (ADR 006)", after "Weapons":

> `Game.Zombies`: `ZombieAnatomy` (pure: parts, `LimbLoss` mask, what a loss removes, crawl and travel rules; the numeric values are wire and prefab data, append only), `ModularZombie` (presentation only: `Restore` for spawn, late join and pooling, without effects; `Sever`/`Die`/`TryAttack` for live, server-confirmed events), `ZombieAudio`/`ZombieSoundBank`, `ZombiePerformance`. `ZombieHitRegion` is a client-only query helper and never decides a hit. Blood art: `Assets/Game/Art/Infected/Blood` (original, committed). Zombie prefabs, meshes and animations derive from paid packs and exist only in `Assets/ThirdParty/GrandZ/` on the owner's PC. Tests that need them skip on a clean clone.
>
> **Server** (`Game.Zombies.Server`, only in server builds and the editor, created by type name through `ZombieServerFactory`): `ZombieServer` owns the crowd: movement and AI (`ZombieBrain`), limb damage (`ZombieDamage`), who is sent what (`ZombieInterest`). Not NetworkObjects. Entity ids start at 65536 (`CrowdIds`), so they never meet a player's. Each tick the session runs hit validation, the crowd, the player damage flush, then the player states. Zombies are recorded in the same `HitboxHistory` as players with capsules per stance (`HitBodies`), minus the missing parts. A zombie attack goes through the normal `DamageService`; its killer id is -2 (`KillFeed.ZombieClientId`).
>
> **Network** (`Game.Net.FishNet.Zombies`): `FishNetZombies` installs itself next to `FishNetSession` at start, so no scene or prefab mentions it. One reliable `ZombieBroadcast` per tick per client that has zombies, with our own codec (`ZombieCodec`): enter, leave, move (7 B), event, confirm. "Not mentioned" means "unchanged". `ZombieCrowd` is the client's copy and draws at the same view time as remote players; its poses must stay bit-identical to the server's rewind (`ZombieCrowdTests`).
>
> **Look**: `ZombieViews` gives each drawn zombie a pooled body: the registry prefab of the definition's asset id when it has a `ModularZombie`, else one box per hit capsule. `Tools > Setup > Map Local Zombie Look` maps `zombie.infected` in the local override (batch: `ZombieLocalLook.CreateFromCommandLine`). `BloodFx` draws from `fx.blood.*` and `decal.blood.*` in the committed registry: at most 16 bursts and 64 stains; at most 12 pieces of debris. WebGL skins on the CPU, so only the `ZombieViews.FullMotionCount` (10) nearest living zombies are skinned every frame; the rest and settled corpses are baked meshes (`ModularZombie.SetFrozen`/`Rebake`). The shooter sees a small puff at once; a limb only comes off on the server's word.
>
> **Data**: `Content/Zombies/zombie.infected.asset` (shared: compare the `[Zombies] ... definitions <hash>` lines of server and client) and `ZombieCatalog` in `Content/Zombies/Resources`. Created when missing by `Tools > Setup > Create Zombie Content` (batch: `ZombieContentGenerator.CreateFromCommandLine`).
>
> **Try it**: server options `-zombies N` (env `GAMESERVER_ZOMBIES`), `-zombieArea M` (default 40), `-zombieRespawn S` (default 2, 0 = never); in the editor Tools > Zombies, then Host. Server stats line: `zombies` (`alive`, `severed`, `deaths`, `attacksLanded`, `tickMsMean`, ...). Bots shoot the nearest zombie and change the part they aim at every 2 s. Run the PlayMode tests with `-buildTarget Win64 -standaloneBuildSubtarget Player`: after a server build the editor counts as a dedicated server, which draws no zombies.

**`docs/roadmap.md`**, Phase 6: add "(first server zombie, limb loss and crowd replication: ADR 006, brought forward)" to the state-machine and compressed-state items. Tick them only when Phase 6's own scope is met.

**Merge order and the main checkout.** This branch stacks on `feat/weapons-combat`, which stacks on `feat/player-third-person`. The main checkout still holds untracked copies of these files at the same paths, and git refuses to overwrite untracked files: before this branch is checked out or merged there, move those copies aside with the owner's approval. Three test files differ from the copies (see "Changed").

## Sources

- Our code at `5abfe7b`, and ADR [001](001-netcode-library.md), [003](003-third-person-character.md), [004](004-player-collision.md), [005](005-weapons-and-combat.md), read 2026-12-15.
- Local zombie production notes, joint traces and prefabs on the owner's PC (not in git, derived from paid packs), read 2026-12-15. The table in Z4 was calculated from the joint traces: 14 idle, 8 walk, 4 run, 28 standing attack and 5 crawl clips.
