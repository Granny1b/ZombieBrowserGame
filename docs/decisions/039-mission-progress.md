# ADR 039: Mission progress is saved, and missions can ask for guards

| | |
|---|---|
| **Status** | Accepted (the plan's brief 8, `docs/wave-3.md`) |
| **State** | Built on `wave3/mission-progress`, not online |
| **Date** | 2026-12-23 |
| **Deciders** | Project owner (the wave). Design by Claude Code. |
| **Roadmap item** | Phase 7 "Missions" |
| **Builds on** | [ADR 010](010-persistence.md) and [ADR 011](011-saved-characters-in-the-game.md) (the journal), [ADR 013](013-missions.md), [ADR 023](023-survival-layer.md) (hunger and thirst are saved the same way), [ADR 033](033-thirty-missions.md) |

## Context

What a player had done of a mission, and how long a mission stayed closed after its reward, lived in the game server's memory. Every restart, so every update, threw it away: a mission of four steps began again, and a mission that had just paid could be done again at once.

The special zombies (`special-zombies`, the same round) need a way for a mission to ask for guards.

## Decisions

### Saving

**G1. A line in the journal, of the kind `mission`.** The server writes one when a step is done, also a step shared with the party, and when a mission ends. It says the mission's id, the step to do next, or when the mission opens again. The API keeps the last one per character and mission (`character_missions`) and gives them all back with the join ticket.

**G2. The seconds inside a step are not saved.** After a restart the step that was under way begins again. Saving them would mean writing all the time for at most 15 seconds of waiting.

**G3. The waiting time is a time of day in UTC.** It goes on while the server is off. It is never longer than today's rule for that mission: the owner may have shortened it, or a clock was wrong. The shorter time is saved at once, or it would begin again with every visit.

**G4. The end and the crate are one operation.** The line about the end is in the same group as the items of the crate, and a group is never cut in two. After a crash there are both or neither, so nobody is paid twice.

**G5. The game server sends the kind only to an API that lists it.** An API that does not know a kind refuses the whole batch, and a refused batch stops the server for everybody. The list comes with the start of a run and with every stored batch, and the last answer counts, so an API that is rolled back under a running server gets no more of them after its first answer.

**G6. A batch without a mission looks exactly as before.** Unity's JSON writes every field of a class, so every ordinary line would have carried an empty mission, and an API that does not know that field refuses it. `PlainJournalRequest` is the old form. A test compares the fields of both, so a new field cannot get lost there.

**G7. A mission never refuses a batch.** What makes no sense (an id nobody can have, a step below 0, a time that is none, a character that is not here) is left out and counted in `skippedStates`. One lost step is better than a server that stops.

**G8. Who knows better.** A character that comes to a new visit takes what the API has, also when that is less than this server remembers: it may have been on another server. A character that comes back to its body, within the 15 seconds after a lost connection, keeps what the server has. What the API could not be told, because it was an older one, stays in memory and counts there. A wait that still runs here is never made longer by what a character brings. One that is over says nothing: the character may have done the mission elsewhere since. A mission or a step that no longer exists starts anew.

**G9. A death changes nothing about missions,** as before.

### Guards

**G10. A step can ask for guards: what kind, how many (up to 10), and when.** In the Mission Editor, under each step, in plain words:

| They come when | Means |
|---|---|
| A player on this step comes near | within 30 m of its place. Not for step 1, or everybody who walks past would call them |
| The work is heard | at the first noise of this step. Only for a step that makes some |
| Only the last step is left | to the place of the step they are set on |

They appear 20 to 60 m away, where nobody sees them, and walk to the place by themselves (`ICrowdServer.TrySpawnGuard`, ADR 038).

**G11. Never in the way.** No step waits for a guard. When there is no spot, the server tries again once a second, for half a minute at most and only while the step lasts. Who has not come by then stays away. A server without zombies has no guards.

**G12. Once per run of the mission.** The server remembers per character which guards were called, over a lost connection and over leaving and coming back, until the mission ends. A party counts as one, wherever its members are and also while one of them is dead, or they could take turns. Every call has a number, and one call serves each character for one run only: a friend who called them and never finishes takes them from one run of the others, not from all. Who had not begun the mission when the party had its guards goes without them only while it is with the one who called. A mission cannot be given up, so there is no way to begin a run again without finishing it. A step never has more than its number alive, so strangers who do the same mission only replace the dead ones. After a restart of the server they can come again: the zombies went with it.

**G13. Eight missions have a guard.** The two threads that built this left the missions as they were. When they were joined (2026-12-23) each mission with risk 4 or 5 except Fort Kestrel's got the one character that was made for it (ADR 038 G2): one guard, on the last step, called when only that step is left. The other missions have none and keep their hash. More, or fewer, is the owner's choice in the Mission Editor.

## Known gaps, accepted

- **A crate nobody took anything from is not stored** (ADR 010: what lies on the ground is not). If the server dies within the ten minutes such a crate lies there, the reward is gone and the mission still waits.
- **An older API.** While an API without missions runs, steps are not saved. When the newer one comes back, a player may have to do the last steps again.
- **Rolling the API back** still means stopping the game servers first (`infra/README.md`). A mission line that waits in the queue at that moment would be refused.
- **To an API from before the parts on weapons** the game server has to be rolled back too (ADR 034). That stays as it is.

## Deploying

API first, then the game server and the web page together, as always. The table `character_missions` came with the hooks of round 2; this adds no migration and nothing to the messages between server and client.

## Checked (2026-12-23)

- **A killed server, for real:** a Linux server on Alder Vale, the API and PostgreSQL 16, one bot with an account. After step 1 of "mission.t03" the server was killed (`kill -9`) and started again: the bot went on at step 2 and got its crate. Then the server was killed once more: the mission stayed closed, and the database has the opening time 300 s after the end, as the server was told to wait. No refused batch.
- **An older API, for real:** the same new server with an API built from the commit before the hooks (`7a76fd2`, its contract does not mention missions). The bot did the whole mission, all 173 lines were stored, none refused, and no mission was written.
- **An API that is rolled back under a running server:** tests on both sides (`AfterTheApiWasRolledBack_NoMissionIsSent_FromItsNextAnswerOn`, `AnApiThatWasRolledBack_GetsNoMission_AfterItsFirstAnswer`).
- **Backend:** the whole suite against PostgreSQL 16: 536 passed, 0 failed, 1 skipped (it needs Docker), before and after the merge of round 1.
- **Game:** all EditMode tests, after the merges of round 1 (`06f1422`) and of the guards (`065e860`), with the fixes of the review: 2637 run, 2632 passed, 4 skipped, 1 failed. The one that failed (`TheMenu_NamesTheParts_AndNoticesAnUnknownOne`) came with round 1 and fails on its own too: it needs `WeaponCatalog.Active`, which no EditMode test sets.
- **Nobody can farm guards:** tests with a crowd that is made up: leaving and coming back, dying, walking away and back, a party that splits up or takes turns, strangers. The other way round too: a friend who never begins or never finishes does not keep them away for good. And for real, with the API and a saved character: it called four guards, left the world before the step was done and came back four times. Still four guards had appeared, and it finished the mission.
- **Guards on a server, 300 zombies, eight mission bots, 7 minutes each, the PC otherwise quiet.** Eight missions had 40 guards in all, in a local build only:

| | Without guards | With guards |
|---|---|---|
| Guards that appeared | 0 | 32: the most the crowd takes on top of its number (ADR 038) |
| Slowest tick | 8.2 ms | 8.7 ms |
| Slowest tick of 5 s, median | 2.5 ms | 2.6 ms |
| Tick on average | 1.29 ms | 1.29 ms |
| Ticks per second, least | 29.9 | 29.9 |
| Bots that finished their mission | 7 of 8 | 7 of 8 |
| Bot deaths | 9 | 10 |

- **Bots, no saving, 300 zombies:** 8 bots, 8 different missions, 8 of 8 finished within 446 s, no errors. A server tick took 0.8 to 0.9 ms on average at the end.

| | Before | Now |
|---|---|---|
| Steps after a restart | gone | kept |
| Waiting time after a restart | gone, the mission could be done again at once | goes on |
| Lines in the journal per mission | 0 besides the crate | one per step |
| Messages between server and client | | unchanged |

## Not checked

- How hard a mission with guards is: mission bots never shoot, so their deaths do not say.
- A party with guards on a real server: only in tests.
- What 24 players at once write to the journal. A mission writes one line per step, besides the crate's items.
- The live runs with a killed server and with an older API were made before the merges of round 1 and of the guards. The runs with guards were made before two fixes of the review (a call serves one run, a shortened wait is saved); these have tests only.
- The guard fields in the Mission Editor were not looked at on a screen; a test opens the window and checks its fields.
- Nobody has played this by hand.

## Owner later

Nothing but the yes for the live update. The guards of G13 are a first proposal; the owner changes them in the Mission Editor.
