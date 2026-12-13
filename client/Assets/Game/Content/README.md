# Assets/Game/Content

ScriptableObject **definitions** (static content data): `WeaponDefinition`, `ItemDefinition`, `ZombieDefinition`,
loot tables. They will be edited with dev tools (Weapon Creator in Phase 3, Item Editor and Loot Table Editor in
Phase 4) and published to / imported from the API, never hard-coded in scripts. Nothing is here yet: add the first
definition type together with its editor tool.

- One sub-folder per kind, e.g. `Content/Weapons/`, `Content/Items/`, `Content/LootTables/`, `Content/Zombies/`.
- Definitions reference visuals by asset ID (`weapon.ak47`), never by a direct reference to a paid-asset prefab (`Synty/`, `ThirdParty/`).
