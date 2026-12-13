# client/CLAUDE.md — Unity project (PC only)

Unity 6, URP. One project produces three builds: **WebGL client**, **Windows client**, **Linux Dedicated Server**.
Unity MCP (CoplayDev "MCP for Unity") is connected: use it to inspect and edit scenes, prefabs and ScriptableObjects, enter play mode, read the console and run builds, instead of guessing.

## Folder rules
- Our code and content: `Assets/Game/` only.
  - `Scripts/{Core,Net,Player,Weapons,Inventory,Zombies,UI,DevTools}`, one asmdef per folder.
  - `Content/`: ScriptableObject definitions. `Placeholders/`: grey-box art (committed).
- `Assets/ThirdParty/Synty/` exists **only on this PC** and is git-ignored. Never move or copy files from there into `Assets/Game/`.
- Editor-only tools go in `Editor/` folders or editor asmdefs, so they are never in player builds.

## Assets by ID
- Spawn visuals through `AssetRegistry.Resolve(id)`. The committed registry maps IDs to placeholders; the git-ignored local override maps them to Synty prefabs.
- Committed prefabs and scenes must not reference Synty assets. If you need one, add an ID instead.
- After adding IDs, run the Asset Registry validator (`Tools → Validate Asset Registry`).

## Client vs. server code
- Server-only logic sits behind `#if UNITY_SERVER` or in server-only assemblies. Hit validation, loot rolls, AI and inventory authority **never** run on clients.
- The client predicts its own movement and firing FX, interpolates everyone else, and sends inputs/requests.
- Keep game logic behind our own interfaces (`INetworkSession`, etc.) so the netcode library isn't spread through gameplay code.

## Networking & backend
- Gameplay transport: WebSockets (wss) for WebGL. Don't add anything that needs raw UDP or threads in the WebGL build.
- API URL comes from `EnvironmentConfig` (`Local` or `Dev` preset). Never hard-code URLs or secrets.
- API calls use DTOs from the `com.game.contracts` package (`shared/Contracts`). Don't redefine them here.

## WebGL budgets
- Watch draw calls, texture sizes and memory. Initial download target: under 100 MB compressed.
- Big content goes through Addressables.

## Builds & deploy
- `Tools → Build → Linux Server` builds to `Builds/LinuxServer/` (git-ignored).
- Deploy with `infra/scripts/deploy-gameserver.ps1`, which copies the build to the VM and restarts the game-server containers.
- Test a server change against the VM with a WebGL or Windows build pointed at `Dev`.

## Before finishing a task
- No console errors in play mode, all asmdefs compile for WebGL **and** Linux Server, no new references into `ThirdParty/`.
