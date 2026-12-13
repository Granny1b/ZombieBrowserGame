# Assets/Game/Content

ScriptableObject **definitions** (static content data): `WeaponDefinition`, `ItemDefinition`, `ZombieDefinition`,
loot tables. They are edited with the dev tools (Weapon Creator, Item Editor, Loot Table Editor) and published to /
imported from the API, never hard-coded in scripts.

- One sub-folder per kind, e.g. `Content/Weapons/`, `Content/Items/`, `Content/LootTables/`, `Content/Zombies/`.
- Definitions reference visuals by asset ID (`weapon.ak47`), never by a direct reference to a prefab in `ThirdParty/`.
