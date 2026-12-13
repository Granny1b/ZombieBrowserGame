# client/CLAUDE.md — Unity project (PC only)

Unity 6, URP. One project produces three builds: **WebGL client**, **Windows client**, **Linux Dedicated Server**.
Unity MCP (CoplayDev "MCP for Unity") is connected: use it to inspect and edit scenes, prefabs and ScriptableObjects, enter play mode, read the console and run builds, instead of guessing.

## Folder rules
- Our code and content: `Assets/Game/` only.
  - `Scripts/{Core,Net,Player,Weapons,Inventory,Zombies,UI,DevTools}`, one runtime asmdef per folder (`Game.<Folder>`), plus the Editor-only `Game.DevTools.Editor` in `DevTools/Editor/` (build and scene tools). Reference contracts through the `Game.Contracts` assembly (package `com.game.contracts`).
  - `Content/`: ScriptableObject definitions. `Placeholders/`: grey-box art (committed).
- Paid assets exist **only on this PC** and are git-ignored: Synty in `Assets/Synty/` (its default import folder), other paid packs in `Assets/ThirdParty/`. Never move or copy files from there into `Assets/Game/`.
- Editor-only tools go in `Editor/` folders or editor asmdefs, so they are never in player builds.

## Assets by ID
- Not built yet: there is no `AssetRegistry` or validator in the project (plan in `docs/roadmap.md` section 6; the Synty override and the validator are Phase 8). The rules below apply once it exists, except the Synty rule, which applies now.
- Spawn visuals through `AssetRegistry.Resolve(id)`. The committed registry maps IDs to placeholders; the git-ignored local override maps them to Synty prefabs.
- Committed prefabs and scenes must not reference Synty assets. If you need one, add an ID instead.
- After adding IDs, run the Asset Registry validator (`Tools → Validate Asset Registry`) once it exists.

## Client vs. server code
- Server-only logic sits behind `#if UNITY_SERVER` or in server-only assemblies. Hit validation, loot rolls, AI and inventory authority **never** run on clients.
- For branches that are not security-relevant (UI, debug overlays), check `Game.Core.GameInfo.IsDedicatedServer` instead of adding `#if UNITY_SERVER`. Authority code must still be compiled out of clients with `#if UNITY_SERVER` or live in a server-only assembly.
- The client predicts its own movement and firing FX, interpolates everyone else, and sends inputs/requests.
- Keep game logic behind our own interfaces (`INetworkSession`, etc.) so the netcode library isn't spread through gameplay code.

## Networking & backend
- Gameplay transport: WebSockets (wss) for WebGL. Don't add anything that needs raw UDP or threads in the WebGL build.
- API and game-server URLs will come from a git-ignored `EnvironmentConfig` in `Assets/Game/Config/` (`Local` or `Dev` preset). It does not exist yet; create it with the first API call or game-server connection. Never hard-code URLs or secrets.
- API calls use DTOs from the `com.game.contracts` package (`shared/Contracts`). Don't redefine them here.

## WebGL budgets
- Watch draw calls, texture sizes and memory. Initial download target: under 100 MB compressed.
- Big content goes through Addressables.
- `FrameStatsOverlay` (fps/ms, top-left, F3 toggles) appears in editor play mode and Development builds (`-devBuild`), never in release or server builds. `BuildInfoLabel` (bottom-right) shows the version and platform in every client build, so you can see which build the browser loaded.
- WebGL uses the **PC** quality level (`PC_RPAsset`), not Mobile. On Unity 6000.3.13 the `Mobile_RPAsset` with main-light shadows draws no lit geometry in WebGL (browser console: `GL_INVALID_OPERATION ... Mismatch between texture format and sampler type`). A WebGL-specific URP asset is a Phase 8 performance task; check the browser console after changing it.

## Builds & deploy
- `Tools → Build → Linux Server` builds to `Builds/LinuxServer/GameServer.x86_64` (git-ignored). `Tools → Build → WebGL` → `Builds/WebGL/` (Brotli), `Tools → Build → Windows` → `Builds/Windows/ZombieGrandZ.exe`.
- To play a WebGL build, serve it through the infra proxy (`infra/README.md`, "WebGL client through the proxy"). It is Brotli without a decompression fallback, so it only loads over localhost or HTTPS; opening `index.html` directly or `http://<vm-ip>:8000` does not work. PC: `WEBGL_BUILD_DIR=../client/Builds/WebGL` in `infra/.env`, then `http://localhost:8000/`. VM: copy `Builds/WebGL/*` into `infra/webgl/` on the VM, then **on the PC** run `ssh -L 8001:localhost:8000 <vm>` and open `http://localhost:8001/`. Never run a tunnel inside the VM shell: with local port 8000 it takes the proxy's port and the proxy cannot start.
- Builds use the enabled scenes of the build scene list. `Tools → Setup → Create Grey-Box Scene` (re)generates `Assets/Game/Scenes/GreyBox.unity` and makes it scene 0.
- Batch mode (exit code 1 on failure; add `-devBuild` for a Development build). Run from the repo root, with a project that is not open in another editor. `Unity.exe` is not on PATH; use the editor version in `ProjectSettings/ProjectVersion.txt`:
  `"C:\Program Files\Unity\Hub\Editor\6000.3.13f1\Editor\Unity.exe" -batchmode -nographics -quit -projectPath client -logFile <log> -executeMethod Game.DevTools.Editor.BuildTools.BuildLinuxServer`
  (also `BuildTools.BuildWebGL`, `BuildTools.BuildWindows`, `GreyBoxSceneGenerator.CreateFromCommandLine`).
- The Linux server uses the Mono backend. `com.unity.toolchain.win-x86_64-linux` and `com.unity.sdk.linux-x86_64` are in `Packages/manifest.json` on purpose: when the active build target is Linux, Unity's automatic Linux toolchain installer (Project Settings → Toolchain Management) adds them to the manifest. Removing them only makes the manifest change again after the next server build, so keep them. They are also what an IL2CPP server build would need.
- `com.unity.shadergraph` is a direct dependency, at the same version URP uses.
- Deploy from the repo root on the PC: `.\infra\scripts\deploy-gameserver.ps1 -VmHost <vm> -VmUser <user>` (try `-DryRun` first; also `-Status`, `-Rollback`; see `infra/README.md` section 3). It uploads `Builds/LinuxServer` to `infra/gameserver/builds/` on the VM, switches `current` and recreates running `gameserver*` compose services. Those services start in Phase 1; no real deploy has run yet.
- From Phase 1 (once the VM runs game-server containers): test a server change against the VM with a WebGL or Windows build pointed at `Dev`.

## Before finishing a task
- No console errors in play mode, all asmdefs compile for WebGL **and** Linux Server, no new references into `Synty/` or `ThirdParty/`.
