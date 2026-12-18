# ADR 023: The survival layer: bleeding, bandages and medkits, food and water

| | |
|---|---|
| **Status** | Proposed |
| **State** | Built and tested on `feat/survival-layer` (2026-12-18): EditMode and backend tests, WSL runs with bots. Not merged, not live |
| **Date** | 2026-12-18 |
| **Deciders** | Project owner. Draft and implementation by Claude Code. |
| **Roadmap item** | Phase 7: "Health, bleeding, bandages / medkits, food & water (light, Infestation-like), stamina" |
| **Supersedes / superseded by** | Gives `Use` of [ADR 007](007-inventory-and-loot.md) its effects; adds needs to the checkpoint of [ADR 010](010-persistence.md) P6 and [ADR 011](011-saved-characters-in-the-game.md) |

## Context

The core loop of Phase 7 is spawn → loot → survive → back to the safe zone → stash. Everything but "survive" works. A player's health only goes down (hits, zombies, water) and comes back only by dying or from the admin panel. Bandages and beans can be found, and `Use` on them works on the server, but it only uses them up: "Effects are Phase 7" (ADR 007).

What exists and is used here:
- Health is centi-HP (100 HP = 10000) on the server in `DamageService`, sent to the owner in an owner-only SyncVar, saved in the 60-second checkpoint (`CharacterStateDto.healthCentiHp`). `IDamageService.Heal` exists (the admin panel uses it).
- `InventoryRequestKind.Use` goes from the client to `InventoryServer`, which consumes the unit through `InventoryWorld.Use` with the journal reason `used`. The API accepts that.
- Every hit, from players, zombies and water, goes through `DamageService.OnHit`, past the damage rules (safe zone, party, god mode), and lands in one batch per tick.
- Stamina is predicted motor state (`MotorState.Stamina`), the same on the owner and the server, bit for bit. This ADR does not touch it.

## For the owner: decisions (answered 2026-12-18)

| # | Question | Answer |
|---|---|---|
| Q1 | How does using an item work? | **Timed, you can walk.** A bar fills; walking and running go on. Firing, reloading or switching weapons cancels it. Another item cannot be used meanwhile ("Already using something"). Getting hit does not |
| Q2 | Does health come back by itself? | **Slowly when fed.** While food and water are both above half and the player is not bleeding |
| Q3 | What starts bleeding? | **Hard hits and some bites.** A hit of 10 HP or more from a player, and one zombie hit in three. Bleeding out counts as a kill by whoever caused it |
| Q4 | What happens when food or water runs out? | **Slow health loss.** It never kills inside the safe zone |

Smaller choices made with them (the owner can change each, they are numbers in the tool):

| # | Choice | Default |
|---|---|---|
| D1 | A new life starts with | full health, full food and water, not bleeding |
| D2 | Food and water | 0 to 100 %; full food lasts **90 min** of play, full water **60 min** |
| D3 | Empty food or empty water | **−1 HP every 10 s** each (both empty: twice that) |
| D4 | Health back when fed | **+1 HP every 10 s** while food and water are both above **50 %** and not bleeding |
| D5 | Bleeding | **−1 HP every 2 s** until a bandage or a medkit stops it. One level only: bleeding or not |
| D6 | Starts bleeding | a single hit of **10 HP** or more from a player weapon (after armor), and **33 %** of zombie hits; never water |
| D7 | Bandage (`med.bandage`) | **3 s**, stops bleeding, **+5 HP** |
| D8 | Medkit (`med.medkit`, new) | **6 s**, stops bleeding, **+40 HP**. Stacks to 3 |
| D9 | Beans (`food.beans`) | **2 s**, **+35 %** food |
| D10 | Water bottle (`drink.water`, new) | **2 s**, **+40 %** water. A new item kind: Drink |
| D11 | An item that would do nothing | is refused and kept: a bandage when not bleeding and at full health, beans at full food, water at full water |
| D12 | In the safe zone | nobody is hurt (as today): bleeding, hunger and thirst do no damage there, but they go on; a bandage works there |
| D13 | Quick keys | **5** bandage, **6** medkit, **7** food, **8** drink: the first matching stack in the backpack. Right-click on a usable item in the inventory uses it |
| D14 | Logging out | food, water and bleeding are saved with the character, like health |
| D15 | God mode, admin "heal" | god mode takes no damage from anything (as today); the admin's heal also stops bleeding and fills food and water |
| D16 | Stamina | unchanged by food, water or bleeding (it is predicted; changing it would cost bandwidth and needs its own round) |

## Design

### S1. Who decides what

The game server decides everything (rule 1). The client sends one thing: the `Use` request it already sends. Food, water, bleeding, the use in progress and their effects live in a server-only survival service, one entry per **character** (not per client or body: a body outlives its client, ADR 014).

### S2. The rules are engine-free and integer

`Game.Survival` (no engine, no netcode, integer only, ticks at 30 Hz) holds:
- `SurvivalSettings`: the numbers of D2 to D6 baked from `SurvivalDefinition` (Resources, edited in `Tools > Survival`). Server only: the client shows what the server sends, so they are not in the join hash.
- `SurvivalState`: food and water (0 to 1000, per mille), bleeding, who caused it, the use in progress, and the countdowns of the slow effects.
- `SurvivalRules.Step`: one tick. It returns the damage and healing of that tick (it never applies them).
- `SurvivalRules.OnHit`: whether a landed hit starts bleeding (the chance comes from a random source passed in, so tests are exact).
- `UseRules`: may this item be used now (D11), what it does (from the item's settings, below), when it ends, what cancels it.

### S3. The items carry their effects

`ItemDefinition` / `ItemSettings` get the effect next to `Usable`: use time (ticks), heal (centi-HP), stops bleeding, food (per mille), water (per mille). They are in the item hash, because the client shows the use time and the effects in the tooltip. `ItemCatalog.ValidateItem` checks them: only on usable items, never on worn ones, ranges. New category `Drink = 8` (appended), id prefix `drink.*`. New items, appended to the catalog: `med.medkit` and `drink.water`, in the loot tables (medkits: military and the clinic, water: houses). `loot.clinic` is a starter table, and the map's Medical places (Clinic, Pharmacy, Triage tents and beds, the fort's Field aid, East shops) take it through `LocalMapGenerator.LootFor`; the playable map has to be made again for that and in the admin crate "Food and bandages". The item catalog hash changes: server and web page go out together.

### S4. Timed use on the server

1. The client sends `Use` (handle, 1) as today.
2. `InventoryServer.Prepare` asks the registered use handler (`IItemUseHandler`, set by the survival feature) when the item has a use time. The handler checks D11, the alive state, and that nothing else is in use, then **starts** the use without consuming anything and answers `UseStarted`. A refusal answers `NothingToGain` or `Busy` (new `InventoryReply` values, appended).
3. Each tick the survival feature checks the body: it fired this tick, its weapon is `Reloading` or `Switching`, it died, it left: the use is cancelled, nothing is consumed. A second `Use` while one runs is refused as `Busy`; the running one goes on.
4. At the end tick it calls `InventoryServer.ConsumeForUse`: the normal `InventoryWorld.Use` path, journaled `used` as today. Only when that succeeds (the item is still in the player's backpack or worn) is the effect applied: `IDamageService.Heal`, bleeding off, food or water up.

Nothing new is predicted: walking, running and firing go on as before on the player's own computer. A use is display state only.

### S5. Damage from survival goes through the damage service

Bleeding, hunger and thirst hurt through `DamageService.OnHit` with a synthetic hit, like drowning does: region torso, armor ignored and not worn, a new `ShotKind.Survival` so that `FishNetCombatOutput` sends no hit marker to anyone and no damage arrow or flash to the victim (the health bar and the bleeding mark show it). So every damage rule applies unchanged: the safe zone refuses it inside (D12), god mode refuses it, the party rule lets it through.
- Bleeding: the attacker of the hit that started it (entity and client id, or the zombie id), weapon index **254** = "bled out". A player who bled out was killed by that attacker; the kill feed says "bled out".
- Hunger and thirst: attacker client id **−4** (`KillFeed.HungerClientId`), "starved". New wire id for the kill feed.
- Health back (D4) and item heals use `IDamageService.Heal`.

### S6. Bleeding starts from the damage that landed

`FishNetPlayerCombat` raises a new static server event `ServerDamaged(DamageEvent)` for every damage event of the flush (next to `ServerDied`). The survival feature decides there (S2) with the final damage after armor, only for a victim still alive.

### S7. What the owner sees

One owner-only message, `SurvivalStatusBroadcast` (about 12 bytes): food, water, flags (bleeding, starving, thirsty), the item in use with its start tick and length. Sent when a flag or the use changes, and when food or water cross a whole percent, at most twice a second. It is a new wire part in `SharedContent` (`survival`), so mismatched builds refuse each other. On the client `ClientSurvival` (static, no netcode) holds the last one for the HUD.

- **HUD:** the Field Kit look gets its Hunger, Thirst and Bleeding art back (`FieldKitView`, `LocalHudSetup`, its test). The plain look gets a HUD part (`HudParts.Register`) with food and water bars and a bleeding mark. Both get the use bar (like the mission bar, at another height) and the quick keys 5 to 8 with how many of each are in the backpack. The use bar is on the HUD layer over the inventory: under the mission bar while playing, under the inventory board and its notice line while that is open. The medkit's icon is the pack's pills picture, because the pack has only one first-aid kit and the bandage has it.
- **Inventory screen:** right-click on a usable item in the backpack sends `Use`; the tooltip says what it does and "Right-click: use". New refusal texts: "Nothing to gain", "Already using something".
- **Sounds:** ids `sfx.player.bandage`, `sfx.player.medkit`, `sfx.player.eat`, `sfx.player.drink` in the local sound registry, played on the owner at the start of a use. `tools/audio/build_sounds.py` makes them from the Survival Sound Kit in the owner's local packs. No sound files in git (rule 4).
- **Not in this round:** an animation for using an item, other players seeing or hearing it, a blood trail, bleeding in the party roster, zombies smelling blood.

### S8. Saved with the character

`CharacterStateDto` gets `hasNeeds`, `food`, `water`, `bleeding`. The API stores them in three new columns of `characters` (`food` and `water` int, `bleeding` bool), NOT NULL with defaults 1000, 1000 and false, so old rows are healthy and full and an older API can still write the table after a rollback, and in `needs_at` (timestamptz, nullable): the `state_at` they belong to. The join answer has `hasNeeds` only when `needs_at = state_at`. An older API after a rollback moves `state_at` without them, so they are stale and the game server starts full. A checkpoint without needs keeps current needs current (`needs_at = state_at`) and marks stale ones stale (`needs_at` null). A death sets `needs_at` null.
- `hasNeeds` false (an older game server): the API keeps what it has. JSON has no "missing", and an older game server's 0 would mean starving.
- `JournalReplay.IsSane`: food and water 0 to 1000 when `hasNeeds`; anything else skips that checkpoint, never refuses the batch (P7).
- A death (`died`): the columns go back to full and not bleeding.
- The join answer carries them in `state`; the game server seeds the survival entry from `CharacterPlace` when the character's first body appears, and from full after a death.
- **Order (ADR 010):** the API goes live before the game server. The game server writes every field of the entry (JsonUtility), and an older API refuses fields it does not know: a refused batch stops the game server.

### S9. Tool, stats, bots

- **`Tools > Survival`** (ADR 012 style, plain words, minutes, seconds, HP and percent): a Rules tab for `SurvivalDefinition` and a Consumables tab for the use time and effects of every usable item. The logic is in a tested plain class.
- **Server stats line:** a `survival` part: players bleeding, uses started, finished and cancelled, damage from bleeding and hunger, health given back.
- **Bots:** the looting bots bandage when bleeding, use a medkit below 50 HP, eat below 30 % food and drink below 30 % water. `-survivalTimeScale N` (server, default 1) makes food and water run out N times faster for test runs. `-survivalKit N` (server, test runs only, default 0 = off, 0 to 20) gives every new life of every player N of each item that heals, stops bleeding, feeds or quenches thirst (today bandage, medkit, beans, water), in the backpack with its starter kit: the same `InventoryWorld.GiveKit` commit, journaled as the starter kit, so the API accepts it. Both options are logged in the `[Survival] server` line.

## Consequences

- Loot matters more: medicine, food and water decide how long a trip can be. The safe zone stays safe.
- A fight leaves marks: bleeding costs up to 30 HP a minute if not treated.
- The checkpoint is a contract change with a migration on live data: back up first, API first.
- The item catalog, the inventory replies and the kill feed change: server and web page go out together (as every content change).
- Stamina, prediction and the per-tick bandwidth are untouched; the survival message is small and sent on change.

## Validation

- EditMode tests: the rules (drain, empty, health back, bleeding chance, bleeding stopped, each item, refusals, cancel by fire, reload, switch, death, another use, item gone at the end), the item validation, the status codec, the HUD part (no garbage per frame), the inventory screen's use plan, the tool's logic.
- Backend: the migration on old rows, the checkpoint with and without needs, a death resets them, the join answer, the contract's frozen names.
- A real run in WSL: a server and looting bots with zombies, `-survivalTimeScale` and `-survivalKit`: bots bleed, bandage, eat and drink; the stats line counts it; no refused journal batch.
