# Next wave: more zombies, the Hunter's new look, more missions

Started 2026-12-22 by the lead session, which alone edits this file. Base branch for every thread: `test/next-wave` (= `main` at 5513145 plus this file and three helpers). It follows [the first master plan](master-plan.md); its closed files and common rules still count, except where this file says otherwise.

**State on 2026-12-23:** all six threads are done and merged into `test/next-wave` on this PC. The common measurement is below. A real run in Chrome (300 zombies, 7 bots, scope, gear, map) and a review of how the pieces work together followed; what they found is fixed. Next: the owner's yes for `main` and for going online.

## Measured together (2026-12-23)

All six threads in one build, on the owner's PC. Milliseconds of work per picture in Chrome, median of two runs (`tools/bench`); "slowed" is a processor at a quarter of its speed.

| Case | Before the wave | Together |
|---|---|---|
| Town, no zombies | 2.65 | 2.37 |
| Town, 40 zombies | 7.36 | 5.22 |
| Town, 60 zombies | 9.38 | 6.36 |
| Town, 80 zombies | 11.75 | 7.29 |
| Mall, 40 zombies | 8.84 | 6.43 |
| Town, 40 zombies and 20 players | 12.93 | 8.39 |
| Town, 40 zombies, slowed | 57.6 (17 pictures/s) | 29.3 (33) |
| Town, 60 zombies, slowed | 104 (9) | 33.0 (29) |
| Mall, 40 zombies, slowed | 68.9 (14) | 34.2 (28) |
| Whole web page | 86.8 MB | 85.2 MB |

The server with 500 zombies and 20 bots in one town (WSL): at most 60 per player and 12 new at a time: tick p99 3.2 ms, 13.5 kbit/s of zombies per player; at most 40: 2.8 ms, 9.9 kbit/s. **So 60 is the default now**.

## Why

1. The owner wants **more zombies** in the browser. A search on 2026-12-21 gave 36 checked findings: [next-wave-findings.md](next-wave-findings.md) (ids such as `render-1`). What limits us, in order: frame time in the browser, traffic per player, the download, and last the server's tick.
2. ChatGPT, the project's artist, finished **new art for the player** (worn helmet and vest, packs, holsters, draw, reload, vertical aim, footwork) and lighter zombie meshes. The game does not use either yet.
3. 2 of the island's 31 **missions** work. The places for the rest are in the map.

## What the owner wants from the game (2026-12-22)

- Highly optimized, but not at much cost to how the game plays. Where the two collide, first give up what nobody notices (far away, behind the camera, tiny), then ask the lead. Not to give up: how weapons feel and answer, zombies near the player, hit results.
- Missions: make them work now; polish comes after the owner has played them.
- Better tools in Unity for making weapons, and models the owner can switch.

## Threads

| # | Thread | Branch work | ADR | Ports ws/udp | Owns (nobody else edits these) |
|---|---|---|---|---|---|
| 1 | `zombie-server` | plan steps 2, 3, 6, 7, 8 | 025 | 7900 / 7901 | `Zombies/Server/`, `ZombieCodec`, `ZombieMessages`, `ZombiePath`, `ZombieCrowd`, `ZombieLaunchOptions`, `ZombieSpawnRules`, `ZombieSettings`, `Net/FishNet.Zombies/`, `Net/Crowd/`, `Net/Server/`, `NetInterest`, `FishNetServerStats`, `FishNetPlayerStates`, both vendored network packages |
| 2 | `zombie-looks` | plan steps 4b, 4c, 5 | 026 | 7910 / 7911 | `ModularZombie`, `ModularZombieView`, `ZombieViews`, `ZombieArmorLook`, `ZombieAudio`, `ZombiePerformance`, `BloodFx`, `DetachedZombiePart`, `Zombies/Editor/ZombieLocalLook` |
| 3 | `web-speed` | plan steps 1, 4a and the render settings | 027 | 7920 / 7921 | `DevTools/FrameStatsOverlay`, `DevTools/MotionProbe`, `DevTools/Editor/BuildTools`, `Player/ScenePipelineOverride`, `ProjectSettings/`, `Assets/Settings/`, the pipeline line of `LocalMapGenerator`, `tools/bench/` |
| 4 | `hunter-look` | the player's new art | 028 | 7930 / 7931 | `Player/` (without `ScenePipelineOverride`), `FishNetPredictedMotor*`, `Core/AssetRegistry`, in `DevTools/Editor/`: `AnimationReview/`, `AnimationLimits`, `JointRanges`, `CharacterAnimatorGenerator`, `CharacterAnimationClipSet`, `LocalAssetRegistrySetup`, `LocalMotionSetup`, `LocalWeaponSetup`, `MotionFitter`, `WeaponHandFits`, `WeaponVisualsGenerator`; `Content/Weapons/WeaponVisuals.asset`, `Content/Characters/PlayerAnimation.asset` |
| 5 | `missions-2` | ten more missions and a mission list | 029 | 7940 / 7941 | `Missions/`, `Net/FishNet.Missions/`, `Content/Missions/`, `MapUI/`, `SafeZone/UI` |
| 6 | `content-tools` | Weapon Creator round 2 and the Model Manager | 030 | 7950 / 7951 | in `DevTools/Editor/`: `WeaponCreator/`, the new `ModelManager/`, `WeaponModelSetup`, `WeaponSounds`, `WeaponDefinitionEditors`, `LocalHudSetup`, `ToolUi`; `Weapons/`, `Content/Weapons/` (without `WeaponVisuals.asset`) |

Paths are under `client/Assets/Game/Scripts/` unless they say otherwise; each thread also owns the tests of its own code and may add new files beside it. Everything not listed is the lead's: ask by message.

**What the threads share**
- `Core/CrowdDrawStats.cs` (in the base): thread 2 fills it, thread 3 reads it. Nobody changes its fields without the other.
- Number of zombies a client can be sent: today 40. Thread 1 makes it a launch option and leaves the default at 40; thread 2 makes the views work with up to 80. The lead raises it after the common measurement.
- **Download**: about 13 MB are left below 100 MB. Thread 2 may add 7 MB, thread 4 may add 4 MB, compressed. Measure with a build before you report.
- **The wire**: threads 1 and 4 may change it. Each raises only its own version or its own `SharedContent` part. All of it goes online once, server and web page together.

## Plan for more zombies

1. **Measure the browser** (3): frame log, a fixed benchmark place, a committed headless Chrome run, a run with a slowed CPU.
2. **Measure the server and the traffic** (1): cost per phase, bytes per player, how often the limit of 40 binds, a run with 150, 300 and 500 zombies.
3. **Keep the crowd alive** (1): today one zombie comes back every 2 s for the whole server, so fights empty the map. Fill up at 5 to 10 per second instead.
4. **Cheap browser fixes**: the build compiled for speed (3); frozen zombies animate only when a new pose is baked (2); shadows for the nearest ones only, a limit on swaps and bakes per frame (2).
5. **Lighter meshes far away** (2): swap the detail without touching lost limbs, helmets or pooled bodies; ship only the looks the game uses.
6. **Traffic without a new web page** (1): bundled sends, a slower rate from 20 m on.
7. **One new wire format** (1), then 60 zombies per player (lead).
8. **More than 500 alive** (1): zombies nobody is near sleep, cheaper look-ups.
9. Later, only if the measurements ask for it: animation on the graphics card.

Goal: 500 alive on a server with p99 of the tick below 10 ms, and 60 per player inside 4 ms per frame and 32 kbit/s.

## Rules for every thread

- **Nothing leaves the PC**: no push, no pull request, no merge into `main`, no deploy, nothing on the VM. The lead asks the owner and does it.
- Commit in small steps on your own branch, with the noreply address git is set up with. The repository is public: no server address, e-mail, secret or bought art in it.
- The owner's main checkout is **read only** (it holds the newest art and is open in Unity), other worktrees too. Art comes from the lead's worktree through `tools/copy-local-art.ps1`, newer art from the main checkout by copying into the same git-ignored folder of your own worktree. Run git and Unity in your own worktree only.
- Every Unity run goes through `tools/unity-slot.sh` (three at a time for all threads). Jobs of a few minutes use `--short`; runs that measure time use `--alone` (the PC to themselves) and stay short; builds and full test runs use no flag. PlayMode tests need graphics: no `-nographics`. Run only the tests your change can touch while you work, the full EditMode run once at the end.
- Never use the Unity MCP tools: they are connected to the owner's open editor.
- Threads 1 to 4: at most **one** subagent at a time, no workflows. Threads 5 and 6: none, the lead reviews them. The owner's limit is ten agents for everything together.
- Unity builds rewrite files in `Assets/Settings` and `ProjectSettings`: put them back before a commit (thread 3 commits only what it means to).
- Do not edit `docs/roadmap.md`, any `CLAUDE.md`, `docs/decisions/README.md` or this file. Put the text for them in your report.
- Disk space is short: delete your own logs, test databases and old builds after a run.
- **Done** means: an ADR with what was decided and measured, tests written and green, a real run with a server and bots, a review by one agent that tries to break it with its findings fixed, and a short report: what changed, the numbers before and after, what is not checked, what the owner must decide.

## After this wave

| Next | Waits for |
|---|---|
| Common measurement, 60 zombies per player, one deploy (lead) | 1, 2, 3 |
| Zombie Spawn Editor: zones with their own number, types and refill | 1 |
| Special zombies for the missions (30 looks are ready) | 2 (download), 5 |
| Settings menu: mouse, volume, picture quality | 3 |
| Weapon customization part 2: find, fit and save attachments ([ADR 031](decisions/031-weapon-customization.md)) | 4, 6 |
| Sending players and zombies further away in the direction a scoped player looks (ADR 031, limits) | 1 |
| Item Editor, publishing weapons to the API | 6 |
| Ambience and music | free to start, sounds need the owner's choice |
| Blocks from the menu also in the game's chat and trade | the owner's answer (master plan, question 2) |
| List of servers in the menu, servers that report themselves | a second game server |
| Developer dashboard, next phases | paused by the owner |
