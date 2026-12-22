# ADR 030: The Model Manager, and the Weapon Creator's second round

| | |
|---|---|
| **Status** | Proposed |
| **Date** | 2026-12-22 |
| **Roadmap item** | Phase 3 "Weapon Creator", Phase 8 content tools |
| **Builds on** | ADR 012 (the tools), ADR 005 (weapons), root rule 4 (bought art stays local) |
| **Guide for the owner** | `docs/guides/models-and-weapons.md` |

## Context

The owner designs weapons and does not program. They asked for better weapon tools and for a way to switch models. The game looks every model up by an id. Which bought prefab stands behind an id was decided in code (`LocalAssetRegistrySetup`, the `ILocalLook`s), and a change made by hand in the local registry was gone after the next setup.

Walking the whole path of a new weapon showed where one gets stuck, worst first:

1. A new weapon began with a dropdown "copy of", with no pictures. The kind followed from the source, which nobody said.
2. After making it, the window showed the first page and no hint of what comes next. That a weapon is in no loot list, still has another weapon's hands or is silent had to be found out page by page.
3. Making a weapon could not be undone.
4. Only ammo that already existed could be chosen; new ammo needed assets made by hand.
5. Only one weapon could be compared, never against a vest.
6. Slow steps (making a model ready, starting the game) gave no sign of work.
7. "It starts with" silently ignored a way of firing the weapon did not have.

## Decisions

**M1. One window for every model: `Tools > Model Manager`** (assembly `Game.ModelManager.Editor`, `DevTools/Editor/ModelManager/`). `ModelSlots` lists the ids with plain names in groups. Each slot has a `ModelNeed`: what a model must be to work there. Logic is in plain classes (`ModelSlots`, `ModelRules`, `ModelFacts`, `ModelSearch`, `ModelChoices`, `ModelSwitch`), the window shows it.

**M2. A choice is a file, not an edit of the registry.** `ModelChoices` keeps prefab name, pack name, size, turn and place per id, and the favourites, in the git-ignored `Assets/AssetRegistry/Local/`. The registry is derived from it: `RegistrySaveWatcher` puts the choices in again whenever Unity is about to write the local registry. So a choice lasts through `Apply All Local Looks` and every single setup, and no setup had to learn about it. "Back to the game's own choice" forgets the choice.

A zombie's registry entry also carries its lighter meshes for far away (ADR 026). They belong to one model, so choosing a zombie builds them for that model into a file of its own (`ZombieLocalLook.BuildLighterMeshes`), and going back brings the setup's file back. The artist's `_LOD1..3` prefabs are not offered.

**M3. Only what works can be chosen, and the reason is said.** A zombie needs `ModularZombie` and its parts, a player a Humanoid skeleton, a gun must point forward. What does not fit is grey with the reason. What works but is heavy for a browser gets a warning, not a refusal. The limits for triangles and pieces are about twice what the game's own models have (`ModelRules.Budget`, measured 2026-12-22). A large picture counts only when no other model of the game loads it: the models of one pack share one picture of 4096 pixels, and a warning on every weapon would say nothing.

**M4. Weapons go through the Weapon Creator's path** (`WeaponModelSetup`: parts, muzzle, hands, icon), also for the game's first weapons. Their entries in `WeaponVisuals.asset` belong to the generator, so another model for one of them gets the id `weapon.<name>.own` beside it. Weapon models are therefore committed as names and numbers, as before; all other choices are on this computer only.

**M5. One grid for choosing** (`ModelGrid`, `ModelPickerWindow`): search, kind, pack, pictures. The Weapon Creator's own picker is gone.

**M6. A new weapon has four questions:** kind (pictures), numbers to begin with, model, name. `WeaponStarts` holds the numbers: a weapon of the game, or changes that make a kind the game does not have yet (submachine gun, machine gun, double barrel). They are data for a tool, not values of the game: a new weapon takes them once and owns them from then on. A test gives every start to the game's own checks.

**M7. A list of what is missing** (`WeaponChecklist`), worked out from the assets every time, never stored. One line on every page, the whole list on the first, each with a button to the page. Only "tried it" is remembered, for this computer.

**M8. Making a weapon can be undone** with Ctrl+Z as long as it may still be deleted (never in git, never in a server build: the rule of ADR 012 E5). The assets cannot go through Unity's Undo, so `MadeWeapons` follows it: a remembered step that is undone moves the files to the recycle bin, redo makes the weapon again from the same start. Numbers changed in between are lost on redo.

**M9. Comparing** up to three weapons as a table, charts and recoil, against the body, every vest of the game, the legs or the head (`HitTarget`), from the server's own models.

**M10. New ammo** (`AmmoCreation`, window "Kinds of ammo"): the definition and its item, appended to both lists, whose order is a wire index. Deleting follows the rule for weapons, stricter: builds do not remember ammo, so any server build newer than the file blocks it.

**M11. The Item Editor** (`Tools > Item Editor`, same assembly) does the same for medicine, food, drinks, vests, helmets and backpacks. `ItemFields` is the table of what can be changed per kind, in plain units and inside the limits of `ItemCatalog`; `ItemCreation` makes and deletes. What using an item does can also be changed in `Tools > Survival`: both write the same fields. An item's `ModelId` is not offered, because the game does not draw it anywhere; what is worn on the body comes from the fitted pieces of ADR 028.

## Finding

`HeadshotsKill` is on, and it also kills through a player's helmet: in the game a helmet stops nothing against shots at a player. The tools say so in words. Whether it should is a decision for the owner.

## Consequences

- Model choices exist only in the checkout where they were made. Web builds must come from there.
- Players see a change only after a new web build; for weapons a new server build too. The windows say so.
- `BuildTools` should remember the ids of built ammo and items, as it does for weapons. Then ammo could be deleted by the same rule.
- Switching the player's body leaves the fitted armour (thread `hunter-look`) made for the Hunter; the window warns.

## Checked (2026-12-22)

- Real switches in the editor, in a worktree: chest, quest giver, player, zombie, icon. Each held after its own setup ran again and went back to what the setup had made.
- The windows drawn to pictures and looked at. Making a weapon with a model takes about 1 s, fitting its hands 55 to 87 s. Undo, Redo and deleting left the catalogs as before.
- To choose from: 122 weapon models, 166 characters, 43 zombies, 3270 props, 907 icons. The search for zombies took 30 s the first time, so its answer is kept in `Library`.
- Looking at a model wrote a new drawing order into five committed blood materials: `Material.GetTexture` makes URP work it out anew. Read through `SerializedObject` and drawn with copies now; `LookingAtAModel_ChangesNoMaterialOfTheGame` guards it.
- Not checked: the owner's own hands on the windows (drag, wheel, the button "Try it"), a web build with a switched model, a zombie with its lighter meshes (their builder is on another branch).

## Not in this round

Publishing to the API (ADR 005 W15), new classes of weapons, editing the models themselves, looks on the body for new vests, helmets and backpacks.
