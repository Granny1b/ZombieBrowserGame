# ADR 021: Trade between players

| | |
|---|---|
| **Status** | Proposed |
| **State** | Built and tested on `test/master-plan`, not live and not merged to `main`. Built on `feat/trade` (2026-12-18), after [ADR 020](020-safe-zone-stash-quest-giver.md) |
| **Date** | 2026-12-17 |
| **Deciders** | Project owner. Draft and implementation by Claude Code. |
| **Roadmap item** | Phase 7: trade. Package P8 of the [master plan](../master-plan.md) |
| **Supersedes / superseded by** | Opens the rule of [ADR 010](010-persistence.md) P6 that nothing goes directly from one character to another, for one reason: `trade` |

## Context

The owner: "Prepare for trade between players, but only inside of safe zone."

Until now two players could only drop things and hope. The API refuses every entry in which an item goes straight from one player to another, because nothing in the game does that, so it would be a bug or a fraud. A trade is the first thing that does.

A trade has two dangers: an item that exists twice or not at all, and a player who is cheated although everything "worked". Both are treated here.

## For the owner: decisions with their defaults

| # | Question | Default | Why |
|---|---|---|---|
| Q1 | What can be offered? | **Whole stacks from the backpack**, at most 12 on each side. Not what is worn, not from the stash | What you see is what you get. Split a stack first; take things out of the stash first |
| Q2 | May one side be empty? | **Yes**: a present | It is clear on both screens, and both confirm |
| Q3 | How close? | Both in the safe zone and within 5 m of each other, the whole time | |
| Q4 | A fee or a limit? | **No** | |

## Design

### T1. The course of a trade

1. A asks B (in reach, both in the zone, neither in a trade). B sees the question for 20 s and accepts or not. A can have one question open at a time, and after a "no" cannot ask B again for 30 s. A question nobody answers ends as "no answer" without a pause: maybe B did not see it. A question blocks nothing for B: B can ask somebody else meanwhile, and can shut out a player for as long as this server runs (a respawn does not undo it). Taking back one's own question pauses asking that player again for 5 s; a question overtaken by another trade is answered "busy", without a pause.
2. Each puts stacks on their own side. Nothing moves and nothing is reserved: an offer is a list of items the server remembers, each with **a full copy of the item as the other one sees it** (kind, quantity, wear, rounds and their kind). The message needs a field for the kind of rounds; the inventory's own view of an item has none.
3. Both confirm, then the server carries it out. Either can cancel until then.

The server owns all of it. A client sends only: ask, answer, put on the table, take back, confirm (with a number), cancel.

### T2. The number of the offer

- The trade has one number, from a counter of the whole server, so a late message can never fit another trade. **Every** change on either side raises it and clears both confirmations, also one that nobody asked for: every tick, and before every other step, the server compares each offered item with its copy. If it is no longer in that player's backpack or differs in any way (a reload took rounds, somebody dropped or stored it), its line is updated or removed and the number goes up.
- A confirmation names the number the player saw. Another number than the present one is not a confirmation; the client shows the new offer.
- For the player: what changed is marked, and the confirm button is off for 1.5 s after a change. That is comfort. The number is what protects.

### T3. Carrying it out

`InventoryWorld.Trade(a, offersOfA, b, offersOfB)`: one transaction with the reason `trade`.

0. An item named twice, an empty trade, or a trade with oneself is refused before anything else.
1. Each offered item must be in the backpack of the one who offers it and **equal to its copy**. Else `ItemGone`.
2. All of them leave their slots. Then each goes into the first free slot of the other backpack. They keep their ids and are not merged into stacks, so an `item_audit` row reads "this item went from A to B".
3. The checks of every transaction: no slot used twice, all units accounted for, and the slot and weight limits of **both** characters. No room or too heavy on either side undoes everything; both are told whose backpack it was (the check has to report that, today it only says what was wrong), and the number goes up.

4. The traded items are linked in a ring through `Related`: each names the next one, a single one names itself. The API uses it (T6).

It is **one** commit, so one group in the journal and one database transaction. It is never split between two batches. Both characters are in the same run, because one `InventoryWorld` holds both.

### T4. The weapon step

Offered spare rounds may be the reserve of the weapon in hand, which the owner's client predicts. They may not just disappear; they are announced for an input tick ahead (ADR 007 I5), and the two players have different ticks.

**Starting.** When both have confirmed the same number, the trade waits for a moment in which neither has a delayed item change, an announcement that is not applied yet, or a reload under way, and both have a tick to announce for (`TryGetChangeTick`, asked for both before telling either). Then the fired rounds of both are written to their weapons (else a magazine that was just emptied still weighs), T3 is previewed, and from here on no request of either runs.

**Announcing.** To each player, also when there is nothing to lose: only the **spare rounds that leave the own backpack**. Not the net change, as for other requests: here the gain would come up to seconds before the commit, and the step could load rounds that the items do not have and perhaps never get. What is gained is announced after the commit, like any pickup.

**Held.** When a player's tick comes, the step gives up the rounds and the player is *held*. This is a state of `CharacterWeapons` of its own: no `PutRight` after the tick, no `Announce`, no request from the queue, and no comparison by the audit, because step and items differ on purpose.

**Committing.** When the second one is held, T3 runs, after all checks of T5 once more. It is called from that player's weapon step, so nothing in it may throw.

**Releasing.** After the commit, or when the trade has ended for any reason, whoever is held is released with an ordinary `Announce()`: the step gets what the items say now. That is enough, because a trade never touches what is worn.

**The tick that comes too late.** An announcement cannot be called back, because the owner applies it too. So each belongs to **one attempt**. When its tick comes and that attempt has ended (2 s have passed, the other one died, somebody cancelled), nobody is held: the step is put right at once, as after any request that was refused. The same when that player is in another trade by then.

So there is no moment in which one side has given and the other has not.

### T5. What ends a trade

Death, leaving the zone, more than 5 m apart, disconnecting, the character taken over from another window, its object leaving the world, the end of the server, cancelling, 3 minutes without any input. It is checked every tick and right before the commit: both alive, both with a client, both in the zone, close enough, the same number, and the server is saving normally (`Ready`, or `Off` without an API): while the API is silent, a trade could be undone by the end of the run.

"Both with a client" means: the client still plays this very character, and it is the same `JoinAttempt` object as at the start. A body stands for 15 s without its player and is alive, and client numbers are used again, so neither "alive" nor the number is enough.

Death and leaving end the trade from `InventoryServer.Finish`, which runs before the body is made.

### T6. The API

`trade` becomes a reason in the contract (`ItemReasons.Trade`) and one of the balanced reasons of `JournalReplay`. Being balanced is not enough, that would allow it for everything: it gets a rule of its own in `CheckReason` and in `CheckOwners`. It is allowed only when:

- the item belongs to a character before and to **another** character after, both in this run and neither has left, with quantity, wear, rounds and their kind unchanged;
- or it is the tidying of a backpack that every operation may do.

**Half a trade is refused.** Each item of a trade balances by itself, and a present is allowed, so the books alone would not notice when one direction is missing. `Finish` therefore follows the ring of T3: the related item of every traded one must have been traded in the same batch, between the same two characters.

Every other reason still refuses player to player, and `trade` never touches the world or a stash.

**Order of deployment: the API first, then the game server.** An API without `trade` would refuse the batch, and a refused batch stops the server for everybody; two players could do that again and again. A checklist does not help when the API is rolled back later, so the server asks: the answer to starting a run gets a list of the reasons the API knows beyond the first ones (`StartRunResponse.reasons`). An old API does not send it, and then trading is switched off and everything else works. Every journal answer carries the same list (`JournalResponse.reasons`, added after the inspection of 2026-12-18), so a rolled-back API turns trading off at the game server's next stored batch, not only after its run restarts. That cannot save trades that are already waiting in the queue: the old API refuses that batch, and the server stops. So an API rollback stops the game servers cleanly first (they send their last batch), then rolls back the API, then starts the game servers again (procedure in `infra/README.md`).

In the game `JournalEntries.ReasonOf` gets the new reason in the same change; without it the first trade would throw.

### T7. Cheating that is not a bug

| Trick | Answer |
|---|---|
| Swap a good item for a bad one in the last moment | T2: the number |
| The same item with fewer rounds or worn armor | The copy has everything, the other side shows it, and any difference raises the number |
| Ask again and again | One question at a time, 30 s pause after a "no" (none after no answer, 20 s are the wait already), shut out one player; the request limit of the inventory applies. A question never keeps anybody from trading with others |
| Confirm, then pull the plug, so that the trade runs with a body nobody plays | T5: the same player must still be there |
| Get rounds announced, load them, and let the trade fail | T4: gains are announced after the commit only |
| Regret a trade and have the run ended while the API is silent | No commit unless the server is saving |
| Lure somebody out and shoot | Not a matter of trade: nothing has moved before the commit |
| Offer somebody else's item, or one from the ground | Handles are looked up on the server; only what is in the own backpack can be offered |
| Trade with oneself | Two different characters. One account cannot have two in the world |

## How an item could be doubled or lost

| # | What happens | Why nothing is doubled or lost |
|---|---|---|
| 1 | The server dies before the commit | Nothing has moved. An offer is only a list |
| 2 | The server dies after the commit, before the journal is stored | Both players have what they had before the trade. One group: never one side alone |
| 3 | The API stored it, its answer is lost, the batch comes again | Skipped by its number |
| 4 | One side leaves right after the trade | Its `left` comes after the trade in the journal |
| 5 | One side leaves, drops out or is taken over while the trade is being committed | Cancelled. Who is held is released; whose tick is still to come is put right when it comes |
| 6 | Death between the two ticks | Cancelled before the body is made. The item falls with its owner |
| 7 | The same item offered in two trades | One trade per player |
| 8 | An offered item is dropped, stored, worn, used, split or reloaded | Compared with the copy every tick and inside the transaction. While the commit is under way other requests wait, and a reload that still comes through changes the copy's quantity: refused |
| 9 | Both confirm in the same tick | One commit: the state of the trade changes before the transaction runs |
| 10 | A confirmation arrives late or twice | It names an old number, or there is no trade any more |
| 11 | No room or too heavy on one side | All undone |
| 12 | Wearing a smaller backpack between confirming and the commit | The limits are checked in the transaction, on what is worn then |
| 13 | Somebody is over the limit already (content changed) | May trade if it gets no heavier; as with every operation |
| 14 | A reconnect in the middle | Another connection: the trade has ended. Nothing to resume |
| 15 | A trade, then a move to the stash, then a crash | The journal is in order, so the API has a beginning of what happened: none, the trade, or both |
| 16 | The API is old, or was rolled back | Trading is off after the next stored batch. Trades still waiting in the queue would be refused, so a rollback stops the game servers first |
| 17 | Half a trade reaches the API | Refused: the ring is broken |
| 18 | One client sends no input at all after both confirmed | The attempt ends after 2 s. Its late tick finds an attempt that is over |

## Validation

| # | Test |
|---|---|
| V1 | `InventoryWorld.Trade`: presents, full backpacks that only fit because something leaves, too heavy on either side, each kind of difference from the copy, items worn, in the stash, on the ground or of somebody else, the same item twice in the list |
| V2 | Random trades mixed with stash, shooting, reloading, death and leaving; `FindProblems` after each |
| V3 | `JournalReplay`: `trade` only as in T6; every other reason stays refused (`FromPlayerToPlayer_IsRefused` unchanged); a batch with half a trade |
| V4 | The real journal against the real API and PostgreSQL with crashes and lost answers |
| V5 | The two ticks: each of the ends of T5 between the first and the second; one client without input; reloads in the same tick and while held, with a present of rounds; the second tick after the attempt has ended, also when that player is in another trade by then; the audit while somebody is held |
| V6 | A real run with two players; the server is killed during trades and every item is compared |

## Other side

API (done in the same branch): the reason `trade`, the ring, and `reasons` in the answer to starting a run. It should be live before the game server; until then trading is off.

## What the review changed

An independent review of the first draft against the code found no way to double or lose an item, as long as T3 is one commit, but these, all worked in above: a player whose tick came after the end of the trade would have been held for ever; rounds announced before the commit could be loaded and kept; an old API could have been used to stop the server; the API could not see half a trade.

Two reviews of the finished code by independent agents, one looking only for ways to double or lose an item, found none: not in the server's memory, the journal or what the API accepts. What they changed: the API's ring check no longer closes through a neighbouring trade of the same two (it did not matter for what the game sends, but the check should be as strict as this text says), opening another screen no longer makes it flash shut, the backpack list scrolls (a large backpack has 32 slots), notices are shown inside the trade panel, an empty table cannot be confirmed, a player whose question is overtaken by another trade hears "busy" instead of "no" and may ask again at once, taking back a question pauses asking again for 5 s, "never" and the pause hold across a respawn, and the start of a hand-over that cannot begin (a player without input) ends after 5 s instead of waiting.

## Results (2026-12-18)

| # | Result |
|---|---|
| V1, V2 | Unity EditMode: `TradeWorldTests` (10), `TradeMatchTests` (15, including a side without input, a reload and the audit while one side is held, an empty table, a start that cannot begin, crossed questions), `InventoryRandomTests` with a trade among the random operations (8 seeds, more than 20 trades each, the books and the rings checked after every step), `InventoryCodecTests` (a broken trade message is refused without reading past the end), `TradeScreenTests`. The whole EditMode suite: 1841 passed, 6 skipped, 1 failed (`IslandMapTests.EveryZoneOfTheIsland_HasAName`: the local Alder Vale copy in this worktree has no Coach camp zone; nothing to do with trade). PlayMode: 8 passed |
| V3, V4 | `backend/Api.Tests` on the real API and PostgreSQL 16: 377 passed, 1 skipped (needs Docker). `JournalReplay`: a whole trade, half a trade, a half trade next to a whole one, every other reason still refused between players. `SaveLinkTests` play random trades through the real journal and the real API, with crashes and lost answers |
| V5 | In `TradeMatchTests`, with the weapon step and the owner's prediction checked after every tick: no weapon mismatch, no corrected rounds, no late change |
| V6 | 6 rounds on the grey box, each ended by killing the server process, with four bots that trade at random (offer, take back, confirm, cancel, walk off, move weapons between hands and backpack during the trade): 25 trades done, 71 trade rows in `item_audit`, 24 different items changed hands, every row's ring correct. After each kill every item had one owner, one place and a history without a gap; each new server left every kept item as it was; in the two rounds in which the bots stood still at the end, what they saw last was stored exactly; the API refused nothing; `problems`, `mismatches` and `internalErrors` stayed 0 |

## Changes after the inspection (2026-12-18)

- **The screen never closes by itself.** A browser gives the mouse back to the game only at a key, so a screen that closed when the server ended the trade, or on a click, left the player with a free mouse and the pause menu at the next click. Now the end of a trade (done, cancelled, walked away) keeps the panel open, greyed, with the result and "Esc: back to the game". Escape cancels a running trade and closes; after the end it only closes. The Cancel button only tells the server. The quest giver's screen has no close button any more, only "F or Esc: back to the game".
- **Not under the pause menu.** A trade that starts while the pause menu is open opens its screen in the first frame after the menu closed.
- **The question can be answered with a screen open.** Y and N also work while the inventory, the stash or the map is open, as long as nobody types; the question line is drawn above those screens, below the mission bar, away from the party and mission notices. A question nobody answers ends with the new `TradeEnd.NoAnswer` and no pause, so the inventory message version (`itemMessages` in the join hash) is 4.
- **The API's list in every journal answer** (T6 above) and the rollback order.
- **A HUD part that is switched off after an error** is also taken off the F key and the compass.
- A question whose other side died or left ends as "gone", without the pause meant for a "no".
- One review round with two agents, one looking only for ways to double or lose an item: none found. Fixed from it: a cancel that could not be sent (too many requests waiting) is sent again, and the question line has its own canvas, over every game screen.
- Tests: EditMode 1849 passed, 6 skipped, 0 failed; PlayMode 8 passed; `backend/Api.Tests` on PostgreSQL 16: 383 passed, 1 skipped (needs Docker). The screen's behaviour is tested through `TradeScreenRules`; the screen itself, the browser and two people trading were not tried.

**Trying it:** F on a player in a safe zone asks; Y, N or Shift + N answers (since 2026-12-24 also 9 = yes and 0 = no, because a browser does not say which key carries the letter Y on the player's keyboard), also with the inventory open. The bot option `-botTrade S` trades for S seconds, then stays and logs what it has (0 = for ever). Server stats: `items.trades`.

**Not checked:** the look and the feel of it with a person at the screen, the browser build, two people trading on the VM, and the Alder Vale map (the runs used the grey box).

