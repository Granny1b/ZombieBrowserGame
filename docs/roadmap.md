# Roadmap — Browser Zombie Loot & Shoot (working title)

An Infestation-style, persistent, third-person zombie survival PvP game. Plays in the browser (WebGL), with an optional downloadable desktop client. Authoritative dedicated servers run on a self-hosted VM, and all persistence lives in PostgreSQL.

---

## 1. Vision & pillars

| Pillar | What it means |
|---|---|
| **Loot → risk → reward** | You keep your stash (global inventory) between sessions. Whatever you carry into the world, you can lose. |
| **Readable 3rd-person combat** | Over-the-shoulder aim. Semi-auto and full-auto fire. Distinct pistol / shotgun / assault rifle / sniper roles. |
| **Zombies as pressure, players as threat** | Zombies punish noise and carelessness. Other players are the real danger. |
| **Server is the truth** | The server decides every hit, loot roll and inventory change. The client only predicts and renders. |
| **Data-driven + great tools** | Weapons, items, loot tables and zombie types are data, edited in dev tools, never hard-coded. |
| **Art-agnostic core** | Grey-box first. Synty assets plug in through an ID → prefab mapping that is never committed to git. |

**Initial target:** 20 players per server instance, one persistent open map.

---

## 2. Locked decisions

| Area | Decision |
|---|---|
| Engine | **Unity 6** (LTS). C# everywhere. |
| AI-assisted dev | **Claude Code** on the repo + **Unity MCP** for in-editor work |
| Client targets | **WebGL** (browser) + **Windows desktop** build from the same project |
| Game server | **Headless Unity Linux build** (dedicated server), authoritative |
| Transport | **WebSockets (wss://)**. Browsers can't do raw UDP. Desktop may later use UDP via a multi-transport. |
| Backend API | **ASP.NET Core** (.NET 10 LTS) REST API, minimal APIs under `/api` ([ADR 002](decisions/002-backend-stack.md)) |
| Database | **PostgreSQL**, accessed only through the backend API (never by clients, never directly by game servers) |
| Persistence model | **Persistent, Infestation-style.** The account keeps a global stash. Characters carry a backpack/loadout that drops on death. |
| Hosting | Self-hosted **Linux VM** + Docker Compose. **Caddy** reverse proxy (plain HTTP on port 8000 in dev; TLS via Let's Encrypt in Phase 9). |
| Source control | **GitHub**. Synty and other paid assets are excluded via `.gitignore`. |

### Decisions to settle in Phase 0 (spikes)
- **Netcode library.** Evaluate **FishNet** (client-side prediction, lag compensation, Bayou WebSocket transport) against **Netcode for GameObjects + Unity Transport (WebSocket)**. Pick based on: WebGL support, prediction quality, lag compensation, documentation, and how well Claude can work with it.
- **Auth.** Own accounts (email + password, hashed with Argon2/bcrypt) issuing JWTs, or an external provider later.
- **Inventory style.** Slot + weight (Infestation-like) or a Tarkov-style grid. Decided: **slot + weight** ([ADR 007](decisions/007-inventory-and-loot.md)), which is simpler and more Infestation.

---

## 3. Architecture

```
          ┌───────────────────────┐        ┌───────────────────────┐
          │  Browser client        │        │  Desktop client        │
          │  (Unity WebGL)         │        │  (Unity Win64)         │
          └──────────┬────────────┘        └──────────┬────────────┘
                     │ HTTPS (login, stash, server list)      │
                     │ WSS (gameplay)                          │
                     ▼                                         ▼
     ┌──────────────────────────────── VM (Docker Compose) ───────────────────────────┐
     │                                                                                 │
     │   Caddy          ── TLS, routes /api → API, /play/<id> → game server            │
     │                                                                                 │
     │   ┌───────────────────┐   internal REST + service token  ┌──────────────────┐   │
     │   │ Game server(s)     │ ───────────────────────────────▶ │ Backend API       │   │
     │   │ headless Unity     │   (load character, commit loot,  │ ASP.NET Core      │   │
     │   │ 30 Hz tick         │    report kills, checkpoints)    │                  │   │
     │   └───────────────────┘                                  └────────┬─────────┘   │
     │                                                                   │             │
     │                                                          ┌────────▼─────────┐   │
     │                                                          │ PostgreSQL        │   │
     │                                                          └──────────────────┘   │
     │   Static hosting: WebGL build (Brotli-compressed) + desktop client download      │
     └─────────────────────────────────────────────────────────────────────────────────┘
```

**Responsibilities**

- **Client:** input, camera, client-side prediction of own movement and firing FX, interpolation of others, UI. Holds no authority.
- **Game server:** simulation, movement validation, hit detection with lag compensation, zombie AI, loot spawning, in-match inventory state, anti-cheat sanity checks.
- **Backend API:** accounts, auth, characters, stash, item instances, content definitions (weapons/items/loot tables), server registry, audit log.
- **PostgreSQL:** the single source of persistent truth.

**Network targets (initial)**
- Server tick: 30 Hz. Snapshot send rate: 20 Hz (player states go at 30 Hz since Phase 1, see ADR 001 section 11). Client input send rate: 30 Hz.
- Interpolation delay of about 100 ms. Lag compensation rewind up to 250 ms.
- Bandwidth budget: under 64 kbit/s per client down at 20 players. Phase 1: player states cost about 259 B/s per visible player + 1.6 kB/s per client, an estimated 52 kbit/s with 19 others in view (not measured at that density). The 20-player load test measured 75 kbit/s median with about 6 players and 24 dummies in view. Phase 2 (ADR 003, round 3): up to 330 B/s per visible player (pitch and flags) plus about 570 B/s more for the owner's reconcile (21 -> 40 B per tick), an estimated 67-68 kbit/s with 19 others in view: **over budget**; round 4's vault block made the reconcile 69 B (another 870 B/s, about 74-75 kbit/s). Round 4 (S13, part 1): a lossless custom reconcile serializer (`MotorStateCodec`: flag byte, raw floats, vertical velocity only when not +0, vault block only while vaulting) sends 33 B on the ground, 37 B in the air, 62-66 B during a vault (66-70 B since the round 4 review added the vault's rise distance); measured locally (3 bots, 2 others in view) the server's downstream per client fell from 3.75 to 2.64 kB/s (-37 B per reconcile, -8.9 kbit/s). Estimate with 19 others in view: **about 66 kbit/s, still about 2 kbit/s over budget**. **Measured in S13 on the VM** (2026-12-14; 20 players plus 150 dummies; payload, as in Phase 1): **119.2 kbit/s per client in total**, with all 19 others and about 28 dummies in view. The player traffic alone (a fit that removes the dummies) is **about 65 kbit/s** (95% interval 60.6-70.7). That is **more likely over the 64 kbit/s budget than under, and not shown to be under it** (ADR 003, "Remote-state broadcast"). The dummies add about 54 kbit/s on top. Next lever, estimated and not implemented: reconciles at 15 Hz while the input is unchanged, about -4 kbit/s. Crowds (zombies) come on top and need their own budget (Phase 6).
- Interest management: only replicate entities within relevance range (players, zombies, loot).

---

## 4. Repository layout

```
/
├── client/                      # Unity 6 project (client + server share this project) — PC only
│   ├── CLAUDE.md                # rules for Claude Code in Unity (MCP, assets, netcode)
│   ├── Assets/
│   │   ├── Game/                # all our code, prefabs, scenes
│   │   │   ├── Scripts/{Core,Net,Player,Weapons,Inventory,Zombies,UI,DevTools}
│   │   │   ├── Content/         # ScriptableObject definitions (exported to/imported from API)
│   │   │   ├── Scenes/          # GreyBox.unity (Tools → Setup → Create Grey-Box Scene)
│   │   │   └── Placeholders/    # grey-box meshes/materials (committed)
│   │   ├── Synty/, ThirdParty/  # ⚠ NOT committed (.gitignore)
│   │   └── AssetRegistry/       # README only; Local/ = git-ignored override (ID → Synty prefab); committed registry in Game/Content/
│   └── ProjectSettings/
├── backend/                     # VM side
│   ├── CLAUDE.md                # rules for Claude Code on the API
│   ├── Backend.sln
│   ├── Api/                     # ASP.NET Core
│   ├── Api/Migrations/          # EF Core migrations (ADR 002)
│   └── Api.Tests/
├── shared/                      # used on both machines
│   └── Contracts/               # DTOs shared between API and Unity (netstandard2.1)
│       └── package.json         # makes it a local Unity package too
├── infra/                       # VM side
│   ├── CLAUDE.md                # rules for Claude Code on hosting/deploy
│   ├── README.md                # VM setup, dev stack, WebGL, deploy, backups
│   ├── docker-compose.yml       # postgres, api, proxy (game servers from Phase 1)
│   ├── proxy/                   # Caddyfile
│   ├── webgl/                   # WebGL build served at / on the VM (contents git-ignored)
│   └── scripts/                 # setup-vm, deploy-gameserver.ps1 + gameserver-release, deploy-web.ps1 + web-release, backup-db, restore-db
├── docs/
│   ├── roadmap.md
│   └── decisions/               # ADRs (one file per decision)
├── .github/workflows/           # CI: backend.yml (API build + tests, Docker Compose smoke test)
├── .config/dotnet-tools.json    # dotnet-ef (dotnet tool restore)
└── CLAUDE.md                    # shared rules for every Claude Code session (both machines)
```

---

## 5. Development workflow (PC + VM)

Two machines, one repo. Each machine owns its own folders.

| | **PC (Windows)** | **VM (Linux)** |
|---|---|---|
| Works on | `client/` (Unity: client **and** game-server code), `shared/` | `backend/`, `infra/`, `shared/` |
| Tools | Unity 6 + Unity MCP (CoplayDev) + Claude Code | Claude Code over SSH (or VS Code Remote-SSH), Docker, .NET SDK |
| Checkout | Full clone | Sparse: `git sparse-checkout set backend infra shared docs .github .config` |
| Runs | Unity editor, local server builds, optionally a local `docker compose` for offline work | PostgreSQL, API, proxy, game-server containers (dev environment) |

**Why the game server lives on the PC side:** it is a headless Linux build of the Unity project. It is *written and built* on the PC and *run* on the VM.

### Shared contracts
- `shared/Contracts` is a `netstandard2.1` class library with DTOs only (no logic, no Unity or ASP.NET dependencies).
- The API references it as a `ProjectReference`.
- Unity references it as a local package: `"com.game.contracts": "file:../../shared/Contracts"` in `client/Packages/manifest.json`.
- **Order for a change that touches both sides:** contract → API (VM) → Unity (PC), all on one branch / PR.

### Game-server build & deploy
1. Develop and test server logic in the editor (host mode, or a local dedicated-server build).
2. Build the **Linux Dedicated Server** target with an editor menu item (`Tools → Build → Linux Server`), which Claude can trigger via MCP.
3. Run `.\infra\scripts\deploy-gameserver.ps1 -VmHost <vm> -VmUser <user>` (PowerShell on the PC; try `-DryRun` first). It packs `client/Builds/LinuxServer` as a .tar.gz, copies it with scp to `infra/gameserver/builds/` on the VM, switches `builds/current` (the old build stays as `previous`; `-Rollback` and `-Status` are available) and, through SSH, recreates any running `gameserver*` compose services (there are none until Phase 1). See `infra/README.md` section 3.
4. Later: build in CI and push a Docker image to a registry. CI has no Synty files, which is fine for the server.

### Environments & config
- `client/Assets/Game/Config/` will hold a git-ignored `EnvironmentConfig` (API URL, game-server URL) with presets: `Local` (localhost) and `Dev` (the VM). Not created yet: only the `.gitignore` entry exists. It comes with the first client → API call.
- The VM's `infra/.env` (git-ignored) holds DB password, JWT secret and the game-server service token. A `.env.example` is committed.
- Secrets never go in Unity builds. Clients only ever get JWTs from the API.

### Daily loop
- **Backend task:** SSH to the VM → `git pull` → Claude Code in the repo → `cd infra && docker compose up -d --build` → `dotnet test backend/Backend.sln` from the repo root (Testcontainers, so Docker must be running) → `curl http://localhost:8000/api/health` → push.
- **Gameplay task:** PC → `git pull` → Unity (editor pointed at `Dev` or `Local` once `EnvironmentConfig` exists) → Claude Code with MCP → push.
- **Server gameplay change:** PC → build Linux server → deploy script → test with the browser build against the VM.
- Always `git pull` before starting on either machine. Keep branches short-lived.

---

## 6. Asset strategy (Synty stays local)

1. **Everything referenced by ID.** Gameplay code and data use string IDs such as `weapon.ak47`, `zombie.walker_01` or `prop.crate_small`, never direct prefab references to paid assets.
2. **AssetRegistry.** A ScriptableObject maps each ID to a placeholder prefab, which is committed. A **local override registry** (git-ignored) maps the same IDs to Synty prefabs.
3. **Fallback.** If the override is missing (fresh clone, CI), the placeholder loads. The game always runs.
4. **Builds with real art** are made on Sam's machine. CI builds are placeholder-only, which is still useful for tests and the server.
5. **Animation.** Synty characters use their own skeleton. Use Humanoid rigs + retargeting, and keep animation state names stable so placeholder and Synty characters share one Animator Controller.
6. **WebGL budget.** Initial download under 100 MB compressed. Use Addressables to stream map chunks, texture atlases, and Synty LODs.
7. **License.** Ship assets only inside built games, never as raw files. Check that each pack's licence covers your use (store vs. Unity Asset Store purchases differ).

---

## 7. Phases

Each phase ends with a **playable or testable milestone**. Dev tools are built **alongside** the system they serve, not at the end.

### Phase 0 — Foundations
- [x] GitHub repo, `.gitignore` (Unity + Synty + local registry + `.env`), root + per-folder `CLAUDE.md` files
- [x] PC: full clone, Unity MCP (CoplayDev) connected to Claude Code
- [ ] VM: sparse clone (`backend infra shared docs .github .config`), Docker, .NET SDK, Claude Code, SSH key access from the PC. Done on the one.com VM (Ubuntu 26.04.1; the script targets 24.04 and only warns) with `bash infra/scripts/setup-vm.sh --skip-docker`, because Docker CE was already installed there for RustDesk; only Claude Code on the VM is left
- [x] `shared/Contracts` referenced by both the API (ProjectReference) and Unity (local package)
- [x] `Tools → Build → Linux Server` editor menu + `deploy-gameserver` script (PC → VM). First real deploys on 2026-12-13 (Phase 1), with rollback kept
- [x] Unity 6 project, URP, WebGL + Linux Dedicated Server build targets configured (Unity 6000.3.13f1). WebGL has its own quality level "Web" since 2026-12-23 ([ADR 027](decisions/027-web-speed.md))
- [x] Claude Code via MCP can open scenes, create prefabs, and run play mode
- [ ] Netcode spike: FishNet vs NGO with WebSocket transport → write ADR, pick one. [ADR 001](decisions/001-netcode-library.md) (FishNet + Bayou): the spike ran on 2026-12-13 and M1-M10 pass (results in its section 11). Waiting for the owner to set it to Accepted
- [x] Docker Compose: PostgreSQL + empty ASP.NET API + health endpoint ([ADR 002](decisions/002-backend-stack.md))
- [x] CI (GitHub Actions): API build + tests; Unity build optional (license needed) or local build script. `.github/workflows/backend.yml` runs API build + migration check + tests and a Docker Compose smoke test (`/api/health` through the proxy); both jobs passed on PR #1 ([ADR 002](decisions/002-backend-stack.md)). Unity builds stay local: `Tools → Build → …` or batch mode (see `client/CLAUDE.md`)
- **Milestone:** a browser build loads a grey-box scene; the API responds; the DB migrates. **Met 2026-12-13** on the VM (WebGL served by the proxy, `/api/health` 200, `InitialCreate` applied). To open the build from the PC, run the SSH tunnel from `infra/README.md` section 2 **on the PC**, never in a VM shell (a `-L 8000:…` tunnel started on the VM takes port 8000 there and blocks the proxy); Brotli needs HTTPS or localhost until the Phase 9 TLS setup. The one.com panel firewall is the only firewall and opens port 8000 only to the owner's IP (ufw is inactive, and Docker-published ports bypass ufw anyway).

### Phase 1 — Netcode vertical slice
- [x] Headless server build runs in Docker on the VM, reachable via `wss://` (`wss://<PUBLIC_HOST>/play/1`, Let's Encrypt via Caddy, ports 80/443 open)
- [x] Capsule players: connect, spawn, move with client-side prediction + server reconciliation (FishNet, owner-only prediction; no corrections at 100 ms / 1% loss (3 bots, 75 s); at 120 ms some 0.15-0.23 m corrections without contact, and corrections whenever players touch; see ADR 001 section 11)
- [x] Remote player interpolation, disconnect/reconnect handling (3 ticks behind, never extrapolated; reconnect with backoff; lag compensation against the drawn pose: 100% of client hits confirmed at 120 ms netem)
- [x] Interest management (distance-based): players within 80 m, crowds by 40 m grid cells
- [x] Bot clients (headless) for **load test with 20 players**: measure CPU, bandwidth, tick stability. 19 bots + a browser + 150 dummies on the VM: 30 Hz steady, tick p99 under 3.6 ms, about 18% of one core; 75 kbit/s median per client (a median of 6 other players and about 24 dummies in view; player states alone estimated at 52 kbit/s with 19 others in view)
- [ ] Net debug overlay: ping, packet loss, snapshot rate, prediction error. Implemented (F3 in the editor and Development builds); not yet checked in a Development WebGL build
- **Milestone:** 20 (bot + real) players moving smoothly in the browser against the VM. **Met 2026-12-13** (19 bots + one browser client).

### Phase 2 — Third-person character
Design: [ADR 003](decisions/003-third-person-character.md) (input/state, posture, aim, fire origin, animation) and [ADR 004](decisions/004-player-collision.md) (player collision). Round 1 done: physics layers, server-side soft separation, character definitions with inspectors and a settings hash. Round 2: own third-person camera rig (`ThirdPersonCameraRig`: shoulder swap Q, aim zoom on right mouse, two-cast level collision, crosshair; ADR 003 D3) implemented, feel check in a WebGL playtest pending. Also in round 2: a first `AssetRegistry` (committed `character.player` = capsule; git-ignored local override = Synty `SM_Chr_Hunter_Male_01`, kept out of the server build) and a state-driven Animator (`CharacterVisual`, `PlayerAnimationDriver`, controller generated from Synty Base Locomotion clips: idle, 8-way walk/run, sprint, jump/fall/land); playtest pending, crouch, aim layer and pitch in round 3. Round 3, steps S4/S5 done: the input carries pitch, Aim (right mouse), Walk (Left Alt toggle) and the requested posture (C / Left Ctrl toggle; crouch itself is simulated in S8); the server repeats the last known input without Jump/Fire for a late tick, for at most 4 ticks in a row before it stops the player (D8, `InputRepeatTicks`; `-inputFallback stand` for the old behaviour, `hold` to skip the step, which a late input catches up exactly; the local 120 ms A/B ran without a single missing input on the server, so the discriminating run with jitter and with loss on the VM followed in S13, below); the remote-state broadcast adds pitch and flags (posture, aiming, airborne, sprinting): 11 B per player on level ground (max 13), so remote animation uses the exact airborne flag instead of round 2's height estimate. Step S7 done: walk 2.0 / run 4.5 / sprint 7.0 m/s gaits, aim x0.6 and back/strafe x0.75, 0.12 s acceleration with a reconciled `HorizontalVelocity` (D7), forward-only sprint with integer stamina (drain, flat jump cost, regen delay, restart threshold), a temporary F3 stamina bar, and bots that sprint to exhaustion; the 120 ms netem check of the exhaustion tick followed in S13 (passed). Steps S8/S9 and D6 done: crouch (stand-up only where the standing capsule fits, Level layer only; no posture change in the air; Sprint or Jump stands up; controller reshaped on reconcile; camera eye height and placeholder follow the posture, the camera pivot stops below a low ceiling; the crouch toggle follows the simulated posture), a grey-box crouch tunnel and crouch covers that bots use, per-posture hitboxes on client claims and server rewind (bit-identical across posture changes), a generated Crouch animator state on `Posture` and the procedural spine aim pitch (Spine/Chest/UpperChest in `OnAnimatorIK`); playtest of crouch animation and pitch pending. Round 4, step S10 done: camera-vs-eye aim resolution (the camera picks the aim point, the shot goes from the eye; corner peeks show a blocked crosshair and marker; a visual-only tracer from the hand) and server shot checks (`FireRequest.InputTick`: the request waits until that input ran, origin rebuilt from the shooter's recorded state of that input incl. posture, direction within asin(0.8 m / distance) + 3 degrees of the input's look, shots clamped at the first level hit = WORLD_BLOCKED, future/old/not-fired input ticks rejected, bounded buffer with a 20-tick timeout; the 3 m origin check is gone); bots fire through the same path; local 8-bot runs (0 and 120 ms): 100% of client hits confirmed, nothing rejected or blocked, shots buffered 1-6 ticks; the blocked-marker check needs a playtest. Step S12 done: a simple vault (Jump while running forward at a 0.5-1.2 m obstacle within 0.8 m: over thin ones up to 0.6 m deep, onto deeper ones; level probes only, pure and reconciled, 12 ticks along a sine arc by teleport (a rise / over / drop path since the review below), no push, no shots, costs like a jump; the broadcast's vaulting flag, Stand hitboxes while vaulting, a generated Vault animator state with a running-jump stand-in clip) and a grey-box vault lane (0.5/1.0/1.2 m walls, a deep box, a 1.5 m wall that is too high) that bots run; the reconcile grew to 69 B; in the local bot runs no correction came near a vault, but the 0.5 m wall gave a plain jump live (the controller's skin gap; fixed in the review below), and the 120 ms netem vault check followed in S13, below. Step S13, part 1 done: a custom, lossless reconcile serializer (`MotorStateCodec` behind `FishNetReconcileSerializers`; the state the owner is reset to is the server's bit for bit, checked at start-up and by tests): 69 -> 33 B per reconcile on the ground (37 airborne, 62-66 vaulting), measured -1.1 kB/s per client in a local 3-bot run with no corrections; the estimate at 20 players is about 66 kbit/s, still over the 64 kbit/s budget. Round 4 review fixes (EditMode-tested; re-measured in local 8-bot runs at 0 and 120 ms: still 100% of client hits confirmed, nothing rejected, and 4 vaults per lane run incl. the 0.5 m wall): the server rejects a view time that is not before both the request's arrival and the tick its fire input ran (no pairing an old press with a later view); the direction bound uses the distance of a near miss (hitbox capsules inflated by a 0.1 m `NearMissMargin`) and rejects only hits outside it (misses outside it are counted as `directionMissed`); a waiting shot keeps the targets it had on arrival; the client re-bases the camera ray on the predicted eye, so the pivot smoothing after a crouch cannot push honest shots out of the parallax bound (the inspectors warn when a shoulder offset exceeds it); the vault measures from the ground under the player (the 0.5 m wall now vaults from a real controller), finds the top of panels thinner than 5 cm, treats exactly max depth as thin, and follows a rise / over / drop path that never passes through the obstacle (new reconciled `VaultRise`, vault reconcile 66-70 B); a corrupt reconcile is consumed to its implied size and resets the owner to its own prediction of that tick instead of double-applying the replays. Step S13 measured on the VM (2026-12-14; ADR 003 Validation). The deployed round 4 build ran with 19-20 bots over the real `wss` path and 150 dummies:
- Bandwidth: 119.2 kbit/s per client in total with all 19 others in view. The player part is about 65 kbit/s, more likely over the 64 kbit/s budget than under.
- Fire: 99.9-100% of client hits confirmed.
- Server tick: 30 Hz at about 18% of one core. p50 is 2.1-2.2 ms, and p99 is above Phase 1's 3.6 ms in about 40% of intervals, with about 16 others in view per client instead of 6.
- 120 ms checks: sprint exhaustion and crouch under the ceiling pass; one unexplained 1.43 m vault correction with VM bots.
- D8 A/B with jitter and loss: inconclusive. `hold` is the candidate default, the owner decides after a longer rerun. Decided 2026-12-15: `hold` (ADR 005 W27).
- A new 120 ms finding: FishNet's 15-input server queue probably drops inputs (ticket).

Left for Phase 2: the owner playtest (feel, blocked marker, crouch animation and pitch), the bandwidth lever, and prone (S14, ticket).
- [x] Over-the-shoulder camera, shoulder swap, aim zoom, collision handling (ADR 003 D3; feel in the owner playtest)
- [x] Movement: walk / run / sprint / crouch / prone (optional), stamina, jump/vault (simple). Prone is optional and not done: ticketed as S14 (ADR 003 D4)
- [x] Placeholder Humanoid + Animator Controller (locomotion blend tree, aim offsets, upper-body layer). Owner playtest 2026-12-15: feels good. The humanoid is the local Synty character mapped by asset ID (D1); clean clones show the capsule. Aim offsets are the procedural spine pitch (D6) on layer 0's IK pass, not a separate upper-body layer
- [x] Camera vs. muzzle aim resolution (raycast from camera, fire from muzzle, handle corner peeking). The shot goes from the eye; the muzzle is visual only (D5). S13 at 20 players: 99.9-100% of client hits confirmed
- **Milestone:** a character feels good to move and aim in multiplayer. **Met 2026-12-15** (owner playtest in the browser against the VM: "it feels good"). Noted in the same playtest: the frame rate in the browser is low; WebGL performance is tracked in Phase 8 and investigated separately.

### Phase 3 — Weapons & combat (+ Weapon Creator)
Status: in progress, plan in [ADR 005](decisions/005-weapons-and-combat.md) (Proposed; owner decisions W15/W18/W19/W20 made). Round 1, first half done on `feat/weapons-combat` (not yet playtested): the debug-fire cleanups (W23: `NetRoundTrip`/`WeaponFireSender`/`BotAim`, `TracerPool`, per-verdict fire counters, `-fireLog`/`-fireClaim`, `MaxPendingShots` 24), the per-client input-queue histogram and drop counter (W22), the integer weapon models in `Game.Net/Combat` with EditMode tests, the weapon definitions, catalog, combat rules and starter content (7 weapons, 5 ammo, W20 fast-TTK table) with validating inspectors and the weapon hash in `[Defs]`, and the content contracts (`shared/Contracts` 0.2.0). Round 1, second half done (EditMode 450/450; not yet playtested): the held `Trigger` and the weapon input byte (R reload, B fire mode, 1-4 and the wheel for slots), the weapon step inside the player's tick on owner and server (frozen on fallback and vault ticks), the reconcile weapon block (36 B idle / 41 B firing on the ground), the owner's loadout ring and the server's WeaponInventory corrections, the per-field weapon prediction counter (F3, `[Bot]`), shots only when the server's own step fired (W2) with the slim 12 B fire request, and bots that spray, reload and switch. Round 1 local check done in WSL (8 bots, 7 of them firing, + 150 dummies, 90 s at 0 and 120 ms). Results: 0 weapon-field corrections; every fire request `Evaluated`; every auto shot on the exact 700 RPM grid; reconcile 36.1 B idle / 40.8 B firing; 0 dropped inputs; tick p50 1.18-1.20 ms. The runs had 0 slot switches, so slot-switch prediction is still untested live. The WebGL fps baseline is **partial**: only the deployed Phase 2 build was measured (60 fps locked up to 4K, about 940 / 880 / 510 fps uncapped at 1080p / 1440p / 4K); the W24 scenes with 1/5/10/19 visible players, the 60 s median/p95 capture, the profiler top 5 and the `FrameStatsOverlay` frame-time recorder (section 8 ticket) are still open and must be done before round 4. Review fixes applied (EditMode 464/464): a holster cancelled back to the same slot keeps the fire credit and spray (and `Validate` requires holster + equip to cover one shot interval), the starter kit hash is in `[Defs]`, the owner's holstered magazines and reserves are restored from the server's `WeaponInventory` messages in every reconcile and replay (`OwnerLoadoutHistory`), guns need recovery, the TTK floor applies to projectile weapons, ammo pellet overrides are validated, the publish contract carries the combat rules, `baseVersionId` and `publishedBy`, and the starter generator no longer changes an existing catalog. The WSL local check was repeated on the fixed code with the same gate results (0 weapon-field corrections, every request `Evaluated`, reconcile 36.1 / 40.7-41.0 B, no per-shot lines by default). Details in ADR 005. Round 2 task 1 (server combat) done in code, EditMode 483/483 (not yet run against a server or playtested): the direction check against the recoil-turned look, server-side hybrid spread with every pellet in one rewind, per-weapon range, lag-compensated projectiles (one chord per tick at a constant rewind age, gravity, level, max flight) and melee sweeps (one target per swing), the `RejectedDead` verdict and the `viewTimeSuspect` counter, and the server-only `DamageService` (centi-HP, region multipliers, falloff, per-tick batch with same-tick trades) with the health SyncVar, hit-confirm and damaged TargetRpcs and the kill feed broadcast (`FishNetPlayerCombat`). Round 2 task 2 done in code, EditMode 511/511, LinuxServer and WebGL builds succeed (not yet run against a server or playtested): death (input lock, no weapon step, no hitbox recording while dead, procedural fall, a temporary death screen) and respawn after 5 s at the spawn point farthest from the killer with the starter kit; other players' shot effects from the fired flag in the per-tick broadcast and the equipped-weapon SyncVar (muzzle flash, tracers, impacts, visual bullets; pooled placeholders); combat bots (bursts, reload, mode and slot switches, melee within 2 m, respawn) with the trigger held back before the tick instead of skipping requests, and `-botWeapon <id>` to put any starter weapon in a bot's kit. Round 2 task 3 done in code, EditMode 531/531, WebGL build succeeds (not yet playtested): the combat HUD on one code-built UGUI canvas (`GameHud`: health, weapon with magazine/reserve/fire mode and reload/switch state, a class reticle widened by the server's spread cone with the eye-blocked marker, server-confirmed hit marker with head and kill variants, a 5-line kill feed, damage direction indicators, the death screen with the respawn countdown, replacing the IMGUI death screen and crosshair dot), paid HUD art only through `ui.hud.*` asset IDs in the local registry override, and the W25 `beforeunload` guard in WebGL while connected. Round 2 review fixes done in code, EditMode 543/543 (not yet run live): the dev loadout request is honoured only by a server started with `-allowDevLoadout` (off by default; once per connection, before its first spawn, authenticated), melee no longer hits players behind the attacker or through thin walls and picks the region from the look, buffered projectiles and swings skip players that died before their view, the dead owner keeps getting reconciles, `sinkHits` counts every hit kind and the rewind mean excludes swings (projectile chords and melee sweeps timed), the `-strafe` target is passive again, the HUD ammo text no longer allocates per shot, and new tests for the owner/server recoil offset through a spray, every death event field, the kill feed wire mapping and two inputs per tick (details in ADR 005). Round 2 local runs done 2026-12-15 (WSL server and bots on the PC, 120 ms through the fixed-delay proxy; details in ADR 005): hit confirmation (zero spread, claims on, 8 bots) **99.68% at 0 ms and 99.48% at 120 ms** after one fix (the client's debug claim now stops at the weapon's range, as the server's hit does; before it 97.4-97.5%); every starter weapon killed with `-botWeapon` bots, 28-81 respawns per run at 4.95-4.98 s, all at the corner farthest from the killer; slot switches live (15 by one plain bot); weapon prediction off only around deaths, 0 inventory corrections; input queue p99 3-5, max 6, 0 drops, 0 too-old, 0 overflow (no jitter or loss locally); tick p50 1.05 / p99 1.42 ms with 150 dummies; server GC uncorrelated with shots (-1 +- 995 B per shot); downstream about 3.0 kbit/s per seen player + 12.3 kbit/s own, about 69 kbit/s at 19 seen (budget 64); a Development WebGL client in Chrome was killed and respawned 14 times without console errors; **local WebGL fps baseline** (release build, Chrome 157, 1920x1080, 60 s per scene, 1/5/10/19 bots, about 1/4/8/13 seen): locked 60 fps at 60 Hz in every scene, uncapped 811 / 498 / 336 / 237 fps (p95 1.7 / 2.8 / 4.2 / 5.9 ms). VM part done 2026-12-15: round 2 and then the W22 build (release `20261215-160238`, matching WebGL client) are deployed, and the queue gate was run with per-bot netem (ADR 005, "Results: W22 VM rerun"): no overflow; with 120 ms + jitter 95-96.5% of hits confirmed with the code defaults and 99.6-100% with `-inputFallback hold`; a catch-up depth of 3 causes 6-7x more owner corrections, depth 6 none extra; too-old misses its 0.5% limit at 120 ms + jitter (0.7-1.9%) and with 2% loss (6.5-10.9%) under every setting (TCP stalls the fire request). The owner chose `hold` with a catch-up depth of 6 as the default (W27). Checked on the VM with release `20261215-163655`: 99.7% confirmed without delay, 100% twice with 120 ms + jitter, 96.4-97.9% with 2% loss, corrections as before. Open: the too-old limit. Not done: the fps baseline against the VM, the kill loop by hand (editor + WebGL client) and the client profiler check. W22 input queue done in code 2026-12-15 after the VM runs failed the queue gate (120 ms + jitter 97.03% confirmed; with 2% loss too-old 7.68% and the queue at FishNet's cap): FishNet 4.7.5 is now embedded under `client/Packages/` with one patch (`ZGZ-PATCHES.txt`, patch (a): a server catch-up hook in `Replicate_NonAuthoritative`), and the server runs at most one extra queued input per tick while more than 3 wait, within a per-client step budget (since the first input at most elapsed ticks + 4 motor steps, repeated fallback ticks included; idle credit expires after 2 s and every 2 s window ending on an extra holds at most 60 + 4 steps; a speedhack bot is held to the tick rate); launch options `-inputCatchUp auto|on|off|N` (default `auto`: on only with `-inputFallback hold`, so off with the D8 default `repeat`), `-inputSlack`, `-inputWindowSeconds`; `caughtUp`/`throttled` in the server stats; review fixes applied the same day (the first token bucket banked idle credit without expiry and counted repeated fallback ticks as idle); EditMode 557/557, LinuxServer and WebGL builds succeed. Config alone could not fix it (FishNet has no tick-lead setting; only the queue cap, which trades depth for drops). Local WSL runs with a jitter/loss proxy: the queue median drops from 9 to 2 under loss, but too-old under loss is the fire request's own TCP stall (unchanged by any queue setting), and with the `repeat` fallback the catch-up costs confirmations (97.96% at 120 ms + jitter), hence the `auto` default; with `-inputFallback hold` 100% (details and the recommendation for the D8 default, W27, in ADR 005). Open: the VM rerun with this build, ideally with `-inputFallback hold`. Field Kit HUD art done 2026-12-15 (server and WebGL builds with and without the art succeed; checked live in a browser against a local server with bots): the owner's HUD art replaces the plain health and weapon panels through `ui.hud.field_kit` in the local registry override and adds stamina, weapon slots, compass and an injury flash; clean clones keep the plain HUD. Not yet played by hand or against the VM. Round 3 publish API done in code 2026-12-15 (`POST /api/admin/content/weapons`, version list and snapshots, static admin token, no admin access through the public site), tests 86/86, not deployed to the VM; the Weapon Creator that uses it is still open. Round 4 (weapons in the hands) done in code 2026-12-16, not yet playtested by the owner or on the VM: hold, aim, fire, recoil, reload, draw, put away, sprint, crouch and axe swing for the owner and everybody else, carried weapons on the body, 6% of the frame with 10 bots (limit 10%). Numbers, open defects and the score against the owner's quality bar (not reached) are in `Documentation/Animation/`; results in ADR 005. The first six checkboxes were ticked 2026-12-18: built, played by the owner and live on the VM since the master plan went online; the Weapon Creator's publishing and the firing range are still open.
- [x] `WeaponDefinition` data: class, fire modes (semi / auto / burst), RPM, damage, falloff curve, headshot multiplier, magazine, reload times, spread (hip/ADS/moving), recoil pattern, bullet velocity/drop (for snipers), noise radius, attachment slots
- [x] Fire-mode switching, reload, ammo types, empty-mag behaviour
- [x] Server-side hit validation with **lag compensation** (rewind hitboxes)
- [x] Hitscan for pistol / shotgun (pellets) / AR; simulated projectiles with drop for sniper
- [x] Damage model: health, hitboxes (head / torso / limbs), death, kill feed
- [x] Starter set: 2 pistols, 1 shotgun, 2 assault rifles, 1 sniper, 1 melee
- [x] **Weapon Creator (editor window):** create/clone a weapon, edit stats with live preview graphs (damage over range, recoil pattern plot, TTK vs. armor), assign model ID / sounds / FX, validate, then **publish to API** (versioned). The window exists ([ADR 012](decisions/012-content-editors.md), `Tools > Weapon Creator`; second round with a checklist, starting numbers, comparison and own ammunition, and the Model Manager to switch any model: [ADR 030](decisions/030-model-manager-and-weapon-creator-2.md); not yet used by the owner); open: TTK vs. armor. Publish and pull: `Tools > Publish Weapon Numbers` ([ADR 040](decisions/040-weapon-numbers-without-a-build.md)). From inside the game, by an admin: [ADR 045](decisions/045-weapon-changes-from-the-admin-panel.md), tested.
- [x] **Firing range scene:** targets at set distances, DPS/TTK readout, recoil trace overlay. In the Weapon Creator, beside "Try it" ([ADR 037](decisions/037-firing-range.md))
- **Milestone:** a 1v1 firefight in the browser, with a weapon tuned entirely through the Weapon Creator.

### Phase 4 — Inventory & loot (+ Item & Loot editors)
Status: design in [ADR 007](decisions/007-inventory-and-loot.md) (Proposed). Round 1 done: the engine-free rules and seeded loot rolls. Round 2 done (tested with bots only, not yet playtested by hand): requests, owner snapshot and changes, weapons and ammo from items, ground loot, crates and bodies, 15 s in the world after leaving, carried weapons on other players, first item and loot-table assets, test loot on the grey-box map, F/G as a first way to pick up and drop, looting bots. Round 3 done: the inventory screen (tested in the browser by script, not yet by hand). Vests reduce damage and wear out. Next: round 4 (editors).
- [x] Item model: `ItemDefinition` (static data) vs. `ItemInstance` (unique ID, durability, ammo count, stack size)
- [x] Backpack (slots + weight), equipment slots (primary, secondary, sidearm, melee, armor, helmet, backpack), quickbar (the four weapon slots; keys 5 to 8 use medicine, food and drink since ADR 023)
- [x] Ground loot, containers, loot spawn points with respawn timers
- [x] Loot tables (weighted, tiered by map zone; the zone tier is set per loot spot until Phase 6 has a map)
- [x] Pickup / drop / move / split / use, **all as server-validated requests** (what using an item does comes in Phase 7)
- [x] Death → lootable body with backpack + equipment
- [x] **Loot Table Editor** (`Tools > Loot Editor`, [ADR 012](decisions/012-content-editors.md): percentages, calculated chance per visit instead of simulated rolls, loot spots placed in the scene)
- [x] **Item Editor** (`Tools > Item Editor`, [ADR 030](decisions/030-model-manager-and-weapon-creator-2.md); weapons are covered by the Weapon Creator). Open: publishing to the API
- **Milestone:** players loot, fight, and loot each other's bodies.

### Phase 5 — Persistence (PostgreSQL)
Status: API side built and tested, [ADR 010](decisions/010-persistence.md) (Proposed): accounts, characters, stash, join tickets and the item journal. Game server and client use it since [ADR 011](decisions/011-saved-characters-in-the-game.md) (Proposed): login, character and stash screens, loading, saving, coming back.
- [x] Accounts + auth (JWT); game servers authenticate to the API with a service token
- [x] Characters (multiple per account), position, health, backpack, equipment (needs since [ADR 023](decisions/023-survival-layer.md))
- [x] **Global stash** per account (Infestation-style) — accessible only in safe zones / main menu. In the menu, and in the world at a chest in a safe zone ([ADR 020](decisions/020-safe-zone-stash-quest-giver.md)).
- [x] Join flow: client → API (pick server) → game server pulls the character from the API → play
- [x] Save strategy: on logout, on death, on stash transfer, plus a periodic checkpoint for position, health and needs; items are saved through one ordered journal per game server (ADR 007 I10)
- [x] **Anti-dupe:** every item instance has a UUID and a single owner (stash / character / world); all moves are transactional in the API; an audit log of item movements
- [x] Crash safety: server crash → characters restored to their last checkpoint; no item exists in two places
- [ ] Content definitions served from the API; clients/servers cache them by version
- **Milestone:** log out with loot, log back in tomorrow, and it's still there; die and it's gone.

### Phase 6 — Zombie AI (+ Spawn editor)
Status: first part brought forward, [ADR 006](decisions/006-zombies-limb-loss.md) (Proposed): a server-owned crowd of up to 150 zombies that wander, chase and attack, limb loss decided on the server, compressed crowd replication, blood and debris. Path-finding and hearing gunfire added ([ADR 009](decisions/009-aim-senses-and-feel.md)). No variants or spawn zones yet.
- [x] Server-side NavMesh, zombie agents with a simple state machine: idle → wander → investigate (noise) → chase → attack → lose target ([ADR 009](decisions/009-aim-senses-and-feel.md))
- [x] Perception: sight cone, hearing (gunshots, sprinting use the weapon noise radius), memory. Gunshots and memory done (ADR 009); sprinting heard since 2026-12-18: a zombie hears a sprinting player within its `SprintHeardCm` (12 m in the four zombie assets, through walls, like a shot) and goes to look
- [x] Variants via data: ordinary zombie and three soldiers with helmet and vest (`ZombieDefinition`, [ADR 015](decisions/015-limbs-helmets-armor.md)), chosen by the risk of the zone. Runner and tank: still open
- [x] Spawning: zone-based density (ADR 032, 047), those far from everybody sleep (ADR 025) instead of being taken away
- [x] Performance budget: AI ticks at a lower rate than players, plus LOD (distant zombies update rarely); target **150+ active zombies** at 20 players. 500 alive with 20 bots: tick p99 2.9 to 3.6 ms on the PC ([ADR 025](decisions/025-more-zombies.md)); in the browser: resting zombies, limits per frame, lighter meshes far away ([ADR 026](decisions/026-zombie-crowd-cost.md)).
- [x] Network: compressed zombie state, relevancy-filtered (ADR 025, wire version 3).
- [x] **Zombie Spawn Editor** (Tools > Zombie Spawn Editor): paint zones on the map, number / kinds / refill per zone, heat map; the server fills each zone at its own rate ([ADR 032](decisions/032-zombie-zones.md)). Not played by a person yet
- [x] **Guards for missions and far sight** ([ADR 038](decisions/038-mission-guards-and-far-sight.md)): the eight missions with risk 4 and 5 outside Fort Kestrel each call a guard of their own, one of the artist's characters, for the last step; and through a scope of 4x or more players and zombies up to 160 m away are there. Not played by a person yet
- [x] **Zombies by danger, lone ones in the woods, safe starts** ([ADR 047](decisions/047-zombies-by-danger-and-safe-starts.md)): crowds in the dangerous places, now and then a single one beside a tree in the country between them, and every life begins at a start without zombies, players or a dangerous place near it. Not played by a person yet
- **Milestone:** gunfire draws hordes; zombies make PvP fights risky.

### Phase 7 — Survival layer & world
- [x] Health, bleeding, bandages / medkits, food & water (light, Infestation-like), stamina ([ADR 023](decisions/023-survival-layer.md); stamina stays as in Phase 2)
- [ ] Map: a town, a military area (high-tier loot), forest, roads, plus 1 safe zone: Alder Vale Island ([ADR 008](decisions/008-playable-maps.md)), a local map with paid art; the safe zone is its Coach camp ([ADR 020](decisions/020-safe-zone-stash-quest-giver.md) Q1); the committed grey box stays for tests
- [x] Safe zone rules: no weapons fire, nobody is hurt inside, stash access, a quest giver ([ADR 020](decisions/020-safe-zone-stash-quest-giver.md)). A life does not start there (owner's default, Q2).
- [ ] Weather, the same for the whole server, changed by admins in the game ([ADR 044](decisions/044-weather.md), [ADR 048](decisions/048-day-and-night-and-more-weather.md)). Built and off by default: clear, overcast, mist, rain, thunderstorm, snowfall, four profiles, the World page, `Tools > Weather`. Not ordered: wet ground, lying snow
- [x] Day and night from a clock on the server, with a profile per map, changed by admins in the game ([ADR 048](decisions/048-day-and-night-and-more-weather.md)); off by default. Not ordered: anything that plays differently at night
- [x] Breakable shop windows at Pacific Mall: every gun and the axe break them, the bullet goes on, zombies hear it, whole glass hides you from zombies and loot, repaired after 15 min with nobody near ([ADR 024](decisions/024-breakable-windows.md)).
- [ ] Missions at the stations of the map ([ADR 013](decisions/013-missions.md), [ADR 029](decisions/029-more-missions-and-a-mission-list.md), [ADR 033](decisions/033-thirty-missions.md)). Thirty of 31 work, with crates as rewards, the Mission Editor and a mission list on the map (M) and at the quest giver; not yet played by hand. Open: mission 21 (both its places lie in the safe zone). Steps and waiting times survive a server restart, and a step can ask for guards ([ADR 039](decisions/039-mission-progress.md); eight missions have one, ADR 038). Parties share steps ([ADR 019, game half](decisions/019-party-in-the-game.md) G7)
- [x] The player's look: helmet, vest and backpack are seen by everybody, weapons on back and thigh, new draw, holster, aim, fire, reload and slow side steps ([ADR 028](decisions/028-the-hunters-look.md)).
- [x] The Hunter's handling and movement: a kick, an aiming camera and a feel for every weapon, changed in the Weapon Creator; folded before a wall, looked over with V, empty magazines fall; slow steps in all directions, hills, landings and stops ([ADR 046](decisions/046-hunter-handling-and-movement.md)). Built, not online yet.
- [x] Map on M with zones, missions and markers; markers on the compass ([ADR 018](decisions/018-map-and-compass.md)).
- [x] Chat: everybody, nearby (60 m) and party; the server decides who reads a line ([ADR 016](decisions/016-chat.md)).
- [x] Friends, party (up to 4) and lobby: start together, no harm between members, their places and health, shared missions ([ADR 019, game half](decisions/019-party-in-the-game.md)). The API for friends, blocks, parties of four, the common start, roles, mute and ban: built and tested ([ADR 019, API half](decisions/019-friends-party-lobby.md)); the game half is package P7, the admin panel P3. A block set in the menu counts in the All and Near chat and for trade questions, both ways, not in the chat with admins ([ADR 042](decisions/042-fair-play.md))
- [x] Trade between players inside a safe zone ([ADR 021](decisions/021-trade.md)).
- [ ] Main menu, server browser, character select, settings, death screen. Settings and the choice of a server are done ([ADR 035](decisions/035-settings-and-server-choice.md)). Keys cannot be chosen yet; there is no music and so no volume for it
- **Milestone:** a complete core loop — spawn → loot → survive → extract to the safe zone → stash.

### Phase 8 — Synty integration
- [ ] Local override registry for all IDs (characters, weapons, zombies, props, buildings)
- [ ] Animation retargeting for Synty characters and zombies; weapon hold poses / IK
- [x] Map art pass with Synty modular buildings; LODs (Alder Vale Island, [ADR 008](decisions/008-playable-maps.md)). No occlusion culling: a trial was 7 to 9 % slower and 4 MB bigger (ADR 027)
- [ ] WebGL performance pass: draw calls, texture compression, Addressables, memory under ~1.5 GB
- [ ] Audio pass. First set for weapons, zombies, hits, steps and loot done (ADR 009); ambience and music open
- **Milestone:** the game looks like the real thing and holds a stable 60 fps on desktop and a playable 30+ fps in the browser on mid-range hardware.

### Phase 9 — Ops & hosting
- [ ] Production Docker Compose on the VM: proxy (TLS via Let's Encrypt), API, PostgreSQL, N game-server containers. Since Phase 1: proxy with Let's Encrypt, API, PostgreSQL and one game-server container on the VM
- [x] Server registry: game servers register/heartbeat with the API; the server list shows player counts. The list (`GET /api/servers`) and a status every 15 s ([ADR 036](decisions/036-server-protects-itself.md)). The menu shows the list ([ADR 035](decisions/035-settings-and-server-choice.md)).
- [ ] Nightly PostgreSQL backups + restore test. The nightly backup runs on the VM since 2026-12-17; the weekly restore test is `infra/scripts/restore-test.sh` ([ADR 022](decisions/022-developer-dashboard.md) D8): tick this once its cron job (`setup-vm.sh --ops-cron`) has run on the VM
- [ ] Logs + metrics (tick time, players, bandwidth, API latency) — e.g. Grafana + Prometheus or a simple dashboard. The developer dashboard ([ADR 022](decisions/022-developer-dashboard.md)) shows runs, players in the world, refusals and table sizes (phase 1, read only), and the server's disk, memory, containers, backups and each game server's players, tick rate and bandwidth from its stats line, with alerts to an optional webhook (phase 2); open: API latency, and the game server reporting its numbers itself instead of its log (phase 4) Since [ADR 036](decisions/036-server-protects-itself.md) it also has a day of curves per game server and the time answers take per route.
- [x] Flood guard, 24 places, 10 connections per address, an invite code for new accounts (off) ([ADR 036](decisions/036-server-protects-itself.md)).
- [ ] Deploy script: build → upload → rolling restart; version check (client must match server). The web page has a safe deploy of its own since 2026-12-24 (`infra/scripts/deploy-web.ps1`: releases, checksums, moved in by renames, `-Rollback`). Still open: a rolling restart of the game server
- [ ] Desktop client download page + auto-version check
- **Milestone:** friends can play from a URL without you touching anything.

### Phase 10 — Admin tools, anti-cheat basics, alpha
- [x] Admin accounts and the in-game admin panel (F10, role admin only; [ADR 017](decisions/017-admin.md)). Open: Firefox, and "Go to" / "Teleport here" on the real map
- [ ] **In-game admin console:** spawn item / zombie, teleport, god mode, kick / ban, inspect a player's inventory, server time scale. All but inspecting an inventory and the time scale are in the admin panel (ADR 017)
- [ ] **Web admin panel** (API-backed): players, bans, item audit search, edit content versions, server status. Phase 1 of the developer dashboard ([ADR 022](decisions/022-developer-dashboard.md)) reads players, items with their audit, runs and the moderation log; bans stay commands, content is edited in the Unity tools
- [ ] Anti-cheat sanity: speed / teleport checks, fire-rate checks, LOS checks on hits, rate limiting on inventory requests. Since [ADR 042](decisions/042-fair-play.md) the server counts refused and odd shots, hits, kills and too much movement per account, asks in its log to look at a player (at most once in ten minutes) and shows the numbers in the admin panel; nothing is punished by itself.
- [x] Bug reporter ([ADR 041](decisions/041-bug-reports.md)): F8 or the pause menu, a sentence, a picture that can be left out, the last 200 log lines; read on the dashboard.
- [ ] Closed alpha with a 20-player session; collect metrics; balance pass via the Weapon Creator. Rehearsed with 20 bots ([ADR 043](decisions/043-the-evening-rehearsed-by-bots.md), `tools/alpha-rehearsal.sh`); guide for the evening: [closed-test](guides/closed-test.md). Open: the date and the testers.
- **Milestone:** closed alpha.

---

## 8. Dev tools checklist ("fully working")

| Tool | Where | Phase |
|---|---|---|
| Frame stats overlay (fps / ms; editor and Development builds only) | In-game (F3) | 0 (done) |
| **Frame-time recorder** (ticket, ADR 005 W24): in `FrameStatsOverlay`, Development builds only, a key starts a 60 s capture and logs median, p95 and max frame time to the browser console; done in another form (ADR 027): `FrameLog` writes mean, 95 %, 99 % and max every 10 s, and `tools/bench` compares builds | In-game | 3 (done) |
| Net debug overlay | In-game (F3) | 1 |
| Bot clients / load tester | CLI + headless Unity | 1 |
| Character definition inspectors (movement, hitboxes: validation, settings hash, Scene-view capsule/hitbox/eye gizmos) | Unity inspector | 2 (done, ADR 003 S3) |
| **Character Tuning window** (ticket): edits movement, hitbox, camera and animation definitions live in Play Mode, shows the settings hash, warns that shared values need a server restart | Unity editor window | 2 |
| **Weapon Creator** | Unity editor window → API | 3 (done, ADR 012, 040) |
| Firing range + TTK/recoil readouts | Scene | 3 (done, ADR 037) |
| Item Editor | Unity editor window → API | 4 (window done, ADR 030; publishing to the API open) |
| Model Manager (switch the model behind any id) | Unity editor window | 3 (done, ADR 030) |
| Loot Editor (loot lists, odds, loot spots on the map) | Unity editor window | 4 (done, ADR 012; publishing to the API open) |
| Mission Editor (texts, steps, rewards, waiting time) | Unity editor window | 7 (done, ADR 013) |
| Content publish/version tool | Editor + API | 5 (weapon numbers done, ADR 040; items and loot open: a new contract, a migration and a route only game servers can read) |
| Zombie Spawn Editor + heat map | Unity scene tool | 6 |
| AI debug gizmos (state, perception, path) | Editor + in-game | 6 |
| Asset Registry validator (missing IDs, missing overrides) | Editor | 8 |
| Admin console | In-game | 10 |
| Web admin panel | Browser | 10 |

**Rule:** if a designer value can be tuned, it must be editable in a tool, versioned, and hot-reloadable on a dev server.

---

## 9. Database sketch (PostgreSQL)

```
accounts            (id, email, password_hash, created_at, banned_until, role)
characters          (id, account_id, name, alive, health, hunger, thirst,
                     pos_x, pos_y, pos_z, server_id, updated_at)
item_definitions    (content_version_id, definition_id, type, sort_order, data jsonb)  -- weapons, ammo, rules; later gear, consumables
item_instances      (id uuid, definition_id, owner_type, owner_id,
                     slot, quantity, durability, data jsonb, updated_at)
                     -- owner_type: stash | character | world (on a server)
loot_tables         (id, data jsonb, version)
zombie_definitions  (id, data jsonb, version)
content_versions    (id, published_at, published_by, notes, content_hash, schema_version, base_version_id)
game_servers        (id, name, address, region, max_players, current_players, last_heartbeat, last_journal_seq)
item_audit          (id, item_id, from_owner, to_owner, reason, server_id, at)
sessions            (id, account_id, character_id, server_id, started_at, ended_at)
kills               (id, killer_char_id, victim_char_id, weapon_def_id, distance, at)
```

Item ownership changes happen **only** in API transactions; `item_audit` makes duplication traceable.

---

## 10. Key risks

| Risk | Mitigation |
|---|---|
| WebGL performance with a 3D open map | Desktop client as the "best experience"; Addressables streaming; strict draw-call/memory budgets from Phase 2 |
| WebSocket (TCP) latency/head-of-line blocking | Small snapshots, 20 Hz, good interpolation; desktop can use UDP later; evaluate WebTransport when stable |
| Netcode library choice locks us in | Phase 0 spike + ADR; keep game logic behind our own interfaces |
| Item duplication / loss | UUID item instances, transactional API, audit log, checkpoint strategy |
| Unity server CPU cost per instance | Phase 1: about 18% of one core for 20 players + 150 dummies at 30 Hz. AI LOD; tune tick rates |
| Bandwidth when many players and zombies share one area | Player states are quantized (about 11 B per player per tick with pitch and flags, ADR 003; 9 B in Phase 1); zombies need cheaper replication than `NetworkTransform` (Phase 6) |
| Corrections when players touch (remote players are drawn about 100 ms in the past) | Decided in ADR 004: no hard player collision (Player x Player off in the layer matrix), a capped soft push on the server instead |
| Synty assets not in repo → "works on my machine" | ID registry + placeholders; registry validator; CI uses placeholders |
| Scope creep (base building, vehicles, crafting) | Parked in the backlog until after the alpha |

---

## 11. Backlog (after alpha)

- Vehicles
- Crafting / base building
- Clans / groups, voice chat
- Weapon attachments with visual changes: done: [ADR 031](decisions/031-weapon-customization.md) (scope, numbers, models) and [ADR 034](decisions/034-weapon-parts.md) (find, fit, take off, save). Open: a tab in the Weapon Creator, parts on the dashboard, a sound for the silenced shot
- Multiple maps / server instances with matchmaking
- Seasons / wipes, leaderboards
- UDP transport for the desktop client
- Mobile / controller support

---

## 12. Working conventions

- Each phase is broken into GitHub Issues; one feature branch per issue; PR + review (Claude Code can open PRs).
- Architecture decisions go in `docs/decisions/NNN-title.md` (ADR format).
- Root `CLAUDE.md` holds the shared rules; `client/`, `backend/` and `infra/` each have their own `CLAUDE.md` for that side (see section 5).
- Local dev: `cd infra && docker compose up -d --build` (Postgres + API + Caddy proxy on port 8000; create `infra/.env` from `.env.example` first) + Unity editor as host or client + optional local headless server.
