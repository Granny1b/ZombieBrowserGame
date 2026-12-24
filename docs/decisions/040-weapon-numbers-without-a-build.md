# ADR 040: Weapon numbers without a build

| | |
|---|---|
| **Status** | Accepted (the plan's brief for this thread, `docs/wave-3.md`, "9. publish") |
| **Date** | 2026-12-23 |
| **Roadmap item** | Phase 3 "Publish from the Weapon Creator" (ADR 005, W15) |
| **Builds on** | ADR 005 (W14 to W16: content hash and publish API), ADR 011 (join), ADR 012 and 030 (Weapon Creator), ADR 034 (weapon parts) |
| **Guide for the owner** | `docs/guides/models-and-weapons.md` |

## Context

A changed number of a weapon reached players only with a new server and a new web page. The API has stored versions of the weapon numbers since ADR 005, but no tool sent any and no game read one.

Every part of the game reads the weapon catalog, some of them once when the game starts. The danger is not a version that fails; it is a game that plays with two sets of numbers and says nothing.

## Decisions

**P1. Numbers only.** A version changes the numbers of weapons, of ammunition and of the combat rules. Names, classes, slots, places for parts, models, icons, sounds and the starter kit stay those of the build. Weapon parts, items and loot are not published.

**P2. A version is used whole or not at all.** `PublishedCatalog.TryMake` makes a copy of the build's catalog in memory, puts the numbers in, and refuses it when the format is another one, the ids are not exactly the build's in the build's order, the hash is not the one the API stored, or the game's own rules (weapons and items) say no. The assets of the build are never written.

**P3. The ids must be the same.** A version from before a new weapon was added is refused by a build that has it. Filling the gap with the build's numbers would make a third set that nobody published. After a build with a new weapon: publish once.

**P4. One place decides which numbers count.** `RunningWeapons` sets the catalog, its version and the two hashes of the join together. Nobody else calls `WeaponCatalog.SetActive` in the running game.

**P5. The server gets its version before it opens its port.** `GAMESERVER_CONTENT_VERSION`: `0` the build's numbers (default), a number that version, `latest` the newest one. Without an answer it asks again every 2 seconds for 3 minutes, then it plays with the build's numbers and writes an error line. A version it cannot use means the build's numbers at once, with the reasons in the log. A version never changes while the server runs.

**P6. The run says what the server really plays with,** not what it was asked for (`RunningWeapons.Version`). The API names that version with every join ticket, and the client loads it before it connects. So after P5's fallback the clients fall back too.

**P7. A client never connects with numbers it could not get.** No answer: it tries again by itself. A version it cannot use: "There is a new version of the game. Load the page again to get it." An answer that comes after the player left, or after a later question, is dropped: it must not change a game that is running.

**P8. The hash of the join stays the last guard.** The server compares it before it looks at the ticket, so "another version" can now also mean "other numbers". `ClientJoin` therefore
- opens the menu for a player without a login (only a ticket names the version). That is also so when the accounts do not answer: the menu says that and tries again by itself. Before, a page opened while the API started again stayed at "new version" for good, and loading it again did not help;
- believes "another version" with a ticket only the second time (the first ticket may be from before a restart);
- without a running server in the API, only after 10 tries.

**P9. The window** `Tools > Publish Weapon Numbers` (also a button in the Weapon Creator) first shows every difference in words and units, then the button. It makes the same check as the game, refuses a list whose order changed or that lost an id, and names the version it was compared with, so the API refuses it when somebody else was faster. "Older versions" puts the numbers of one back into the weapons, with Undo.

**P10. The password** (`CONTENT_ADMIN_TOKEN`) is in Unity's own settings on that computer or in `ZGZ_CONTENT_ADMIN_TOKEN`. It is in no file of the project and in no log. The window refuses an `http` address that is not this computer: the way to the live machine is the tunnel.

**P11. The tab "Attachments"** in the Weapon Creator shows the weapon with its places, which parts fit, and where they sit. Weapon parts have their own category in the Item Editor. They cannot be made new or deleted there. The Model Manager lists their models in a group of their own, to look at only, because one model must fit every weapon that takes the part. Their pictures can be switched and put back.

## Proof that nothing keeps old numbers

- `OneSetOfNumbersTests` (play mode) starts the whole game as server and client on the grey box, in one process: the build's numbers, a version, another version, the build's again. Each time it follows every reference from every static field and component of the game (about 4300 objects, 168 with weapon numbers) and fails on one with other numbers than those in use. With two old mistakes put back (`FishNetInventory` keeps the items it saw first, `DamageService` gets the build's rules) it named both.
- `WeaponNumberHoldersTests` reads the code, because a test run has no screen: every field that can hold weapon numbers is on a list with the way it follows a change. A new one fails the test until somebody has thought about it.

What had to change: `FishNetBootstrap`, `FishNetInventory`, `GroundViews` and the bots' looter kept the catalog or the items from the start.

## Checked

A local run against a real API with its own database, a Linux server and two bots with accounts that stayed the whole time (the same programs, never built again):

| Server start | Server plays | The bots, by themselves | The most common pistol hit |
|---|---|---|---|
| 0 | build `488ee44e` | the same | 15 health |
| `latest` (light pistol and fire axe with half the damage) | version 2 `ad6b5cbd` | version 2, in the game about 2 s after the server started | 7.5 |
| 1 (back) | version 1 `488ee44e` | version 1 | 15 |
| 999 (does not exist) | build, with an error line | the build's | 15 |

- No weapon correction in 861 comparisons, no item problems.
- The API answers a client with an error for the version: it never connected, and tried again. With "there is no such version": it stopped with the message of P7.
- The API came 12 s after the server: the port stayed closed until then, and the server had version 2. No API at all: the build's numbers after the wait (measured with 60 s, before P5 made it 3 minutes).
- The versions of that run were published with the window's own buttons. Getting version 1 back gave the hash of version 1.
- A round trip of all starter weapons and ammunition through JSON keeps every hash.

Tests, on the joined round 1: EditMode 2653 of 2653. PlayMode 16 passed, 1 skipped (a measurement), 1 failed: `AReloadThatEndsAtAnyMoment_NeverJumps` measures 91 mm where 90 are allowed. That worktree's local art is older than ADR 028, so it plays the old hand movement; with the new art the same test measures 73 mm. Nothing in this change moves a hand.

## Not checked

- The web page: the bots are Linux programs. The page uses the same code with the browser's own way of asking.
- The live machine, its tunnel and its password. Nothing was put online.
- Nobody has used the window by hand.

## Known limits

- On a site without any accounts an old page says "The accounts do not answer" instead of "new version": the client cannot tell the two apart. The live site has accounts.
- The stash in the menu does not say how many rounds a magazine holds until a server has let the page in once: before that nobody knows which numbers count. Afterwards it is the number of the last server.

## Consequences

- For the first time a server and a page can be of the same build and still differ. Compare the `[Content]` and `[Defs]` lines first.
- Going back is another number in `infra/.env` and a restart.
- With `latest`, any restart takes what was published last, also one that nobody planned. A fixed number is safer; the owner chooses.
- What keeps something worked out of the weapon numbers keeps the catalog beside it and compares, or asks every time.
- A new number in `WeaponDefinition` has to go into the contract, the mapper and `ContentDifferences`; tests name what is missing.
