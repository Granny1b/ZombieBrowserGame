# ADR 014: Connection points for party, chat, admin, safe zone, map and trade

| | |
|---|---|
| **Status** | Proposed |
| **Date** | 2026-12-17 |
| **Roadmap item** | Foundation of `docs/master-plan.md` |
| **Builds on** | ADR 007, 008, 009, 010, 011 |

## Context

The owner asked for eight features at once: chat, an admin panel, a map, friends and parties, a safe zone with a stash, a quest giver, trade, and armored zombies. They are built at the same time in separate branches. Without a common base each would have changed the same files (`GameHud`, `FishNetJoin`, `DamageService`, `LocalMapGenerator`, the database schema) and would have had its own idea of who a player is.

## Decision

**C1. Features plug in, they do not edit.** The shared files get one connection point each, once. After that they are closed for everybody but the lead session. With no feature installed the game plays exactly as before.

| Question | Connection point |
|---|---|
| Who plays, with which name, role and party? (server) | `PlayerServices.Directory` (`PlayerDirectory`, `PlayerRecord`) |
| The same on a client | `ClientPlayers.NameOf`, `IsTogether`, `LocalRole` |
| Ask the API something outside the save journal | `PlayerServices.RunApi` |
| May this hit hurt? Do zombies see this player? | `DamageRules.Add(IDamageRule)` |
| Heal a player | `IDamageService.Heal` |
| An attack crossed the air from A to B (server) | `ShotPasses.Sink` (`IShotPassSink`, ADR 024) |
| Move a player by hand | in `FishNetSession.ServerBeforeStates` |
| Where does a player start? | `FishNetPlayerSpawner.AddChooser`, `TryFindGround`, `TryStandAgain`, `GetSpawnPose` |
| Which zone is this, is it safe? | `MapInfo.Zones`, `IsSafe`, `TierAt` |
| Add something to the generated map | `IMapStep` (editor) |
| Bought art for an id | `ILocalLook` (editor), `Tools > Setup > Apply All Local Looks` |
| Something on the HUD | `HudParts.Register(() => new MyPart())` |
| A screen with the mouse free | `GameScreens.Open` / `Close`, only one at a time |
| The F key | `Interactions.Register` |
| A dot on the map or the compass | `HudMarkers.Add` |
| A button on the map | `MapActions.Register` |
| A text field, a button | `UiKit`, `UiEvents.Need` |

**C2. A player is its character.** Client ids and entity ids are used again by others and change with every life. A feature keeps its state by `PlayerRecord.Character` or `Account`. A record lives until both the client and the body are gone, so it survives a reconnect and a takeover from another window.

**C3. Role, party, mute and ban come from the API only.** They travel with the join answer, and the game server asks again every 2 seconds (`StandingPoll`). With no answer everybody keeps what was said last. A client is told only its own admin flag and who is in its party. It cannot ask for either.

**C4. A mistake in a feature stays in that feature.** Answers of the API, events of the directory, damage rules, HUD parts and the step before the player states each run guarded, and an error is logged once. A damage rule that throws says "no": nobody loses items because of a bug in it. Calls of the features have their own HTTP client, because Mono opens only two connections to a host per client and a hanging call held the save journal back for 10 seconds in a measurement.

**C5. No attack starts in a safe zone, already in the prediction.** `WeaponContext.NoAttack` is set from the position at the start of the tick, the same on the owner, in a replay and on the server. Who can be hurt there is a damage rule of the safe zone itself.

**C6. Zones are part of the content hash** (`MapInfo.ComputeHash`), because the prediction uses them. A server and a web page with different zones refuse each other.

**C7. `-devAdmin` and `-devParty`** make everybody admin or one party, for tests without an API. A server that saves ignores them with a warning.

## Consequences

- The map formula and the new part `roster` change the content hash: server and web page have to go online together.
- The playable map must be generated again before the next build, else it has no zones.
- A screen closes when the player dies, unless it says `StaysWhenDead` (the chat).
- Nobody is pushed by other players inside a safe zone.
- A screen opens and closes only inside `IHudPart.Update` or `IInteraction.Press`. Clicks and text field events come earlier in the frame, so a part keeps them until then.
- The safe zone, the stash and everything else from the list are separate decisions (015 to 021).

## Results

2026-12-17: 1344 EditMode tests and 285 backend tests pass (real PostgreSQL 16), both maps generated with the new code (Alder Vale: 20 zones).

*Note 2026-12-18:* Alder Vale now has 31 zones: 30 population zones and the Coach camp safe zone ([ADR 020](020-safe-zone-stash-quest-giver.md)), which replaced the Coach camp's population zone.
