# Wave 3: zones, all missions, weapon parts, settings, and a door for a closed test

Planned 2026-12-23 by the lead session, which alone edits this file. Base branch for every thread: `test/wave-3` (= `main` at 4638c3c plus this file and the hooks below). It follows [the next wave](next-wave.md); the closed files of [the master plan](master-plan.md) still count, except where this file says otherwise.

**State (2026-12-23, evening):** all six threads of round 1 are done and combined with the hooks of round 2. Of round 2, fair-play (ADR 042), publish (ADR 040), mission-progress (ADR 039), reports (ADR 041), rehearsal (ADR 043) and special-zombies (ADR 038) are combined too, so all of round 2 is in, and so is the first stage of weather (ADR 044, off by default). See [Result](#result) at the end. What the rehearsal found is fixed: after an outage `SaveLink` sends what waited in batches of 250. How sure this is: four studies read the code and the plan checked the files it splits. Nothing was built or measured for it, and proposed limits are first guesses.

## What the owner asked for

On 2026-12-23: "do the next up and bigger actions". That is the table "After this wave" in next-wave.md plus the open roadmap items of Phases 3, 6, 9 and 10. It is no yes for `main`, for going online or for touching the live server.

Still true from the last wave: highly optimized, but not at much cost to how the game plays. How weapons feel, zombies near the player and hit results are not given up. Missions work first and are polished after the owner has played them. Better tools in Unity.

## Round 1

Six threads side by side. No file belongs to two of them.

| # | Thread | Work | ADR | Ports ws/udp | API / database | Owns (nobody else edits these) |
|---|---|---|---|---|---|---|
| 1 | `zombie-zones` | Zombie Spawn Editor | 032 | 7900 / 7901 | | `Zombies/` (without `ZombieLookSettings`, `ZombieViews`), `Net/FishNet.Zombies/`, `Net/Crowd/`, `Content/Zombies/`, `tools/zombie-load.*` |
| 2 | `missions-3` | 18 of the other 19 missions | 033 | 7910 / 7911 | | `Missions/`, `Net/FishNet.Missions/`, `Content/Missions/`, `MapUI/`, `SafeZone/UI/` |
| 3 | `weapon-parts` | ADR 031 part 2; first the dead Hunter's weapon | 034 | 7920 / 7921 | 5220 / 55520 | `Inventory/`, `Persistence/`, `Trade/`, `Weapons/`, `Net/Combat/`, `Net/FishNet/`: `FishNetInventory`, `FishNetBootstrap`, `FishNetPlayerCombat`, `FishNetPredictedMotor*`; `Player/`: `PlayerWeaponView`, `AttachmentLooks`, `PlayerAudio`, `CombatFx`, `ShotFx`; `UI/`: `InventoryScreen*`, `InventoryActions`, `FieldKitView`, `ScopeHud`; `DevTools/Editor/`: `Starter*Generator`, `AttachmentLocalLook`, `LocalHudSetup`, `WeaponVisualsGenerator`; `Content/`: `Weapons`, `Attachments`, `Items`, `LootTables`; backend `GameServers/`: `JournalEntry`, `JournalReplay`, `JournalService`, `ItemMapping`, `RunService`; backend `Stash/` |
| 4 | `client-menu` | Settings, server choice, invite field | 035 | 7930 / 7931 | 5230 / 55530 | `UI/`: `AccountMenu*`, `MenuText`, `UiKit`, `UiTextField`, `NetConnectPanel`; `Account/`; `Social/SocialClient`; `Core/GameAudio*`; `Player/`: `ThirdPersonCameraRig`, `ScreenFx`; `Zombies/ZombieLookSettings`, `Zombies/ZombieViews`; `DevTools/Bench*` |
| 5 | `server-ops` | Flood guard, player cap, invite code, server list, the server's own numbers | 036 | 7940 / 7941 | 5240 / 55540 | `Net/FishNet/`: `FishNetServerStats`, `FishNetCountingMultipass`; backend `Accounts/`, `Auth/`, `Http/`, `Ops/`, `GameServers/GameServerEndpoints`, `GameServers/ServerListEndpoints`, `GameServers/ServerStatusEndpoints`, `appsettings*.json`; `infra/` (without `README.md`, `CLAUDE.md`) |
| 6 | `firing-range` | Targets, damage and time to kill, recoil trace | 037 | 7950 / 7951 | | `DevTools/Editor/WeaponCreator/`, new `DevTools/FiringRange*` |

**Who does it:** the sessions of the last wave go on, each in its own worktree, which has the import cache already (six new copies would not fit on the disk). `zombie-server` does 1, `missions-2` 2, `hunter-look` 3, `web-speed` 4, `zombie-looks` 5, `content-tools` 6. Each makes a new branch `wave3/<thread>` from `test/wave-3`.

Paths are under `client/Assets/Game/Scripts/` unless they say otherwise (`Content/` = `client/Assets/Game/Content/`, backend = `backend/Api/`). Each thread also owns the tests of its own code, one ADR, and new files beside its own. **Everything not listed is the lead's: ask by message.**

### What the lead adds before round 1 starts

One commit on `test/wave-3`. Everything is empty or switched off by default, so the game plays as before.

1. `Net/JoinRefusal.cs`: `ServerFull = 10`. An older page already treats numbers above `Kicked` as "try again".
2. `Net/FishNet/FishNetJoin.cs` with `PlayerServices.JoinGate` (`Net/Players/PlayerServices.cs`): a function (client id, identity) that gives a `JoinRefusal`. Asked in `Finish` when the answer would be yes and before `Directory.Join`; a no also calls `Items.ForgetClient`. Empty = everybody gets in.
3. `Net/FishNet/FishNetSession.cs`: an event `ServerStarting` (with the start options) in `StartServer`, after the ports are set and before the connection starts, so the guard can set the transports' largest number of clients.
4. `Net/Crowd/CrowdServices.cs`: `int Alive => 0` on `ICrowdServer`, answered by `FishNetZombies`. New members get a default body, so the range's own crowd keeps compiling.
5. `shared/Contracts`, additions only: `attachments` on `ItemStateDto` and `ItemDto` (one text: item ids with commas, in the order of their places; empty = none, null = not known, what is stored stays; Unity's `JsonUtility` never sends null, so every build with the field must fill it), `ItemReasons.Fit` and `Unfit`; `Servers/ServerListMessages.cs`; `GameServer/ServerStatusMessages.cs`; the routes `GET /api/servers` and `POST /api/gameserver/runs/{id}/status`; an optional `invite` field for registering; error codes `invite_needed` and `invite_wrong`.
6. Database, one migration `WeaponParts`: a text column for the parts on `item_instances`, before and after on `item_audit`, with `AppDbContext` and the entities. No other migration in round 1.
7. `backend/Api/Program.cs`: calls to empty methods for the server list (player group), the status (server group) and request times. `server-ops` fills them: `GameServers/ServerListEndpoints.cs`, `GameServers/ServerStatusEndpoints.cs` (with its services), `Ops/RequestTimes.cs`.

Not needed: `GameHud` (it reads the magazine from the loadout's settings, which will hold the parts), `LaunchOptions` (guard and range read their options in a class of their own, as `MissionLaunchOptions` does), `FishNetPlayerSpawner`, `DamageService`, `MapInfo`, `LocalMapGenerator`, `Content/AssetRegistry.asset`.

### What the lead does when merging round 1

- Order: `missions-3`, `firing-range`, `zombie-zones`, `server-ops`, `client-menu`, `weapon-parts`.
- One line in `AccountMenu.Build.cs` (`About`): the text of an item with its parts, from a function `weapon-parts` leaves in `UI/`.
- Roadmap, ADR index, all `CLAUDE.md`, `infra/README.md`, `shared/Contracts/README.md`.
- One build of everything, the benchmark, the 500-zombie load run, bots that fit parts and do new missions, a look in Chrome.

## Briefs, round 1

### 1. `zombie-zones` (L)

- **Goal:** the owner paints where zombies live, how many, which kinds and how fast they come back, and sees it as a heat map.
- **Today:** `FishNetZombies.SpawnOne` takes a random one of the map's ground points. So density follows the number of points, and an emptied zone fills up anywhere.
- **Smallest useful version:** one committed asset per map, `Content/Zombies/Maps/aldervale.asset`: zones (id, name, colour, number alive, kinds with weights, refill per minute), a painted grid of about 8 m cells, and checked standing points. "Start from today's zones" fills it, so nothing begins empty.
- **Window:** Tools > Zombie Spawn Editor with a brush in the Scene view, the fields per zone, a heat map of expected zombies, and a list of problems in words.
- **Server:** a zone number per zombie, alive counted per zone, refill in the zone with the largest gap at that zone's own rate. The rules for 45 m, out of view and safe zones stay. `GAMESERVER_ZOMBIES` stays the total and scales the zones. No layout = exactly as today.
- **Reuse:** `DevTools/Editor/LootLayout.cs`, `Inventory/Editor/LootEditorWindow.cs`, `LootSceneOverlay.cs`, `LootSceneProcessor.cs`, `SafeZone/Editor/SafeZoneLayout.cs`, `DevTools/Editor/ToolUi.cs` (read, not edit).
- **Limits:** the layout never reaches a client build (it tells where zombies are). No wire change. Every point passes the walk test, or zombies get stuck. The asset remembers the map's fingerprint and says when the map has changed. Tick p99 with 500 zombies stays below 10 ms.
- **Done:** tests for refill, scaling, weights, "no layout = today" and "no layout in a client build"; a walk test over all points; a server with bots whose stats show alive per zone as in the layout; a zone that cannot refill because players stand in it says "waiting".
- **Owner later:** how dangerous each district should feel. Default: today's total, spread by the zone's tier and size.

### 2. `missions-3` (S to M)

- **Goal:** 30 of the island's 31 missions can be played.
- **Smallest useful version:** data only. Add T01, 01, 06, 07, 09, 10, 11, 13, 14, 15, 17 to 20 and 22 to 25 to `Missions/Editor/MissionContentGenerator.cs` and append them to `Content/Missions/Resources/MissionCatalog.asset` (append only: the position is on the wire). Titles, steps and risk come from the artist's `DISTRICTS.md` in the main checkout (read only).
- **Left out:** mission 21 has both stations inside the safe zone, so it has no risk and the test refuses it. It waits for another place.
- **Rewards:** more ammunition, medkits and food with the risk. No guns, armour or weapon parts, as ADR 029 decided.
- **Map and list:** raise `MostSigns` in `MapUI/MapScreen.Build.cs` from 32 to 40. Look at the map and at the quest giver's list with 30 entries on a small window and fix what is crowded. The one order everywhere (`MissionList`) stays.
- **Limits:** only the two kinds of step that exist. The join message grows to about 250 bytes, its format does not change. The hash of the missions changes, so server and page go online together.
- **Done:** `MissionMapTests` walks every mission with the real controller; list and map tests with the full number; bots with `-botMission` through at least six new missions on a real server.
- **Owner later:** whether risk 4 and 5 may give a gun, and what happens with mission 21.

### 3. `weapon-parts` (L, the largest)

- **First, a small step of its own (merged early):** the weapon of a dead Hunter lies down. Start with one picture per case (in the hands, on the hip, on the back). `PlayerWeaponView` stops posing the weapon at death and lays it on the ground beside the body; the axe on the hip stops hanging upright. Do not just turn the held weapon with the body: a rifle held forward would then point straight up. After the fall nothing runs per frame.
- **Goal:** the 8 parts of ADR 031 are found as loot, fitted and taken off in the inventory, saved, work on the server, and are seen on the own and on other players' weapons.
- **Decided:** a mounted part belongs to the weapon like its rounds (A8). Fitting uses up the item, taking off makes one with a new UUID, both in one transaction. `ItemInstance` carries five bytes.
- **Rules:** fit only when the weapon is ready, never during a reload. A part already there goes back to the backpack, surplus rounds of a large magazine too; no room = refused. Every place that reads a weapon's `MagazineSize` uses the one with its parts.
- **Combat:** `AttachmentMath.Apply` once per weapon and parts, applied at the announced input tick through `LoadoutChange`. A changed part counts as a changed slot. Hits, damage and noise follow by themselves.
- **Wire:** `InventoryCodec` 4 to 5, the loadout, the trade item, one `SyncVar` for others that is sent only on change, two request kinds at the end of the enum, a new `SharedContent` part `attachments`.
- **API:** `fit` and `unfit` join `RunService.ExtraReasons`. The server allows fitting only when the API lists them, as trade does (`SaveLink.Knows`). An entry without the field keeps what is stored, so an older server loses no parts.
- **Screen and loot:** a row of places under the chosen weapon, after the artist's `HUD_Attachments`. All seven weapons have `AttachmentSlots: 0` today: set them. Parts are rare in `loot.military`, very rare in `loot.house`, never in the starting kit.
- **Limits:** at most 1.5 MB more download. Two equal guns with different parts must not share a model. Not now: a tab in the Weapon Creator (round 2), parts on the dashboard (round 2).
- **Done:** random fit and unfit keep the books (`InventoryRandomTests`), the journal and a migration test with old rows, play tests for both looks, bots that fit parts with 60 ms and loss while loadout corrections are counted, and by hand: fit, leave, come back, die, let somebody else take the gun.
- **Owner later:** the silenced shot's sound (none was found in the packs; until then the normal one, quieter and lower) and how rare parts are.

### 4. `client-menu` (M)

- **Goal:** players set mouse, volume and picture, see how full the server is, and can type an invite code.
- **Settings, smallest useful version:** mouse speed, mouse speed in the scope, invert, volume, picture Low / Medium / High, sharpness, screen effects, frame rate shown, Reset, and a list of the keys to read. Desktop also full screen and vsync. Opens from Login, Characters, Pause and `NetConnectPanel`. Escape goes back one step.
- **Design:** `Core/GameSettings.cs` (plain, with a version and limits) saved as one text in the browser, `PlayerPrefs` on desktop, never sent. `Player/GraphicsSettings.cs` works on a run-time copy of the pipeline asset; nothing writes to `Assets/Settings`. Volume groups "effects" and "music" exist by name from the start.
- **Limits:** shadows are never fully off (the build has no shader for that) and stay long enough for the mall's walls. Low saves by render scale, detail and zombies. Medium is today's picture and the default. The benchmark (`?bench=`) ignores saved settings.
- **Server choice:** a line under the characters: name, players, places. A list opens only with two or more servers. Choosing sets `AccountClient.ServerId` and the `/play/<id>` path together, and a party start switches the member's server. Ask every 10 s and only while the page is open. A 404 from an older API = play on 1 as today.
- **Door:** the code field appears only after `invite_needed`; a text for `ServerFull`.
- **Work against** the contracts of hook 5 and a fake API until `server-ops` is merged; then one run together.
- **Done:** tests for limits, broken text and old versions; a Chrome run in which the values survive a reload; benchmark of the three levels with Medium equal to today; pictures of all three in town and mall; one Windows build.
- **Owner later:** whether Low still looks good enough.

### 5. `server-ops` (L, in four steps that can each be merged)

- **Goal:** the server protects itself, lets a chosen number of people in, and says how it is.
- **Guard:** new `Net/FishNet/FishNetGuard.cs`, with a pure rule in `Net/FloodRule.cs`. Once a second it reads `PerClientTotals` and cuts off a client that is above 300 messages or 64 KB a second for 3 seconds in a row. At most 10 connections per address. One `[Guard]` line with the reason. Every limit is an option and can be off. A bot option `-botFlood`. Measure the honest maximum first, under delay and loss.
- **Cap:** `-maxPlayers`, default 24, through `JoinGate`. Admins and a character whose body still stands always get in. Somebody who is still joining is not counted twice.
- **Invite code:** `REGISTRATION_CODE`. When set, registering needs it and logging in does not. Compared in constant time, never logged.
- **Server list:** `GET /api/servers` for logged-in players: open runs that are not lost, with id, name, map, players and places, kept for 3 s. Name and places come from settings, no database change. Never an address or a player's name.
- **Own numbers:** every 15 s a small status over `PlayerServices.RunApi`, never over the save journal: players, zombies alive, tick times, traffic, memory, waiting entries. One collector fills both the log line and the status, because some counters start over when read. The API keeps a day in memory. The dashboard shows curves and the time answers take per route. An older server without a status keeps working through its log line.
- **Not now:** restart or deploy by button, bans from the dashboard, a second server.
- **Limits:** no migration. No measurable change of the tick. New settings go into `infra/.env.example` with a placeholder.
- **Done:** rule tests (steady, a burst after 2 s of silence, a real flood); a run with 20 bots and one flooder in which only the flooder goes, repeated with delay and loss in which nobody goes; cap 5 with 8 bots; API tests for each new route, also that the status is a 404 on the public site.
- **Owner later:** where alerts go. He enters that address himself: it is a secret.

### 6. `firing-range` (M)

- **Goal:** a button "Firing range" beside "Try it" shows what a weapon really does.
- **Smallest useful version:** a lane built by code at play start in the grey box: marks and standing targets at 5, 10, 25, 50, 80 and 150 m. Nothing in the scene, in a build, on the wire or on a server.
- **Design:** the targets are a small crowd of their own (`ICrowdServer` and `ICrowdView`, set after start and without zombies), so shots go through the real fire, rewind and damage code. A pose with body 0 uses the player's own hit shapes; try that first. This differs from ADR 005 W17 (bots on marks): write down why.
- **Panel:** shots, hits by body part, damage, measured time to kill beside the one from `TtkModel`, damage per second, share of pellets. Armour on the targets off, light or heavy. Read the settings of the shot, so parts show up later without more work.
- **Second half:** the recoil trace over the weapon's pattern.
- **Reuse:** `TryWeapon.cs`, `WeaponCharts.cs`, `HudParts.Register`. The editor key lives in the range's own class.
- **Limits:** the panel says that it has no network delay. The files that must be outside an editor assembly are under `UNITY_EDITOR`.
- **Done:** tests for the numbers; for every starter gun and distance a simulated burst needs the shots and the time `TtkModel` says; after play mode git is clean.
- **Owner later:** nothing.

## Round 2

Planned to start when round 1 is merged and measured. Changed on 2026-12-23: 8, 9 and 11 start early from `wave3/round-2-base`, because their threads are free and writing code does not need the machine the last runs of round 1 wait for. They touch files round 1 still owns last. Again six threads and no shared file. Owned paths that round 1 had and nobody has here go back to the lead.

| # | Thread | Work | ADR | Ports ws/udp | API / database | Owns |
|---|---|---|---|---|---|---|
| 7 | `special-zombies` | Guards for missions, first special looks, seeing further through a scope | 038 | 7960 / 7961 | | `Zombies/`, `Net/FishNet.Zombies/`, `Net/Crowd/`, `Net/NetInterest`, new `Net/ScopeSight.cs`, `Net/FishNet/Editor/NetSceneSetup`, `Prefabs/Net/`, `Scenes/GreyBox.unity`, `Content/Zombies/`, `Content/AssetRegistry.asset` |
| 8 | `mission-progress` | Progress survives a restart; missions ask for guards | 039 | 7970 / 7971 | 5270 / 55570 | `Missions/`, `Net/FishNet.Missions/`, `Content/Missions/`, `Persistence/`, `Inventory/IInventoryServer`, `Inventory/Match/InventoryServer*` (without `.Trade`), backend `GameServers/`: `Journal*`, `JoinService` |
| 9 | `publish` | Weapon numbers from the tool to the game without a build; tab for parts | 040 | 7980 / 7981 | 5280 / 55580 | `DevTools/Editor/WeaponCreator/`, `Weapons/`, `Content/Weapons/`, `Content/Attachments/`, `Net/FishNet/`: `FishNetBootstrap`, `FishNetInventory`; `Inventory/ItemContent`, `Inventory/SaveOptions`, `Account/`, backend `Content/`, `GameServers/RunService` |
| 10 | `reports` | Bug report with F8; dashboard pages | 041 | 7990 / 7991 | 5290 / 55590 | new `Reports/`, new `Core/LogRing.cs`, `UI/`: `AccountMenu*`, `UiKit`, `UiTextField`; backend new `Reports/`, `Ops/`, `Http/RateLimits` |
| 11 | `fair-play` | Who behaves oddly; blocks in chat and trade | 042 | 8000 / 8001 | 5300 / 55600 | `Net/Server/HitValidationService`, new `Net/Server/ShooterRecord.cs`, `Net/Players/`, `Admin/`, `Net/FishNet.Admin/`, `Chat/`, `Net/FishNet.Chat/`, `Inventory/Match/`: `InventoryServer.Trade`, `StandingPoll`; backend `GameServers/StandingService` |
| 12 | `rehearsal` | 20 saved bots, logs that last, a checklist | 043 | 8010 / 8011 | 5310 / 55610 | `infra/` (without `README.md`, `CLAUDE.md`), new `tools/alpha-rehearsal.sh`, new `docs/guides/closed-test.md` |

### What the lead adds before round 2 starts

1. `ICrowdServer`, with default bodies: spawn a guard near a place (kind, nearest and farthest distance, out of view) that gives a handle, and "does this handle still live". The handle holds a generation, because places in the crowd are used again. Until 7 is merged, the default says "no place" and 8 tests with a fake.
2. Database, one migration `WaveThreeSecond`, after `WeaponParts`: `character_missions` (character, mission id, step, open again at in UTC, updated at), `bug_reports`, the content version on `game_server_runs`, and indexes on `world_sessions` (account, start), `moderation_log` (account) and `item_audit` (run, number). Look at the table sizes on the dashboard before the last one.
3. `shared/Contracts`, additions only: journal kind `mission` with its entry, `kinds` beside `reasons`, missions in the join answer, a content version in the run's start and in the ticket's answer, `apartFrom` in the standing, the report's messages and routes.
4. Backend plumbing for 3: `kinds` is sent with an empty list that lives in `JournalService`; `JoinService` copies the run's content version into the ticket's answer.
5. `Persistence/SaveLink.cs` sends `SaveOptions.ContentVersion` (0 today). `GAMESERVER_CONTENT_VERSION` in `infra/docker-compose.yml` and `.env.example`.
6. `Program.cs`: the calls for reports, with their own size limit.

Not needed: `DamageService` (the event `FishNetPlayerCombat.ServerDied` tells who killed whom), `GameHud` (`HudParts`), `LaunchOptions`, `FishNetJoin`.

Merge order: `fair-play`, `reports`, `special-zombies`, `mission-progress`, `publish`; then `rehearsal` runs once more against everything.

## Briefs, round 2

### 7. `special-zombies` (L)

- **Goal:** dangerous missions have a guard of their own, and a sniper sees who stands 150 m away.
- **Guards first, with the kinds that exist:** the crowd side of hook 1: a walkable place near the station, out of view, at least 20 m away, outside safe zones, counted in the total. Zones do not refill for a dead guard.
- **Looks, in stages with a real build after each:** first 6 to 8 of the 30 finished ones, for the missions with the highest risk. Each is a `ZombieDefinition` with `SpawnWeight` 0 that differs in values only, appended to the catalog.
- **Download:** the page is 89.4 million bytes, so about 10 are left below 100, not 14. This stage may add 4. The looks use a blood shader that the mesh builder does not strip: give them a plain Lit copy of the material when they are registered.
- **Far sight, last:** while a living player aims with a sight of 4x or more, the server also sends what is in a cone of 160 m and 12 degrees to each side, and keeps it for 3 s. Players through a new observer condition, zombies with at most 20 of the client's 60 places, sleeping ones are woken first. One pure struct for both, and one place that asks whether the sight magnifies (standard scope or fitted part).
- **Limits:** without a scope not one byte changes. No paid art in git; the grey-box zombie stays the fallback. Hit rules stay: only what was sent can be hit.
- **Done:** tests for the handle with a used-again place, for the cone's edges and hold time; the benchmark before and after the first look; two bots 150 m apart at 60 ms where a hit is the same on both sides; a load run with 5 of 20 bots aiming.
- **Owner later:** which characters come first, and whether snipers may reach players who cannot see them.

### 8. `mission-progress` (M to L)

- **Goal:** a server restart no longer throws away steps and waiting times, and a mission can ask for guards.
- **Design:** a journal entry of kind `mission` when a step is done, a mission ends or is given up. The game server sends it only after the API listed the kind, because an unknown kind refuses the whole batch. Waiting times are a time in UTC. The last step is in the same group as the crate, so a crash never pays twice.
- **Coming back:** saved progress counts only when this server has nothing newer in memory. An unknown mission or step starts anew.
- **Known gap, accepted:** a crate nobody took from is not stored, so a crash within its ten minutes loses that reward. Write it in the ADR.
- **Guards:** a step gets an optional guard (kind, number, when: on arrival, on noise, at the last step). Once per run of the mission, shared by a party, never in the way of a step. Set in the Mission Editor.
- **Reuse:** the way hunger and thirst are saved (ADR 023: `SaveLink`, `SaveSessions`, `JournalReplay`, `SurvivalMigrationTests`).
- **Limits:** a mistake in the journal can stop saving for everybody: an older API and a rolled-back one each get their own test.
- **Done:** API tests against PostgreSQL; a local run: a bot does a step, the server is killed and started, the step is still done; join and leave cannot farm guards.
- **Owner later:** nothing but the yes for the live update.

### 9. `publish` (M)

- **Goal:** the owner changes a number in the Weapon Creator, presses Publish, and the next start of the server uses it, without a build.
- **Now:** weapons, ammunition and combat rules (the API for these is complete: `backend/Api/Content/`, `WeaponContentMapper`). Later: items and loot, which need a new contract, another migration, and a route only game servers can read.
- **Design:** Publish and Pull with the list of differences and the checks before sending. At start the server takes the pinned version (0 = what the build has), checks it with the game's own rules, puts it into a run-time copy of the catalog and only then sets the hashes. The ticket's answer names the version and the client loads it before it connects. If loading fails, both use the build's content.
- **Honest limit:** numbers only. New models, sounds, hand places, fields or code need a build. The version changes at a restart, never during play. Parts of a weapon are not published yet.
- **Also:** the tab "Attachments" in the Weapon Creator with the places on the model, and the new item category in the Item Editor.
- **Safety:** ids keep their order and are never removed. The admin token lives in the editor's own settings or an environment variable, never in a file. Going back = pin the older version.
- **Watch out:** everything reads the catalog in `Awake`, and `FishNetInventory` keeps what it read. One missed copy gives a server with two sets of numbers.
- **Done:** a round trip with the same hash for every starter weapon; a reordered or missing id is refused; a run against a local API: publish, restart, join with an old build, see the new damage, pin back.
- **Owner later:** sets the admin token on the live machine himself.

### 10. `reports` (M)

- **Goal:** a tester presses F8, writes a sentence, and the owner sees it with picture and log.
- **Client:** the picture first, then a small screen: up to 1000 characters, a preview with a tick box to leave it out, one sentence about what is sent. JPG of at most 1280 x 720 and 250 KB, the last 200 log lines, build, content hash, graphics card, frame rate, map and place. A button on the pause page too.
- **Cleaning:** addresses, e-mails, web addresses and long random strings are taken out in the client and again in the API.
- **API:** login needed, 3 per 10 minutes and 10 a day, 512 KB, the picture must really be a JPG. Pictures and logs go after 30 days, at most 300 pictures are kept, the text stays a year.
- **Dashboard:** a page for reports, always as text and never as HTML; "Item changes" for one character over a time span; the parts of a weapon in the item pages. It stays read only.
- **Limits:** never a picture without the key. Measure how long taking one stops the browser.
- **Done:** a test for each limit, for cleaning and for the page's safety; a run in Chrome with and without a picture, seen on the dashboard; the new indexes are used on a test database with a million rows.
- **Owner later:** whether pictures may be sent, and for how long they stay.

### 11. `fair-play` (M)

- **Goal:** an admin sees who behaves oddly, and a block from the menu also counts in the game.
- **Numbers per account, in memory:** shots, hits on players, headshots, refused directions, late view times, throttled inputs, kills, usual hit distance. A `[Suspect]` line at most once per player in ten minutes; the numbers of a chosen player in the admin panel. The text says "look at this player", never "cheater". Nothing is punished by itself.
- **Blocks:** both ways in the All and Near chat and for trade questions. Not in the party chat, fights, map or names. The blocked one is not told. The API adds the blocked characters of the same run to the standing, in one query for all; `PlayerDirectory` answers "are these two apart".
- **Limits:** the hit rules do not change. The list in `PlayerStanding` is compared by content, or everybody "changes" every 2 s. If the API is away, the last known blocks count.
- **Wire:** only the admin messages (`AdminCodec`), so server and page together.
- **Not now:** blocking a stranger from the chat or the trade question, hiding who is behind a wall, any aim analysis.
- **Done:** each kind of refused shot lands on the right player, also after a reconnect; 20 ordinary bots stay below the limits; blocks set during play work within about 2 s in both directions.
- **Owner later:** question 2 of the master plan.

### 12. `rehearsal` (M)

- **Goal:** the evening with 20 people has been played by bots before.
- **Bots:** `{n}` in `BOT_ARGS` becomes the bot's number, so each has its own account. The limit on new accounts is raised only in the test stack.
- **Script:** the whole stack on this PC: all join at once; the server restarts and all come back; the API is away for 60 s; 100 ms and 1 % loss; a flood, a kick and a ban in between. At the end nobody is missing, no item is doubled, no save was refused.
- **Logs:** 100 MB may be gone within a day with 20 players. Measure a line, then a nightly packed copy kept for 14 days (logs hold addresses and places).
- **Guide:** backup first, who is admin, which numbers to watch, how to stop. No server address in it.
- **Limits:** local only. Bots show neither frame time on weak laptops nor whether it is fun; say so.
- **Done:** 30 ticks a second, p99 below 10 ms, all 20 back within 30 s of a restart.
- **Owner later:** the date, the testers, and whether it may run once against the live server.

## Rules for every thread

- **Nothing leaves the PC**: no push, no pull request, no merge into `main`, no deploy, nothing on the VM. The lead asks the owner and does it.
- Branch from `test/wave-3`. Commit in small steps on your own branch, with the noreply address git is set up with. The repository is public: no server address, e-mail, secret or bought art in it.
- **Agents:** the owner's limit is ten for everything together. At most one subagent per thread at a time, and only while a round has four threads or fewer. With more threads, as in round 1: none. The lead reviews and counts.
- The owner's main checkout and other worktrees are **read only**. The newest map with all mission stations and the weapon parts' local models are in the lead's worktree: take art from there with `tools/copy-local-art.ps1`.
- **Disk:** 92 GB are free and one import cache alone is 9.5 GB. The lead checks the space before each start and hands out art copies one after the other. Round 1 uses the worktrees of the last wave with their caches; whoever misses art copies only that folder from the lead's worktree (`tools/copy-local-art.ps1` refuses when there is a `Library`). Delete your own logs, test databases and old builds after a run; ask before anything else.
- Every Unity run goes through `tools/unity-slot.sh` (three at a time). `--short` for a few minutes, `--alone` for measurements, no flag for builds and full test runs. PlayMode tests need graphics: no `-nographics`. Run what your change can touch while you work, the full EditMode run once at the end.
- **After a Linux server build** the project stays on that target: start test runs with `-buildTarget Win64 -standaloneBuildSubtarget Player`.
- Never use the Unity MCP tools: they are connected to the owner's open editor. Stop only processes you started.
- Unity builds rewrite files in `Assets/Settings` and `ProjectSettings`: put them back before a commit.
- Do not edit `docs/roadmap.md`, any `CLAUDE.md`, `docs/decisions/README.md` or this file. Put the text for them in your report.
- **The wire and the hashes:** raise only your own version or `SharedContent` part. All of it goes online once, server and page together.
- **Contracts** only grow. If a hook does not fit, ask the lead; do not change it or the database yourself.
- **Done** means: an ADR with what was decided and measured, tests written and green, a real run with a server and bots, a review by one agent of the lead's that tries to break it with its findings fixed, and a short report: what changed, the numbers before and after, what is not checked, what the owner must decide.

## Going online (lead, each time with the owner's yes)

Backup, then the API with its migration, then game server and page together. Round 1 can go online without round 2.

**Going back:** the journal refuses fields it does not know, and from round 1 on every item entry has `attachments`. An API from before this wave therefore refuses everything the new game server saves: API and game server go back together, never the API alone. The database stays as it is.

## Left out, and why

| What | Why |
|---|---|
| Moods of the evening light, weather, a real night | Optional. The artist's sky, leaves and sea have fixed colours, and darkness is unfair between players. After both rounds, if wanted. Stage 1 of [ADR 044](decisions/044-weather.md) (clear, overcast, mist) is built and off by default; stages 2 to 4 are not ordered |
| Publishing items and loot | Needs its own contract and a route only servers can read; first see weapons work |
| A second game server | Needs a proxy route, room on the machine and a decision; the list is ready for it |
| Mission 21; guns as rewards | No risk where it lies; balance is unplayed |
| The other 22 or more special looks | Would use nearly the whole download |
| Bans, restarts and deploys by button on the dashboard | It never writes (ADR 022), one key for everybody, and F10 and commands exist |
| Key binding | Keys are read in about 12 files; a list to read helps more now |
| Blocking strangers from the chat | Second step, after blocks count at all |
| Ambience and music | The sounds are the owner's choice |
| Animation on the graphics card | The last measurement did not ask for it |

## Open questions for the owner

Nobody waits for these: the default is used until the owner answers.

| # | Question | Default meanwhile |
|---|---|---|
| 1 | How do testers get in: one shared invite code, personal codes, or open? | The code is built and switched off |
| 2 | How many places has the server? | 24 |
| 3 | How many zombies in all, and how dangerous is each district? | Today's total, spread by tier and size |
| 4 | Which special characters first, and how much download may they use? | 6 to 8 for the riskiest missions, 4 MB |
| 5 | May risk 4 and 5 missions give guns, armour or weapon parts? | No |
| 6 | Mission 21: a harmless first mission, or another place? | It waits |
| 7 | Which sound has a silenced shot? | The normal one, quieter and lower |
| 8 | How rare are weapon parts? | Rare in military places, very rare in houses |
| 9 | May snipers reach players who cannot see them? | Yes, up to 160 m |
| 10 | Does a block also hide chat and refuse trade? | Yes, both ways, not in the party chat |
| 11 | May testers send pictures, and how long do they stay? | Yes, 30 days, and up to 14 more in the backups |
| 12 | Is the picture "Low" still good enough? | Today's picture for everybody, Low by choice |
| 13 | May the rehearsal run once against the live server, and when is the test? | Local only, no date |
| 14 | The owner's Unity shows an older checkout without the new tools. Update it, or open another worktree? | It is not touched |
| 15 | Moods of the evening light? | Not built. Would use the same message and admin page as weather (ADR 044, setting 1 = time of day) |

## Result

All threads are joined (2026-12-23). Everything below was checked by tests, bots and scripts in a browser. **Nobody has played it yet.** It is on one PC only: not pushed, not in `main`, not online.

| What | Result |
|---|---|
| Speed in the browser, this morning's version against this one, 5 places, 3 turns each | The same: the differences are smaller than those between two turns. Same draw calls |
| Download | 92.9 MB, before 89.4 MB, limit 100 MB |
| An evening with 20 bots and 500 zombies (ADR 043) | 16 of 16 checks, no item lost or doubled, longest tick 7.7 ms in ordinary play |
| A look in Chrome by script: the menus, map, two missions to the end, weapon parts, reports, published numbers, weather | Works. The faults it found are fixed and were looked at again |
| Weather (ADR 044) | No measurable cost while it is steady, about 0.04 ms per picture while it changes |

## To try by hand

What no test can say. In this order the first evening is enough for most of it.

1. **The mouse in a normal Chrome window**: click into the game, Escape, F8, F10, Tab, M, and back each time. The scripts used a stand-in for the captured mouse.
2. **Fun and difficulty**: one mission with risk 4 or 5 and its guard. How strong a guard is stands in its zombie definition, which guard comes and when in the Mission Editor.
3. **The new missions**: times, rewards, the walk between the steps.
4. **Weapon parts**: are they found too often or too seldom? How does a silenced shot sound? (Today the normal shot, quieter and lower.)
5. **The scope at 160 m**, and being shot from there without seeing who it was.
6. **Danger by district**, and zombies that come back after five minutes.
7. **Picture level Low**: does it still look good enough?
8. **Weather**: overcast and mist on the World page (F10), with the server started with `-weather auto`.
9. **The tools in Unity**: Zombie Spawn Editor, firing range, `Tools > Weather`, `Tools > Publish Weapon Numbers`.
10. **Other computers**: a weak laptop, Firefox, Safari.
