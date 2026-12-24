# ADR 031: Weapon customization and scopes

| | |
|---|---|
| **Status** | Accepted: the owner asked for it on 2026-12-22 and leaves the design to the lead |
| **State** | Part 1 (scope, data, rules, models) built on `test/next-wave`. Part 2 (finding, fitting, saving) is planned below |
| **Date** | 2026-12-22 |
| **Roadmap item** | Backlog "Weapon attachments with visual changes"; Phase 3 `WeaponDefinition` attachment slots |
| **Builds on** | [ADR 003](003-third-person-character.md) D3/D5 (camera, aim), [ADR 005](005-weapons-and-combat.md) W13 (baked weapons), [ADR 007](007-inventory-and-loot.md) (items), [ADR 010](010-persistence.md) (saving), [ADR 012](012-content-editors.md) (tools) |

## Context

The owner wants to change scopes, silencers and more on a weapon, and to look through a scope with the sniper. Weapons already name five places for attachments (`AttachmentSlotFlags`: optic, muzzle, grip, magazine, stock), also in the shared contracts, but nothing uses them. The owner's Synty packs (Polygon Military and Polygon Apocalypse) have the models.

## Decisions

**A1. Aiming with a scope is client-only.** Right mouse raises the weapon as before (0.15 s), then the camera goes to the eye, where every shot starts anyway, and the picture opens (0.12 s). Letting go leaves at once. The server sees the same Aim button as always, so nothing is on the wire and no shot is judged differently. The mouse wheel changes the magnification (sniper: 4x and 8x) and does not change weapons meanwhile. The mouse turns the picture at the usual speed on the screen. While reloading or changing weapons the player is out of the scope and sees the hands.

**A2. No sway and no breath to hold.** The game's rule is that the bullet goes where the crosshair is (true aim). The recoil is seen in the scope in full.

**A3. The picture is made in code** (`ScopeHud`): no download. Its canvas lies behind the rest of the HUD, so health and ammo stay readable.

**A4. What draws less far away asks `CameraZoom.Apparent`.** A body at 70 m in an 8x scope is as large as one at 9 m, so its detail and its motion must be those of 9 m. The same goes for where a shot meets the level. The player's own muzzle flash and smoke are left out from 2x on: they would fill the lens just when the hit is to be seen.

**A5. An attachment is data** (`AttachmentDefinition`, `Content/Attachments/`): id for good, one place, the kinds of weapon it fits, its effects, its magnifications, model and icon by id. `AttachmentCatalog` lists them: append only, the position is the number on the wire.

**A6. Effects are changes in permille and are added up** (`AttachmentEffects`, `AttachmentMath`): -150 is 15 % less. So the order of the parts does not matter, and server and client get the same integers. They are applied once to the baked `WeaponSettings` when the loadout changes; simulation, spread, recoil, noise and damage then need no change. Nothing falls below 10 % of the weapon's own value.

**A7. A kind of weapon can come with a part** (`AttachmentCatalog.Standards`): every sniper has the long-range scope, also one the owner makes in the Weapon Creator. Its effects do not count, they are in the weapon's numbers. Fitting another sight takes its place.

**A8. A mounted part belongs to the weapon like the rounds in it.** Fitting destroys the item and writes its id on the weapon's row, taking it off makes an item with a new UUID, both in one API transaction and in `item_audit`: the way loading and unloading ammo works today. A fitted weapon is then dropped, looted, traded and stored as one thing with one owner (rule 3), without child items to move along.
Not chosen: parts as items of their own with the weapon as owner. Every move, trade, stash and death would have to carry them, and one path forgotten makes copies.

**A9. Models** come from the owner's packs through ids, as everywhere. `AttachmentVisuals.asset` names the prefab and pack of each part and the places on each weapon's model. `AttachmentLocalLook` makes local copies with their origin where they are mounted, so one place suits every part of its kind. The sniper's own scope is a separate piece of its model: the local copy leaves it out and the same scope from the pack is mounted instead, so another one can take its place. Only parts a player can see are in the local registry and so in the download.

## The first parts

| Part | Place | Fits | Effect |
|---|---|---|---|
| Long-range scope | optic | sniper (comes with it) | 4x and 8x, handling +10 % |
| Rifle scope | optic | rifles, sniper | 2.5x |
| Red dot sight | optic | all guns | spread -10 %, handling -5 % |
| Silencer | muzzle | pistols, rifles, sniper | heard 70 % less far, damage -8 %, handling +5 %, no flash |
| Muzzle brake | muzzle | rifles, sniper | recoil -20 %, heard 20 % further |
| Vertical grip | grip | rifles | recoil -12 %, bloom -10 % |
| Large magazine | magazine | rifles | +10 rounds, reload +15 % |
| Metal stock | stock | shotgun (the rifles have one) | recoil -15 %, handling +8 % |

With the numbers of 2026-12-24 only the pump shotgun has spread, and no gun has spread per shot: the red dot's spread -10 % works on shotguns only, and the vertical grip's bloom -10 % does nothing. The item's text says so; the data is unchanged.

Every part costs something or takes the place of another. The silencer matters most with many zombies: they hear shots.

## Part 2, in this order

After the running wave, because it touches the inventory, the contracts and the player's code that other threads work on now.

1. **Contracts and API:** `attachments` (up to five ids) on `ItemStateDto`, `ItemDto` and the row of `item_instances`; audit reasons `fit` and `unfit`; one migration. Old rows have none.
2. **Items:** a category "attachment" with an item for each part, generated as `WeaponItemSync` does for weapons; `ItemInstance` carries five bytes.
3. **Server:** requests fit and unfit with the checks (the part fits, both are the player's, the hands are free); `AttachmentMath` where the loadout is made. A magazine that gets smaller gives the rounds back. The catalog's hash becomes part of `SharedContent`.
4. **The wire:** five bytes per weapon in the loadout; other players get them with the weapon index, for the model and the quiet sound.
5. **Screen:** the weapon in the inventory with its places, after ChatGPT's `HUD_Attachments` picture (attach, swap, detach).
6. **Look and sound:** parts of other players' weapons, the longer barrel for flash and tracer, the silenced shot (a sound the owner chooses), the other magazine during a reload.
7. **Loot:** parts in the loot tables. **Tools:** a tab "Attachments" in the Weapon Creator with the places on the model.

## Limits that stay

- **80 m.** The server sends players within 80 m and zombies in the squares around the player (40 to 80 m). A scope shows the map beyond that, but nobody on it, while the sniper is made for 150 m. Sending more in the direction a scoped player looks is a step of its own: it needs the Aim button and a look at the traffic, and is on the list after this wave.

## Consequences

- The scope needs a new web page only, no new server.
- A new optic in the data works at once; other parts have no way into the game before part 2.

## Validation

`AttachmentTests`: effects, order, limits, fits, the content on every weapon with every place, the way into and out of the scope. Pictures and a run in the browser before it goes online.
