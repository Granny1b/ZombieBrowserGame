# ADR 043: The evening with 20 players is played by bots first

| | |
|---|---|
| **Status** | Accepted (the plan's brief 12, `docs/wave-3.md`) |
| **State** | Built and run 2026-12-23 on `wave3/rehearsal`. Local only; nothing of it is online |
| **Date** | 2026-12-23 |
| **Deciders** | Project owner. Draft by Claude Code |
| **Roadmap item** | Phase 10: closed alpha with a 20-player session |
| **Supersedes / superseded by** | Adds to [ADR 011](011-saved-characters-in-the-game.md), [ADR 022](022-developer-dashboard.md) and [ADR 036](036-server-protects-itself.md) |

## Context

The owner wants to invite about 20 people for an evening. Until now nobody had seen 20 players with accounts at once, a server restart in the middle, or a minute without the accounts. Each was tested alone, with 6 bots or fewer. And the game server's log, the only trace of such an evening, is thrown away after 100 MB.

## Decision

1. **One command plays the evening**: `tools/alpha-rehearsal.sh`, about six minutes, on this PC. All come at once; the server restarts; the API is away for a minute, while one player reloads the page; 100 ms and 1 % loss; an admin throws one out and bans one; one floods the server. It ends by itself with a verdict for each of 16 checks, and with exit code 0 only when all are well. Before anybody plays, the API is asked once from inside WSL, the way the bots go: without an answer it ends at once with "cannot start", names the program and says that Windows Firewall may block it. Without that question an evening behind a closed firewall ran for eleven minutes and then blamed the game.
2. **It runs without Docker**, which is not started on this PC: a throw-away PostgreSQL, the API as a program, the real Linux server build and real bots with accounts in WSL.
3. **It touches nothing else.** Server and bots live in a network and a process space of their own (`unshare`): the bad line exists only in there, and when the script ends, for whatever reason, the kernel ends everything inside. On the Windows side a job object does the same for the API and the database. A port that is in use stops the script before it begins; it never ends a program it did not start.
4. **`{n}` in `BOT_ARGS` becomes the bot's number**, so each bot can have its own account. The limits on new accounts are lifted only in the rehearsal and in `infra/docker-compose.test.yml`, never by a setting that could be left on.
5. **Logs are packed every three hours** and kept for 14 days (`infra/scripts/keep-logs.sh`, `setup-vm.sh --logs-cron`), and on each deploy, which throws the container and its log away: the server is stopped, its log packed to the last line, then the new container is made. Each step has a time limit, and a failure is told but never keeps the new version from starting. Lost lines are told (exit code 1). The folder stays below 1 GB, the oldest copies go first, and nothing is packed with less than 2 GB free. The plan said nightly: with 20 players that would lose most of the day (see below). The API and the proxy, whose logs had no limit at all, now have the same 100 MB as the game server. Between stop and start the names of the services are in `builds/.restart-pending`: a start that fails is tried twice, and the next deploy, rollback, restart or `after-boot` makes up for it. A server the owner stopped stays stopped.
6. **A guide for the owner**: [An evening with invited players](../guides/closed-test.md).

## What the checks ask

| Check | Passes when |
|---|---|
| All come at once | each bot has a body within 60 s |
| The restart | each has a body again within 30 s, **counted from the moment the old server is told to stop** |
| The API is away for 60 s | nobody is thrown out; who reloads meanwhile is back within 30 s of its return; everything is stored within 30 s |
| 100 ms and 1 % loss | nobody is lost |
| Kick, ban, flood | the kicked one may come back at once; the banned one is refused, and is let in after `unban`; the flooder is cut off, and no other client in the whole evening (its numbers come from its own log) |
| Nobody is missing | all 20 play at the end, all 20 characters are there, none is still marked as in a world |
| No item is doubled or lost | eight questions to the database, below |
| No save is refused | no refused batch, both servers stored everything before they ended, every session ended as "left" |
| Ticks | at least 29.5 a second and p99 below 10 ms in **every** window of 5 s, except those that overlap a moment when all come in or are sent away (told, not judged) |
| The server itself | its own item check finds nothing (`-itemAudit`), no exception in its log |

**The questions about items.** Every item has a story (`item_audit`); it is as its last change left it; what is gone has a reason to be gone; each change begins where the last one ended, owner included, also across the restart; handing over, splitting and stacking neither makes nor loses anything, for each kind and each run; the same for loading rounds; nothing begins to exist for another reason than loot, a new life or a part taken off; no two things in one place. `tools/rehearsal/test_rehearsal.py` damages a small database in one way for each question and checks that it is noticed.

Four of these questions were wrong at first and called a good evening bad. Two of them because **loot that no player ever had is not in the books** (ADR 010 P6). Its story begins with "picked up", and a stack of it poured whole into a player's own shows there only as growth (10 rounds in the first run). For those the check relies on the API, which refuses a batch whose sums do not agree, and on the server's own check. The third did not know that part of a stack, picked up with no room for all of it, becomes a new stack (8 of 60 rounds in the second run); it now passes only when it names the stack it came from, and the sums are still checked. The fourth showed up in the evening with guards below: 60 rounds of such loot, of which 30 filled the player's own stack (30 to 60) while the other 30 came along as a stack of their own (60 to 30). The question left out the first line and counted the second, and saw 30 rounds missing; there were 90 before and 90 after. Now both count when both are in the books at the same moment, and a rest that does not add up is still found (tested with 29, 31 and 60).

## Measured

Four full evenings on this PC, 2026-12-23, nothing else running in the queue: 20 bots, 500 zombies, Alder Vale. Evenings 1 to 3 with the server of commit `06f1422`, the third with temporary stopwatches in it; evening 4, the last rehearsal, with server and API of `7d3efbfe`, which has all of round 2 in it.

| | Evening 1 | Evening 2 | Evening 3 | Evening 4 |
|---|---|---|---|---|
| All 20 in, the slowest | 4.5 s | 4.8 s | 6.9 s | 7.0 s |
| All 20 back after the restart | 13.3 s | 13.3 s | 13.0 s | 13.0 s |
| The reloading player, after the API's return | 6.7 s | 6.3 s | 6.2 s | 6.3 s |
| Everything stored, after the API's return | 8 s | 9 s | 8 s | 8 s |
| Items / changes in the books | 1,098 / 10,483 | 1,031 / 8,812 | 1,144 / 10,029 | 971 / 9,323 |
| Doubled, lost or refused | 0 | 0 | 0 | 0 |
| Fewest ticks a second in a window | 29.9 | 29.9 | 29.8 | 29.9 |
| p99, middle / worst window | 4.5 / **10.8 ms** | 3.5 / 8.9 ms | 3.8 / 7.4 ms | 3.5 / 5.6 ms |
| Longest single tick | 51 ms | 106 ms | 139 ms, mostly the stopwatches' own trials | 7.7 ms |
| Longest tick / p99 in the 5 s when the API came back | 51 / 10.8 ms | 31 / 5.2 ms | 139 / 7.4 ms, about 99 ms of it the trials | **5.8 / 5.6 ms** |
| Verdict | **15 of 16** | 16 of 16 with the checks as they are now | 16 of 16 | 16 of 16 |

Evening 2 said 14 of 16 when it was played. Both were faults of the checks and are corrected: the pickup named above, and a window that overlapped the restart by half a second. Asked again with the corrected checks, evening 2 passes and evening 1 still fails.

**The slow tick when the API comes back** was real, in evenings 1 to 3. About 2,300 changes waited after a minute, and the first batch took 2,000 of them (`GameServerRules.MaxJournalEntries`), 1.4 MB of text. Building and sending it took 28 ms on the game's own thread; the next one, 412 changes, 5 ms. Tried in the same server: 1,000 changes 9 to 15 ms, 500 changes 2 to 6 ms, 250 changes 1 to 5 ms, 100 changes 0.4 ms. Nobody was lost and nothing went wrong, it was one hitch of a tick or two; but it is what made evening 1 fail, and on a slower machine it is longer. The limit stayed at 10 ms. Since `eeb30772` `SaveLink` sends at most 250 entries in a batch while people play, one right after the other until it has caught up, and 2,000 only when the server stops. **In evening 4 it is gone**: about 2,100 changes waited, twelve batches in that window took them away, its longest tick was 5.8 ms, and everything was stored as fast as before.

The 106 ms in evening 2 came earlier, while the API was still away, in no other evening, and at the moment when a search ran over the disk of this PC. Probably that; not proven.

While all come in or are sent away, the worst window had a p99 of 43 to 49 ms and a longest tick of 79 to 91 ms.

**Guards, scopes and published weapon numbers.** None of the three happens in the evening above: its bots do no missions and have no scope, and its server plays with the numbers of its build (`guards` 0, `scoped` 0 in its log). So two more evenings of 7 minutes were played with the same server, by a script that was not kept: eight bots on the eight missions with a guard, three that aim through a sniper's scope, nine as usual, 500 zombies over the whole island, no restart and nothing taken away.

| | Evening 5 | Evening 6 |
|---|---|---|
| Weapon numbers | the build's: the version was refused, see below | published version 1 on the server and all 20 clients: half the damage for the light pistol and the fire axe |
| Guards called | 7: missions 06, 07, 14, 18, 23, 24, T01 | 4: missions 07, 18, 23, T01 |
| Zombies sent because of a scope (`scoped`) | 784 | 2,038 |
| p99, worst window / longest tick | 5.3 / 6.2 ms | 4.8 / 6.6 ms |
| Errors in the server's log, its own item check, refused batches | 0 | 0 |
| Kinds of item changes in the books | 8, all known | 9, all known |
| The eight questions about items | 0 faults | 0 faults with the corrected question; 1 when it was played |

In evening 5 the server refused the version, rightly: it was made from the API's test file, which is older than the places for weapon parts. The log named the weapon and the reason, and everybody played with the build's numbers.

**Logs.** With 20 players the game server writes 309 to 331 MB a day as Docker stores them, so its 100 MB last 7 to 8 hours; the API 18 to 19 MB a day. Nearly two thirds of the game server's share were the statistics lines (every 5 s here, 12 KB each; seen in a shorter run). Packed they are 7 to 8 times smaller: about 670 MB for 14 days with a full house around the clock, about 8 MB for one evening of four hours. Hence every three hours, and the limit of 1 GB.

## Not checked

- **Nothing here ran in Docker.** `keep-logs.sh` was tested against a stand-in that answers as `docker logs` does (no line twice, none missing, lost lines are told, a failed copy leaves nothing, only its own files are deleted, a new container, the size, a full disk, the order of a deploy and what may fail in it, 24 tests). Whether Docker's own rotation behaves as described there, and `docker-compose.test.yml` beyond `docker compose config`, has to be seen on a machine with Docker.
- `shellcheck` is not installed on this PC; the scripts were only checked with `bash -n` and by running them.
- **This PC is much faster than the VM.** The tick times say that the program is in order, not how much room the VM has.
- **Bots draw nothing.** They show neither how smooth the game is on a weak laptop nor whether it is fun.
- They connect directly: not through Caddy, not with TLS, not from a browser, and all from one address that counts as private. So the limit of 10 connections per address plays no part.
- One bad line for all, not twenty different ones.
- They stand together in one town and die often. Quests, trade, the stash and parties are not played.
- The guard of mission 25 was never called: its bot did not get to the last step in 7 minutes, twice. Played by a script in Chrome afterwards: all four steps work and the guard comes.
- That no zombie appears where a scope looks cannot be read from a log. ADR 038 has the tests for it.
- Published numbers together with a server restart or without the API: ADR 040 has that with two bots, not with 20.

## For the owner, later

The date, who is invited, and whether the rehearsal may run once against the live server. Until then: local only (question 13 of the plan).
