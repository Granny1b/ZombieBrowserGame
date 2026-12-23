# Master plan: party, chat, admin, map, safe zone, trade and armored zombies

Started 2026-12-17 from the owner's list. The lead session keeps this file; other sessions read it and never edit it.

**How to read it.** Sections 1 to 5 are the design. The tables and corrections here come first: where they differ from the text below, **these win**.

## Status

Evening of 2026-12-17. The base for everybody is the local branch **`test/master-plan`**: the foundation (ADR 014) with the missions (ADR 013). It is a test branch: `main` gets nothing without the owner's yes.

| Package | Branch | State |
|---|---|---|
| Right-click equips (wish 1) | `feat/lead-foundation` | done, tested |
| Foundation (F1-F13) | `feat/lead-foundation` | done, tested, reviewed |
| Missions (ADR 013) | `feat/missions` | finished there; a snapshot of it is in the test branch |
| B: API for everything | `feat/social-api` | done, in test/master-plan |
| P1 Limbs, helmets, armor, military zombies | `feat/zombies-armor` | done, in test/master-plan |
| P2 Chat | `feat/chat` | done, in test/master-plan |
| P3 Admin | `feat/admin` | done, in test/master-plan |
| P4 Map and compass | `feat/map-screen` | done, in test/master-plan |
| P6 Safe zone, stash, quest giver | `feat/safe-zone` | done, in test/master-plan |
| P7 Party in the game | `feat/party` | done, in test/master-plan |
| P8 Trade | `feat/trade` | done, in test/master-plan |

## Inspection 2026-12-18

A 10-agent inspection checked the combined branch `test/master-plan`: nothing critical, 34 confirmed findings that became 16 tasks, which are being fixed now.

Tasks 1-16 are fixed on `test/master-plan`, except the code part of task 6 (blocks in the game: waits for the owner, question 2) and two small leftovers: the extra safety in `AccountMenu.Resume` for task 3 (no cursor lock while a game screen is open; the trade screen no longer opens under the menu, which is the fix) and a `MapActions` clean-up for task 7 (it has no `Remove`).

**Blocks** (finding of the inspection): a block set in the menu has no effect in the game yet. The game server is not told about blocks, so a blocked player's chat lines still arrive and their trade questions can still be asked. No package had this work; if the owner says yes (question 2 below), the lead session owns it, contract and API in one branch with the game server (ADR 016, "Not in this round"). **Done 2026-12-23** with [ADR 042](decisions/042-fair-play.md), both ways, not in the party chat and not towards admins; the owner may still change it.

**Questions for the owner** (the game goes on with today's behaviour until answered):

1. Should a party leader who is already in the game be able to press Start and call the friends who wait in the menu, or is "Go with them" plus Play enough?
2. Should a block set in the menu also hide that player's chat lines and refuse their trade questions in the game?
3. Should a player standing at the chest be able to drag an item from the ground straight into their stash?
4. Is it acceptable that every client gets the character names of everybody on its server, which a changed client could use as a list for spamming friend requests?
5. Should a helmet save a player from one headshot? (already open, section 5)
6. Should somebody who hurt a player in the last 10 seconds be unprotected in the safe zone? (already open: ADR 020 Q3b, server option `-safeZoneHurt`, off)

## Decisions after the designs (they win over everything below)

1. **The foundation as built** is ADR 014; where its signatures differ from section 1, the code counts. New since the plan: `IGameScreen.StaysWhenDead`, `HudMarker.Shape`, `FishNetPlayerSpawner.AddChooser(order, ...)`, public `TryStandAgain` and `GetSpawnPose`, `ClientJoin.Follow` and `WasIn`, no pushing inside a safe zone, the pause menu waits for the key that closed a screen.
2. **Start places**: `AddChooser` order 10 = beside the party (P7, yes: friends with new characters start side by side), order 20 = safe zone (P6, not used now).
3. **`MapZone.Id`** = the marker's name in lower case with `-` for spaces (`alder-air-service`), unique on the map.
4. **`HudFrame.KeysAreFree`** = alive, no screen open when the frame began, nobody types, the mouse belongs to the game.
5. **P4**: right click opens a small menu of actions, and the picture is 1536. Both yes.
6. **P3** may change the one condition in `SampleRemote` (`Player/CharacterAnimation.cs`).
7. **B** also builds: `PartyDto.called` (30 seconds, ends with a new `ready` or another party); only members who wait in the menu must be ready; commands `ban` and `unban` beside `role`; mute and ban for an account that was in this run and has left; at most ten years; character names that could pass for the game are refused for new characters (You, Server, System, Admin, Moderator, Zombie).
8. **P6** takes its own version of `CharacterSession` and adds `Standing` from the foundation. The safe zone's damage rule lets water and falls through (`KillFeed.WaterClientId`). "Who hurt a player in the last 10 seconds is not protected" is built as a setting, off until the owner decides.
9. **P8** may edit `GameServerMessages.cs` and `RunService.cs` for `StartRunResponse.reasons`: without `trade` there, trading stays off.
10. **P7** also does the three fixes of the menu's stash that P6 asked for, and edits nothing in `ClientJoin.cs`.
11. **Unity** runs only through the queue script in the shared notes folder (`unity-slot.sh`): three at a time for all sessions together.

## Corrections

1. **The API is one package (B).** One session makes the migration, the contracts, standing, role command, social, party and moderation endpoints. P3 and P7 make no backend change. P8 adds the `trade` reason itself, later.
2. **Assemblies.** `Game.Persistence`, `Game.Inventory.Core` and `Game.Inventory.Server` are also compiled into the backend (`backend/GameRules`): no engine, no `Game.Net`, C# 9. So `CharacterSession` keeps the contract type `PlayerStandingDto`, and `InventoryServer.Saves.cs` turns it into `PlayerStanding`. Whoever changes these folders also runs `dotnet test backend/Backend.sln`, and may add a test file beside `SaveLinkTests.cs`.
3. **Grey box.** The foundation gives it a `MapInfo` (`MapId = "greybox"`, `RandomRespawn = false`) and zombie paths are then still built at run time. P6 only adds the zone, the chest and the NPC.
4. **Safe zones in the map generator** are part of the foundation (F5): map steps run before the markers are used; population zones with their centre in a safe zone are skipped whole; zombie points and paths inside are left out by the generator. Loot spots inside stay in the scene and in `LootLayout`, and are removed only when a scene is built or played (`MapSceneProcessor.LeaveOutLoot`), so nothing is written back to the loot layout because of it. (Corrected 2026-12-18.)
5. **Safe zone damage rule**: no damage when ANY of these is inside: the victim's position on the server now, `VictimFeet` (rewound), the shot's origin.
6. **Party damage rule**: find attacker and victim by entity id (`hit.AttackerId`), never by client id: the body outlives the client.
7. **Zombies**: two lists, all living players (distance for new zombies) and prey (targets). Zombies also never choose a goal inside a safe zone and stop at its edge, not only through the baked paths.
8. **Teleport** is queued and applied by the foundation's hook `FishNetSession` runs before the player states are sent, so the state sent and the state recorded for a tick are the same.
9. **Heal**: the foundation adds `Heal(entityId, centiHp)` to `IDamageService`.
10. **God mode** below the world's floor: the player is moved to a start point, else the fall never ends.
11. **Hit marker colours** move from `GameHud` into `HudModels` in the foundation. Crosshair and prompts hide while ANY `GameScreens` screen is open.
12. **P1 vest** weakens torso hits only, never arms or legs.
13. **Mission marker** (P4) comes from `MissionChoice.Find`; the followed mission (P6) is added only inside that function.
14. **Party start** must not count as a click: `ClientJoin` gets an entry that stays automatic, and the first `startNo` a page sees is only its baseline.
15. **Trade commits for two characters**: an item that the weapon step uses is announced to both sides first, the one commit runs only after both ticks have passed and is checked again there (alive, in the zone, session live, same offer number); other item requests of both wait meanwhile. `trade` belongs to the balanced reasons in `JournalReplay`.
16. **Stash**: at most 254 slots; what breaks a later content rule is repaired when it is loaded, never deleted.
17. **Party missions**: a member who is behind gets the step as well when the party completes it nearby.
18. **Local looks** (ids in the git-ignored registry): each package has its own setup class behind `ILocalLook`, found by the foundation's menu `Tools > Setup > Apply All Local Looks`. Nobody edits a shared setup.
19. **Documents** only the lead edits: this file, `docs/roadmap.md`, `docs/decisions/README.md`, all `CLAUDE.md`, `infra/README.md`, `shared/Contracts/README.md`. Others write their own ADR and hand over the rest as text in their report.

## Ports and databases on the PC

Never use the default ports: another session may be there.

| Session | Game ws / udp | API | PostgreSQL |
|---|---|---|---|
| Lead | 7790 / 7791 | 5090 | 55490 |
| P1 | 7800 / 7801 | | |
| P2 | 7810 / 7811 | 5110 | 55410 |
| P3 | 7820 / 7821 | 5120 | 55420 |
| P4 | 7830 / 7831 | | |
| B | | 5150 | 55450 |
| P6 | 7860 / 7861 | 5160 | 55460 |
| P7 | 7870 / 7871 | 5170 | 55470 |
| P8 | 7880 / 7881 | 5180 | 55480 |

## Rules for every session

- Own worktree, own branch. Commit there in small steps; e-mail only the noreply address; no push, no pull request, no merge, no deploy: the lead does that with the owner's yes.
- Touch only what your package may edit. Anything else: ask the lead session by message.
- Closed for everybody but the lead: the list in section 2, plus `FishNetSession.cs`.
- The repository is public: no server address, no e-mail, no secrets, no paid art.
- The VM, the live game, the owner's main checkout and other worktrees are read only or off limits (art may be copied from the lead's worktree into the same git-ignored folders).
- Unity runs in batch mode on your own project. Stop only processes you started. At most one Unity per session.
- Finished means: tests written and all green (EditMode, PlayMode, backend where touched), a real run with server and two bots, your own review by agents that try to break it, and a short report with what is not checked.

---


Paths are relative to the repository. `S/` = `client/Assets/Game/Scripts/`, `T/` = `client/Assets/Game/Tests/`. Line numbers are from `feat/lead-foundation` at fb8d093. "M" = the uncommitted missions worktree (`feat/missions`, `epic-brahmagupta-d4dee4`).

**How sure this is.** I read the code named below. Nothing was compiled or run, and all new signatures are proposals.

**Where readers disagreed, and what the code says**

| Question | Answer used here |
|---|---|
| Does a safe zone need a new `FireVerdict` or fire rule? | No. A shot only exists if the server's own weapon step produced it (`RejectedNotFired = 9`). Blocking the weapon step is enough. |
| Where to block it? | `S/Player/PlayerMotorSimulation.cs:374`, the only place that builds `WeaponContext`. The other caller with a weapon (`FishNetPredictedMotor.Items.cs:194`, an abandoned body) passes `inputReceived: false`. |
| Is raising `FishNetJoin.Protocol` needed for each message change? | No. `JoinBroadcast.Content` carries `SharedContent.Hash`, and any difference refuses the client. Each feature sets its own part, so nobody edits the same line. `Protocol` stays 1 unless `JoinBroadcast` itself changes. |
| Must screens coordinate Escape with `AccountMenu`? | No, if they open and close in `GameHud.LateUpdate` as `InventoryScreen` does. `AccountMenu.Update` runs earlier in the frame and still sees `ScreenOpen`. |
| Is right-click equip still open? | fb8d093 does it for the backpack. Its test exists but has not been run by me. |

---

# 1. FOUNDATION

**Branch.** `feat/lead-foundation`, rebased after `feat/missions` is merged. Missions changes the same files: `GameHud`, `LootPrompt`, `IInventoryServer`, `InventoryServer.*`, `CrowdServices`, `FishNetZombies`, `LocalMapGenerator`.

**Before the missions merge, that session must**
- delete `S/UI/TempMissionView.cs` and `S/Missions/Editor/TempMissionWay.cs`, with their metas;
- leave out the changed files in `client/Assets/Settings/*` and `client/ProjectSettings/*` unless they are intended.

**Rule for everything here.** With no feature installed the game plays exactly as today. All calls are on the main thread. All static registries are cleared in `SubsystemRegistration`, and features register in `BeforeSceneLoad` (client) or at server start (server).

## F1. Player directory (server) — new `S/Net/Players/PlayerDirectory.cs`, assembly `Game.Net`

```csharp
public enum PlayerRole : byte { Player = 0, Admin = 1 }

public struct PlayerStanding : IEquatable<PlayerStanding>
{ public PlayerRole Role; public Guid Party; public DateTime MutedUntilUtc; public DateTime BannedUntilUtc; }

public readonly struct PlayerIdentity
{ public readonly Guid Account, Character; public readonly string Name; public readonly PlayerStanding Standing; }

public sealed class PlayerRecord
{ public int ClientId; /* -1 = gone */ public int EntityId; /* -1 = no body */
  public Guid Account, Character; public string Name; public PlayerStanding Standing; }  // setters internal

public sealed class PlayerDirectory
{
    public IReadOnlyList<PlayerRecord> All { get; }
    public bool TryGetClient(int clientId, out PlayerRecord player);
    public bool TryGetEntity(int entityId, out PlayerRecord player);
    public bool TryGetCharacter(Guid character, out PlayerRecord player);
    public bool AreTogether(PlayerRecord a, PlayerRecord b);   // same non-empty party, a != b
    public event Action<PlayerRecord> Joined, Changed, Gone;
    public void Join(int clientId, in PlayerIdentity who);
    public void ClientLeft(int clientId);
    public void SetBody(int entityId, int clientId);
    public void BodyGone(int entityId);
    public void SetStanding(Guid character, in PlayerStanding standing);
    public void Clear();
}
public static class PlayerServices
{ public static PlayerDirectory Directory { get; } public static IRunApi RunApi { get; set; } }
```

**Rules**
- A record lives until both the client and the body are gone (an abandoned body stands 15 s).
- A returning or taken-over character reuses its record. A late `ClientLeft` of the old client id then does nothing.
- Features keep their state by `Character` or `Account`, never by client id or object id. Both ids change or are reused.

**Edits**

| File | Edit |
|---|---|
| `S/Net/FishNet/FishNetJoin.cs` | `Finish`: `Join(...)` just before `OnAuthenticationResult(connection, true)`. `OnRemoteState`: `ClientLeft`. `OnServerState` stopped: `Clear`. |
| `S/Net/FishNet/FishNetPlayerSpawner.cs` | `SetBody` after line 244, `BodyGone` in `OnSpawnedRemove`. |
| `S/Inventory/IInventoryServer.cs`, `Match/InventoryServer.Saves.cs` | `bool TryGetIdentity(int clientId, out PlayerIdentity who);` next to missions' `CharacterOf`. |
| `S/Persistence/SaveSessions.cs` | `CharacterSession` gets `Account`, `Standing`, `Stash` and `StashSlots` (today dropped at lines 55-66). `OnRedeemed` refreshes `Standing` on a resumed session too. |

When nothing is saved, `FishNetJoin` makes one random identity per connection, named "Player N".

**Tests:** `T/EditMode/PlayerDirectoryTests`
- respawn gives a new entity id;
- reconnect within 15 s;
- takeover with a late leave;
- a reused client id does not inherit anything;
- a host's own client gets a record.

## F2. Server calls outside the save journal

```csharp
// S/Net/Players/IRunApi.cs  (status 0 = no answer, also before the run has started)
public interface IRunApi
{ void Get<T>(string route, Action<int, T, string> answer) where T : class;
  void Post<T>(string route, object body, Action<int, T, string> answer) where T : class; }
```

- Implementation: `S/Inventory/Match/HttpRunApi.cs`, with its own `ApiHttp`. `{id}` in a route is the run. `SaveLink` only gains `public string RunId => _runId;`.
- It is created in `PrepareSaving` next to `HttpSaveApi` (not when tests inject their own) and ticked in `TickSaving`.
- **It must never call `SaveLink.Fail`.** That would restart the server for everybody.
- `S/Inventory/Match/StandingPoll.cs`: every 2 s, `GET .../players` → `Directory.SetStanding`. With no answer it keeps the last known state. A banned player gets `SendAway(clientId, JoinRefusal.Banned)`.

**Tests:** a fake `IRunApi`: no answer keeps the state, a role and party change arrives, a ban sends the player away, and 1000 failures leave `Saving == Ready`.

## F3. Names on the client

- New `S/Net/Players/ClientPlayers.cs`: `NameOf(int clientId)` (null = unknown), `IsTogether(int clientId)`, `LocalRole`, `Changed`.
- New `RosterCodec` in `Game.Net`. New `S/Net/FishNet/FishNetRoster.cs` with `RosterBroadcast` (server → client, reliable, only when something changed, sent in post-tick).
- Entry: client id u16, name (at most 20 characters), flags u8: 1 gone, 2 together with you, 4 you are admin. Flag 4 goes only to the admin.
- `HudText.Player`, `DeathLine` and `KillFeedText` use the name, with "You" and "Player N" as the fallback. `HudTests.cs:297-298` stays green.

**Tests:** codec round trip and broken bytes; a name in the kill feed.

## F4. One rule chain for damage to players — new `S/Net/Combat/DamageRules.cs`

```csharp
public interface IDamageRule
{ bool Allows(in ShotHit hit);                       // false = nothing happens
  bool IsPrey(int entityId, Vector3 feet); }         // false = zombies ignore this player
public static class DamageRules
{ public static void Add(IDamageRule rule); public static void Remove(IDamageRule rule);
  public static bool Allows(in ShotHit hit); public static bool IsPrey(int entityId, Vector3 feet); }
```

- `DamageService.OnHit` (line 116), right after `_stats.Hits++`: `if (!DamageRules.Allows(hit)) { _stats.Refused++; return; }`.
- This covers bullets, pellets, projectiles, melee, zombies and water. A refused hit gives no marker, no armor wear and no kill.
- One "no" is enough. Only when every rule said yes is each told `Landed(hit)`, where it may remember the hit; `Allows` has no side effects, so order never matters. No allocation.
- `FishNetZombies` prey list (line 289): skip players for whom `IsPrey` is false.
- Party rules must find the attacker by `hit.AttackerClientId` (a projectile outlives its shooter's body) and the victim by entity id.

**Tests:** no rules gives the same result as before; a refused hit changes neither health, armor nor batch; a removed rule is gone.

## F5. Zones in `S/Net/MapInfo.cs`

```csharp
[Serializable] public struct MapZone
{ public string Id; public string Name; public Vector3 Centre; public float Radius;
  public int Tier; public bool IsSafe; public int FirstPoint; public int PointCount; }
public MapZone[] Zones = Array.Empty<MapZone>();
public static bool IsSafe(Vector3 feet);             // false without a map; a circle seen from above
public int TierAt(Vector3 position);                 // highest tier there, 0 = none
public bool TryZoneOfPoint(int groundPoint, out MapZone zone);
public uint ComputeHash();                           // map id and every zone, in whole centimetres
```

| File | Edit |
|---|---|
| `LocalMapGenerator.cs` | `FindZombiePoints` (288-343) also returns the zones; points are already added zone by zone. `BakeZombiePaths` adds a "not walkable" `ModifierBox` per safe zone, like the one for water. |
| same | Before `World/Gameplay` is destroyed (line 120) and before points and paths: run every `IMapStep` found with `TypeCache`. |
| new `S/DevTools/Editor/IMapStep.cs` | `public interface IMapStep { int Order { get; } void Add(Transform world, MapInfo info); }` |
| `FishNetJoin.Start` | The part `"map"` becomes `MapInfo.ComputeHash()`. |
| `FishNetZombies.SpawnOne` | Skip places where `MapInfo.IsSafe`. |

Zones stay in both builds. `MapSceneProcessor` keeps clearing only points and paths. No safe zone exists after the foundation.

**Tests:** inside, outside and edge; without `MapInfo`; overlapping zones; the hash changes with a zone.

## F6. No attacks in a safe zone (predicted)

- `WeaponState.cs:365`: `WeaponContext` gets `public bool NoAttack;`.
- `PlayerMotorSimulation.cs:374`: `NoAttack = MapInfo.IsSafe(state.Position)`, the position before the step, the same on owner, replay and server.
- `WeaponSimulation.Shoot`, right after the phase check: with `NoAttack`, end a running burst, drop presses, return false (also no dry-fire click).
- `Swing`: treat `NoAttack` like `Sprinting`.
- Reloading and switching stay allowed.

**Tests:** held automatic, burst across the border, counted presses do not fire on leaving, swing, replay gives the same state.

## F7. Zombie type per place

- `ZombieDefinition`: `public int SpawnMinTier = 0, SpawnMaxTier = 5, SpawnWeight = 100;` in `Validate` and `ComputeHash`.
- New `S/Zombies/ZombieSpawnRules.cs`: `public static int Pick(ZombieDefinition[] definitions, int tier, float random01)`: weighted choice, index 0 when none fits.
- `FishNetZombies.SpawnOne` (line 260) uses it with the tier of the chosen point's zone. With one definition the answer is always 0.
- `ICrowdServer.TrySpawn(string zombieId, Vector3 feet, float yaw, out int entityId)`: server only, false when there is no room.

## F8. HUD registries, assembly `Game.UI`

```csharp
// HudParts.cs
public readonly struct HudFrame
{ public readonly IPlayerMotorView Motor; public readonly Camera Camera;
  public readonly bool IsAlive, KeysAreFree; public readonly float Now; }
public sealed class HudContext
{ public RectTransform Under, Over; public Font Font; public Func<string, Sprite> Icon; }
public interface IHudPart : IDisposable { void Build(HudContext context); void Update(in HudFrame frame); }
public static class HudParts { public static void Register(Func<IHudPart> create); }

// GameScreens.cs : one screen at a time
public interface IGameScreen { void OnClosed(); }
public static class GameScreens
{ public static IGameScreen Current { get; }
  public static void Open(IGameScreen screen);                  // closes the other one, frees the mouse
  public static void Close(IGameScreen screen, bool capture); } // capture only on a key press (browsers)

// Interactions.cs : who gets the F key
public interface IInteraction
{ bool TryOffer(in HudFrame frame, out string prompt, out float metres); void Press(in HudFrame frame); }
public static class Interactions { public static void Register(IInteraction interaction); }

// HudMarkers.cs : compass and map
public struct HudMarker { public Vector3 Place; public Color32 Colour; public string Label; public bool OnCompass, OnMap; }
public interface IMarkerSource { void AddMarkers(List<HudMarker> into); }
public static class HudMarkers
{ public static void Add(IMarkerSource s); public static void Remove(IMarkerSource s); public static void Collect(List<HudMarker> into); }
public interface IMapAction { string Label { get; } bool IsOffered { get; } void Run(float x, float z); }
public static class MapActions { public static void Register(IMapAction action); public static IReadOnlyList<IMapAction> All { get; } }
```

**`GameHud.cs`** (the only change; afterwards closed except one line for P4)
- `Build`: container "Under" before `BuildLoot()` and "Over" after it, then build all parts.
- `LateUpdate`: update the parts after `UpdateLoot`. `OnDestroy`: dispose them.
- Each part runs in its own try/catch. A part that throws is logged once and switched off.
- Not alive or not connected: close the current screen.
- F goes to the first that wants it: loot (`LootPrompt.UsesKey`), then the nearest registered interaction, then missions (`promptIsFree`).

**Other edits**
- `HudBuilder` becomes public.
- `InventoryScreen.Open/Close` go through `GameScreens`.

**Screen rule:** a screen opens and closes only inside `IHudPart.Update`.

**Tests:** empty registries (existing `FieldKitTests.AssertShared` stays green), a throwing part, two screens, F order.

## F9. Typing and text fields

- `PlayerInputSampler`: `public static void SetTyping(object owner, bool typing); public static bool Typing { get; }`. While typing, `Sample` sends no WASD and no Shift. Everything else is already off while a screen is open. `CloseScreens` clears it.
- New `S/UI/UiKit.cs`: `Canvas(name, order, parent)` with raycaster, `Button(...)`, and `Field(...)` returning `UiTextField` (moved out of `AccountMenu.Build.cs` 339-369 and 496-507) with `Submitted` and `Cancelled`. Focus, blur, disable and destroy call `SetTyping`.
- New `S/UI/UiEvents.cs`: `Need(object owner, bool needed)`, the only `EventSystem`. It replaces `AccountMenu._events`.

## F10. Spawner and launch options

- `FishNetPlayerSpawner`:
  - `public bool TryFindGround(float x, float z, out Vector3 feet)`: ray from above, then `Fits`.
  - `public static Func<int, (Vector3 Feet, float Yaw)?> Chooser`: asked in `GetSpawnPose` before the normal rule; null = today.
- `LaunchOptions`:
  - `-devAdmin`: everybody is admin. `-devParty`: everybody is in one party.
  - Both are **ignored with a warning on a server that saves**, and shown in `Describe()`. An editor host that does not save behaves like `-devAdmin`.
- After this, features parse their own options in their own class, as `MissionLaunchOptions` does.

## F11. Reserved asset ids

`client/Assets/Game/Content/AssetRegistry.asset`, entries without a prefab: `zombie.military_sentry`, `zombie.military_corpsman`, `zombie.military_breacher`, `npc.quest_giver`, `prop.stash`. The map picture `ui.map.aldervale` exists only in the local override.

## F12. Contracts and API

**One migration `SocialAndModeration`** (entities in `backend/Api/Data/Social.cs`, `CreateSocial` in `AppDbContext`). Expected SQL:

```sql
ALTER TABLE accounts ADD role varchar(16) NOT NULL DEFAULT 'player',
                     ADD muted_until timestamptz NULL,
                     ADD CONSTRAINT ck_accounts_role CHECK (role IN ('player','admin'));
CREATE TABLE account_relations (account_id uuid REFERENCES accounts ON DELETE CASCADE,
  other_account_id uuid REFERENCES accounts ON DELETE CASCADE,
  kind varchar(16) NOT NULL CHECK (kind IN ('requested','friend','blocked')), created_at timestamptz NOT NULL,
  PRIMARY KEY (account_id, other_account_id), CHECK (account_id <> other_account_id));
CREATE INDEX ON account_relations (other_account_id);
CREATE TABLE parties (id uuid PRIMARY KEY, leader_account_id uuid NOT NULL REFERENCES accounts,
  created_at timestamptz NOT NULL, start_no int NOT NULL DEFAULT 0, start_server_id varchar NULL); -- length as game_servers.id
CREATE TABLE party_members (account_id uuid PRIMARY KEY REFERENCES accounts ON DELETE CASCADE,
  party_id uuid NOT NULL REFERENCES parties ON DELETE CASCADE, joined_at timestamptz NOT NULL, ready boolean NOT NULL DEFAULT false);
CREATE INDEX ON party_members (party_id);
CREATE TABLE party_invites (party_id uuid REFERENCES parties ON DELETE CASCADE, account_id uuid REFERENCES accounts ON DELETE CASCADE,
  invited_by uuid NOT NULL REFERENCES accounts, expires_at timestamptz NOT NULL, PRIMARY KEY (party_id, account_id));
CREATE INDEX ON party_invites (account_id);
CREATE TABLE moderation_log (id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, at timestamptz NOT NULL,
  actor_account_id uuid NULL, target_account_id uuid NOT NULL, action varchar(16) NOT NULL, until timestamptz NULL, reason varchar(200) NOT NULL);
```

- Database defaults let the previous API image keep working after a rollback.
- `party_members.account_id` as the key guarantees one party per account.

**Contracts** (`shared/Contracts`, with their Unity `.meta` files, all listed in `ContractTests.Messages`)

| Type | JSON fields |
|---|---|
| `PlayerStandingDto` | accountId characterId role partyId mutedUntil bannedUntil |
| `RedeemTicketResponse` | + standing |
| `RunPlayersResponse` | players |
| `ModerationRequest` | actorAccountId targetAccountId action minutes reason |
| `ModerationResponse` | targetAccountId mutedUntil bannedUntil |
| `FriendDto` | accountId characterName online inWorld |
| `PartyMemberDto` | accountId characterName online inWorld ready |
| `PartyDto` | id leaderAccountId members startNo startServerId maxMembers |
| `PartyInviteDto` | partyId fromName expiresAt |
| `SocialResponse` | friends requests sent blocked party invites pollSeconds |
| `SocialNameRequest` | characterName |
| `SocialAccountRequest` | accountId accept |
| `PartyAnswerRequest` | partyId accept |
| `PartyReadyRequest` | ready |
| `PartyStartRequest` | serverId |

- Empty string = none. An empty or unknown role = player.
- Example: `"standing":{"accountId":"…","characterId":"…","role":"admin","partyId":"","mutedUntil":"","bannedUntil":""}`.

**Routes.** `ApiRoutes` becomes `partial`, new file `ApiRoutes.Social.cs`:
- player: `GET /api/social`; `POST /api/social/friends/{request|answer|remove}`, `/api/social/{block|unblock}`, `/api/party/{invite|answer|leave|kick|leader|ready|start}`;
- server: `GET /api/gameserver/runs/{id}/players`, `POST /api/gameserver/runs/{id}/moderation`.

New error codes: `unknown_player`, `blocked`, `party_full`, `not_leader`, `not_ready`, `not_allowed`.

**API code in the foundation**
- `GameServers/StandingService.cs`, used by both `JoinService.LoadAsync` (165-194) and the new players route, so the two answers cannot differ. The players route does not touch `last_seen_at`.
- `Auth/RoleCommand.cs`: `dotnet Api.dll role <account> admin|player`, handled in `Program.cs` right after `builder.Build()`. It writes `moderation_log` with no actor. `Program.cs` then ends with `return 0;`.
- Empty `AddSocial()`, `MapSocialEndpoints(player)` and `MapModerationEndpoints(servers)`, called from `Program.cs`. After that `Program.cs` is closed.
- The role is never put in the JWT and can never be changed over HTTP.

**Tests:** migration on existing rows; standing in the join answer, also repeated and resumed; the players list; the role command for unknown and known accounts; the new server route in `AccessTests`.

## F13. Documents

- ADR 014 (these connection points).
- Rows 014-021 as "Planned" in `docs/decisions/README.md`.
- A "New features" section in `client/CLAUDE.md`: own folders, registries, id rules.

**Not in the foundation, on purpose:** item signals, trade, stash, spawn editors, a moderator role, chat storage, menu registry. Each has only one user and belongs to that package.

**Foundation done when:** all Unity and backend tests pass; clean clone builds; two bots and zombies on the grey box give no new errors or corrections; the HUD looks the same; the editor host works.

---

# 2. WORK PACKAGES

**Common rules for every session**
- Own worktree and branch from fresh `main`, own Unity instance. Pin it with `set_active_instance`.
- **Closed files, lead only:** `GameHud.cs`, `Game.UI.asmdef`, `HudParts/GameScreens/Interactions/HudMarkers.cs`, `LaunchOptions.cs`, `FishNetJoin.cs`, `FishNetPlayerSpawner.cs`, `DamageService.cs`, `MapInfo.cs`, `LocalMapGenerator.cs`, `Program.cs`, `AppDbContext.cs`, migrations, `docs/roadmap.md`, `docs/decisions/README.md`, `client/CLAUDE.md`. If something is missing there, ask the lead. Text for the last three goes in the PR under "Docs".
- A new assembly that nothing references needs `[assembly: AlwaysLinkAssembly]`. Server rules sit in an assembly with the constraint `UNITY_SERVER || UNITY_EDITOR`, created by type name. Only `Game.Net.FishNet.*` may reference FishNet.
- Each feature calls `SharedContent.Set("<name>", version)` in `Awake`.
- Clients send requests only. Every request is rate limited. No allocations per tick.
- Never commit `client/Assets/Settings`, `ProjectSettings`, or anything paid. Never touch the main checkout (it holds uncommitted map and character work), the VM or the live game.

| Wave | Packages | Unity projects |
|---|---|---|
| 0 | Missions finish, then Foundation | 1 to 2 |
| 1 | P1 zombies, P2 chat, P3 admin, P4 map, P5 social API | 4 (P5 needs none) |
| 2 | P6 safe zone + stash + quest giver, P7 party client | 2 |
| 3 | P8 trade, then lead's full test | 1 to 2 |

P6 depends only on the foundation, so it may start as soon as one wave 1 Unity project closes.

**Wish 1, right-click equip:** done in fb8d093; the lead runs its test and tries it by hand. No package.

## P1. Limbs, helmets, armor, military zombies — `feat/zombies-armor`

**Goal.** One shot in an arm or leg takes it off, and a shotgun does so easily. Zombie types can have a helmet that stops the first headshot and a vest that weakens body shots, and three military types appear only in high tier zones.

**Rules**

New `ZombieSettings` fields: `OneShotSeversLimbs`, `SeverMinCentiHp`, `PelletsToSeverLimb`, `MaxLimbsPerShot`, `HelmetHits`, `BodyArmorPermille`. Code defaults keep the old rule, so the existing tests stay; `zombie.infected.asset` turns the new one on with 600 / 1 / 2.

- Bullet, projectile or melee: the part that was hit comes off if the hit deals at least `SeverMinCentiHp`. Weaker hits use part health as today.
- Shotgun: pellets of one discharge (same attacker, input tick, kind and victim) are counted per limb. The most-hit limbs come off, at most `MaxLimbsPerShot`. 600 (6 HP) means up to about 25 m with today's shotgun (my calculation).
- Body damage is unchanged. **Do not raise `LimbBulletPermille` or `LimbPelletPermille`**: they also scale body damage (`ZombieDamage.cs:108-109`).
- Helmet: the first discharge that meets the head uses one `HelmetHits` and does no head damage at all. The next distinct discharge kills. Other pellets of the first blast still hurt body and limbs.
- A bare head still always dies. `DamageModel` is not changed.
- Vest: `BodyArmorPermille` through `DamageModel.HitCentiHp(..., armorPermille)`, so weapon penetration counts. `ZombieServer.OnHit` passes the value to `ZombieDamage.Add`.

**Wire, no extra bytes**
- Enter word bit 30 = helmet gone. Event kind 4 `HelmetLost`, third kind bit = bit 7. Confirm bit 6 = blocked.
- Part `"zombies.wire"` = 2.

**Own files:** `S/Zombies/ZombieArmorLook.cs`, `T/Zombies/ZombieArmorTests.cs`, `T/Zombies/ZombieLimbRuleTests.cs`, three definition assets.

**May edit**
- Everything in `S/Zombies/**` and `S/Net/FishNet.Zombies/FishNetZombies.cs`.
- `CombatServices.cs`: only `HitConfirmInfo.Blocked`.
- `HudModels.cs`: only the hit marker. Give `Blocked` an explicit rank, because `Trigger` compares kinds by number.
- `CombatFeedback.cs` (own sound), `DamageTab.cs:54` (text), `ZombieCatalog.asset` (append).

**Must not touch:** `DamageModel.cs`, weapon content, inventory.

**Dev tool:** `ZombieDefinitionEditor` shows shots per limb, helmet, armor and tier.

**Tests**
- one shot per weapon and part; pellet grouping and cap;
- one blast can never strip and kill; two shooters in one tick;
- late joiner sees the right helmet; a reused slot starts with a new helmet;
- codec bits; spawn by tier.

**Done:** measured again with many cut zombies on screen in a browser build (ADR 006 never measured that). Local look: three `Infected_*` prefabs by id, with a grey box fallback.

**Depends on:** foundation. Fort Kestrel's fixed guards come later through `ICrowdServer.TrySpawn`.

## P2. Chat — `feat/chat`

**Goal.** Players can write to everybody, to those nearby and to their party. The server decides who receives a line, and muted players cannot write.

- **Own:** `S/Chat` (`Game.Chat`: codec, client copy), `S/Chat/Server`, `S/Chat/UI` (references `Game.UI`), `S/Net/FishNet.Chat`, `T/Chat`.
- **Messages:** `ChatSendBroadcast` (channel u8, text), `ChatLineBroadcast` (channel u8, client id u16, text). At most 120 characters, control characters removed, no rich text. 1 line per second, burst 5. Nearby = 60 m.
- **UI:** Enter opens, Enter sends, Escape closes, Tab changes channel. Bottom left from (28, 220), about 520 x 220. The text field is built when chat first opens, because a HUD test forbids one in `GameHud.Build`.
- **May edit:** nothing existing.
- **Uses:** `Directory`, `ClientPlayers`, `HudParts`, `GameScreens`, `UiKit`.
- **Tests:** who receives what per channel; muted; too fast; too long; unknown channel; a party change takes effect; WASD sends nothing while typing.
- **Done:** tried in a browser, including å, ä, ö, paste and Escape.

## P3. Admin — `feat/admin`

**Goal.** Accounts with the admin role open a panel with god mode, teleport, player list, kick, mute and ban. The server checks the role on every single request.

- **Own:** `S/Admin`, `S/Admin/Server`, `S/Admin/UI`, `S/Net/FishNet.Admin`, `S/Net/FishNet/FishNetPredictedMotor.Teleport.cs` (new partial), `backend/Api/Moderation/`, `T/Admin`, `backend/Api.Tests/Persistence/ModerationTests.cs`.
- **Panel:** god mode (also: zombies ignore me), heal, teleport to a place or player, bring a player, spawn a zombie type, supply crate through `IInventoryServer.DropCrate` (never items straight onto a character), kick, mute and ban with minutes and reason.
- **Keys:** F10, and the key left of 1 as a fallback in browsers.
- **God mode:** an `IDamageRule` by character id. It also stops drowning. Off again after leaving the server.
- **Teleport:** `public bool ServerTeleport(Vector3 feet)`:
  - sets position, zeroes velocities and vault, moves the body;
  - runs in post-tick, never inside replicate;
  - `PoseInterpolation.Feet` in `S/Net/RemoteView.cs` snaps when two states are more than 8 m apart, which fixes the remote picture and the server's rewind together.
- **On the map:** registers the `IMapAction` "Teleport here".
- **API moderation route:** the API itself checks that the actor is admin, has an open session in this run, and that the target is not an admin. It writes `moderation_log` in the same transaction.
- **May edit:** `RemoteView.cs` (above), `JoinRefusal.cs` (`Kicked = 9`; today anything above `TakenOver` retries by itself, so `TryAgain` must exclude it), `MenuText.cs` (one text), `infra/README.md` (role command).
- **Must not touch:** `AccountMenu*`, `DamageService.cs`, `SaveLink.cs`.
- **Tests:** a normal player sending every request changes nothing; a role removed while playing works within seconds; god mode against bullets, zombies and water; teleport is not a hit or a rewind smear; kick does not reconnect; a forged actor is refused by the API.
- **Done:** every accepted command gives one `[Admin]` line in the server log.

## P4. Map on M and compass markers — `feat/map-screen`

**Goal.** M opens a map with the player, zones and markers. The same markers show on the compass.

- **Own:** `S/MapUI` (`Game.MapUI`), `Content/Map/MapPicture.asset` (map id, picture id, size 1650 m, centre 0/0), its editor check, `T/MapUI`, its own mission marker source reading `ClientMissions.Local`.
- **Math:** `u = 0.5 + x/1650`, `v = 0.5 + z/1650`, north up. Wheel zooms, drag moves, right click runs the first offered `IMapAction`.
- **Without the picture or `MapInfo`:** a dark square with grid, 400 m wide. Without the Field Kit art: a small plain compass, so markers exist on a clean clone.
- **May edit:** `FieldKitView.cs` (markers beside the strip), `GameHud.cs` (**one line** in `UpdateKit`, the only exception), `LocalHudSetup.cs` (one line: picture at 1024, about 512 kB before compression).
- **Must not touch:** `HudModels.cs` (P1), `MissionHud.cs` (P6). Do not use `HUD_IslandMap.prefab`: 659 objects, and its script cannot be referenced.
- **Tests:** world to picture and back, marker position at 0/360 degrees, edges, no allocation in an open map per frame.
- **Done:** a browser build still under the 150 MB check, frame time with the map open noted.

## P5. Friends, party and lobby in the API — `feat/social-api` (no Unity)

**Goal.** Accounts can have friends, block, make a party of up to four, be ready and start together. Every answer is the full `SocialResponse`.

- **Own:** `backend/Api/Social/`, `backend/Api/Parties/`, tests `SocialTests.cs`, `PartyTests.cs`.
- **May edit:** `PlayerFilter.cs` (one line for "seen now"), `RateLimits.cs`, `appsettings.json`, `infra/.env.example`, `infra/docker-compose.yml`, `TestApi.cs`, `AccessTests.cs` (player routes, append).
- **Rules:**
  - Online = heard from in the last 30 s or in the world, kept in memory.
  - Show and search **character** names, never account names: those are the login names.
  - Lock the party first, then accounts in id order. Never lock a run or ticket.
  - Start: the leader only, everybody ready, server alive; `start_no` + 1.
  - Leader leaves: the longest member takes over. Last one leaves: the party is deleted.
- **Must not touch:** `JournalReplay.cs`, `JoinService.cs`, the schema.
- **Tests:** both request each other; blocked in both directions; two parties at once; full; expired invite; races between invite, leave and start.
- **Local tests without Docker:** own PostgreSQL data folder and port, `ZGZ_TEST_POSTGRES` set (a reader ran 254 tests green that way).

## P6. Safe zone, stash in the world, quest giver — `feat/safe-zone`

**Goal.** A safe place where nobody can attack or be hurt and zombies do not come, with a chest that opens each player's own stash. A quest giver there shows the missions and lets the player follow one.

- **Own:** `S/SafeZone` (layout, markers, rule), `S/SafeZone/Editor` (an `IMapStep` and a small editor), `S/SafeZone/UI`, `S/Net/FishNet.SafeZone`, `Content/SafeZones/`, `S/Inventory/Server/InventoryWorld.Stash.cs`, `T/SafeZone`.
- **Zone:** an `IDamageRule`: no damage if the victim **or the shot's origin** is inside; players inside are not prey.
- **Place:** Coach camp, about (277, 30, -568), radius 40 m (owner decides). The step leaves out zombie points and loot spot 88 there.
- **Stash:**
  - Loaded with the character from the join answer as one more container (`ContainerKind.Stash = 5`), and unloaded with it.
  - Moves are ordinary `Move` commits; the API already accepts own stash ↔ own character. **No API or database change.**
  - `JournalEntries.StateOf` throws for a stash owner today, so that comes first.
  - One shared chest opens a different container per player, so the open container must be separated from the thing on the ground (`Client.Open`).
  - Zone and reach are checked when opening, every tick and when a delayed move runs.
  - 200 slots need pages (`LeftCells = 42`, no scrolling today).
- **Quest giver:** `IInteraction` → list of missions → `ClientMissions.Track(int mission)`. Client only, so nothing new to trust. Capsule as placeholder, look by id `npc.quest_giver`.
- **May edit:** all of `S/Inventory/**`, `S/Persistence/**`, `InventoryScreen*`, `LootPrompt.cs`, `ClientMissions.cs`, `MissionHud.cs` (prefer the followed mission), `GreyBoxSceneGenerator.cs` and `GreyBox.unity` (**only this package**; the grey box gets a `MapInfo`, a zone, a chest and an NPC), `MapSceneProcessor.cs` (a map without a "World" root is left alone), `GameRulesTests.cs` (replace its shadow stash).
- **Must not touch:** `MissionServer.cs`, `MissionMessages.cs`, `FishNetMissions.cs` (P7), backend code.
- **Tests:** shooting in, out and inside; a projectile in the air; two players at one chest never see each other's things; an unknown stash item does not block joining and keeps its slot; random item operations with the stash; the journal against the real API; equal collider counts in both builds.

## P7. Friends, party and lobby in the game — `feat/party`

**Goal.** In the menu players see friends, invite, get ready and start together. In the game a party cannot hurt each other, sees its members on compass and map, and does missions together.

- **Own:** `S/Social` (`Game.Social`), `S/Social/UI`, `S/Net/FishNet.Party`, `T/Social`.
- **Menu:** friends left, party right, beside the character list. Polls every 3 s in the menu, 5 s in the game. A higher `startNo` makes each member press Play by itself. P opens the panel in the game.
- **Protection:** an `IDamageRule` on `AreTogether`, with 10 s of protection after a split, so nobody leaves and shoots at once. Bullets still stop on the body.
- **Positions:** `PartyPositionsBroadcast`, twice a second, members only, about 10 bytes each. Needed because clients only receive players within 80 m.
- **Missions:** `IMissionWorld.AreTogether(Guid a, Guid b)`. When a step completes, members in the same mission at the same step, alive and within 60 m of the place advance too, **after** the player loop. On the last step each gets an own crate and own waiting time. `FishNetMissions.Know` takes the id from the directory.
- **May edit:** `AccountClient.cs` (one public `Send<T>` around the private `Call`), `AccountMenu.cs`, `AccountMenu.Build.cs`, `MissionServer.cs`, `MissionMessages.cs` (interface only), `FishNetMissions.cs`.
- **Must not touch:** `S/Inventory/**`, `MenuText.cs` (own text class), backend.
- **Depends on:** P5. Test against a local API.
- **Tests:** no damage in a party for bullets, pellets, axe and projectiles; reconnect; a shared step with the list in both orders; a party member who arrives late catches up; a stranger, or a member who arrives after the step is done, gets nothing; without a party all existing mission tests stay unchanged.

## P8. Trade — `feat/trade`

**Goal.** Two players in the safe zone put items on the table and both confirm. The items change owner in one commit or not at all.

- **Own:** `S/Trade`, `S/Trade/Server`, `S/Trade/UI`, `S/Net/FishNet.Trade`, `S/Inventory/Server/InventoryWorld.Trade.cs`, `T/Trade`.
- **Rules:**
  - Whole stacks from the backpack. Every change raises the offer's number and clears both confirmations; a confirmation names the number the player saw.
  - Cancelled by death, leaving the zone, distance or disconnect.
  - Commit only when neither player has a reload or a delayed item change under way.
- **May edit:** `S/Inventory/**` (after P6), `JournalEntries.cs`, `ItemDtos.cs` (`ItemReasons.Trade`), `JournalReplay.cs`: reason `trade` only, between two different characters in this run. Player to player stays refused for every other reason.
- **Depends on:** P6.
- **Tests:** random trades with stash and shooting mixed in; books balance; no room or too heavy undoes everything; the real journal against the real API; `FromPlayerToPlayer_IsRefused` stays green.
- **Deploy:** the API with `trade` must be live **before** the game server. A refused journal entry stops the server for everybody.

---

# 3. ORDER OF MERGES

| # | Merge | Test again before going on |
|---|---|---|
| 1 | `feat/missions` | All tests; both missions with the mission bot; loot and shooting |
| 2 | Foundation | All Unity and backend tests; migration on a copy with existing rows; host, two bots, zombies; reconnect and respawn; HUD comparison; WebGL compiles |
| 3 | P5 social API | Backend tests; old game build still joins |
| 4 | P4 map | HUD, inventory, missions on F, build size |
| 5 | P2 chat | Keys while typing, pause menu on Escape, inventory keys |
| 6 | P1 zombies | Zombie and weapon tests, hit markers, bandwidth, browser frame time |
| 7 | P3 admin | Movement correction counts, remote players' hit tests, teleport from the map |
| 8 | P6 safe zone + stash | All item tests and `GameRulesTests`; shooting at the zone border; both map builds |
| 9 | P7 party | Damage rules together (god, zone, party; now also `DamageRuleOrderTests` in Game.Tests.Admin); missions alone and together; login and menu |
| 10 | P8 trade | Everything about items; then the full round below |

- Order 3 to 7 may change with who is finished first. 8 → 10 and 3 → 9 may not.
- After each merge the open branches rebase on `main`, and the lead updates roadmap, ADR table and `CLAUDE.md`.

**Full round at the end.** Four clients (two in a party, one admin, one stranger), a saving server and a local API: lobby start, mission together, safe zone, stash, trade, chat, ban, a server kill in the middle, then compare every item with the database.

**Going live** needs the owner's yes each time. Order: backup, API, then game server and web page together. The Alder Vale scene has to be generated again after merges 2 and 8, on the owner's PC, without overwriting the local map work.

---

# 4. NUMBERS AND NAMES

**ADRs**

| No. | Subject | Package |
|---|---|---|
| 013 | Missions | taken |
| 014 | Connection points, player directory, roles | Foundation |
| 015 | One-shot limbs, helmets, armor (replaces parts of 006 Z3/Z-Q2 and 009 item 1) | P1 |
| 016 | Chat | P2 |
| 017 | Admin | P3 |
| 018 | Map and compass | P4 |
| 019 | Friends, party, lobby (names the change to 013 M3). Two files by mistake: the API half `019-friends-party-lobby.md` and the game half `019-party-in-the-game.md` | P5 writes, P7 adds |
| 020 | Safe zone, stash in the world, quest giver | P6 |
| 021 | Trade | P8 |

**Migrations:** only `SocialAndModeration`, foundation. No package makes one. If one is needed after all, the lead makes it.

**Messages (struct names must be unique)**

| Package | Messages |
|---|---|
| Foundation | `RosterBroadcast` |
| P2 | `ChatSendBroadcast`, `ChatLineBroadcast` |
| P3 | `AdminRequestBroadcast`, `AdminStateBroadcast` |
| P7 | `PartyPositionsBroadcast` |

P8 has no messages of its own: trade rides on the inventory messages (`InventoryBroadcast`, `InventoryRequestBroadcast`, request kinds 7-12), versioned by the join hash part `itemMessages` = `InventoryCodec.Version`.

**Reserved enum values**

| Value | Package |
|---|---|
| `ZombieEventKind.HelmetLost = 4`, `HitMarkerKind.Blocked = 4` | P1 |
| `JoinRefusal.Kicked = 9` | P3 |
| `ContainerKind.Stash = 5`, `GroundKind.Stash = 3`, `InventoryReply.NotInSafeZone = 69` | P6 |
| `ItemChangeReason.Trade` (after `Expired`) | P8 |

**Keys**

| Key | Use |
|---|---|
| M | Map (P4) |
| Enter | Chat (P2) |
| P | Friends and party (P7) |
| F10, or the key left of 1 | Admin (P3) |
| F | Loot, stash, quest giver, trade, mission |
| Y / N / Shift+N | Answer a trade question: yes, no, no and do not ask again (only while asked, also over the inventory, stash and map, not while typing; P8) |
| Tab or I | Inventory |
| Tab, while the chat is open | Next chat channel (P2) |
| Esc | Closes the open screen; with none open, the pause menu |
| J | Reserved for a mission list |

**Screen places (1080 high)**

| Place | Use |
|---|---|
| Top left, y -28 to -240 | Party list |
| Top left, y -250 | Missions |
| Bottom left, above the vitals | Chat |
| Top right | Kill feed only |
| Centre, y +260 | Party notice |
| Centre, y +210 | Mission notice |
| Centre, y -222 / -250 | Mission prompt and its bar |
| Centre, y -300 | Trade question, "waiting for an answer" and trade notices (drawn above the inventory, stash and map) |

**Join hash parts (`SharedContent`)**

| Part | Changes with |
|---|---|
| `map` | Foundation, P6 |
| `zombies` | Foundation, P1 |
| `zombies.wire` (new) | P1 |
| `roster` (new) | Foundation |
| `chat`, `admin`, `party` (new) | their packages |
| `itemMessages` (new) | P6 and P8: `InventoryCodec.Version`, raised for the stash and for trade (no `stash` or `trade` part); 4 since the inspection fixes (`TradeEnd.NoAnswer` is a new byte value on the wire) |
| `items`, `missions` | unchanged by this plan |

Every such change means server and web page are deployed together.

---

# 5. DECISIONS FOR THE OWNER

Work goes on with the default unless the owner says otherwise.

| Question | Default |
|---|---|
| **Right-click** | From the backpack it swaps with the weapon in your hands. From the ground or a crate a weapon is put on if a slot is free, else it goes to the backpack, so you never lose your gun into a crate by mistake. With a crate open, right-click on your own things still puts them in the crate. |
| **What comes off with one shot?** | The limb is cut where you hit it: thigh = whole leg, hand = hand. The axe does it too. |
| **Shotgun** | At most two limbs per shot, up to about 25 m. Farther away it takes several hits. |
| **Do zombies die from lost limbs?** | No. They crawl on; body damage is as before. |
| **Helmets on zombies** | The first headshot knocks the helmet off, whatever the weapon, sniper included. The next one kills. |
| **Where do military zombies appear?** | In zones of risk 4 and 5, mixed with ordinary ones. |
| **Helmets on players** | Still do nothing against a headshot, as today. Should a helmet save a player once? This needs your answer. |
| **Where is the safe zone?** | Coach camp in the south: shelter, bus, far from zombies, on the way to the two finished missions. Alternative: Reedwater landing in the north. |
| **Do you start in the safe zone?** | No, at the coast as today. It can be switched on later. |
| **Running into the safe zone from a fight** | Protected at once. If this is abused, we add a 10 second delay. |
| **What does the quest giver do?** | Shows all missions and lets you follow one. Missions can still be started without him. |
| **Admins** | You name the first one with a command on the server. Only admin and player exist, no moderators. |
| **Admin panel in the live game** | Yes, but the server checks every command and logs it. ChatGPT.md says a console should stay out of public builds; your new wish goes before that. |
| **God mode** | Stops everything, drowning too. |
| **Party size** | 4. Everybody in the party gets their own reward crate. |
| **Shooting a party member** | No damage, but the body still stops the bullet. Protection lasts 10 s after leaving a party. |
| **Friends list** | Shows character names, never login names. |
| **Lobby** | Ready buttons and a common start. Chat in the lobby comes later; chat in the game comes now. |
| **Chat** | Not stored anywhere. Mute and ban exist. Storing lines for reports would need a decision on how long. |
| **Missions after a server restart** | Progress is lost, as today. |
| **Trade** | Whole stacks from the backpack, not what you wear. |

---

# NOT CHECKED

- Everything that needs Unity, a browser, the VM or the live database.
- The Coach camp in 3D.
- Whether tents or a bus block the way there.
- How FishNet's smoothing looks after a teleport. P3 must try it.
- Whether each worktree can open the local map and art, which are not in git. P1, P4 and P6 need that for their last step; otherwise the lead does it in the main checkout.
- How well the PC handles four Unity projects at once. If it struggles, P4 waits for P2.
- Chat text entry with Swedish letters, and F10, in real browsers.
- Files I know only from the readers' reports, for example the `ZombieBrain` body, `FrameStatsOverlay`, `LocalHudSetup` and the local art prefabs.