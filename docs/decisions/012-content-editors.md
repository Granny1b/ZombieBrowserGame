# ADR 012: The Loot Editor and the Weapon Creator

| | |
|---|---|
| **Status** | Proposed |
| **Date** | 2026-12-17 |
| **Roadmap item** | Phase 3 "Weapon Creator", Phase 4 "Loot Table Editor" |
| **Builds on** | ADR 005 (W13 to W16), ADR 007 (I6, I7), ADR 008 |

## Context

The owner designs loot and weapons and does not program. Until now a loot spot came from code (a marker of the map or a list in a generator), percentages were bare weights in an asset, and a new weapon needed edits in about ten places. Both are data already, so what was missing are the tools.

Two facts shape the decision. The playable map is generated and git-ignored, so spots placed in it by hand were lost with the next run. And one broken loot table made the server start without any loot on the whole map, with one exception in the log.

## Decisions

**E1. Two windows, UI Toolkit** (as ADR 005 W16): `Tools > Loot Editor` (`Game.Inventory.Editor`) and `Tools > Weapon Creator` (own assembly `Game.WeaponCreator.Editor`, above the item, weapon and animation tools). Logic lives in plain classes with tests; the windows only show it. Plain words, percent, metres and seconds on the screen; the integer units of the assets stay.

**E2. Percentages.** One table has one list of shares per zone level; "nothing" is one of them and the list always adds up to 100 %. A row takes from "nothing" first, then the other rows shrink in proportion (`LootShares`). The window also shows the chance per visit, calculated (`LootOdds`), because "5 % per try" is not what a player feels.

**E3. Placed spots are kept in a layout file.** `LootLayout` (editor-only asset, `Content/LootTables/Maps/<map>.asset`, names and numbers, committed) is written whenever the map's scene is saved. The generators (`LocalMapGenerator`, `GreyBoxSceneGenerator`) take the spots from it when it exists, else from the map's markers or the list in code. So the scene is where one works and the file is what lasts. When the two differ (the scene is git-ignored, the file is not), the editor asks which spots to take. A spot is always its own empty object under the root `Loot`.

**E4. Broken loot cannot be deployed.** A server build fails when a table is invalid or a spot names a table that does not exist, when a map has no spots or others than its layout, and when a spot would be stripped from the server (inside `World`, or on a prop). Play mode logs the same as errors.

**E5. A new weapon is a copy of one that works.** The copy gets its own id for good (saved characters refer to it), is appended to the weapon catalog, and gets its item (`WeaponItemSync`: slot, name, icon, weight follow the weapon from then on). It looks and sounds like its source until something else is chosen. No delete once the weapon is in git or was in a server build: a saved character that owns it could not join any more. Every server build adds its weapon ids to `Content/Weapons/BuiltWeapons.txt` (commit it); nothing ever leaves that list. Take it out of the loot tables instead.

**E6. Own model.** `WeaponVisuals.asset` gets two entries for the new model id (the stand-in and the model, by prefab name and pack name, never a path or GUID). The trimmed copy, the icon and the hand fit are made by the existing tools, per weapon. The copy carries the numbers it was made from, so an Undo makes it again. An icon picture the owner chose stays when the model changes. The generator owns the entries of the starter weapons only and keeps all others.

**E7. Sounds.** A weapon's sound for an event is, in this order: its own id if the local sound set has it, the id in the weapon's field, the same event of the weapon it borrows from (the one `FireSoundId` names), which may borrow in turn. Own clips are files in the git-ignored `Assets/ThirdParty/GrandZ/Sound/Own/<sound id>_NN.*`, so the sound set can be made anew from files at any time.

**E8. Tests check rules, not the owner's numbers.** Tests that compared the committed weapons with the starter values now check the starter values in code, and the committed assets against the rules (valid, slot and item agree, every weapon has its sounds, looks and icon, loot tables valid).

## Not in this round

Publishing to the API (ADR 005 W15), editing other items, new weapon classes or ammo types.

## Consequences

- A change reaches players only with a new server build and web build, deployed together. The windows say so.
- Models, icons and sounds are on the owner's PC only. A clean clone shows the box gun and is silent.
