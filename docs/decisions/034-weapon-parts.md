# ADR 034: Weapon parts: finding, fitting, saving

| | |
|---|---|
| **Status** | Accepted: the owner asked for it on 2026-12-22 and 2026-12-23 |
| **State** | Built on `wave3/weapon-parts`, not online |
| **Date** | 2026-12-23 |
| **Roadmap item** | Backlog "Weapon attachments with visual changes" |
| **Builds on** | [ADR 031](031-weapon-customization.md) (the parts, their effects, A8), [ADR 007](007-inventory-and-loot.md), [ADR 010](010-persistence.md), [ADR 021](021-trade.md) |

## Context

ADR 031 made the parts, their numbers and their models. This is its part 2: a player finds the eight parts, puts them on a weapon and takes them off in the inventory; they are saved, change the weapon on the server, and are seen on everybody's guns. No item may ever be doubled or lost by it.

Also here, because it came first: the weapon of a dead player lies on the ground.

## Decisions

**P1. A fitted part is a number on the weapon, not an item** (ADR 031 A8). `ItemInstance.Parts` (`WeaponParts`) holds one byte for each of the five places: the part's number in `AttachmentCatalog`, 0 = none. Fitting uses up the item, taking off makes one with a new UUID, each in one commit with its own reason (`fit`, `unfit`) and its own line in the audit. So a drop, a death, a trade or the stash moves one thing, and none of that code had to learn about parts.

**P2. The books count parts.** `InventoryTransaction` already refuses a commit in which units come from nowhere. A part on a weapon counts as one unit of its item, so a forgotten or doubled part refuses the commit, whatever the operation.

**P3. What comes off goes to the backpack**: the part that was in the place, and the rounds a smaller magazine cannot hold. No room = nothing happens. The slot of the part that goes on is free by then, so a swap works with a full backpack.

**P4. Only when the weapon is ready**, and never on one that is reloaded, drawn, put away or in a burst. For a weapon in a weapon slot the change is announced for an input tick a moment ahead (`LoadoutChange`, as every change of ADR 007), and owner and server apply it after their step of that tick. A reload that starts in between ends there and moves no rounds. All checks run again inside the commit.

**P5. A magazine's size is always asked with the parts** (`ItemCatalog.MagazineSize(item, parts)`, `IWeaponLookup.TryGet(index, parts)`). `AttachmentMath.Apply` runs once per weapon and combination and is kept; damage, spread, recoil, noise and speed follow from those settings on both sides.

**P6. Fitting is off unless the API lists `fit` and `unfit`** (`SaveLink.Knows`), like trading. The player then reads "Parts cannot be changed right now. Nothing is lost". This is not a way to run with an API from before the parts: every item entry now has the field `attachments`, and such an API refuses fields it does not know, so it would refuse every batch. The game server looks at the answer that starts its run. When it lists neither reason, it stops with one line in the log, before anybody joins.

**P7. A missing field keeps what is stored.** In a journal entry `attachments` = null means "this server does not know parts", and the API keeps the stored ones; an empty text means none. A part that no longer fits its weapon is taken off when a character is loaded and lies in the backpack. A part this build does not know is treated like any unknown item: the build does not touch it.

The order of the ids in the text follows the places, so it changes when a part gets another place in the content. The API therefore compares them as a set and keeps the text it has stored. Two parts that now claim one place do not keep a player out: the second one comes off when the character is loaded.

**P8. On the wire**: `InventoryCodec` 5 (parts of an item, two requests at the end of the list), the loadout, the trade's items (1 byte without parts, at most 6), and one `SyncVar` for the other players that is sent only when it changes. The join hash has a new part `attachments`. Server and page go online together.

**P9. The look.** Models of a weapon are kept per weapon **and** parts, so two equal guns with different parts are two models. A change on the weapon in the hands swaps the model in place, without a new draw motion. The shot begins at the end of the silencer. A large magazine takes the place of the weapon's own and moves with the hand in a reload. A silenced shot has no flash, is quieter and lower, and has no far sound: the packs have no sound for it.

**P10. The screen.** Under the worn weapons lies a row with the places of the chosen weapon: the one clicked on, else the one in the hands. Only places it has are shown. Drag a part onto the place or onto a weapon, or click an empty place (a "+1" says that something in the backpack goes there); right-click takes it off. The box beside the pointer says in words what a part does and what it fits. The trade names every part before anybody confirms.

**P11. Loot.** Parts are rare in `loot.military` and very rare in `loot.house`, never in the starting kit. The long-range scope is in no list: every sniper comes with one.

**P12. The fallen weapon** is only a picture: the weapon a player held when they died lies beside the body, on the ground under it. The item is in the body, as before.

**P13. What a weapon comes with is not used up for it.** The sniper has its scope anyway. Fitting a found one would change nothing, so the server refuses it (`NothingToDo`), and the screen names the weapon's own part.

## Not chosen

- Parts as items that belong to the weapon: every move would have to carry them, and one forgotten path makes copies.
- Changing the weapon at once instead of at a tick: the owner's prediction would differ for a moment, with a wrong magazine or rate of fire.
- One model per weapon with all parts on it, switched on and off: eight models in every gun for the few that are seen.

## Measured

All on 2026-12-23 on the development PC, with the Linux server build. Bots pick up, fit and take off parts, shoot, reload, swap weapons and die.

**No delay, no loss** (8 bots, 3 minutes): 111 parts put on, 23 taken off, 429 loadout changes reached the bots, none late. Weapon corrections only for players that were dead.

**30 ms each way and 2 % loss** (four runs of 3 minutes with 8 bots: two with parts in the kit, two without; the bots measured 113 to 480 ms round trip, half of them 180 ms or more, because the WebSocket sends lost packets again):

| Kind of change | Changes | Late | Share | Seen wrong for at most |
|---|---|---|---|---|
| Parts | 235 | 13 | 5.5 % | 11 ticks |
| Weapons picked up, dropped, swapped | 640 | 36 | 5.6 % | 22 ticks |
| Spare rounds only | 786 | 62 | 7.9 % | 19 ticks |

- The weapon state of a living player was corrected in 3.50 % of the reconciles with parts and in 3.49 % without. At 0.3 % loss: 0.69 % and 0.59 % (one run each; two equal runs at 2 % loss differed by more than that).
- So a part adds nothing of its own. What is late is the lead of the announced tick (ADR 007) when packets are lost. It was there before, and this round does not change it.
- **A late change ends in the server's state.** The first reconcile after the message replays it. All 13 late parts were followed: 12 were seen to agree with the server in slot and magazine, at most 21 ticks after the message, and one player died first. The weapons and parts in the loadout never differed from the item messages, which come another way, for more than 27 ticks, with or without parts.
- **No shot is counted twice.** The rounds taken from the items (`roundsFired`) were exactly the shots of the server's weapon step in all six runs, 1,718 to 2,100 each, and no shot was reported twice. A shot that only the owner predicted is refused (`notFired`) and costs no round. `PartsThatComeTooLate_EndInTheServersState_AndEveryShotCostsOneRound` checks both in random matches where every change comes too late.
- Item audit every 5 seconds: no problem, no mismatch, no internal error in any run.

The bots' log line ends with these numbers per kind (`LoadoutChangeWatch`).

**Saved players** (the API with PostgreSQL, a saving server, the server restarted between the rounds):

- One bot alone took a heavy pistol with a silencer on it, left, the server restarted, and it came back: the stored items were the same, the silencer still on the pistol. In the next round it left with a carbine with two parts.
- Six bots in three rounds (137 deaths, 47 parts put on, 6 taken off). For each part, the number made less the number used up is the number stored. Every `fit` used up one part and changed one weapon, every `unfit` made one part; no other reason changed the parts of a weapon. 45 fitted weapons went to the ground with a dead player and 20 were picked up, with their parts. No batch was refused, and every stored item equals its last line in the audit. No loadout change was late.

**Tests**: EditMode 2,425 passed, 4 skipped (one outdated test about the wire format failed in the full run; it was corrected and run again with its class); PlayMode 16 passed, 1 skipped; API with PostgreSQL 493 passed, 1 skipped (it needs Docker). The random games against the API also start with content in which a part has another place, or two parts have the same one.

**Download size**: not measured here. The lead builds all threads of the wave together after the merge and measures it there; the limit for this one is 1.5 MB.

## Going online

1. API first: it takes the new field and lists `fit` and `unfit`. The column came with the migration `WeaponParts`.
2. Then game server and web page together.
3. Back behind this version: API, game server and page together, never the API alone (P6). And only while no character owns a part, on a weapon or in the backpack: an older game server does not know these items and would not let that character in.

## Not in this round

- A tab for parts in the Weapon Creator, and parts on the dashboard (round 2).
- A gun lying on the ground as loot does not show its parts.
- A sound of its own for the silenced shot: the owner chooses one.
- How rare parts are is the owner's: `Tools > Loot Editor`.
