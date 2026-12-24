# ADR 045: Weapon changes from the admin panel, and better tools for admins

| | |
|---|---|
| **Status** | Accepted (asked for by the owner, 2026-12-24); not online |
| **Date** | 2026-12-24 |
| **Builds on** | ADR 005 (weapons, content API), ADR 017 (admin panel), ADR 019 API half (moderation), ADR 040 (weapon numbers without a build) |
| **Changes** | ADR 017 and ADR 019: a ban or a mute can be ended in the game for every player, not only for one of this run |

## Context

Since ADR 040 a changed weapon number needs no build, but it still needs Unity, the content password, a tunnel to the server and a restart by hand. The owner wants to change weapons while playing. Other things an admin needs were only possible on the server's command line, or not at all.

What makes it hard is a rule we keep: **a version of the numbers never changes while a server runs** (ADR 040, P5). Shots are predicted in the client and decided on the server; two sets of numbers at the same time give wrong hits that nobody can explain.

## Decisions

**D1. Publish, count down, restart.** The page "Weapons" (F10) sends only the changes (which weapon, which number, the new value) and the version the admin saw. The game server puts them into a copy of the numbers it runs, checks them with the game's own rules, and publishes the result through the API as a new version. Only after the API has stored it does a countdown start (10, 30 or 60 seconds, with a line for everybody). At the end the server saves, stops with exit code 0, and Docker starts it again with the newest version. The players' games connect again by themselves.

**D2. Say no before anything is disturbed.** Nothing is published and nothing restarts when: `GAMESERVER_CONTENT_VERSION` is not `latest`; the server does not run the newest version; saving is not in order; a restart is already planned; a number breaks a rule. The admin reads the reason in plain words.

**D3. Going back is a new version.** "Go back to version N" puts the numbers of N into the present list of weapons and publishes that. Versions are never changed or deleted. Before the very first change the server stores the numbers of the build as a version of its own: without it there would be nothing to go back to.

**D4. Who did it stays inside.** `publishedBy` and `notes` of a version can be read by anybody, so the API writes "in the game" and no notes, whatever was sent. The admin's account goes into `moderation_log` (`publish_weapons`, "content version N") in the same transaction. No migration.

**D5. The API decides who is an admin.** `RunAdmin` checks the run and the acting account for every such call: publish, list of bans, mute and ban. The game server's own check comes on top. The content password is never on the game server.

**D6. The restart belongs to the server, not to an admin.** `ServerRestart`: one countdown at a time; any admin can stop it; not in the first 60 seconds after a start; not while the server does not save. If the API goes away during the countdown, the end waits until it stores again (`SaveLink.IsStoring`, known within 4 seconds; the state "Ready" lasts half a minute longer and would let the server end with losses). Everybody is sent away with the reason `Restarting` (11), and `ClientJoin` tries every 2 seconds for a minute.

**D7. Limits.** `WeaponTuning` is the list of numbers that can be changed in the game, each with its words, its unit and fixed outer limits. The server enforces those limits and all rules of the game. How far one weapon can go with the other changes made so far (`WeaponTuning.Room`) is only a help on the page. Recoil is a percentage of the pattern in the build.

**D8. More for admins.** See what a player carries (to look at, never to change); a crate with any item and amount; a message to everybody, which is not chat and is never logged with its text; remove the zombies near you (guards of missions stay; the zones fill up again as usual); restart with a countdown; the list of all bans and mutes that still last, by character name, each with a button that ends it.

**D9. One new version of the admin protocol** (`AdminCodec.Version` 3). Server and web page go online together, the API before them. The role is checked for every request, as before.

## Consequences

- The live server must be set to `GAMESERVER_CONTENT_VERSION=latest`. From then on **every** restart takes what was published last, also when it was published from Unity.
- A restart ends open trades, and what lies on the ground is gone; characters, their items and mission steps are saved.
- After a change from the game, the weapon files in the project are older than the game. Pull the newest numbers in `Tools > Publish Weapon Numbers` before publishing from Unity; the API refuses it otherwise.
- A build with a new weapon needs one publish from Unity first (ADR 040, P3). Until then the server plays with the build's numbers and the page says why nothing can be changed.
- A smaller magazine takes the rounds that no longer fit out of guns players already have. The page says so beside the number.
- New balancing numbers need a line in `WeaponTuning` beside the contract, the mapper and `ContentDifferences`.

## Checked

On the owner's PC, 2026-12-24, with a throw-away database, the real API, a Linux server that is started again when it ends (as Docker does), an admin bot (`-botAdminPublish`) and four players who stayed the whole time:

| What | Result |
|---|---|
| A countdown of 60 s, stopped after 1 s | stopped, the server goes on |
| Light pistol 25 to 26 damage, published, 10 s countdown | the server ended with code 0 and everything stored, and played version 1 two seconds after its end; all bots back by themselves with 26 |
| Back to the old number | version 2, the hash of the build's numbers; all four back 2.5 s after the start |
| The API goes away right after the start of a 10 s countdown | the server still ran 25 s later; 1.4 s after the API was back it had stored everything and ended |
| The books of the items afterwards | nothing lost, nothing twice, in both runs |

Three reviewers and three who tried to refute them found five faults, all repaired, each with a test. The worst: the countdown took "Ready" for "stores at this moment", so a server could have ended while the API was away.

Then in a real browser, with the web page on the same PC: all four pages, a message, a bag, a crate with a carbine, a change of the light pistol and the restart; the player was back in about 10 s after the server had gone. Two faults that no test had seen, both repaired: the line of the news stood on the scale of the compass, and after the very first change there was no version to go back to.

The same way again with the final repairs of 2026-12-24 (window sizes 960x945 to 1920x1080, screens with one and two points per pixel): version 2 with 26 damage after the restart, the player back by themselves. All Unity tests that run without a graphics card pass (3126, 5 skipped).

A second review of those two repairs found three small faults, repaired as well: a build that remembers a version of another database could not store its numbers in an empty one; after a first try that the API refused, the page asked for a restart that was not needed; and the line of the news covered the party's list on a 16:10 screen.

Again in the browser, with the server and page from before these three repairs: a first change (version 1 with the build's numbers, version 2 with the change), then "Go back to version 1" from the list of versions: version 3 has 25 damage again, and the player came back after both restarts. The line of the news stands under the compass while playing. In a browser F10 works only after a click into the game, also after a restart.

Tests: API 655 of 655 (without the one that needs Docker). EditMode 3066 passed, 0 failed, 5 skipped.
