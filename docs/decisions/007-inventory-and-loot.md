# ADR 007: Inventory and loot: item instances, carry limits, ammo as items, loot tables, bodies and the path to persistence

| | |
|---|---|
| **Status** | Proposed. The eight [owner decisions](#owner-decisions) were made on 2026-12-15. Rounds 1 to 3 (rules, netcode, inventory screen) are implemented; the editors are not. The project owner sets `Accepted` (see [README.md](README.md)). |
| **Date** | 2026-12-15 |
| **Deciders** | Project owner. Research and draft by Claude Code. |
| **Roadmap item** | Phase 4, "Inventory & loot (+ Item & Loot editors)": all items. Prepares Phase 5 "Anti-dupe", "Save strategy" and "Crash safety". |
| **Supersedes / superseded by** | none. Builds on [ADR 001](001-netcode-library.md) (interest), [ADR 002](002-backend-stack.md) (API) and [ADR 005](005-weapons-and-combat.md) (loadout, ammo, starter kit, death). Follows the crowd pattern of ADR 006 (zombies, on its own branch). |

**How to read this document.** Statements about our code refer to commit `9e1186b`, read on 2026-12-15. Statements marked **Judgement:** are opinion. Numbers under "Starting values" and "Bandwidth" are targets or estimates, not measurements. Byte counts are payload bytes.

## Context

Phase 3 gives every player the same weapons from a `StarterKitDefinition`, with ammo as a counter per ammo type. Nothing can be picked up, dropped or lost. Phase 4 replaces that with real items, and Phase 5 stores them for good.

Constraints that shape the design:

- **Root rules 1 and 3.** Clients only send requests. Every item has a UUID and exactly one owner (stash, character or world). Ownership changes happen in API transactions and are written to `item_audit`.
- **The weapon step is predicted.** Owner and server both simulate the active weapon every tick (ADR 005 W1). The server owns holstered magazines and reserves and reports them with `WeaponInventory` messages. ADR 005 left the reserve as a counter on purpose, so that Phase 4 can back it with item stacks.
- **The bandwidth budget is full.** Player states alone take about 65 kbit/s of the 64 kbit/s budget at 20 players. Loot must cost close to nothing while nothing changes.
- **Duplication is the worst bug this genre has.** One duplicated item in a persistent economy cannot be taken back. The rules must make it impossible by construction, and tests must try to break them.

## Requirements

| # | Requirement | Weight |
|---|---|---|
| G1 | No operation, in any order or with any input, duplicates or loses an item or a round | Gate |
| G2 | An operation either happens completely or changes nothing | Gate |
| G3 | The server decides. A client cannot name a result, reach into another player's inventory, or learn what a closed container holds | Gate |
| G4 | Every change produces a record that `item_audit` can store | Gate |
| R1 | The Phase 3 weapon prediction keeps working without new mispredictions | 5 |
| R2 | Phase 5 adds storage without changing the rules | 5 |
| R3 | Loot adds at most about 2 kbit/s while running through a town, and nothing while standing still | 4 |
| R4 | Items and loot tables are data a designer can edit and preview | 4 |
| R5 | The rules run without Unity, so they can be tested in milliseconds | 3 |

## Owner decisions

These change how the game feels, so the owner decided them, on 2026-12-15. Every recommended answer was accepted.

| # | Question | Recommended | Owner's answer |
|---|---|---|---|
| Q1 | **What happens when you carry too much weight?** | You cannot pick up more than your limit. Clear, and movement stays as it is | **Refuse the pickup** (as recommended) |
| Q2 | **What is ammo in your backpack?** | Loose rounds in stacks ("60 x 5.56"). A reload takes from the stacks. The other way is magazines as separate items that you fill and swap | **Loose rounds** (as recommended) |
| Q3 | **What do you start with after dying?** | A small kit: fire axe, light pistol with 15 rounds loaded and 15 spare. Enough to defend yourself, too little to make dying free | **Small kit** (as recommended) |
| Q4 | **What happens to the contents when you take off or swap a backpack?** | Contents never travel inside a pack. You can only take it off or swap it when everything still fits in what remains. A pack on the ground is always empty | **Must fit** (as recommended) |
| Q5 | **How long do bodies stay, and when does loot come back?** | A body stays 10 minutes. A loot spot refills 15 minutes after it was emptied, and only when no player is within 60 m | **10 / 15 minutes, 60 m** (as recommended) |
| Q6 | **Does picking up a weapon, armor or backpack put it on?** | Yes, when its slot is empty. Otherwise it goes in the backpack | **If the slot is empty** (as recommended) |
| Q7 | **What happens when somebody closes the game in the world?** | The character stays in the world for 15 seconds and can be killed and looted, so leaving does not save you in a fight | **Stays 15 s** (as recommended) |
| Q8 | **Do items wear out?** | Armor and helmets do: each hit they stop wears them. Weapons do not jam or break for now | **Armor only** (as recommended) |

**Already settled by the roadmap, not asked again:** inventory is slots plus weight, not a grid (section 2); everything you carry can be lost, so a body holds everything (section 1); the stash comes in Phase 5 and only opens in safe zones and the main menu.

## Design

### I1. Definition and instance

**`ItemDefinition`** is what an item *is*: a ScriptableObject in `Content/Items/`, edited in the Item Editor and, like weapons, baked into plain engine-free values (`ItemSettings`) that the rules use.

| Field | Meaning |
|---|---|
| `Id` | `weapon.*`, `ammo.*`, `armor.*`, `helmet.*`, `backpack.*`, `med.*`, `food.*`, `misc.*`. Stable forever |
| `Category`, `DisplayName` | for rules and UI |
| `MaxStack` | 1 = does not stack |
| `WeightGrams` | per unit, whole grams |
| `EquipSlots` | which equipment slots accept it |
| `MagazineSize`, `AmmoIds` | weapons only: rounds it can hold and the ammo it accepts |
| `MaxDurability` | 0 = does not wear |
| `ArmorPermille` | armor and helmets: damage stopped (ADR 005 W9 already has the term, 0 today) |
| `ExtraSlots`, `ExtraCarryGrams` | backpacks only |
| `ModelId`, `IconId` | asset IDs, never paid files |

A weapon or ammo item does not repeat the weapon's numbers. Its `ItemSettings` takes magazine size and ammo ids from `WeaponDefinition`/`AmmoDefinition`, so there is one place to edit them. Ids already match (`weapon.ar_carbine`).

**`ItemInstance`** is one real item: `Id` (UUID), definition, `Quantity`, `Durability`, and for weapons `LoadedAmmo` and `LoadedRounds`. It is an immutable value. Changing an item means writing a new value to its slot, which makes undo trivial (I4).

**Where UUIDs come from.** The game server creates a random UUID when an item first exists: a loot roll, a starter kit, or the new half of a split. They are never reused. A client never receives a UUID. It gets a 32-bit handle that is valid only for this server run, which is smaller and leaks nothing.

**Stacks and identity.** A stack is one instance with a quantity.
- **Split:** the original keeps its UUID with less in it. The part taken gets a new UUID. The record names both.
- **Merge:** the target keeps its UUID. If the source becomes empty its UUID is retired. The record names both.

So history can always be followed, also through "60 rounds became 40 + 20".

### I2. One owner, one place

Every item sits in exactly one slot of exactly one container, and the container has the owner:

| Container | Owner | Slots |
|---|---|---|
| Equipment | character | 7 fixed: primary, secondary, sidearm, melee, armor, helmet, backpack. The first four are in the order of `WeaponSlot` |
| Backpack | character | base slots + `ExtraSlots` of the worn backpack |
| Crate | world | fixed per container type |
| Body | world | equipment + backpack of the dead player |
| Ground | world | one per server, grows as needed. The position of each item is kept by the network layer |
| Stash | stash | Phase 5, only inside the API |

Because the owner is a property of the container, an item cannot have two owners unless it is in two slots, and one index (UUID to slot) makes that impossible to write.

**Equipping is a move.** Putting a rifle in the primary slot is a move from a backpack slot to an equipment slot, with the rule that the item must fit the slot. Long guns fit both long-gun slots, as `StarterKitDefinition.Fits` already says. There is no separate "equipped" flag that could disagree with the place.

**The quickbar** holds item *types*, not items ("key 5 = bandage"), and is a setting on the client. Pressing the key sends a `Use` request for a matching item. It owns nothing, so it cannot duplicate anything.

### I3. Slots and weight

- **Carried weight** = equipment + backpack, including rounds loaded in weapons, in whole grams.
- **Limit** = base + `ExtraCarryGrams` of the worn backpack.
- A stack can be picked up partly: if 100 rounds lie there and 40 fit, you take 40 and 60 stay.
- If a character is ever above the weight or slot limit (a designer lowers a value between sessions), it may still do everything that does not make it worse, one-for-one swaps included. It never gets stuck and nothing is deleted.
- When a smaller backpack is put on, items in slots that disappear move to free slots by themselves. If they do not all fit, the swap is refused and nothing changes (Q4).

**Judgement:** a hard limit (Q1) is also the cheapest to build. A slowdown would make weight an input to predicted movement, so each pickup would need to reach the owner's prediction at the right tick.

### I4. Transactions

All changes go through one type, `InventoryWorld`, which is not networked and knows nothing of Unity.

1. An operation opens a transaction and writes slots. Every write remembers the old value.
2. Before commit, the **result** is checked, not the steps: each touched item fits its slot and stack size, each touched character is within its slots and weight, and **the books balance**: for every item type, the amount after equals the amount before, plus what was created and minus what was used up on purpose. Loaded rounds count as ammo.
3. If any check fails, every slot gets its old value back and the caller gets a reason. Otherwise the changes go to the journal (I10) and then the operation is final. If the journal cannot take them, the operation is undone too: nothing happens without a record.

Checking the result keeps rules like "swap two items" or "change backpack" simple, since the steps in between may be illegal. The balance check is the safety net: a future bug in an operation becomes a refused request and a logged error, not a duplicated rifle.

The game server handles one request at a time on its main thread. Two players grabbing the same item in the same tick are handled in order: the first gets it, the second is refused.

### I5. Ammo and magazines: from the starter kit to items

| Phase 3 | Phase 4 |
|---|---|
| `StarterKitDefinition` builds the loadout on both sides from local assets | The server creates real items and sends the loadout. The kit becomes a list of items (Q3) |
| `Reserve` per ammo id is a counter | `Reserve` = the sum of that ammo's stacks in the backpack. The weapon step does not change |
| A reload lowers the counter | The server's step reports `RoundsLoaded`. The server moves that many rounds from the stacks (smallest stack first, which frees slots) into the weapon item |
| A shot lowers `WeaponState.Magazine` | Unchanged, with no item write per shot. The weapon item's `LoadedRounds` is brought up to date when it matters: holster, reload, drop, move, death, leaving, save. It can only be lowered this way; the difference is recorded as fired |
| One ammo per weapon | `AmmoIds` lists what fits. Switching ammo puts the old rounds back in the backpack and loads the new ones in one step. If the old rounds do not fit, nothing happens |

**Effect on prediction (for the netcode round).** Today "nothing else changes" reserves and slots between messages (`OwnerLoadoutHistory`). With items, pickups and drops change them too.

- A changed reserve uses the existing `WeaponInventory` message, stamped with the last input tick the server has run. `OwnerLoadoutHistory` already replaces values by tick. If the owner starts a reload in the moment before the message arrives, the reconcile corrects it, as it does today.
- A changed weapon in a slot needs a new message: slot, weapon index, magazine, ammo, reserve and input tick.
- **As built (round 2):** both cases use one message, `LoadoutChange`, sent a moment *before* the input tick it applies to. Both sides apply it right after their weapon step of that tick, so nothing has to be corrected. See the round 2 results.
- A change to the weapon in hand always goes through the switch phase (holster or equip time) on the server. Equip times are longer than a normal round trip, so the owner knows the weapon before it can fire.
- A weapon in the middle of a reload or swing can be dropped; the reload is cancelled and rounds that were not loaded never left the stacks.

### I6. Ground loot, containers and bodies

- **Loot spot:** a marker on the map with a loot table, the zone's tier and a refill time. It puts items on the ground or fills a crate.
- **Containers are shared.** Everyone sees the same contents, first come first served, and several players can have one open.
- **Refill** per Q5. A refill only tops up a spot that is empty. Dropped player items are not touched. Equal stacks are joined, and what does not fit in a crate is left out and never existed, so a rich roll fills a small crate instead of being refused (`InventoryWorld.Refill`). The refill count goes up on every attempt, whatever came of it, so the next attempt rolls something else.
- **Items dropped by players** stay on the ground as long as a body (Q5). There is a limit per server (starting value 1500 ground items). Since 2026-12-24 nobody can push out what others dropped: at most 240 things per character (a whole stash and a full pack), its own oldest go first; above 1500 on the server, whoever has the most lying there loses its own oldest. Every expired item is recorded.
- **Death** is one transaction: all equipment and backpack items move to a new `Body` container in the same slots. It runs on the `DeathEvent` of ADR 005. The dead player's new character starts with the Q3 kit. Bodies expire per Q5; what is left in them is destroyed and recorded.
- **Leaving** per Q7 uses the same path: if the character is killed in those seconds, its items are on a body.

### I7. Loot tables

A `LootTableDefinition` describes one kind of place (`loot.house`, `loot.police`, `loot.military`). The map zone gives the tier (1 = countryside, 4 = military base).

- **One table, one weight per tier.** Each row has an item and four weights. A designer sees in one line that a carbine is 0 in tier 1 and 40 in tier 4, instead of comparing four tables.
- **Rows** can also point to another table ("any pistol ammo"), up to 4 levels deep. Circular references are refused when the table is validated.
- **Rolls:** between min and max rolls per refill. Each roll picks one row by weight. An "empty" weight per tier makes nothing a possible result.
- **Amounts:** min to max per row. An amount above the stack size becomes several stacks. Weapons can come partly loaded, with a fill range in permille. Every whole number of rounds in that range is equally likely, the full magazine included.
- **Random numbers** come from our own small generator, not `System.Random` or `UnityEngine.Random`, so a seed gives the same loot on every platform. The seed combines a server secret, the loot spot's id and its refill count. The server logs it, so any roll can be repeated when someone reports odd loot, and a player cannot predict it.
- **Server only.** The roll code and the tables live in a server-only assembly and do not ship in client builds.

### I8. Requests from the client

`InventoryRequestKind` already exists (Pickup, Drop, Move, Split, Use). That set is enough: equip, unequip, swap and merge are all `Move`.

| Request | Fields | The server also checks |
|---|---|---|
| `Pickup` | item handle, amount | within 2.5 m, not through a wall |
| `Drop` | item handle, amount | puts it at the player's feet, not where the client says |
| `Move` | item handle, target container and slot, amount | both containers are yours, or an open world container in reach |
| `Split` | item handle, amount | goes to the first free slot |
| `Use` | item handle | the item can be used. Effects are Phase 7 |
| `Open` / `Close` (new) | container handle | within 2.5 m. Closes by itself when you walk away or die |

For every request the server also checks that the player is alive and spawned, that the request rate is at most 10 per second with a short burst of 20, and that amounts are within range. The item is named by its handle, not by the slot it was in. A request based on an old view is refused (`ItemGone`) instead of moving whatever is in that slot now.

Each request gets an answer: done, or the reason. The client does not predict the inventory. It marks the item as "moving" and waits for the answer, which takes one round trip. **Judgement:** predicting inventory adds a second way for client and server to disagree, for about 100 ms of gain.

### I9. Replication and bandwidth

| Data | Who gets it | When | Size (estimate) |
|---|---|---|---|
| Own inventory, full | the owner | at spawn | about 14 B per item, under 0.6 kB |
| Own inventory, changes | the owner | on change | about 16 B per slot |
| Ground item, crate or body enters | players nearby | once, when it enters their area | about 12 B |
| Leaves or is taken | players who had it | once | 4 B |
| Container contents | only players who have it open | at open and on change | about 12 B per item |
| What others wear (armor, helmet, backpack) | observers | on change | 3 B; the weapon in hand exists already. *Round 2 sends the four carried weapons (4 B); armor, helmet and backpack wait until there is something to draw* |

**Ground items are not network objects.** A plain server array with the 40 m grid of `NetInterest` sends batched enter and leave messages, the same decision and reasons as ADR 006 Z1. Nothing is sent while nothing changes.

**Estimate.** 30 items per 40 m cell, sprinting at about 7 m/s: a new row of 3 cells every 6 s = 90 x 12 B per 6 s = about **1.5 kbit/s** while sprinting through a town, 0 standing still. Joining in a full town costs about 3.2 kB once. Total traffic is already at the budget, so this must be measured together with the open 15 Hz reconcile option (ADR 005 W26).

**Closed containers stay secret.** Their contents are only sent when opened, so a modified client cannot see through crates. Ground items in the area are visible to such a client; that cannot be avoided for something it must draw.

### I10. Phase 5: persistence and `item_audit`

**Every commit returns a list of changes**, and that list is the contract with Phase 5. One change holds: sequence number, item UUID, definition, owner before and after, quantity before and after, related UUID (split or merge) and a reason (loot spawn, starter kit, pickup, drop, move, split, loaded, unloaded, fired, used, worn, death, expired; a merge is a move or pickup with a related UUID). Every change becomes a row in `item_audit`, except a move between slots of the same owner, which only updates the item's slot. Changed quantities count too: picking up rounds onto a stack you already have moves value between owners although neither stack changes owner.

**Saving items per character is not safe.** The roadmap plans a checkpoint every 60 s. Suppose A drops a rifle, B picks it up, B is saved, and the server crashes before A is saved. After the restart both have the rifle. The same happens in reverse as a loss.

**Decision: one ordered journal per game server.** Changes get increasing sequence numbers. The server sends them to the API in order, in small batches (about every second, at once for death and leaving). The API applies each batch in one database transaction and stores the last sequence number of that server. Sending a batch twice has no effect.

- **Crash:** everything after the last stored batch is lost for *everyone* at the same point, so no item is in two places and none disappears. At most about a second of looting is undone.
- **Leaving:** a character is released for another server only after its last change is stored.
- **API unreachable:** play continues and the journal grows. The server stops accepting joins and leaves after a limit. Details belong to the Phase 5 ADR.
- **World items** get a database row when a character first takes them, with "from: world (server id)". Loot that nobody touched never costs a write. What lies on the ground after a restart is gone, except for what Phase 5 chooses to keep.

This satisfies rule 3: the game server decides the move, and the *persistent* owner changes only in the API's transaction. Waiting for the API at every pickup was rejected, since it would add a round trip and make a slow API stop all looting.

Mapping to the roadmap tables: `item_instances.slot` = container and slot; `quantity`, `durability` as they are; `data` holds loaded ammo and rounds; `owner_type`/`owner_id` from the container. `game_servers` gets `last_journal_seq`.

### I11. Code layout

| Assembly | Content |
|---|---|
| `Game.Inventory.Core` (new, `Scripts/Inventory/Core`, no engine references) | item settings, catalog, instance, slots, owners, results, carry rules. Shared: the client uses them to grey out impossible moves |
| `Game.Inventory.Server` (new, `Scripts/Inventory/Server`, no engine references, `UNITY_SERVER \|\| UNITY_EDITOR`) | `InventoryWorld`, transactions, changes, loot tables, loot roller |
| `Game.Inventory` (exists) | later: ScriptableObject definitions, client view of the inventory |
| `Game.Inventory.Tests` (new, `Tests/Inventory`) | EditMode tests |

"No engine references" is enforced by the compiler. A separate test assembly avoids edits to files other branches are changing.

## Starting values

All are data, tuned later. They go in `Content/Items/` with the Item Editor round.

| Value | Start |
|---|---|
| Base slots / base carry weight | 8 slots, 20 kg |
| Small / medium / large backpack | +8 slots, +5 kg / +16, +12 kg / +24, +20 kg |
| Stack sizes | 9 mm 60, .45 60, 5.56 60, 7.62 60, 12 gauge 20, bandage 5 |
| Weights | carbine 3.2 kg, battle rifle 4.3, sniper 5.5, shotgun 3.4, pistols 0.9-1.1, axe 2.5; rounds 8-25 g, shell 45 g; armor 4-9 kg |
| Reach | 2.5 m |

## Rounds after this one

1. **This task:** design, engine-free rules, loot rolls, tests.
2. **Netcode:** adapter in `Game.Net.FishNet`, requests, owner snapshot and changes, loadout from items, ground array, bodies on `DeathEvent`, leaving (Q7).
3. **UI:** inventory screen, loot panel, pickup prompt, quickbar.
4. **Tools and content:** `ItemDefinition` and `LootTableDefinition` assets, Item Editor, Loot Table Editor with preview over N rolls, loot spots and zone tiers on the grey-box map, armor values in the damage model.
5. **Measure:** 20 bots that loot, fight and die; bandwidth, tick time, balance check errors = 0.

## Consequences

- **Positive.** Duplication is stopped in three places: the index, the balance check at commit, and the single ordered journal. The rules are tested in milliseconds without Unity. The weapon step stays as it is.
- **Negative.** The inventory answers after one round trip. Partial pickups and automatic compaction are extra rules to explain in the UI. Loot tables with per-tier weights have wider rows.
- **Risks.** (1) The prediction of reserves now has more sources of change; the netcode round must repeat ADR 005's zero-corrections gate with bots that loot. (2) One journal per server means a failing batch blocks everything behind it; the Phase 5 ADR needs a plan for a batch the API refuses. (3) Total bandwidth is already at its limit.
- **Revisit** if weight should affect movement, if magazines become items (Q2), or if several game servers ever share one world.

## Validation

| # | Check | Pass |
|---|---|---|
| V1 | Randomized operations (valid and invalid) on many characters and containers | After every step each UUID is in one slot, and per item type created - used = present |
| V2 | Refused operations | The whole world is identical to before, down to each slot |
| V3 | Replay: the change list applied to a copy | The copy equals the original, so Phase 5 can rebuild state from the journal |
| V4 | Loot rolls | Same seed = same loot; frequencies match the weights within statistical limits; pinned results for a fixed seed |
| V5 | Netcode round: 8 looting bots, 120 ms | 0 balance errors, 0 new weapon corrections |
| V6 | Final measurement with 20 bots | Loot traffic within R3 |

### Results: round 1, engine-free core (2026-12-15)

- **Built:** `Game.Inventory.Core` and `Game.Inventory.Server` as in I11, without assets, networking or UI. `InventoryWorld` has pickup, drop, move (also merge, swap, equip), equip, split, use, load, unload, fired rounds, wear, loot spawn, starter kit, death to a body, and expiry.
- **Tests:** the whole EditMode suite in batch mode gives 612 passed, 0 failed, 1 skipped (the paid-asset reference check, which has nothing to check in a worktree without paid assets). 56 of them are new.
- **V1-V3 pass.** 8 seeds x 4000 random operations on 4 characters, 2 crates, bodies and the ground. After every step the test counts all items itself, compares the world with a copy rebuilt from the journal alone, and checks that only spawns and kits add units and only firing, using and expiring remove them. Every refusal leaves every slot as it was. Each of the 15 operations must succeed at least 20 times per seed, so the test cannot pass by doing nothing.
- **The safety net works:** 8 deliberately broken operations (item in two places, from nothing, lost, one round too many, unknown id, and so on) are all undone and counted.
- **V4 passes.** Shares match the weights within 5 standard deviations in every tier (40,000 rolls each), the generator matches the published SplitMix64 values, and a separate Python version of the roller gives the same pinned loot.
- **Compiles for both targets** (script compilation, not a full build): the Linux server contains `Game.Inventory.Server`, WebGL does not.
- **Found on the way:** a character above a lowered *slot* limit would have been refused everything. Fixed and tested (I3).
- **Not done:** V5 and V6 need the netcode round. Loading a saved character into `InventoryWorld` comes with Phase 5.

### Results: review fixes (2026-12-15)

A review of round 1 found no way to duplicate or lose an item. It found three smaller defects, all fixed with a test each:

- **A rich roll was refused whole** when it had more stacks than the crate has slots, so small crates stayed empty exactly when the roll was good. Loot now goes through `Refill` (I6). `Spawn` stays all or none.
- **Magazine fill rounded down**, so a full 5-round magazine came in about 1 of 1000 drops. Rounds and durability are now picked as whole numbers (I7). The pinned loot of V4 did not change.
- **A character above a lowered slot limit could not swap weapons** with an item in an overflow slot. One-for-one swaps now work (I3).
- **Tests:** the whole EditMode suite gives 621 passed, 0 failed. The random test also runs `Refill`. A separate random test with its own bookkeeping (1.6 million operations) found no lost or duplicated item.

### Results: round 2, netcode (2026-12-16)

- **Built.** Server: `Game.Inventory.Match` (requests, handles, ground grid, bodies, loot spots, kit, journal), which changes items only through `InventoryWorld`. Network: `FishNetInventory` (one message per tick per client that has news, our own byte format) and `FishNetPredictedMotor.Items`. Client: `ClientInventory`, simple ground drawing, and F / G to pick up and drop. Data: 19 items and 3 loot tables, and 8 test loot spots on the grey-box map. Bots loot, empty bodies, drop, move, split and swap.
- **Weapon prediction.** The plan in I5 would have let a reconcile repair a changed reserve. Instead the server announces every change for an input tick a moment ahead (round trip + 4 ticks), and both sides apply it after their step of that tick. What you gain is in the inventory at once. What you give away stays in the hands until that tick, and later requests wait behind it.
- **Tests.** EditMode 784: 780 passed, 0 failed, 4 skipped. PlayMode 7: 2 passed, 0 failed, 5 skipped (they need the paid art, which this worktree does not have). New: 4 players loot and shoot at random, 6 seeds at 3 delays, with no misprediction, no late change and balanced books.
- **Builds.** Linux server and WebGL (14.8 MB) succeed. The WebGL player contains `Game.Inventory` and `Game.Inventory.Core` only: no server code and no loot tables.

**V5 passes.** Server, bots and a TCP delay proxy on one PC (WSL), 60 ms each way, 130 s per run, loot refilled after 20 s instead of 15 minutes, all items counted again every 5 s, no zombies:

| Run | Balance errors | Weapon corrections, alive | Ammo corrections | Changes (late) | Deaths |
|---|---|---|---|---|---|
| 8 bots | 0 | 0 of 29,866 | 0 of 63 | 216 (0) | 51 |
| 8 bots, 20 ms jitter | 0 | 0 of 30,268 | 0 of 89 | 184 (0) | 37 |
| 8 bots, 2 leave halfway | 0 | 0 of 15,870 | 0 of 41 | 87 (0) | 17 |
| 20 bots | 0 | 0 of 73,703 | 0 of 92 | 1,046 (0) | 318 |

"Alive" matters: a player predicts about one round trip of living ticks before it hears of its own death, and those are corrected (143 in the first run, about 3 per death). That is ADR 005 W10 and happens without loot too (103 in the same run with loot off). The `[Bot]` line now counts them apart.

**Bandwidth**, payload per client, server to client:

| | Loot on | Loot off | Inventory messages alone (on / off) |
|---|---|---|---|
| 8 bots | 34.0 kbit/s | 33.1 | 0.26 / 0.06 |
| 20 bots | 54.3 kbit/s | 53.7 | 0.81 / 0.16 |

- The total moves more between runs (20 bots with loot: 52.6 to 57.1 in four runs) than loot adds, so the last column is the number to trust. It leaves out the loadout changes and the carried weapons, which are small and go through other messages. "Off" is not zero, because the spawn kit and bodies are items too.
- **The total is not solved.** The budget is 64 kbit/s per client. These runs stay below it because the players are spread out; 20 players in sight of each other were estimated at 66-68 before loot (ADR 005), and loot comes on top. The open 15 Hz reconcile option (ADR 005 W26) is still the way to make room.
- **R3 and V6 are not settled.** 0.81 kbit/s is below the 2 kbit/s of R3, but on a map with 8 loot spots, not in a town with 30 items per cell. Measure again when Phase 6 has a town.
- Server cost: 0.04 ms per tick on average with 20 bots.

**Found on the way.** The first runs showed up to 2 "ammo corrections" per 100 messages. The owner had the right numbers: when a pickup fell on the same tick as a reload or a holster, it compared the server's value from before the pickup with its own from after it. The random test had not looked at that counter. It does now, failed in 8 of 18 games, and passes with the fix.

**Limits and differences from the design:**

- A character that leaves is gone after its 15 s, with everything it carried (recorded). Coming back, also within the 15 s, gives a new character. Phase 5 has to store it and give it back. **Since ADR 011:** on a server that saves, the character and its items are stored, and coming back (also within the 15 s) gives the same character back.
- A player who leaves while dead gets no 15 s: the body already holds everything.
- Armor, helmet and backpack of other players are not shown yet, and armor does not reduce damage yet (it does since round 3).
- Not tried by a person yet, only by bots, and not on the VM.

### Review of round 2 (2026-12-16)

Looked for ways to duplicate, steal or lose an item. None duplicates one. What was found and fixed, each with a test unless noted:

- **A swap that waits for its tick** (a gun from a body into a slot that is taken) was announced as it looked when it was asked for. When somebody else took that gun first, the weapon step still got it, and its rounds were written into the other player's gun. When it had been fired and put back, the step had the old number of rounds. Now the request is checked again when it runs (same place, body still open and in reach), and `CharacterWeapons.PutRight` corrects the step in the same tick. The owner is corrected once. Rounds are never written to an item the character does not have.
- F and G never ask for such a swap, but the server accepts it from any client, and the screen of round 3 needs it.
- **The wait had no upper limit.** It follows the measured round trip, which a client can stretch by answering pings late. It counts 30 ticks of it at most (no test).
- **Moving a gun to its other slot, or dropping it and taking it back, skipped the rest of the shot interval**: the bolt sniper fired every 31 ticks instead of 40. The interval now goes on through the change (`WeaponSimulation.BusyTicks`).
- **Without an inventory server** (a Windows build as server) a player whose client left stayed for ever. It is despawned at once now (no test; tried with a Windows build).
- **Drawing:** a thing taken and dropped again between two frames stayed where it was, and a gun swapped into the backpack stayed on other players' backs.

**Checked again after the fixes.** EditMode 805: 803 passed, 0 failed, 2 skipped. PlayMode 8: 7 passed, 0 failed, 1 skipped (no sound bank in this checkout). Linux server, WebGL and Windows builds succeed. The same bot runs as above: 8 bots, 8 with jitter, 8 with 2 leaving, and 20. All had 0 balance errors, 0 mismatches, 0 weapon corrections while alive and 0 late changes. Traffic is the same (34.5 kbit/s per client with 8 bots, 55.7 with 20). Bots do not swap with bodies, so that part is covered by the tests only: 3 cases, and 8 random games with long waits.

Open question, as designed in Q5: a crate or spot refills only when it is completely empty, so one item left behind blocks it.

### Results: round 3, the inventory screen (2026-12-16)

- **Built.** `InventoryScreen` on the HUD's canvas: left what is in reach or in the open body or crate, in the middle what is worn, right the backpack with its weight. Drag and drop, right-click or double-click to send a thing to where it belongs, Shift for half a stack, G to drop, 1 to 4 for the weapon slots, F for everything that fits. Tab or I opens and closes it; F on a body or crate opens it with the contents instead of emptying it at once.
- **The client still predicts nothing.** A thing that was asked for is drawn pale until the server has answered. `InventoryActions` turns a gesture into at most one request and refuses what cannot work (wrong slot, no space) with the same text as the server.
- **The server chooses the slot** when the player does not name one (`InventoryRequest.AnySlot`): right-click, "take all" and dropping on a panel. A client that asks twice before the first answer cannot know which slot is still free, and two moves to the same one would swap with each other.
- **Armor counts** (from round 4). A vest stops its share of a hit on the body, less what the weapon's `ArmorPenetrationPermille` lets through, and loses one point of durability per health point it stopped; worn out it stops nothing. Zombie bites count too, drowning does not. A helmet would do the same for the head, but "any headshot kills" (`HeadshotsKill`) is on, so **helmets have no use at the moment**: an owner decision.
- **Walking goes on** while it is open; looking, aiming and shooting do not (`PlayerInputSampler.ScreenOpen`). The player can be shot meanwhile, as intended by the genre.
- **No EventSystem.** The HUD has no raycaster; the screen tests about 70 rectangles itself.
- **Using items is not offered.** Food and bandages do nothing until Phase 7.
- **Icons** come through `ItemDefinition.IconId` (`icon.<item id>`) and the local registry. Without the local art the cell shows the name.

**Tests.** EditMode 1029 passed, PlayMode 8 passed, none skipped. New for the screen: what each gesture asks for, the pointer (drag, half, beside the board, a gap, single and double click, lost button release), the keys, two requests before the first answer, a body closed before it was open, take all, the largest body fits, armor.

**Reviewed** from four angles, then the fixes again. Worth knowing, all fixed:

- Two quick right-clicks named the same free slot, and the second sent the first item back. Hence `AnySlot`.
- A body closed before the server had opened it stayed open unseen, and right-clicks put things in it. The screen now keeps asking to close it, and only a body it shows counts as open.
- The screen closed by itself when a body was empty, and the next click fired the weapon. It stays open now, and a mouse button that went down on a screen is never the trigger.
- A drag followed the cell, not the thing in it.

**Bots** (8 bots, 150 zombies, island map, 125 s, 40 ms each way, everything counted every 5 s): 0 balance errors, 0 mismatches, 0 late changes, 0 weapon corrections while alive; 256 of 306 requests done, the rest refused for a reason. Server tick 1.6 ms median, 2.9 ms p99.

**In the browser** (headless Chrome, scripted mouse and keys, against a local server): opening, tooltips, dragging, a refused drag, dropping, taking two weapons off quickly, looting a body, take all, walking with the screen open, closing with the button held (no shot). The frame time with the screen open is about the same as without (CPU 3.4 ms median against 3.5).

**Not done:** a person has not tried it yet; controller support; a sound for opening the bag and moving things; showing what others wear.

## Doc updates at merge

All applied: the roadmap, `README.md`, `client/CLAUDE.md`, and the note in ADR 005 (W1).
