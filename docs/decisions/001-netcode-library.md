# ADR 001: Netcode library: FishNet vs Netcode for GameObjects

| | |
|---|---|
| **Status** | **Proposed.** The project owner makes the final call after the spike in section 9. |
| **Date** | 2026-12-13 |
| **Deciders** | Project owner (Sam). Research and draft by Claude Code. |
| **Roadmap item** | Phase 0: "Netcode spike: FishNet vs NGO with WebSocket transport → write ADR, pick one" |
| **Supersedes / superseded by** | none |

**How to read this document.** Statements with a link are facts taken from that source, checked on 2026-12-13. Statements marked **Judgement:** are my opinion and need checking. Some facts come from reading library source code on GitHub. Those link to the exact file at a pinned tag or commit.

---

## 1. Context

We are building an Infestation-style persistent zombie loot-and-shoot game (see `docs/roadmap.md`). The netcode library is the hardest choice to undo, so the roadmap asks for a spike and an ADR in Phase 0. The constraints below come from the roadmap and `CLAUDE.md`:

- **Engine:** Unity **6000.3.13f1** (Unity 6.3 LTS), taken from `client/ProjectSettings/ProjectVersion.txt`. Unity supports 6.3 LTS until December 2027 ([Unity 6 support page](https://unity.com/releases/unity-6/support)). Unity 6.7 LTS shipped on 2026-12-09 ([Unity blog](https://unity.com/blog/unity-6.7-lts-is-now-available)). We are not on it.
- **Clients:** a Unity **WebGL** browser client is the main target. A Windows desktop client comes later and may use UDP through a multi-transport.
- **Transport:** browsers cannot open raw TCP or UDP sockets ([Unity 6.3 manual: Web networking](https://docs.unity.com/en-us/engine/6000.3/manual/platform-specific/webgl/develop/networking)). Gameplay therefore runs over **WebSockets**, as `wss://` behind a **Caddy** reverse proxy that terminates TLS. The roadmap routes `/play/<id>` to the matching game server.
- **Server:** a headless **Linux Dedicated Server** build in Docker on a self-hosted VM. The server is **authoritative** (root `CLAUDE.md`, rule 1).
- **Scale:** **20 players and 150+ zombies** per instance. The server ticks at 30 Hz and sends snapshots at 20 Hz. The interpolation delay is about 100 ms. Lag compensation rewinds up to 250 ms. The budget is under 64 kbit/s down per client (roadmap section 3).
- **Gameplay networking:** client-side prediction and reconciliation for the local player. Server-side lag compensation (hitbox rewind) for hitscan weapons. Simulated projectiles with drop for snipers. Distance-based interest management.
- **Development:** most code is written by Claude Code, using Unity MCP. How well the library is documented, and how much correct example code exists, matters more than usual.
- **Repo rules:** paid assets never enter git (root `CLAUDE.md`, rule 4). Game logic stays behind our own interfaces, such as `INetworkSession` (`client/CLAUDE.md`).

## 2. Requirements (weighted)

Weights: 5 = critical, 1 = nice to have. **Gate** = pass/fail. An option that fails a gate is out, whatever it scores elsewhere.

| # | Requirement | Weight |
|---|---|---|
| G1 | Runs on Unity 6000.3 LTS today, with no engine upgrade | Gate |
| G2 | A WebGL client can connect over `wss://` through a TLS-terminating reverse proxy to a headless Linux server | Gate |
| G3 | The parts we need can be committed to git, so a clean clone and CI can build the server (rule 4) | Gate |
| R1 | WebSocket path quality: reverse proxy, path routing, maintenance of the WebSocket transport | 5 |
| R2 | Client-side prediction and server reconciliation for the local player (CharacterController-style motor) | 5 |
| R3 | Server-side lag compensation (hitbox rewind) for hitscan, plus support for lag-compensated sniper projectiles | 4 |
| R4 | Interest management that scales to 20 players and 150+ zombies | 4 |
| R5 | Documentation and public example code, and how well Claude Code works with it | 4 |
| R6 | Bandwidth and server CPU efficiency | 3 |
| R7 | Maintenance, release cadence, community size, long-term risk | 3 |
| R8 | Multi-transport: WebSocket for browsers and UDP for desktop on the same server | 2 |
| R9 | Licence cost and terms | 2 |

## 3. Options

### Option A: FishNet 4.x (free edition) + Bayou WebSocket transport

**Versions and Unity support**
- The latest release is **4.7.5**, published 2026-12-08 ([GitHub releases](https://github.com/FirstGearGames/FishNet/releases)). Earlier 2026 releases: 4.7.0 (Mar 26), 4.7.1 (Mar 31), 4.7.2 (Apr 17), 4.7.3 (Sep 2), 4.7.4 (Oct 16) (same page).
- FishNet says Unity 6 LTS is "fully supported" ([Unity compatibility](https://fish-networking.gitbook.io/docs/overview/readme/features/unity-compatibility)). Release 4.7.3 added Unity 6.5 support. 4.7.4 "compiles clean on Unity 6.6". 4.7.5 fixed a CoreCLR (Unity 7) issue ([releases](https://github.com/FirstGearGames/FishNet/releases)).
- FishNet ships a UPM `package.json` (`com.firstgeargames.fishnet`, version 4.7.5) and can be installed as a pinned UPM git dependency ([package.json at tag 4.7.5](https://github.com/FirstGearGames/FishNet/blob/4.7.5/Assets/FishNet/package.json), [installing](https://fish-networking.gitbook.io/docs/tutorials/getting-started/installing-fish-networking.md)).
- **The licence depends on the exact commit.**
  - **Tag 4.7.5** (commit `feab0ac`, 2026-12-07) ships under FirstGearGames' **custom licence** ([LICENSE.md at 4.7.5](https://github.com/FirstGearGames/FishNet/blob/4.7.5/LICENSE.md)). It allows us to "reproduce, modify, and use the Software for developed game" (1.a). It also forbids other networking products from using the code (2.b). It ends on any breach (5.a), and disputes go to courts in Florida (6.a).
  - **Commit [`9de55ee`](https://github.com/FirstGearGames/FishNet/commit/9de55ee581bffffa08ae91f378b9bc0b08d518d8)** (2026-12-10, "License FishNet under Apache 2.0") relicenses the code under **Apache-2.0**. Its only parent is the 4.7.5 commit. It changes only licence files, the `NOTICE` files and the `license` field in `package.json`, so the code is identical to 4.7.5. On 2026-12-13 it is also the head of `main` ([LICENSE.md at 9de55ee](https://github.com/FirstGearGames/FishNet/blob/9de55ee581bffffa08ae91f378b9bc0b08d518d8/LICENSE.md), [NOTICE at 9de55ee](https://github.com/FirstGearGames/FishNet/blob/9de55ee581bffffa08ae91f378b9bc0b08d518d8/NOTICE); GitHub API compare `4.7.5...9de55ee`).
  - Apache-2.0 section 4(d) requires that the `NOTICE` attribution ship with any redistribution, including our game builds (same NOTICE file).

**WebSockets (Bayou)**
- Bayou is FishNet's WebGL transport. It is "evolved from SimpleWebTransport", is not bundled with FishNet, and is downloaded from GitHub. It has a "Use WSS" option with certificate settings, a single port setting (default 7770) and a client address ([Bayou docs](https://fish-networking.gitbook.io/docs/fishnet-building-blocks/transports/bayou)).
- Bayou is MIT-licensed, has 32 stars, and its latest release, **4.1.5**, is dated **2025-09-14**, about 15 months ago ([Bayou releases](https://github.com/FirstGearGames/Bayou/releases), GitHub API).
- **Nothing shows Bayou working with FishNet 4.7.x.** Bayou's `package.json` still says version `4.1.0` and depends on `com.firstgeargames.fishnet` `4.1.0` ([package.json](https://github.com/FirstGearGames/Bayou/blob/c98af7b7d2507e2c8f285f1a6cd44915eb04a662/FishNet/Plugins/Bayou/package.json)). Its code has not changed since 2025-09-14, while FishNet has shipped the 4.6.x and 4.7.x releases since then. The spike must prove that it compiles and runs (M1).
- Third parties document FishNet + Bayou WebGL hosting:
  - Edgegap documents a containerised dedicated server with TLS terminated at Edgegap's edge ([Edgegap FishNet WebGL sample](https://docs.edgegap.com/docs/sample-projects/fishnet-webgl)). The sample was tested with an older FishNet (4.1.6R) on Unity 2021.3.
  - PlayFlow documents FishNet + Bayou with "Use WSS" on its hosting service. It does not say where TLS is terminated or which server build target is used ([FishNet docs: PlayFlow WebGL hosting](https://fish-networking.gitbook.io/docs/guides/server-hosting/services/playflow-cloud/easy-webgl-hosting-with-playflow)).
- Source facts (Bayou commit [`c98af7b`](https://github.com/FirstGearGames/Bayou/tree/c98af7b7d2507e2c8f285f1a6cd44915eb04a662)):
  - The client builds its URL only from scheme, host and port. There is **no path field**, so `wss://host/play/<id>` is not possible without a patch ([ClientSocket.cs](https://github.com/FirstGearGames/Bayou/blob/c98af7b7d2507e2c8f285f1a6cd44915eb04a662/FishNet/Plugins/Bayou/Core/ClientSocket.cs)).
  - The server handshake only checks `GET` and `Sec-WebSocket-Key`. It **ignores the request path** and does not read `X-Forwarded-For` ([ServerHandshake.cs](https://github.com/FirstGearGames/Bayou/blob/c98af7b7d2507e2c8f285f1a6cd44915eb04a662/FishNet/Plugins/Bayou/SimpleWebTransport/Server/ServerHandshake.cs)).
  - Client and server TLS are configured separately ([Bayou.cs](https://github.com/FirstGearGames/Bayou/blob/c98af7b7d2507e2c8f285f1a6cd44915eb04a662/FishNet/Plugins/Bayou/Bayou.cs)):
    - `Use WSS` (`_useWss`) affects the client only. It is passed to the client's `StartConnection(address, _port, _useWss)`.
    - Server TLS comes from `SslConfiguration`, which is only read in `UNITY_SERVER` builds. Other builds use an empty `SslConfiguration`.
    - There is **one `_port` field**. The server listens on it and the client connects to it. `SetPort(ushort)` is public, so the client can change it at runtime.
  - The WebGL plugin [`SimpleWeb.jslib`](https://github.com/FirstGearGames/Bayou/blob/c98af7b7d2507e2c8f285f1a6cd44915eb04a662/FishNet/Plugins/Bayou/SimpleWebTransport/Client/Webgl/plugin/SimpleWeb.jslib):
    - It calls the deprecated Emscripten `dynCall` in all four JS-to-C# callbacks (open, close, message, error). Unity 6.3 says: "The dynCall function is deprecated. If you have any code that uses dynCall, replace it with makeDynCall" ([Unity 6.3: deprecated browser interaction code](https://docs.unity.com/en-us/engine/6000.3/manual/platform-specific/webgl/develop/interactingwithbrowserscripting/web-interacting-browser-deprecated)).
    - Bayou's own tracker says the client fails to connect when "Target WebAssembly 2023" is enabled. That issue has been open since 2025-08-14 ([issue #20](https://github.com/FirstGearGames/Bayou/issues/20)). A fix that switches to `makeDynCall` has been open and unmerged since 2026-11-15 ([PR #23](https://github.com/FirstGearGames/Bayou/pull/23)).
    - Our project has `webWasm2023: 0`, `webGLWebAssemblyTable: 0` and `webGLWebAssemblyBigInt: 0` (`client/ProjectSettings/ProjectSettings.asset`), so this does not break us today.
    - It sends a keep-alive ping (PacketId 14, which is FishNet's `PingPong`) every 10 s from a Web Worker. Browsers throttle timers on background tabs much less in workers.
  - **Judgement:** TLS termination in Caddy works with Bayou as follows. In the server build, `SslConfiguration` is disabled, so the server listens with plain `ws` on 7770. In the WebGL client, `Use WSS` is on, the port is set to 443 at runtime with `SetPort`, and our path patch adds `/play/<id>`. This is a configuration we have to prove in the spike, not something the docs promise.
- An alternative WebSocket transport exists. **FishyUnityTransport** wraps Unity Transport and has a `UseWebSockets` option ([FishNet docs](https://fish-networking.gitbook.io/docs/fishnet-building-blocks/transports/fishyunitytransport.md), [repo](https://github.com/ooonush/FishyUnityTransport)). Facts from GitHub (API and source):
  - It is a pre-release, `2.0.0-pre.2`, published 2025-04-18. Nothing has been pushed since then. It has 60 stars.
  - Its `package.json` depends on `com.unity.transport` 1.3.1.
  - It has **no WebSocket path setting**. Its driver setup only calls `NetworkDriver.Create(new WebSocketNetworkInterface(), m_NetworkSettings)` and never calls `WithWebSocketParameters` ([UnityTransport.cs](https://github.com/ooonush/FishyUnityTransport/blob/master/Assets/FishNet/Plugins/FishyUnityTransport/UnityTransport.cs)). So it has the same `/play/<id>` gap as Bayou.
  - Nobody has shown that it works with FishNet 4.7.x.

**Prediction (free)**
- FishNet's prediction system uses `[Replicate]` methods for inputs and `[Reconcile]` methods for authoritative state. Inputs run in `TimeManager.OnTick`. Reconciles are sent from `OnPostTick` for rigidbodies. The server runs the owner's inputs and sends back authoritative state ([Prediction: controlling an object](https://fish-networking.gitbook.io/docs/guides/features/prediction/creating-code/controlling-an-object.md)).
- The free repo includes `CharacterController` and `Rigidbody` prediction demos ([Demos/Prediction](https://github.com/FirstGearGames/FishNet/tree/4.7.5/Assets/FishNet/Demos/Prediction)). The prediction implementation is in the free source ([NetworkBehaviour.Prediction.cs](https://github.com/FirstGearGames/FishNet/blob/4.7.5/Assets/FishNet/Runtime/Object/NetworkBehaviour/NetworkBehaviour.Prediction.cs), about 68 KB). Prediction is not on the Pro feature list ([Pro, Projects and Support](https://fish-networking.gitbook.io/docs/overview/readme/pro-projects-and-support)).
- Free prediction is under active work in 2026. For example, 4.7.3 "eliminated or significantly reduced wobble in local reconcile resimulations" ([4.7.3 release](https://github.com/FirstGearGames/FishNet/releases/tag/4.7.3)). The "ObserverManager Level of Detail" added in 4.7.0 also works with prediction reconciles, but it is the Pro-only Level of Detail feature ([4.7.0 release](https://github.com/FirstGearGames/FishNet/releases/tag/4.7.0), [Level of detail](https://fish-networking.gitbook.io/docs/guides/features/level-of-detail.md)).

**Lag compensation (Pro only)**
- "Fish-Networking Pro is required for raycast lag compensation. Over-time projectiles may use another approach and do not require Pro." ([Lag compensation: raycast](https://fish-networking.gitbook.io/docs/guides/features/lag-compensation/raycast.md)).
- Source fact: in the free repo, every `RollbackManager.Rollback(...)` and `Return()` method has an **empty body**. The API is there, but it does nothing in the free edition ([RollbackManager.cs at 4.7.5](https://github.com/FirstGearGames/FishNet/blob/4.7.5/Assets/FishNet/Runtime/Plugins/ColliderRollback/Scripts/RollbackManager.cs)).
- The free projectile approach works like this. The shooter spawns the projectile locally. The server and observers spawn it late and move it faster until it catches up. The passed time comes from the client's tick and is capped. Projectiles are plain GameObjects, not NetworkObjects ([Lag compensation: projectiles](https://fish-networking.gitbook.io/docs/guides/features/lag-compensation/projectiles.md)).
- The free edition does give us a usable tick base to build our own rewind on: clients send a `PreciseTick` with each fire RPC ([raycast page](https://fish-networking.gitbook.io/docs/guides/features/lag-compensation/raycast.md)).

**Interest management**
- The free source includes `ObserverManager` with Distance, Grid (with `HashGrid`), Scene, Match, OwnerOnly and HostOnly conditions ([Observing/Conditions at 4.7.5](https://github.com/FirstGearGames/FishNet/tree/4.7.5/Assets/FishNet/Runtime/Observing/Conditions)). The docs say the grid is "less accurate than using the Distance Condition" but gives "better performance" ([HashGrid](https://fish-networking.gitbook.io/docs/fishnet-building-blocks/components/managers/observermanager/hashgrid.md)).
- **Network level of detail** sends distant objects less often. It is a **Pro** feature ([Level of detail](https://fish-networking.gitbook.io/docs/guides/features/level-of-detail.md)).

**Multi-transport**
- **Multipass** "comes with FishNet by default". It runs several transports on one server, for example Tugboat (UDP) for desktop alongside Bayou for web ([Multipass](https://fish-networking.gitbook.io/docs/fishnet-building-blocks/transports/multipass.md)).

**Licence and cost**
- The free edition has "no restrictions for personal and commercial use" and no limit on concurrent users ([Legal restrictions](https://fish-networking.gitbook.io/docs/overview/readme/legal-restrictions)).
- **Pro** has six features that the free edition lacks: Lag Compensation, Level of Detail, Automatic Code Stripping, NetworkTransform Extrapolation, NetworkAnimator Synchronized Parameters, and the Yak offline transport ([Pro, Projects and Support](https://fish-networking.gitbook.io/docs/overview/readme/pro-projects-and-support)).
- **How you buy Pro:**
  - On the Asset Store it is a single purchase: €46, showing version 4.7.5R Pro on 2026-12-13. The listing says nothing about update terms ([Asset Store: FishNet Pro](https://assetstore.unity.com/packages/tools/network/fishnet-pro-networking-evolved-287711)).
  - On GitHub or Patreon it costs a one-time $10 for the first download, then $2/month for updates. GitHub also has a one-time $60 lifetime option (same Pro page).
- **What the Pro licence allows:** "Purchasers may distribute FishNet-Pro to their organization, or team of 20 or fewer members" ([4.7.5 licence, 3.b](https://github.com/FirstGearGames/FishNet/blob/4.7.5/LICENSE.md)). So the licence does not stop us using Pro. Our own rule 4 does: paid assets never enter git.

**Community and docs**
- The repo has about 2.1k stars and 245 forks. It was last pushed on 2026-12-11 (GitHub API, [repo](https://github.com/FirstGearGames/FishNet)).
- The Discord server has about 9.1k members: the listing showed 9,070 on 2026-12-13 ([Discord listing](https://discord.com/servers/firstgeargames-fish-networking-424284635074134018)).
- The docs publish an `llms.txt` index and a GitBook MCP endpoint, both aimed at AI tools ([llms.txt](https://fish-networking.gitbook.io/docs/llms.txt)).

### Option B: Netcode for GameObjects (NGO) 2.x + Unity Transport (UTP) 2.x

**Versions and Unity support**
- NGO now has two release lines. **2.x** requires Unity ≥ 6000.0. Its latest release is **2.14.0** (registry date 2026-11-10, GitHub release 2026-12-06), and it depends on `com.unity.transport` 2.6.0 ([Unity package registry](https://packages.unity.com/com.unity.netcode.gameobjects), [GitHub releases](https://github.com/Unity-Technologies/com.unity.netcode.gameobjects/releases)).
- **3.x** (3.0.0 on 2026-09-15, latest 3.3.0 on 2026-12-11) **requires Unity 6000.7** and makes Netcode for Entities a hard dependency. That pulls in Entities, Burst and Collections ([registry](https://packages.unity.com/com.unity.netcode.gameobjects), [NGO 3.0.0 announcement](https://discussions.unity.com/t/netcode-for-gameobjects-3-0-0-is-now-available/1736792/1)).
- Unity says it will keep supporting and backporting fixes to 2.x for Unity 6.6 and earlier "until their end of life" ([same announcement](https://discussions.unity.com/t/netcode-for-gameobjects-3-0-0-is-now-available/1736792/1)). On 6000.3 we would be on the **2.x maintenance line**.
- UTP latest is 2.7.5 (2026-11-06) ([registry](https://packages.unity.com/com.unity.transport)).
- Unity's own Web manual names NGO as the networking package for the Web platform ([Unity 6.3 Web networking](https://docs.unity.com/en-us/engine/6000.3/manual/platform-specific/webgl/develop/networking)).

**WebSockets (UTP)**
- WebGL players use `WebSocketNetworkInterface` by default. A server for WebGL clients must create its driver with the WebSocket interface. The client can target a path through `WithWebSocketParameters(path: ...)`. A page served over HTTPS must use WSS. Self-signed certificates are rejected. Unity lists "your own reverse proxy that performs TLS termination" as one option, alongside Unity Relay ([UTP 2.6: WebSockets](https://docs.unity3d.com/Packages/com.unity.transport@2.6/manual/websockets.html), [UTP 2.5](https://docs.unity3d.com/Packages/com.unity.transport@2.5/manual/websockets.html)).
- NGO's `UnityTransport` component has `UseWebSockets`, `UseEncryption`, `SetClientSecrets(serverCommonName, …)` and `SetServerSecrets(cert, key)`. A custom `INetworkStreamDriverConstructor` can change how the driver is built ([UnityTransport API 2.6](https://docs.unity3d.com/Packages/com.unity.netcode.gameobjects@2.6/api/Unity.Netcode.Transports.UTP.UnityTransport.html)).
- **Built-in WebSocket path, NGO 2.11.0 and later.** NGO 2.11.0 (2026-03-19) "Added a `WebSocketPath` field to `UnityTransport.ConnectionData` (which also shows up in the inspector…)". The field sets "the path clients will connect to and servers/hosts will listen on". So no custom driver constructor is needed ([NGO CHANGELOG at v2.14.0](https://github.com/Unity-Technologies/com.unity.netcode.gameobjects/blob/v2.14.0/com.unity.netcode.gameobjects/CHANGELOG.md)). In 2.14.0 the field is passed to `settings.WithWebSocketParameters(path: ConnectionData.WebSocketPath)` ([UnityTransport.cs at v2.14.0](https://github.com/Unity-Technologies/com.unity.netcode.gameobjects/blob/v2.14.0/com.unity.netcode.gameobjects/Runtime/Transports/UTP/UnityTransport.cs)). UTP says that "For servers, it will only allow connections made to the given path" ([UTP 2.6: WebSockets](https://docs.unity3d.com/Packages/com.unity.transport@2.6/manual/websockets.html)). So Caddy must forward `/play/<id>` unchanged, and each server must be started with its own path.
- Known issues from the forums:
  - Servers using **in-process TLS** for secure WebSockets started rejecting new clients after hours idle ("TLS handshake failed"). The only workaround in the thread is periodic restarts. Unity staff said they would file a bug (Jan to Mar 2025, NGO 1.11 / UTP 2.4) ([forum](https://discussions.unity.com/t/ngo-with-secure-websockets-stale-tls-connectinos/1581895)).
  - In a 2025 thread on encrypted WebSockets, one user's nginx reverse-proxy setup failed. The cause was never found, and Unity staff suggested dropping the proxy and using in-process TLS with CA-signed certificates. Another user in the same thread later found that their real problem was a closed port on their hosting fleet ([forum](https://discussions.unity.com/t/issues-setting-up-encrypted-websocket-connection-with-unity-transport/1620104)).
  - **Judgement:** Caddy-side TLS avoids the first issue because UTP would not do TLS itself. The second thread does not show that a reverse proxy fails with UTP. It only shows that there are few public success stories, for UTP and for Bayou alike.

**Prediction**
- "Netcode for GameObjects doesn't support full client-side prediction and reconciliation." It offers **client anticipation** instead: `AnticipatedNetworkVariable<T>`, `AnticipatedNetworkTransform`, `StaleDataHandling` and `Smooth()`. Anticipation is "a simplified model that lacks the full rollback-and-replay prediction loop" ([Latency and performance, NGO 2.7](https://docs.unity3d.com/Packages/com.unity.netcode.gameobjects@2.7/manual/latency-performance.html), [Client anticipation](https://docs.unity3d.com/Packages/com.unity.netcode.gameobjects@2.7/manual/advanced-topics/client-anticipation.html)).
- Unity's client anticipation page says: "Implementing a full, production-ready prediction loop is a complex topic and recommended for advanced users only" ([Client anticipation](https://docs.unity3d.com/Packages/com.unity.netcode.gameobjects@2.7/manual/advanced-topics/client-anticipation.html)). **We would write input buffering, replay and reconciliation ourselves.**

**Lag compensation**
- NGO 2.x has no lag compensation or server rewind feature. Its latency docs do not mention one ([Latency and performance](https://docs.unity3d.com/Packages/com.unity.netcode.gameobjects@2.7/manual/latency-performance.html)). Server rewind is documented only for Netcode for Entities ([N4E server rewind](https://docs.unity3d.com/Packages/com.unity.netcode@1.7/manual/server-rewind.html)). **We would write it ourselves**, as we would with free FishNet.

**Interest management**
- `NetworkObject.CheckObjectVisibility` is a callback that runs at spawn and when clients connect. To keep distance-based visibility up to date, our own code has to re-check it, for example every network tick. Hiding an object despawns it on that client ([Object visibility, NGO 2.13](https://docs.unity.cn/Packages/com.unity.netcode.gameobjects%402.13/manual/basics/object-visibility.html), [2.3.2](https://mp-docs.dl.it.unity3d.com/netcode/2.3.2/basics/object-visibility/)).
- There is no built-in spatial grid or send-rate level of detail.

**Multi-transport**
- UTP's `MultiNetworkDriver` lets one server accept UDP and WebSocket connections together ([MultiNetworkDriver API](https://docs.unity3d.com/Packages/com.unity.transport@2.5/api/Unity.Networking.Transport.MultiNetworkDriver.html)). I found no NGO `UnityTransport` setting that exposes it. **Judgement:** we would need a custom NGO transport for UDP + WS on one server.

**Licence**
- Free Unity package. There are no extra paid tiers for the features above.

**Community and docs**
- The repo has about 2.3k stars and was last pushed on 2026-12-11 (GitHub API, [repo](https://github.com/Unity-Technologies/com.unity.netcode.gameobjects)).
- The official Boss Room sample has about 2.0k stars and is still active ([Boss Room](https://github.com/Unity-Technologies/com.unity.multiplayer.samples.coop)). There are also Bitesize samples ([repo](https://github.com/Unity-Technologies/com.unity.multiplayer.samples.bitesize)).
- Docs are hosted on docs.unity3d.com.

### Option C (considered, deferred): Unity Netcode "GhostObjects" (NGO 3.x + Netcode for Entities 7.x)

- On 2026-11-05 Unity released "the first iteration of our GhostObject APIs" in Unity Netcode 7.2.0. They bring prediction, rollback, and Netcode for Entities features such as "server rewind (lag compensation)" to GameObjects. They need **Unity 6000.7+**. Relevancy and importance scaling exist at the Netcode for Entities (ECS) level. The planned work still includes "relevancy APIs on top of ECS APIs" for GameObjects, prediction error smoothing, character controller and collider support, object pooling, and in-scene placed objects ([GhostObjects announcement](https://discussions.unity.com/t/prediction-in-gameobject-netcode-ghostobjects-released/1741239/1), [GhostObjects docs 7.2](https://docs.unity3d.com/Packages/com.unity.netcode@7.2/manual/ghostobject/ghostobject.html)).
- Netcode for Entities lag compensation is built on Unity Physics `CollisionWorld` history ([PhysicsWorldHistorySingleton](https://docs.unity3d.com/Packages/com.unity.netcode@1.13/api/Unity.NetCode.PhysicsWorldHistorySingleton.html)). Our hitboxes would be built-in PhysX colliders.
- **Why deferred:**
  - It fails gate G1: it needs an engine upgrade to a 6.7 LTS that is four days old.
  - It is a first iteration. Its announcement does not mention WebGL. It lists GameObject-facing relevancy APIs and character-controller support as still to come.
- **Judgement:** this is the most important option to look at again, at the latest when we move to Unity 6.7 or 7.

### Not evaluated in depth

Mirror, PurrNet, Netick and Photon Fusion. The roadmap scoped the choice to FishNet vs NGO. Mirror uses the same SimpleWebTransport lineage as Bayou ([Bayou docs](https://fish-networking.gitbook.io/docs/fishnet-building-blocks/transports/bayou)). Fusion needs Photon's cloud and conflicts with self-hosting.

## 4. Comparison

### 4.1 Gates

| Gate | A: FishNet free + Bayou | B: NGO 2.x + UTP | C: GhostObjects |
|---|---|---|---|
| G1 Unity 6000.3 | Pass ([compat](https://fish-networking.gitbook.io/docs/overview/readme/features/unity-compatibility)) | Pass (2.x needs ≥ 6000.0, [registry](https://packages.unity.com/com.unity.netcode.gameobjects)) | **Fail** (6000.7+) |
| G2 WebGL wss via TLS proxy to a Linux server | Likely. Edgegap documents a container with edge TLS termination. A proxy plus a path needs a Bayou patch or port-per-server routing. Nothing shows Bayou 4.1.5 working with FishNet 4.7.x. **The spike must prove it.** | Likely. Unity documents reverse-proxy TLS termination, and NGO 2.11+ has `WebSocketPath`. **The spike should confirm it.** | n/a |
| G3 Committable to git | Pass. Pin commit `9de55ee`, which is Apache-2.0 (4.7.5 code). Bayou is MIT. Tag 4.7.5 would also pass: its custom licence allows modifying and using it for our game. **Pro fails** because of rule 4 (paid assets never enter git), not because of the Pro licence. | Pass | Pass |

### 4.2 Weighted scores

Scores run from 1 (poor) to 5 (excellent). The scores are **judgement** based on the facts in section 3.

| # | Requirement (weight) | A: FishNet free | Why | B: NGO 2.x | Why |
|---|---|---|---|---|---|
| R1 | WebSocket path quality (5) | 3 | Works in containers. Bayou has had no release for 15 months. It has no URL path and does not read `X-Forwarded-For`. Its jslib uses the deprecated `dynCall`, which breaks with WebAssembly 2023. It has not been shown to work with FishNet 4.7. A small MIT patch fixes the path and `dynCall`. | 4 | Official. Built-in `WebSocketPath` (NGO 2.11+), and reverse proxy documented. Few public proxy success stories. |
| R2 | Prediction + reconciliation (5) | 5 | Built in, free, demos for CharacterController and Rigidbody | 2 | Anticipation only. Full loop is ours to build. |
| R3 | Lag compensation (4) | 3 | Rollback is Pro-only, so we build hitbox rewind ourselves. Free `PreciseTick` and the projectile catch-up pattern help. | 2 | Nothing built in. We build tick alignment and rewind ourselves. |
| R4 | Interest management, 20 players + 150 zombies (4) | 4 | Distance and Grid conditions free. Send-rate LOD is Pro. | 2 | Per-object callback that we must re-check each tick. No grid or LOD. |
| R5 | Docs + AI-assisted development (4) | 3 | Focused docs on exactly our hard problems, `llms.txt` + MCP. Smaller corpus, and v3 to v4 API churn makes old snippets wrong. | 4 | Large official corpus, Boss Room. But the docs say prediction and lag compensation are not provided, so Claude has nothing to copy for those. NGO 1.x, 2.x and 3.x differences add noise. |
| R6 | Bandwidth / CPU (3) | 4 | Bandwidth about 3 to 4× lower in a 2023 community benchmark. The settings were not equalised: FishNet ran at 0.01 position precision. | 2 | Same benchmark: highest bandwidth at default settings (tied with Mirror) |
| R7 | Maintenance and longevity (3) | 3 | Steady 2026 releases and an active Discord. Small core team (bus-factor risk). Bayou idle. | 3 | Unity-backed, but on 6000.3 we sit on the 2.x maintenance line while Unity moves to 3.x / Unity Netcode |
| R8 | Multi-transport (2) | 4 | Multipass built in (Tugboat UDP + Bayou WS) | 2 | UTP can do it. NGO needs a custom transport. |
| R9 | Licence and cost (2) | 4 | Free edition is enough. Pinned `9de55ee` is Apache-2.0, so we must ship its NOTICE attribution. Pro conflicts with rule 4. | 5 | Free |
| | **Weighted total (max 160)** | **117** | | **91** | |

The R6 numbers come from a community benchmark run on Unity 2021.3 with FishNet 3.11.10 (Tugboat UDP) and NGO 1.2.0. Server-out bandwidth for the "Move Y / Move All Axis / Move Wander" scenarios was **62 / 103 / 145 kB/s for FishNet** vs **265 / 306 / 461 kB/s for NGO** ([results file, 2023-12-07](https://github.com/StinkySteak/unity-netcode-benchmark/blob/master/benchmark-result/bandwidth/07-12-2023.md), [README](https://github.com/StinkySteak/unity-netcode-benchmark)).

Caveats:
- **The settings were not equalised.** The FishNet run used position precision 0.01 and `TimeManager.OnTick`. NGO used `FixedUpdate()` at 20 Hz, and the results file notes an interpolation-from-origin issue for NGO (same file).
- **It is old.** The repo was last pushed in 2025-02, and it tests older major versions of both libraries.
- **It does not use WebSockets.**
- FishNet's own docs call its own benchmarks against Mirror "very old" ([Fish-Networking vs Mirror](https://fish-networking.gitbook.io/docs/overview/readme/features/performance/fish-networking-vs-mirror)).

**Treat it as a direction, not a number. The spike measures our own numbers.**

**Judgement on sensitivity.** Suppose we give NGO 5 on R1 and R5, and FishNet 2 on R1 and R5. FishNet still leads, 108 to 100. The scores are close in that case. What tips the result is R2: FishNet's prediction is built in, while with NGO we would write and maintain our own rollback-and-replay loop. That is the riskiest piece of netcode in a shooter.

## 5. Decision (Proposed)

**Use FishNet 4.7.x (free edition) as the netcode library. Use Bayou as the browser transport, behind Multipass so a UDP transport (Tugboat) can be added for desktop later. Build our own server-side lag compensation (hitbox history and rewind), instead of buying FishNet Pro.**

Details:
1. **Install.**
   - **FishNet:** add it as a UPM git dependency pinned to the Apache-2.0 relicence commit, which contains the 4.7.5 code: `https://github.com/FirstGearGames/FishNet.git?path=Assets/FishNet#9de55ee581bffffa08ae91f378b9bc0b08d518d8` ([package.json at 9de55ee](https://github.com/FirstGearGames/FishNet/blob/9de55ee581bffffa08ae91f378b9bc0b08d518d8/Assets/FishNet/package.json)). Move to the next release tag once FishNet publishes one after 2026-12-10.
   - Do **not** pin `#4.7.5`. It has the same code, but it is under the older custom licence (section 3).
   - Ship FishNet's `NOTICE` attribution with game builds, for example on a credits or licences screen. Apache-2.0 4(d) requires this.
   - **Bayou:** vendor 4.1.5 (MIT) as an embedded package under `client/Packages/`, keeping its LICENSE. Our small patch does three things:
     - (a) adds a client WebSocket path;
     - (b) replaces `dynCall` with `makeDynCall` in `SimpleWeb.jslib`, the same change as [Bayou PR #23](https://github.com/FirstGearGames/Bayou/pull/23);
     - (c) fixes `package.json` so its version and FishNet dependency match what we actually use.
   - Neither package goes under `Assets/ThirdParty/`.
   - Until patch (b) is in and verified, **"Target WebAssembly 2023" stays off** in the WebGL player settings, and so do WebAssembly.Table and BigInt.
2. **TLS.** Caddy terminates TLS.
   - **Server build:** Bayou's `SslConfiguration` is disabled. The server listens with plain `ws` on 7770.
   - **WebGL client:** `Use WSS` is on. Because Bayou has one shared port field, the client calls `SetPort(443)` at runtime, and it connects to `/play/<id>` through our path patch.
   - **Routing:** the Bayou server ignores the path, so Caddy can route by path without rewriting it.
   - **Real client IPs:** Caddy adds `X-Forwarded-For`, but Bayou does not read it. Until we patch that, the server sees Caddy's address for every player.
3. **Lag compensation.** We build it as a server-only `HitboxHistory`: a ring buffer of hitbox poses per tick, covering at least 250 ms at 30 Hz. It is keyed by FishNet `PreciseTick` minus the interpolation delay. Rewind, raycast, restore. Sniper projectiles are simulated on the server, tick by tick, against rewound hitboxes. FishNet's free catch-up pattern is used for visuals. **Judgement:** this is a few hundred lines of code that we fully understand and can test. It is also the most cheat-sensitive code in the game, so we should own it. It survives a library switch, while Pro's rollback would not.
4. **Interest management.** Use `ObserverManager` with `GridCondition`/`HashGrid` for zombies and loot, and `DistanceCondition` where accuracy matters. Zombie send rates come from our own AI LOD (roadmap Phase 6), not from Pro network LOD.
5. **FishNet Pro is not used.** If the owner buys it anyway, it must be handled like Synty: local only, git-ignored, never required to build or run the server. **Judgement:** that would break clean-clone and CI server builds, so I advise against it.
6. **Fallback if the spike fails.**
   - **If Bayou is the problem, patch Bayou first.** It is small, MIT-licensed, and we vendor it anyway.
   - **FishyUnityTransport is a weak second option.** It is an unmaintained pre-release (`2.0.0-pre.2`, 2025-04, built against UTP 1.3.1). It has **no WebSocket path setting**, so it would also need a patch: add `settings.WithWebSocketParameters(path: ...)` to its driver setup, or route one Caddy port per server. Nobody has shown it working with FishNet 4.7.x ([repo](https://github.com/ooonush/FishyUnityTransport)).
   - **The real fallback is NGO 2.x + UTP.** Use it if Bayou cannot be fixed in reasonable time, or if FishNet itself fails the spike criteria. Re-run the same spike and re-score.

## 6. Consequences

**Positive**
- Prediction and reconciliation (Phase 1) come from a maintained, documented system with demos, instead of a loop we write from scratch.
- Interest management for 150+ zombies is available in the free edition.
- One server build can serve web (Bayou) and desktop (Tugboat) through Multipass.
- Lag compensation is our code behind our interface, so it is testable in EditMode tests and independent of the library.

**Negative / risks**
- **Bayou maintenance risk.** No release since 2025-09 and only 32 stars. A known WebGL break with WebAssembly 2023 has been open since 2025-08, and its fix PR is unmerged. Nothing shows Bayou working with FishNet 4.7.x.
  - We take ownership of a small vendored fork: the path, `makeDynCall`, and maybe `X-Forwarded-For` so bans and rate limits see real client IPs instead of Caddy's.
  - Mitigation: patch Bayou ourselves first. Keep the transport choice behind our session interface. NGO 2.x + UTP is the real fallback; FishyUnityTransport is weak, see section 5, point 6.
- **WebGL build settings are limited.** "Target WebAssembly 2023", WebAssembly.Table and BigInt stay off until our `makeDynCall` patch is verified (spike M7). Verified in M7 (section 11): a `-wasm2023` build connects. The project default is still off; turning it on is a separate decision (browser support).
- **Licence pin.** We pin a commit (`9de55ee`), not a release tag, to get Apache-2.0. We move to a tag once FishNet releases one. The `NOTICE` attribution must ship with builds.
- **Bus factor.** FishNet is driven by a small core team. Mitigation: the pinned commit is Apache-2.0, so we can fork it. Abstraction (section 10) limits how far FishNet spreads.
- **AI-assistance noise.** Older FishNet snippets on the web (v1 to v3, the old prediction API) are wrong for v4. Mitigation: `client/CLAUDE.md` should tell Claude to use the pinned version's docs (`llms.txt`) and the in-repo Demos.
- **We own the lag compensation code.** It needs tests and a debug visualiser. FishNet's free ColliderRollback demo shows a visualiser idea ([Demos/ColliderRollback](https://github.com/FirstGearGames/FishNet/tree/4.7.5/Assets/FishNet/Demos/ColliderRollback)).
- **WebGL background tabs.** Browsers throttle timers in background tabs.
  - Bayou already sends its keep-alive ping from a Web Worker every 10 s (section 3), which helps.
  - Unity closed a background-tab connection issue as "Won't Fix" ([Unity issue tracker](https://issuetracker.unity.com/issues/22707/webgl-client-encounters-connection-errors-when-player-tab-runs-in-the-background)). That case was a WebGL player *hosting* a Relay session through the UGS-Wire package, which is not our setup.
  - **Judgement:** background throttling can still affect any WebSocket client. We need reconnect handling either way (Phase 1 item). Spike M7 tests it.
- **TCP head-of-line blocking.** Every browser option runs over WebSockets, which means TCP. One lost packet delays everything behind it until it is resent, so 1% loss gives worse stalls than over UDP. The roadmap's risk table already lists this. It applies equally to both options, and the M5 thresholds allow for it.

**Follow-up work (if accepted)**
- Run the spike (section 9) and record the results in this ADR. Then set Status to Accepted.
- Update `client/CLAUDE.md` with a netcode section: FishNet version, where Bayou lives, the "use llms.txt / Demos" rule, and the asmdef rule from section 10.
- Tick the roadmap's Phase 0 netcode item. Note in Phase 3 that lag compensation is custom.
- Infra: add a Caddy route for `/play/<id>` with WebSocket upgrade. Caddy's `reverse_proxy` handles the upgrade and adds `X-Forwarded-For`. Forward the path unchanged: Bayou ignores it, and a UTP server (the fallback) only accepts its own configured path.
- Add a revisit date for Option C. Triggers:
  - an engine upgrade to 6.7 LTS or Unity 7;
  - GhostObjects getting GameObject-facing relevancy APIs, character controller support and WebGL support;
  - Bayou breaking with a FishNet update;
  - no FishNet release for more than 6 months.

## 7. Facts vs judgement summary

| Claim | Type |
|---|---|
| FishNet free prediction exists. Raycast lag compensation is Pro-only, and the free RollbackManager is empty. | Fact (docs + source) |
| NGO 2.x has anticipation, not full prediction, and no lag compensation | Fact (Unity docs) |
| NGO 3.x / GhostObjects need Unity 6000.7 | Fact (registry + announcement) |
| Bayou has no URL path support and its last release was 2025-09-14 | Fact (source + GitHub) |
| Bayou's jslib uses deprecated `dynCall`. WebAssembly 2023 breaks it (open issue, unmerged fix). | Fact (source + issue tracker + Unity manual) |
| FishNet tag 4.7.5 uses a custom licence. Commit `9de55ee` (same code) is Apache-2.0. | Fact (GitHub source + commit history) |
| FishyUnityTransport has no WebSocket path setting and is a 2025 pre-release | Fact (source + GitHub) |
| UTP documents reverse-proxy TLS termination. NGO 2.11+ has a built-in `WebSocketPath`. | Fact (UTP docs, NGO changelog + source) |
| Bayou 4.1.5 works with FishNet 4.7.x | Unproven, to be checked in the spike (M1) |
| FishNet uses less bandwidth than NGO | Old benchmark (direction only) |
| Building our own rewind is better than buying Pro | Judgement |
| Caddy TLS termination + plain `ws` server works with Bayou | Judgement, to be proven in the spike |
| Scores in section 4.2 | Judgement |

## 8. Alternatives to the decision

- **NGO 2.x + UTP with our own prediction and our own rewind.** It has the best "official" WebSocket story, but we would build and maintain the hardest parts ourselves. We also start on a release line Unity is moving away from.
- **FishNet + Pro.** Rollback and LOD out of the box, but in conflict with rule 4 (see section 5, point 5).
- **Upgrade to Unity 6.7 LTS now and use GhostObjects.** It has the most features on paper, but it is a first iteration on a four-day-old LTS, with GameObject-facing relevancy APIs and character-controller support still planned. That is too early for our foundation.

## 9. Spike plan: confirming the decision in one day

**Goal:** prove gate G2 and measure R2, R3, R4 and R6 with our own numbers. The spike lives on a throwaway branch, `spike/netcode-fishnet`. Only the interfaces from section 10 and the measured results carry over to `main`.

### 9.1 What to build (Unity, about 5 hours)

1. **Packages.**
   - Add FishNet via the UPM git URL pinned to `9de55ee` (section 5, point 1).
   - Add Bayou 4.1.5 as an embedded package and patch it:
     - `ClientSocket` accepts a `Path`. This is a 3-line change: `UriBuilder.Path`.
     - `SimpleWeb.jslib` uses `makeDynCall` instead of `dynCall` (as in [PR #23](https://github.com/FirstGearGames/Bayou/pull/23)).
     - `package.json` gets its version and FishNet dependency corrected.
2. **Scene `Spike_Netcode`.**
   - A 400 × 400 m grey-box plane and a `NetworkManager`.
   - `TransportManager` → `Multipass` with `Bayou` (and `Tugboat`, to test multi-transport).
   - `TimeManager` at a 30 Hz tick (`NetworkTimings.ServerTickRate` in `client/Assets/Game/Scripts/Net/NetworkTimings.cs`).
   - `ObserverManager` with `GridCondition` (`HashGrid`) for zombies and `DistanceCondition` (80 m) for players.
3. **Player capsule.**
   - A `CharacterController` motor. Its movement step is a plain C# `PlayerMotorSimulation.Step(state, input, dt)`, called from a thin `[Replicate]`/`[Reconcile]` NetworkBehaviour.
   - Input: WASD, sprint and jump.
   - A debug HUD shows RTT, reconcile count, last correction distance, and bytes in and out per second.
4. **150 zombie dummies.** Server-spawned capsules that random-walk on the server, using a NetworkTransform, spread over the map. No AI.
5. **Hitscan test.**
   - The client sends `Fire(origin, dir, PreciseTick)`.
   - On the server, our `HitboxHistory` (16-tick ring buffer; `NetworkTimings.MaxLagCompensationSeconds` × `ServerTickRate` needs at least 8 ticks, so 16 leaves headroom) rewinds three capsule hitboxes (head, torso, legs) on each player, then raycasts and restores.
   - The server logs both the client-side hit result and the server result.
   - A test target bot strafes at 5 m/s at 30 m.
6. **Sniper projectile test (stretch).** One projectile type at 800 m/s with gravity. The server simulates it per tick, with a raycast per segment against the rewound hitboxes.
7. **Builds.**
   - WebGL: `Tools → Build → WebGL`, development off. That build is always Brotli with no decompression fallback (`BuildTools.ConfigureWebGL`), so Caddy must send `Content-Encoding: br` for the `.br` files (see the Caddyfile sketch below). Build once with "Target WebAssembly 2023" off (the project default) and once with it on, for M7.
   - **Linux Dedicated Server**: `Tools → Build → Linux Server`, or in batch mode `-executeMethod Game.DevTools.Editor.BuildTools.BuildLinuxServer [-devBuild]` (full command line in `BuildTools.cs`). Output: `client/Builds/LinuxServer/GameServer.x86_64`.

### 9.2 Environment (about 1 hour)

- `docker compose` on the PC (Docker Desktop) with two services:
  - **gameserver**: `ubuntu:24.04` + the Linux server build. Runs `-batchmode -nographics -port 7770`. Has `cap_add: [NET_ADMIN]` and `iproute2`, for `tc netem`.
  - **caddy**: `caddy:2`.
- Caddyfile sketch:

  ```
  play.localhost {
      tls internal
      handle /play/spike* {
          reverse_proxy gameserver:7770
      }
      handle {
          root * /srv/webgl
          # Brotli headers: copy the @br, @wasmbr, @jsbr and @databr blocks from infra/proxy/Caddyfile here.
          file_server
      }
  }
  ```

  For a local `wss` test, trust Caddy's internal root CA on the PC. Alternatively, run the `wss` leg on the VM with a real Let's Encrypt certificate (prerequisites under "Running parts on the VM" below). Browsers reject untrusted certificates ([UTP WebSockets](https://docs.unity3d.com/Packages/com.unity.transport@2.6/manual/websockets.html)).
- **Two WebGL clients:** two browser windows on the PC, in different browsers. Optional third client: a Windows build on Tugboat UDP through Multipass.
- **Latency and loss:** run `tc qdisc add dev eth0 root netem delay 100ms 10ms loss 1%` inside the gameserver container. This adds about 100 ms RTT and 1% loss.
  - Run every test at **0 ms / 0%** and at **100 ms / 1%**. Also run M5 at **100 ms / 0.1%**, which is closer to a normal home connection.
  - Use **150 ms** for the lag compensation test.
  - Because WebSockets run over TCP, 1% loss causes head-of-line stalls that UDP would not.
  - First check that `tc netem` works inside a Docker Desktop (WSL2) container. This was not verified while writing this ADR. If it does not work, run the gameserver container on the Linux VM instead.
- **Running parts on the VM** (the `wss` leg or the `tc netem` fallback). None of this is in place yet:
  - `infra/docker-compose.yml` has no gameserver service. Add a spike service (with `cap_add: [NET_ADMIN]`) that mounts `infra/gameserver/builds/current`, and a `/play/spike*` route in `infra/proxy/Caddyfile`. Upload the build with `infra/scripts/deploy-gameserver.ps1` (its first real deploy).
  - Today the proxy is published only on port 8000, plain HTTP, and the one.com panel firewall (the VM's only firewall) opens 8000 only to the owner's IP.
  - A real certificate needs a DNS name for `PUBLIC_HOST`, ports 80 and 443 opened in the one.com firewall and published on the proxy, `PUBLIC_HOST` passed to the proxy service's `environment:`, and the TLS site in `infra/proxy/Caddyfile` enabled. Done for the spike (section 11): an sslip.io name, ACME without an e-mail address.
  - If you reach the VM through an `ssh -L` tunnel instead, run the tunnel on the PC, never inside a VM shell. Started inside the VM with local port 8000 (`-L 8000:…`), it takes the proxy's port and the proxy cannot start.

### 9.3 What to measure and pass/fail criteria

Thresholds come from the roadmap's network targets where they exist. All other thresholds are **judgement**, so tune them before running.

| # | Measure | How | Pass |
|---|---|---|---|
| M1 | **Bayou + FishNet compile, then wss connect via Caddy to the Linux server** (G2) | First check that patched Bayou 4.1.5 compiles against the pinned FishNet in both the WebGL and the Linux Server build. Then 10 connects per browser through `wss://play.localhost/play/spike`. | Both builds compile with no errors. 10/10 connects succeed. Connect takes ≤ 3 s. No browser console errors. |
| M2 | **Reconnect** | Kill the tab, or toggle the network off and on | Client reconnects ≤ 5 s. Server cleans up the old connection. |
| M3 | **Bandwidth per client** | FishNet statistics plus `docker stats` NET I/O over 60 s, both clients moving, 150 zombies | ≤ 64 kbit/s down per client with interest management on (roadmap budget). Also record the number with interest management off, to see the saving. |
| M4 | **Server tick cost** | Timestamps in the server's tick loop, plus `docker stats` CPU and memory | Stable 30 Hz. p99 tick ≤ 10 ms with 2 clients and 150 zombies (judgement: one third of the 33 ms budget, leaving room for 20 players and AI). |
| M5 | **Prediction quality** | HUD reconcile log | At 0 ms: corrections < 1 mm. At 100 ms / 0.1%: mean correction < 5 cm, max < 50 cm, and no visible rubber-banding to a human tester. At 100 ms / 1%: record the values. Occasional TCP head-of-line stalls are expected, so judge only whether play stays usable. |
| M6 | **Lag compensation accuracy** | 100 shots at the strafing target at 150 ms RTT. Compare client result vs server result. | ≥ 95% of client-seen hits confirmed. ≤ 2% server hits that the client saw as misses. Rewind + raycast + restore < 0.2 ms per shot. |
| M7 | **WebGL behaviour** | Background the tab for 2 min, then bring it back. Compare build size with and without FishNet. Connect with the "Target WebAssembly 2023" build that uses the `makeDynCall` patch. | Client recovers (stays connected or reconnects cleanly). No server exceptions. Netcode adds ≤ 3 MB compressed. The WebAssembly 2023 build connects; if it does not, the setting stays off. |
| M8 | **Idle server** | Leave the server idle for at least 2 h (start in the morning), then connect | Connect succeeds. This covers the class of bug in the [NGO idle TLS thread](https://discussions.unity.com/t/ngo-with-secure-websockets-stale-tls-connectinos/1581895). |
| M9 | **Multi-transport** | Windows client on Tugboat UDP plus a WebGL client on Bayou, at the same time | Both see each other move |
| M10 | **AI-assisted development** (qualitative) | Claude implements the predicted motor and `HitboxHistory` from the docs and Demos | Works within 2 iterations. Write down which docs were needed. |

**Outcome rules**
- All of M1 to M6 pass → set the ADR to **Accepted** and attach the numbers.
- M1 fails because of Bayou, and our own Bayou patch does not fix it within half a day → treat it as a FishNet failure and go to the NGO rule below. FishyUnityTransport is an optional extra try only (section 5, point 6).
- M4 or M5 fail clearly → run the same spike on NGO 2.x + UTP. Budget 2 days, because prediction must be written for that option. Then re-score section 4.
- M7 to M10 failures are logged as risks. They do not block the decision.

### 9.4 Deliverables

- A "Spike results" section appended to this ADR: a table of M1 to M10 with the measured values, versions used, and the date.
- The interface assembly from section 10 merged to `main`. Spike scenes and scripts stay on the spike branch.

## 10. Keeping the library behind our own interfaces

**Rule:** only assemblies named `Game.Net.FishNet*` may reference `FishNet.Runtime` or Bayou. Gameplay assemblies (`Player`, `Weapons`, `Inventory`, `Zombies`, `UI`) reference `Game.Net` only, as they already do.

**Assembly layout** (under `client/Assets/Game/Scripts/Net/`):

```
Net/               Game.Net.asmdef                 (exists; no netcode-library references; interfaces + plain structs + NetworkTimings)
Net/FishNet/       Game.Net.FishNet.asmdef         (adapters; references FishNet.Runtime, Bayou, Game.Net)
Net/Server/        Game.Net.Server.asmdef          (UNITY_SERVER-only: HitboxHistory, hit validation; references Game.Net only)
```

**Interface sketch.** Names are illustrative. They will be finalised in Phase 1.

```csharp
namespace Game.Net
{
    public enum NetRole { Offline, Client, Server }

    /// Connection lifecycle + clock. One per process.
    public interface INetworkSession
    {
        NetRole Role { get; }
        bool IsConnected { get; }
        int LocalClientId { get; }
        INetworkClock Clock { get; }
        event System.Action<int> ClientConnected;     // server side
        event System.Action<int> ClientDisconnected;  // server side
        event System.Action<DisconnectReason> Disconnected; // client side
        void StartServer(ServerStartOptions options);           // port, max players, transports
        void Connect(System.Uri endpoint, string joinTicket);   // e.g. wss://host/play/42
        void Shutdown();
    }

    public interface INetworkClock
    {
        uint Tick { get; }                 // current simulation tick
        float TickDelta { get; }           // 1 / 30
        double RttSeconds { get; }
        NetTick ToNetTick();               // tick + fraction, sent with fire requests
    }

    public readonly struct NetTick { public readonly uint Tick; public readonly float Fraction; /* ctor */ }

    /// Server-only lag compensation. Implemented by us, not by the library.
    public interface ILagCompensator
    {
        void RecordTick(uint tick);                                       // call after server simulation
        RewindScope Rewind(int shooterClientId, NetTick clientViewTick);  // using(...) restores on Dispose
    }

    /// Distance/grid relevance; adapter maps it to FishNet ObserverConditions.
    public interface IInterestPolicy
    {
        float RelevanceRadius(NetEntityKind kind);    // Player, Zombie, Loot
    }

    /// Feeds the F3 net debug overlay (roadmap Phase 1).
    public interface INetStats
    {
        double RttSeconds { get; }
        float PacketLoss { get; }
        int BytesInPerSecond { get; }
        int BytesOutPerSecond { get; }
        float LastPredictionErrorMeters { get; }
    }
}
```

**Where the abstraction stops (be honest about it).** FishNet's prediction is driven by `[Replicate]`/`[Reconcile]` methods on a `NetworkBehaviour` ([docs](https://fish-networking.gitbook.io/docs/guides/features/prediction/creating-code/controlling-an-object.md)). Spawning uses FishNet `NetworkObject`s. Those cannot hide behind a C# interface without losing what the library offers. We limit the damage this way:
- **Simulation is plain C#.** Examples: `PlayerMotorSimulation.Step(in MotorState, in PlayerInput, float dt) → MotorState` and `ProjectileSimulation.Step(...)`. They do not depend on the network and are unit-tested in EditMode.
- **Network behaviours are thin adapters** in `Game.Net.FishNet`. For example, `FishNetPredictedMotor` only moves `PlayerInput` and `MotorState` between FishNet and the simulation.
- **Input and state structs** (`PlayerInput`, `MotorState`, `FireRequest`) live in `Game.Net`. The adapter wraps them in FishNet's `IReplicateData`/`IReconcileData`.
- **Server authority code** depends only on `INetworkSession`, `ILagCompensator` and the plain structs. That covers hit validation, loot rolls and inventory requests forwarded to the API.
- **Checked automatically:** an EditMode test fails if any asmdef outside `Game.Net.FishNet*` references `FishNet.Runtime`. Claude can run it via MCP.

**Judgement:** with this layout, switching to NGO or GhostObjects later would mean rewriting `Game.Net.FishNet` (adapters, spawning, transport config). Gameplay, simulation and lag compensation would not change.

---

## 11. Spike results (2026-12-13)

**Result: M1 to M6 pass, so the outcome rule in section 9.3 says Accepted.** Setting the status is the owner's call. M7 to M10 pass, with the caveats in the table. The first M6 run failed (74%) because of how we drew remote players, not because of FishNet. The redesign is described below the table.

**Versions and setup**
- Unity 6000.3.13f1 (Mono Linux server, WebGL with Brotli). FishNet 4.7.5 code at commit `9de55ee` (Apache-2.0). Bayou `4.1.5-zgz.2` (vendored, patches a-d in its `CHANGELOG.txt`), behind Multipass with Tugboat. Tick rate 30 Hz.
- Server: the one.com VM (Ubuntu 26.04.1, 4 vCPU, 8 GB), Docker Compose project `zgz`, Caddy v2.11.9 with a Let's Encrypt certificate for an sslip.io name, `wss://<PUBLIC_HOST>/play/1` → `gameserver-1:7770`. `tc netem` runs inside the game-server container (`cap_add: NET_ADMIN`). It delays only the server's outgoing packets, yet the bots' RTT reads well above netem delay + the real path (medians: 40 ms without netem, about 210 ms at 100 ms, 227 ms at 120 ms).
- Clients: the WebGL build in a Chromium browser (the Claude desktop app's browser pane) and headless bots (`-bot`, the Linux build) in WSL on the owner's PC. Both used the real internet path to the VM (bot RTT without netem 20-73 ms, median 40 ms). The server ran `-dummies 150` (server-owned walkers standing in for zombies) for M3/M4.
- Branch `feat/net-phase1`; the final measurements use commit `6df9400`.

| # | Measured | Result |
|---|---|---|
| M1 | Both builds compile (WebGL, Linux server, also Windows). Every browser load connected over `wss` through Caddy (6 loads, no console errors apart from Unity's shader-support logs); 64 bot connects over `wss` in the saved logs, none failed. Connect to spawn on the server: about 0.1-2 s. A scripted 10-connect browser loop was not run. | **Pass** |
| M2 | The browser client reconnected after 1 attempt (about 1 s) when the game server restarted. The server logs every disconnect and despawns that client's player. | **Pass** |
| M3 | 2 clients + 150 dummies: about 7 kB/s = 58 kbit/s payload per client (server count, median; up to 70 kbit/s) (first build). 20 players (spawned in four groups around the (±40, ±40) corners) plus 150 dummies (each client saw a median of 6 other players, at most 15, and about 24 dummies): p50 75 kbit/s, max 98 kbit/s payload per client (the first build: 150-300 kbit/s). Player states alone (least-squares fit from a local 8-bot run with no dummies, mean 2.6 other players in view): 259 B/s per visible player + about 1.6 kB/s base, so an estimated 52 kbit/s with 19 other players in view. That density was not measured. The number with interest management off was not measured (there is no switch for it). | **Pass** for players. The dummies (FishNet `NetworkTransform`) add about 1.7 kbit/s each in view (fit from the 20-player run): zombie replication needs its own budget (Phase 6). |
| M4 | 2 clients + 150 dummies (first build): tick p50 0.9 ms, p99 1.2-2.1 ms. 20 players + 150 dummies: steady 30.0 ticks/s, tick p50 1.9 ms, p99 2.4-3.6 ms, max 4.3 ms, about 18% of one core (16-22%), 96 MiB. | **Pass** |
| M5 | 100 ms ±10 ms with 0.1% loss and with 1% loss (3 bots, 75 s each, bot RTT 160-287 ms (median 207-213 ms)): 0 corrections, including the spawn. At 0 ms: no corrections while players do not touch, apart from one 0.11 m correction at spawn. When two players touch, the client collides with the other player drawn about 100 ms + RTT/2 in the past, and the server with its current position: in the 20-player run 8 of 19 bots had 71 corrections. Of the 48 logged (a bot logs only its first 10), 47 had another player within 3 m; the other was a 0.11 m correction at spawn with no player near. Corrections reached 0.83 m; once 1.5 m in an earlier local run (pre-redesign build, 150 ms delay proxy) when two bots spawned touching. In the M6 run at 120 ms (6 bots firing), 3 bots also had single-tick corrections without contact (0.150, 0.167 and 0.233 m: one tick at walk, strafe and sprint speed), which points to the server running a tick without that client's input. No human tester judged rubber-banding. | **Pass** at 100 ms without contact. Contact corrections need a gameplay decision: no player-vs-player collision, or accept them. The single-tick corrections at 120 ms need a look (see below). |
| M6 | Netem 120 ms (bot RTT 200-267 ms, median 227 ms, above the 150 ms target), 6 bots, one strafing at 5 m/s, 90 s: 95 of 95 client hits confirmed (100%), 0 server-only hits, drawn vs rewound pose 0.000 m. Rewind + raycast + restore p50 9.8 µs, p99 88 µs, max 307 µs (one spike). 20 players at 0 ms: 715 of 715 confirmed, 0 server-only, p99 72 µs. Before the redesign: 74% confirmed, 13 server-only. 9 shots of two bots (7 and 2) were rejected by our 3 m shot-origin sanity check (follow-up below). | **Pass** (the rewind max exceeded 0.2 ms once; p99 is well under it) |
| M7 | Hidden tab: in the browser pane the tab stayed connected for 2 min 41 s in the background and came back without a reconnect. A hidden tab in desktop Chrome was not tested; there the main loop stops and the documented behaviour is a kick after 60 s and an automatic reconnect. Size: the WebGL download grew from 12.85 MB (Phase 0) to 14.36 MB compressed, +1.50 MB for FishNet, Bayou and our netcode. WebAssembly 2023: the `-wasm2023` build connects and plays; its generated JS calls the Bayou callbacks through `getWasmTableEntry` (patch b works); it is 0.2 MB smaller. Unity's WebAssembly 2023 switch also turns on WebAssembly.Table and BigInt, whatever their own settings say. No server exceptions apart from SimpleWebTransport's caught shutdown noise (`ThreadInterruptedException`/`IOException`/`ObjectDisposedException` in `SendLoop` when many clients disconnect at once). | **Pass** (Chrome hidden tab not tested) |
| M8 | The server process had run 3 h 05 min. A strict 2 h idle period was not possible: the public URL was visited by crawlers from cloud IP ranges (15:47 and 16:58 UTC, a few seconds each), so the longest idle stretch was 71 min. A bot connected at once afterwards. TLS ends in Caddy, so the NGO bug class (stale TLS inside the transport) does not apply to this setup. | **Pass** |
| M9 | Locally (Linux server build in WSL; the VM does not publish UDP 7771): a Windows client on Tugboat UDP and a client on Bayou at the same time. Each sees the other while within 80 m, and they hit each other (7 of 7 confirmed, both directions). A headless Bayou bot stood in for the WebGL client; WebGL on Bayou is covered by M1. | **Pass** |
| M10 | Claude wrote the predicted motor, `HitboxHistory` and the bots from the docs. Two iterations: the first failed M6, the second passed; three review rounds found 12 real defects, all fixed. What was needed: the FishNet source more than the gitbook docs (`NetworkBehaviour.Prediction.cs` for state forwarding and `ReplicateDefaultData`, `Packets.GetPacketLength` for unreliable RPCs, `TransportManager` for split messages, `BroadcastsSerializers`). | **Pass** |

**Design changes the spike forced (now in `client/CLAUDE.md`)**
- **Remote players are not predicted.** With FishNet state forwarding on, every client replayed other players' forwarded inputs past the newest server state, so it drew them at positions that matched no server tick. That made lag compensation inaccurate (M6 at 74%). State forwarding is now off: only the owner predicts. The server sends each client, every tick, one unreliable broadcast with the states of the players it observes (quantized to 1/128 m, about 9 bytes per player). Clients draw them interpolated 3 ticks (100 ms) behind the newest received tick, at one shared view time, never extrapolated.
- **Shots carry the exact view time** (`Tick` + `Alpha`). The server blends the same two recorded ticks with the same quantized values, so client and server poses are bit-identical. It only lets a shot hit players whose states it sent to the shooter and the shooter acknowledged as drawn.
- **The rewind window is per shooter:** its server-measured round trip (capped at 8 ticks, 250 ms rounded up to 267 ms) + 3 ticks interpolation + 3 ticks alignment, at most 14 ticks (467 ms). Section 1 said "up to 250 ms" (section 5, point 3: "covering at least 250 ms"); the 250 ms now applies to the network part only.
- **Spawn:** the server holds a new remote player at its spawn state until its first input has run. Otherwise FishNet simulates "no input" ticks under the client's tick, which caused a 0.45-0.6 m correction at every spawn.
- **Player states go every tick (30 Hz), not at the roadmap's 20 Hz snapshot rate:** interpolation and the sent-state filter assume consecutive ticks.

**Follow-ups found by the spike**
- **Player-vs-player collision** (M5): decide whether players collide with each other. Without it, contact corrections disappear. Needs an ADR when Phase 2 builds the real character.
- **Single-tick corrections and shot-origin rejections at 120 ms** (M5, M6): both appeared in the same run and both fit a server that is sometimes short of a client's inputs. Check FishNet's server input buffer (queued inputs) under real-network jitter. Then the shot-origin check: the server compares a shot's origin with the shooter's current server position. When the server is short of that client's inputs (a stalled client or a burst of late inputs), the shooter's server position lags and honest shots fail the 3 m check. Validate the origin at the tick the shot was fired, through the input stream, when Phase 3 replaces debug fire with weapons.
- **Bandwidth with crowds** (M3): zombies need cheaper replication than `NetworkTransform` at 30 Hz before 150 zombies and 20 players share one area (Phase 6).
- **Chrome hidden tab** (M7): check it once in desktop Chrome.
- **The public URL is crawled:** game servers on a public name get visitors within hours. The server-registry and anti-cheat work (Phases 9-10) should expect that.

---

## Sources (accessed 2026-12-13)

FishNet: [releases](https://github.com/FirstGearGames/FishNet/releases) · [Unity compatibility](https://fish-networking.gitbook.io/docs/overview/readme/features/unity-compatibility) · [Pro, Projects and Support](https://fish-networking.gitbook.io/docs/overview/readme/pro-projects-and-support) · [Legal restrictions](https://fish-networking.gitbook.io/docs/overview/readme/legal-restrictions) · [Lag compensation: raycast](https://fish-networking.gitbook.io/docs/guides/features/lag-compensation/raycast.md) · [Lag compensation: projectiles](https://fish-networking.gitbook.io/docs/guides/features/lag-compensation/projectiles.md) · [Prediction: controlling an object](https://fish-networking.gitbook.io/docs/guides/features/prediction/creating-code/controlling-an-object.md) · [Level of detail](https://fish-networking.gitbook.io/docs/guides/features/level-of-detail.md) · [HashGrid](https://fish-networking.gitbook.io/docs/fishnet-building-blocks/components/managers/observermanager/hashgrid.md) · [Multipass](https://fish-networking.gitbook.io/docs/fishnet-building-blocks/transports/multipass.md) · [Bayou](https://fish-networking.gitbook.io/docs/fishnet-building-blocks/transports/bayou) · [FishyUnityTransport](https://fish-networking.gitbook.io/docs/fishnet-building-blocks/transports/fishyunitytransport.md) · [llms.txt](https://fish-networking.gitbook.io/docs/llms.txt) · [Fish-Networking vs Mirror](https://fish-networking.gitbook.io/docs/overview/readme/features/performance/fish-networking-vs-mirror) · [Installing](https://fish-networking.gitbook.io/docs/tutorials/getting-started/installing-fish-networking.md) · [4.7.0 release](https://github.com/FirstGearGames/FishNet/releases/tag/4.7.0) · [4.7.3 release](https://github.com/FirstGearGames/FishNet/releases/tag/4.7.3) · [LICENSE.md @4.7.5](https://github.com/FirstGearGames/FishNet/blob/4.7.5/LICENSE.md) · [relicence commit 9de55ee](https://github.com/FirstGearGames/FishNet/commit/9de55ee581bffffa08ae91f378b9bc0b08d518d8) · [LICENSE.md @9de55ee](https://github.com/FirstGearGames/FishNet/blob/9de55ee581bffffa08ae91f378b9bc0b08d518d8/LICENSE.md) · [NOTICE @9de55ee](https://github.com/FirstGearGames/FishNet/blob/9de55ee581bffffa08ae91f378b9bc0b08d518d8/NOTICE) · [RollbackManager.cs @4.7.5](https://github.com/FirstGearGames/FishNet/blob/4.7.5/Assets/FishNet/Runtime/Plugins/ColliderRollback/Scripts/RollbackManager.cs) · [package.json @4.7.5](https://github.com/FirstGearGames/FishNet/blob/4.7.5/Assets/FishNet/package.json) · [Bayou releases](https://github.com/FirstGearGames/Bayou/releases) · [Bayou ClientSocket.cs](https://github.com/FirstGearGames/Bayou/blob/c98af7b7d2507e2c8f285f1a6cd44915eb04a662/FishNet/Plugins/Bayou/Core/ClientSocket.cs) · [Bayou ServerHandshake.cs](https://github.com/FirstGearGames/Bayou/blob/c98af7b7d2507e2c8f285f1a6cd44915eb04a662/FishNet/Plugins/Bayou/SimpleWebTransport/Server/ServerHandshake.cs) · [Bayou.cs](https://github.com/FirstGearGames/Bayou/blob/c98af7b7d2507e2c8f285f1a6cd44915eb04a662/FishNet/Plugins/Bayou/Bayou.cs) · [Bayou SimpleWeb.jslib](https://github.com/FirstGearGames/Bayou/blob/c98af7b7d2507e2c8f285f1a6cd44915eb04a662/FishNet/Plugins/Bayou/SimpleWebTransport/Client/Webgl/plugin/SimpleWeb.jslib) · [Bayou package.json](https://github.com/FirstGearGames/Bayou/blob/c98af7b7d2507e2c8f285f1a6cd44915eb04a662/FishNet/Plugins/Bayou/package.json) · [Bayou issue #20](https://github.com/FirstGearGames/Bayou/issues/20) · [Bayou PR #23](https://github.com/FirstGearGames/Bayou/pull/23) · [FishyUnityTransport repo](https://github.com/ooonush/FishyUnityTransport) · [FishyUnityTransport UnityTransport.cs](https://github.com/ooonush/FishyUnityTransport/blob/master/Assets/FishNet/Plugins/FishyUnityTransport/UnityTransport.cs) · [PlayFlow WebGL hosting](https://fish-networking.gitbook.io/docs/guides/server-hosting/services/playflow-cloud/easy-webgl-hosting-with-playflow) · [Edgegap FishNet WebGL](https://docs.edgegap.com/docs/sample-projects/fishnet-webgl) · [Asset Store: FishNet Pro](https://assetstore.unity.com/packages/tools/network/fishnet-pro-networking-evolved-287711) · [Discord listing](https://discord.com/servers/firstgeargames-fish-networking-424284635074134018)

Unity: [NGO package registry](https://packages.unity.com/com.unity.netcode.gameobjects) · [UTP package registry](https://packages.unity.com/com.unity.transport) · [NGO releases](https://github.com/Unity-Technologies/com.unity.netcode.gameobjects/releases) · [NGO 3.0.0 announcement](https://discussions.unity.com/t/netcode-for-gameobjects-3-0-0-is-now-available/1736792/1) · [GhostObjects announcement](https://discussions.unity.com/t/prediction-in-gameobject-netcode-ghostobjects-released/1741239/1) · [GhostObjects docs 7.2](https://docs.unity3d.com/Packages/com.unity.netcode@7.2/manual/ghostobject/ghostobject.html) · [NGO latency and performance](https://docs.unity3d.com/Packages/com.unity.netcode.gameobjects@2.7/manual/latency-performance.html) · [NGO client anticipation](https://docs.unity3d.com/Packages/com.unity.netcode.gameobjects@2.7/manual/advanced-topics/client-anticipation.html) · [NGO object visibility 2.13](https://docs.unity.cn/Packages/com.unity.netcode.gameobjects%402.13/manual/basics/object-visibility.html) · [UnityTransport API 2.6](https://docs.unity3d.com/Packages/com.unity.netcode.gameobjects@2.6/api/Unity.Netcode.Transports.UTP.UnityTransport.html) · [NGO CHANGELOG @v2.14.0](https://github.com/Unity-Technologies/com.unity.netcode.gameobjects/blob/v2.14.0/com.unity.netcode.gameobjects/CHANGELOG.md) · [NGO UnityTransport.cs @v2.14.0](https://github.com/Unity-Technologies/com.unity.netcode.gameobjects/blob/v2.14.0/com.unity.netcode.gameobjects/Runtime/Transports/UTP/UnityTransport.cs) · [Unity 6.3: deprecated browser interaction code](https://docs.unity.com/en-us/engine/6000.3/manual/platform-specific/webgl/develop/interactingwithbrowserscripting/web-interacting-browser-deprecated) · [UTP 2.6 WebSockets](https://docs.unity3d.com/Packages/com.unity.transport@2.6/manual/websockets.html) · [UTP MultiNetworkDriver](https://docs.unity3d.com/Packages/com.unity.transport@2.5/api/Unity.Networking.Transport.MultiNetworkDriver.html) · [N4E server rewind](https://docs.unity3d.com/Packages/com.unity.netcode@1.7/manual/server-rewind.html) · [PhysicsWorldHistorySingleton](https://docs.unity3d.com/Packages/com.unity.netcode@1.13/api/Unity.NetCode.PhysicsWorldHistorySingleton.html) · [Unity 6.3 Web networking](https://docs.unity.com/en-us/engine/6000.3/manual/platform-specific/webgl/develop/networking) · [Unity 6 support](https://unity.com/releases/unity-6/support) · [Unity 6.7 LTS blog](https://unity.com/blog/unity-6.7-lts-is-now-available) · [Forum: NGO idle TLS](https://discussions.unity.com/t/ngo-with-secure-websockets-stale-tls-connectinos/1581895) · [Forum: UTP encrypted WebSockets](https://discussions.unity.com/t/issues-setting-up-encrypted-websocket-connection-with-unity-transport/1620104) · [Issue tracker: WebGL background tab](https://issuetracker.unity.com/issues/22707/webgl-client-encounters-connection-errors-when-player-tab-runs-in-the-background) · [Boss Room](https://github.com/Unity-Technologies/com.unity.multiplayer.samples.coop) · [Bitesize samples](https://github.com/Unity-Technologies/com.unity.multiplayer.samples.bitesize)

Community benchmark: [unity-netcode-benchmark](https://github.com/StinkySteak/unity-netcode-benchmark) · [bandwidth results 2023-12-07](https://github.com/StinkySteak/unity-netcode-benchmark/blob/master/benchmark-result/bandwidth/07-12-2023.md)
