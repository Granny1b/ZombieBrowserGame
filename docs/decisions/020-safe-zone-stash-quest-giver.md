# ADR 020: Safe zone, the stash in the world, and a quest giver

| | |
|---|---|
| **Status** | Proposed |
| **Date** | 2026-12-17 |
| **Deciders** | Project owner. Draft and implementation by Claude Code. |
| **Roadmap item** | Phase 7: safe zone and the stash in the world. Package P6 of the [master plan](../master-plan.md) |
| **Supersedes / superseded by** | none. Carries out "In the world" of [ADR 010](010-persistence.md) P8, on top of [ADR 007](007-inventory-and-loot.md) and [ADR 011](011-saved-characters-in-the-game.md) |

## Context

The owner: "I want a safezone prepared as well with a networked stash. Also some quest giver here prepared for."

Today the stash can only be reached in the menu, while no character of the account is in the world. The API already gives a game server the whole stash when a character joins, and already accepts a `move` between a character and the stash of its own account. The game server throws that part of the answer away. This ADR uses it.

There are real players with real items online. Where a choice is between an item that cannot be reached for a while and an item that might exist twice or be gone, the first one wins.

## For the owner: decisions with their defaults

| # | Question | Default | Why |
|---|---|---|---|
| Q1 | Where is the safe zone? | **Coach camp** in the south, about (277, 30, -568), radius 40 m | Shelter and a bus, far from zombies, on the way to the two finished missions |
| Q2 | Does a life start there? | **No**, at the coast as today | |
| Q3 | Running in from a fight | **Protected at once** | If it is abused: a delay of 10 s |
| Q3b | Fighting from the edge: one step in, one step out | **Open, see Z1.** Proposal: whoever hurt another player in the last 10 s is not protected | Without it the edge of the zone is the best place to shoot from |
| Q4 | Must a mission be taken from the quest giver? | **No.** Missions start by themselves as today; the quest giver shows them and lets you follow one | |
| Q5 | Can anything be put in the stash? | **Yes**, also a weapon with rounds in it. No weight limit, 200 slots | As in the menu |

## Design

### Z1. The zone

- A zone is a `MapZone` with `IsSafe` (foundation F5): a circle seen from above. `MapInfo.IsSafe(feet)` is the only question anybody asks. It is in the map of both builds and in the content hash `map`, so a client with another zone is refused at the join (`MapInfo.ComputeHash`, foundation F5).
- Where they are is in one file per map, `Content/SafeZones/<map id>.asset` (`SafeZoneLayout`, with checks in plain words). An `IMapStep` adds the zone, the chest and the quest giver from it while the map is generated; it refuses when somebody could not stand in front of them or see the chest's lid. A build stops when the map no longer has what the file says, also when only the chest has been moved, because both things have a collider. Zombie points and zombie paths inside are left out by the generator (foundation F5, master plan correction 4). Loot spots inside stay in the scene and in the loot layout (`LootLayout`), and are removed only when a scene is built or played (`MapSceneProcessor.LeaveOutLoot`), so nothing is written back to the loot layout.
- **No attacks from inside:** the predicted weapon step does nothing when the player stands in a zone (foundation F6).
- **No damage to anybody inside:** one `IDamageRule`. A hit is refused when **any** of these is inside:
  1. where the server has the victim now, so whoever has reached the zone is safe, however old the shot is;
  2. `VictimFeet`, the rewound place the shot was judged against, so a shot at somebody who was inside when the shooter fired does not count because the victim has stepped out since;
  3. the origin of the shot, so nothing that left a weapon inside hurts anybody outside.

  This covers bullets, pellets, projectiles in the air, melee and zombies. The victim is found by its entity id. A victim without a living object is judged by 2 and 3.
- **Not refused: water and the floor of the world** (`KillFeed.WaterClientId`). The zone has no height, and somebody who fell through the ground under it would fall for ever.
- **The edge.** Somebody who holds the trigger and steps back and forth over the line shoots only while outside, so the shots count, but is hit back only when outside both now and in the rewound pose. A zone can therefore be fought from. The proposal of Q3b closes it within the same rule: it remembers who hurt a player and when, and does not apply 1 and 2 to them for a while. Built as the server option `-safeZoneHurt S`, 0 (off) until the owner has decided. It goes by character, so neither dying nor joining again helps, and an attack counts also when armor leaves nothing of it, but not when another damage rule refused it (the party's 10 s after a split, god mode): that hit never happened. Zombies and the own party do not count.
- **Nobody is pushed out.** The server moves overlapping players apart, also a body whose player has dropped out, so somebody could be shoved over the line in under a minute. In a zone the push is off (`FishNetPredictedMotor.ServerSeparationPush`, foundation).
- **Zombies:** a player inside is not prey, and zombies neither choose a goal in a zone nor walk into it.

### Z2. The stash is one more container of the character

`InventoryWorld` gets a container `ContainerKind.Stash` with the owner `stash:<account id>`.

- **It comes and goes with the character.** Loaded from the same join answer, before anybody can play it, and taken out together with it when the session ends. Neither is in the journal: the API has it already. It stays while the session lasts, also when the player drops out, comes back, dies, or takes the character over from another window. When this server still has the session, the stash in the answer is **ignored**, as the items are: what the game server has is newer. What counts is the session here, not `resumed` in the answer.
- **Who may touch it:** only the character it was loaded for. `MayUse` compares the container with that character's own stash, not with an id the client sent.
- **It is not carried:** it has no weight, is no ammo reserve, does not fall at death, and its weapons cannot be loaded, unloaded, split or dropped. An item goes to the backpack or on the body first.
- **Moves** are the moves that exist: `Move`, `Put`, `Equip`, and the new `Take` (what `Pickup` is for a crate: worn if a slot is free, else as much as slots and weight allow). Each is one `InventoryWorld` transaction with the reason `move`, so it is one group in the journal, one database transaction in the API, and needs **no change there**.
- **The server keeps no second list.** The chest has no items; the open container is the character's own stash.

### Z3. What the game cannot show or does not know

The join must not fail because of the stash, and nothing in it may be deleted or overwritten. So an item that this server cannot handle is **held back**: it does not come into the world, the API keeps it untouched, and **its slot is locked**, so that nothing else can be put there (the database has one item per slot, and a refused journal stops the server for everybody). The player sees a locked cell that says why.

| Held back | |
|---|---|
| its definition, or that of the rounds in it, is not in this build | The cell says "comes back with an update" and does **not** send the player to the menu: an unknown item on a character keeps the character out of the game (ADR 011 S6) |
| its slot is 254 or above | a slot is one byte on the wire and 255 means "any" |
| the answer makes no sense (no id, quantity below 1, slot used twice), or its id is in the world already | also a line for the operator: this is a bug somewhere |
| the content has changed, and putting it right needs more free slots than there are | see below. The cell says "make room and join again": it is only judged while loading |

**Content changed since it was stored.** Every operation insists on today's limits, so the stash is put right by `Repair` like the character, by ordinary journalled operations, when the character gets a body (for every later body there is nothing left to do). **Nothing is destroyed and nothing leaves the stash**: a stack that is too big is split into free slots, and rounds that no longer fit a weapon are unloaded into free slots. Whether there is room is counted while loading, so a repair never stops half-way. Only wear is capped.

**The character's own repair changes as well** (ADR 011 S6), because the way through the menu ends there: somebody takes a stack that was held back out of the stash in the menu, joins, and it is split. Until now the surplus rounds of a weapon were destroyed and what found no slot fell to the ground, where anybody can take it. Now surplus rounds become stacks, and what finds no room goes to a free slot of the **own stash** first, which that very withdrawal has just freed. Only when that is full too, the ground.

**The limit:** `stashSlots` from the answer, at most 254. When it was lowered, items above it stay where they are and can only come out: nothing can be put into, merged onto or swapped with a slot above the limit.

### Z4. Opening it

- The chest is a thing on the ground (`GroundKind.Stash`) without a container and the same for everybody. `Client.Open` becomes its own small object: handle, container, place, and whether it is the stash. The chest's handle opens **the asking character's** stash.
- Changes of a stash are sent to the client of its character only, and only while it is open. Item handles of a stash are given to that client only, and are forgotten with the character.
- Opening, every request while it is open, every tick, and a delayed move when it runs, all check: alive, in reach of the chest, **and** in a safe zone. Otherwise the stash closes and the request gets `NotInSafeZone` or `TooFar`. The checks are inside the delayed operation itself, not only in the tick. Opening what is open already sends nothing again.
- **While the API is silent the stash is closed** (`Saving` is `Stalled` or `Failed`): the game goes on then, but may end without what happened since, and a chest must not look safe when it is not.

### Z5. A delayed weapon change

Taking the weapon from your hands, or the spare rounds it uses, is announced for an input tick a little ahead, and the request runs at that tick (ADR 007 I5). The stash needs no new rule, only the same checks again at that tick: the same opening is still open, the item is still in the container it was in, and Z4. The rounds fired until then are written to the weapon first. Other requests of the player wait meanwhile, also closing the stash: what was put in before is in. When the move is refused then, the weapon step gets the weapon back at once (`PutRight`).

### Z6. A server that does not save

Tests, the editor and the grey box have no API. There each new character gets an empty stash of 200 slots, and a new character is made for each body. So this stash ends with the body, also at death: `RemovePlayer` takes it out with the character, dead or alive.

### Z7. Quest giver

Client only: an `IInteraction` near the NPC opens a list of the missions with their state, and `ClientMissions.Track(mission)` follows one. The HUD and the marker prefer the followed mission, inside `MissionChoice.Find`, except while the bar of another one fills. Doing a step of another mission changes to that one, so nobody has to walk back to the quest giver for it (only a step the player worked on: the client changes when the bar of that mission was running before; a step that comes from the party, ADR 019 G7, leaves the followed mission alone, and a finished one is cleared whoever finished it); one that still has to wait cannot be followed. The server is not told, so there is nothing to trust. The looks are `npc.quest_giver` and `prop.stash` in the local registry (`SafeZoneProp`), a capsule and a box without paid art. `SafeZoneLocalLook` (`Tools > Setup > Map Local Safe Zone Look`, also run by Apply All Local Looks; its own editor assembly, `Game.SafeZone.LocalLook.Editor`, because `Game.DevTools.Editor` refers to `Game.SafeZone.Editor`) maps them by prefab name to a bought character (with the player's generated controller, so it stands idle) and a chest, only in the git-ignored registry. The quest giver's screen closes only on F or Escape (a browser gives the mouse back at a key, not after a click).

## How an item could be doubled or lost

"Journal" means: the batch is stored completely or not at all.

| # | What happens | Danger | Why it does not happen |
|---|---|---|---|
| 1 | The server dies after a move, before the journal was sent | the item in both places or in none | A move is one group with both sides. The API has the state before it, completely. The player loses seconds of moving, no item. When the API was silent before, it is more than seconds, and therefore the stash is closed then (Z4) |
| 2 | The answer of the API is lost, the batch comes again | moved twice | Numbers: what is stored already is skipped (ADR 010 P6) |
| 3 | Swapping with, or merging onto, something in the stash | half a swap | One transaction, one group; `CheckBooks` compares the units before and after, and the API counts again |
| 4 | Two windows with one account, the same character | two copies of the stash | One session per character in the game server. The second window takes it over, and the stash in its answer is ignored |
| 5 | Two windows, two characters of one account | two writers | The API has one open world session per account. Should an answer come all the same, loading a second stash of an account throws, the character is taken out again, and that join is refused |
| 6 | The menu stash while in the world | two writers | The API refuses it with `in_world` |
| 7 | Leaving and joining again at once | an old stash | Redeeming waits until everything up to `left` is stored, and the API checks that number |
| 8 | Leaving while a ticket of the same character is being redeemed | an old stash | No session ends while a ticket is being redeemed (ADR 011) |
| 9 | Death with the stash open, or with a delayed move under way | deposited and fallen | The opening closes and the delayed move is cancelled before the body is made. The item was on the character until then and falls |
| 10 | Death | the stash falls or is wiped | The body takes the equipment and the backpack by name. `died` in the API looks at the character's items only |
| 11 | Leaving the zone or the reach with a delayed deposit under way | a deposit from outside | Checked again at the tick; the item stays with the player |
| 12 | Disconnecting with a delayed deposit under way | deposited, but the body still has it | An abandoned body runs no weapon step, so the tick never comes. The move is cancelled when the body dies or goes, and the item is still on the character |
| 13 | The weapon in hand is fired until it is stored | rounds back for free | Rounds are written to the weapon at the tick, before the move. After it the step no longer has the weapon, and `SetRounds` never writes to one the character does not have on it |
| 14 | A reload while the spare rounds go to the stash | rounds twice | Both are transactions on the same stacks, one after the other. The step is corrected to what is there |
| 15 | Storing into the slot of something held back | the server stops for everybody | The slot is locked in the container itself: `FirstFree` skips it, `Move` refuses it, and the last check of every transaction undoes the operation |
| 16 | An unknown item in the stash | nobody can join, or it is deleted | Held back |
| 17 | `STASH_SLOTS` lowered, or above 254 | items gone | Nothing is deleted. Above the limit: can only come out. From slot 254: held back. The menu has to draw these slots too, see "Other side" |
| 18 | A stack limit lowered, the stash is full | the rest gone, or on the ground at the player's feet | Held back as it is. Taken out in the menu and brought into the game, it is split into the backpack and the stash |
| 19 | A client sends a handle from another player's stash, or the slot number of one | theft | Handles are looked up on the server; the container must be the one this character has open, and `MayUse` compares with its own |
| 20 | Two players at one chest | one sees or takes the other's things | There is no shared container |
| 21 | The journal is refused for another reason | everybody's last seconds | As today: the server stops before anything wrong is stored. No new kind of entry is used, so an older API accepts all of this |

## Validation

| # | Test |
|---|---|
| V1 | `InventoryWorld`: load, take out, repair, held back, limit, weights, every operation refused that the stash does not allow; random operations with two players and their stashes, with `FindProblems` after each and the mirror of the journal equal to the world |
| V2 | `GameRulesTests`: the same against the real API and PostgreSQL, with crashes, lost answers and the menu stash in between; every item compared after each |
| V3 | `SaveLinkTests`: random joins, take-overs, deaths and crashes with the stash, against the real API |
| V4 | Match: two players at one chest; opening, moving and a delayed move at the zone's edge; handles |
| V5 | Damage: shooting in, out and inside; a projectile that enters the zone; the victim steps in or out between shot and hit |
| V6 | Both map builds have the same zone and the same number of colliders |
| V7 | A real run: server, API, two players and zombies at the border; the server is killed in the middle, and every item is compared with the database |

## Other side

- **API:** nothing. `STASH_SLOTS` above 254 should not be set: the rest is only reachable in the menu.
- **Menu** (`AccountMenu*`, package P7; asked for through the lead):
  - It draws only as many stash cells as today's limit. An item above a lowered limit then has no cell and cannot be reached anywhere. The grid needs `max(limit, highest used slot + 1)`.
  - It must not let the player take out an item that this client does not know, or a weapon with unknown rounds: that character could not join any more. The text of that refusal should say "put it into the stash".

## What the review changed

An independent review of the first draft against the code found no way to double an item, to give it to somebody else, or to make the API refuse the journal. Worked in above: the way through the menu that destroyed rounds and dropped stacks, the chest while the API is silent, the edge of the zone, pushing, the endless fall, the stash without saving, and the texts that were wrong about abandoned bodies and the menu.

Two reviews of the finished code by independent agents, and a third of the stash code after their findings were worked in, found no way to double, lose or leak an item, to get a batch refused, or to hurt somebody inside or from inside a zone. What they changed: a drag ends when the stash closes, one notch of a trackpad turns one page, "take all" does nothing at the stash, an opening that is already open is not sent again, a map whose chest was moved by hand does not build, and several tests that proved less than their names said.

## Results (2026-12-17)

| # | Result |
|---|---|
| V1 to V3 | `backend/Api.Tests` on the real API and PostgreSQL 16: 297 passed, 0 failed, 1 skipped (needs Docker). `GameRulesTests` writes the journal with the game server's own `JournalEntries`. Each of four bugs put in on purpose (no lock, a wrong slot in the journal, everybody's stash open to everybody, swapping above the limit) was caught |
| V4, V5 | Unity EditMode: 1451 passed, 0 failed, 13 skipped (need the paid art). `StashMatchTests`, `SafeZoneRuleTests`, `SafeZoneMapTests`, `QuestGiverTests`, and the stash parts of `SavedCharacterTests` (file `SavedStashTests.cs`) and `InventoryScreenTests` (file `InventoryScreenStashTests.cs`): filter by the class names. With random fights of three players who fire, reload, die and drop out, and a thief who asks for nothing but other people's stash |
| V6 | Grey box: 35 colliders, 1 zone and the same map hash in the server and the Windows client. Alder Vale: 16412 colliders, 31 zones (30 population zones for the zombies, and the Coach camp safe zone, which replaced the Coach camp's population zone) and the map hash 096e435e in the server and the Windows client. The chest and the quest giver stand on the ground at the "Coach shelter", 11 m from the zone's centre. One loot spot lies in the zone and gives nothing |
| V7 | 12 rounds on the grey box, each ended by killing the server process: two players who move things in and out of their stash, one to three who shoot, up to 120 zombies. 447 items were made. After each kill every item had one owner, one place and a history without a gap; what the players saw last in the round in which they stood still at the end was stored exactly; each new server left every kept item as it was; the item this build does not know stayed in its slot; the API refused nothing. 53 attacks on somebody in the zone, or from it, were refused, and nobody lost health between two looks (one a second) from inside |

**Trying it:** the bot option `-botStash S` walks to the chest and moves things for S seconds, then stays there and logs what it has (0 = for ever). The server option `-safeZoneHurt S` is Q3b.

**Not checked:** the look and the feel of it with a person at the screen, the browser build, and the zone with two people who try to abuse its edge.
