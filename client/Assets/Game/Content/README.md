# Assets/Game/Content

ScriptableObject **definitions** (static content data): `WeaponDefinition`, `ItemDefinition`, `ZombieDefinition`,
loot tables. They will be edited with dev tools (Weapon Creator in Phase 3, Item Editor and Loot Table Editor in
Phase 4) and published to / imported from the API, never hard-coded in scripts. Add every new definition type
together with its editor tool.

- `Characters/`: `PlayerMovement` (`CharacterMovementDefinition`), `PlayerHitboxes` (`HitboxLayoutDefinition`), both
  shared by server and clients and part of the logged settings hash, `PlayerCamera` (`ThirdPersonCameraDefinition`,
  client-only) and `PlayerAnimation` (`CharacterAnimationDefinition`, client-only: animation smoothing, Jump/Land
  detection, remote falling speed; referenced by the generated `NetPlayer` prefab). Each has a custom inspector that
  validates the values and resets them to the code defaults; movement, hitboxes and camera also draw Scene-view
  gizmos (ADR 003); the movement and hitbox inspectors also show the settings hash. Every spawned player
  applies `PlayerMovement` (motor and CharacterController) at start-up; only the placeholder body mesh is sized when
  the scene is generated, so after a capsule change run `Tools > Setup > Create Grey-Box Scene`
  (`CharacterDefinitionTests` fails while the prefab is stale).

- `AssetRegistry.asset`: the committed asset registry (`Game.Core.AssetRegistry`): asset ID -> placeholder.
  `character.player` maps to nothing (the capsule built into `NetPlayer`). The git-ignored local override in
  `Assets/AssetRegistry/Local/` maps IDs to paid art on the owner's PC (see `client/CLAUDE.md`, "Assets by ID").

- One sub-folder per kind, e.g. `Content/Weapons/`, `Content/Items/`, `Content/LootTables/`, `Content/Zombies/`.
- Definitions reference visuals by asset ID (`weapon.ak47`), never by a direct reference to a paid-asset prefab (`Synty/`, `ThirdParty/`).
