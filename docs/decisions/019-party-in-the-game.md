# ADR 019, game half: Friends, party and lobby in the game

| | |
|---|---|
| **Status** | Proposed |
| **State** | Built and tested on `test/master-plan`, not live and not merged to `main`. Built on `feat/party`; see "Results" for what was checked |
| **Other half** | The API half is [019-friends-party-lobby.md](019-friends-party-lobby.md). The number 019 is used by both files |
| **Date** | 2026-12-17 |
| **Package** | P7 of `docs/master-plan.md`, branch `feat/party` |
| **Builds on** | ADR 011 (joining), 013 (missions), 014 (player directory, damage rules, HUD parts) |
| **Changes** | ADR 013 M3 "There are no groups": see G7 |

## Context

The owner wants to add friends, gather in a lobby before the game starts, do the same quests, not be able to kill each other, and see on the compass where the others are.

Who is whose friend and who is in which party lives in the API. The game server hears it with the player's ticket and then every 2 seconds (`StandingPoll`). This document says what the client and the game server do with it.

## Decisions

### G1. Where the code is

| Assembly | Holds | In |
|---|---|---|
| `Game.Social` (`S/Social`) | `SocialClient`: the last answer of the API, polling, the common start. `ClientParty`: what the game server said about the members. `PartyCodec` | all |
| `Game.Social.Server` (`S/Social/Server`) | `PartyServer`: the damage rule, and what each member is told | server, editor; created by type name |
| `Game.Social.UI` (`S/Social/UI`) | the lobby panels, the panel on P, the party list, the markers, all texts | client |
| `Game.Net.FishNet.Party` | sends and receives `PartyPositionsBroadcast`; installs itself | all |

`Game.Social.UI` uses `Game.UI`, so `AccountMenu` cannot use it. `AccountMenu.cs` gets one small registration point instead (`IMenuSide`): a side panel gets a place to draw, is updated every frame while the player is in the menu, and goes into the game through `IMenuDoor`. Without a registered panel the menu is as it is today.

`AccountClient` gets `Send<T>` around its private `Call`, and `ServerId`.

### G2. The lobby is the character page

```
 FRIENDS                  ZOMBIEGRANDZ                YOUR PARTY  2 / 4
 [name of a character]    Sam              [Log out]  * Ranger     ready
 [Add]                    > Ranger   Stash   Play       Kalle      not ready
 Kalle    in the menu       Doc      Stash   Play
   [Invite] [...]         ...                         Waiting for Kalle.
 Lisa     in the game                                 [Ready] [Start together]
 Wants to be your friend:                             [Leave the party]
 Olle     [Yes] [No]
```

- Each panel is 430 wide, beside the 980 wide character list, at 1920 x 1080. The menu's canvas already scales so that this always fits.
- Shown only when logged in and only after the first good answer. An API without the social routes gives today's menu.
- An invitation stands above the party: "Kalle invites you. [Join] [No]". Somebody who is in a party already also reads "You leave your party."
- Blocking and removing a friend are behind "..." and ask once more.
- Clicking a character's row selects it. The selected one is who goes in at a common start. Without a character the Ready button is off.
- Play stays and goes in alone, at once. Who was ready then is not any more: the page tells the API.
- `ready` outlives a page that is loaded again. So a page says "not ready" after its first answer, unless that answer calls it (G3): the call would end with it.
- When the start is not possible, the panel says for whom it waits and why: "not ready" or "offline".
- A panel is built again only when something it shows has changed. The typed name and the focus stay.

**Asking the API.** Every `pollSeconds` (3 in the menu, 5 in the game), and at once after a click. No answer: again after 5, 10, then 30 seconds, with the last state shown greyed. An answer is thrown away when

- it is older than one already shown: every request has a number, and nothing is polled while a click is under way. Else a slow poll would undo what the player just did;
- it arrives more than 12 seconds after its question (a request gives up after 10), by a clock that also runs while the tab is hidden. A hidden browser tab does not run: an answer can lie there for an hour and look new;
- the account is another one by now. All tabs of a browser share the login, so another tab can change it. In the menu everything starts anew; in the game the panel switches off with "You are logged in as somebody else in another window". Else P would show, and change, the wrong account's party.

Polling in the game also renews the login there, which nothing did before. If it ends meanwhile, the running game must not notice: `AccountMenu` remembers for itself that the player came in through an account. Today the pause menu depends on `AccountClient.Playing`, which is emptied then.

### G3. The common start

The leader presses Start together. The API raises `startNo` and **calls** the leader and every member who was ready and in the menu. The call is a flag in each member's own answer and lasts 30 seconds.

A page goes in when the answer says it is called, it has not handled this `startNo` yet, and the player is in the menu. It has handled it as soon as it starts to go in, so "Back to the menu" stays in the menu.

Nobody else is pulled in. As long as a member is in the world, everybody else in the party sees "Your party is playing. [Go with them]" in the menu, which is an ordinary Play. That covers the member whose tab was hidden, the one who was not ready, and the one who joined the party later.

- Going in waits up to 30 seconds for a stash move that is under way, and for another character of the account that is still in the world (also when the server refuses for that reason). After that the button is there.
- It goes through `ClientJoin` as **automatic** (correction 14). With two tabs open both go, one gets in, and the other is refused instead of the two taking the character from each other.
- The same refusal can meet an honest player whose old connection the server has not noticed as dead yet. "Go with them" then works, because a click always wins.
- The texts for this first automatic connect are their own: "Your party starts", not "The connection was lost".
- If `startServerId` is not the server this page belongs to, it is only shown. There is one server today.

**Where they appear.** Everybody with a saved place comes back there, as always: the start is not a way to travel. See G11 for new lives.

### G4. Who is in the party, on the server

`PlayerDirectory` says it, from the API alone. A client never tells the game server anything about its party, and no request is added for it. If the API does not answer, the last known state stays.

It takes about 2 seconds until the server knows of a change. The party list on the HUD comes from the game server, not from the API: who stands there is protected.

### G5. Protection

`PartyServer` is an `IDamageRule`. A hit between two different players is refused when they are in the same party, or were until a moment ago (G6). It covers bullets, pellets, projectiles and the axe, because all go through `DamageService.OnHit`. Zombies and water are untouched. It is judged when the hit lands.

- A bullet still stops on the body, and an axe blow still ends on it. No damage, no armor wear, no hit marker.
- Both are found by entity id (correction 6). No hit can arrive from a body that is gone: its projectiles and swings are dropped with it.
- Parties are of **accounts**, so the rule remembers by account. Another character changes nothing.
- The directory tells neither what the party was before nor, with `Changed`, that somebody came back with another one. The rule keeps its own last party per account and listens to `Joined` and `Changed`.

**Joining in the middle of a fight.** Only the leader and the newcomer agree to a new member; the others are not asked. Somebody who is about to lose against one of them could otherwise accept an open invitation and be safe. So two who hurt each other are protected from each other only 10 seconds after the last hit before they came together. Until then the party list shows the name in amber.

### G6. Leaving a party, also in a fight

Leaving, being put out and joining another party are possible at any time. The API does not know about fights. The game server goes on protecting the two from each other for 10 seconds.

- They count per pair, from the moment the server learns of the split, and in both directions. Nobody can leave and shoot, and nobody can be shot by those he has just left.
- **They do not run while one of the two has lost the connection.** Its body stands for 15 seconds; else the leader could put a friend out who has just dropped, wait, and loot the body.
- Both read "Kalle is not in your party any more. In 7 seconds you can hurt each other." The game server sends it (G8), so it also comes in the next case.
- **Leaving the party from the menu and coming back as an enemy:** the server remembers the last party of every account for as long as it runs. Whoever comes in with another party than last time gets the 10 seconds then.
- Coming together again ends them. Leaving and joining over and over is no better than staying.
- Positions and shared missions stop at once.

### G7. Missions together

Replaces "There are no groups" in ADR 013 M3. Each character keeps its own progress. What is shared is the moment a step is done.

When a player completes step S of a mission, the same step counts for every member who at that tick is in the same party, in the world with a connection, alive, within 60 m of the step's place (seen from above), not in the waiting time of that mission, and at step S or before it. Somebody who is behind catches up (correction 17); somebody who is further on keeps what he has.

The rules, against `MissionServer`:

1. The loop over the players runs as today and only notes the completions: mission, step, who. It runs to its end first.
2. For each completion and each member as above: the running bar is stopped **with its ticks set to 0**, the hold is released, the state is marked as changed, and the step becomes S + 1. The ticks matter: a "Stay" step keeps them when somebody walks off, and 10 of 12 seconds from one step would finish a following step of 5 seconds at once.
3. On the last step each member gets an own crate in front of them and an own waiting time. If no crate can be made for a member, that member keeps the step it had. If none can be made for the one who finished, nothing was completed and nothing is shared.
4. Who finished a mission in this tick, alone or through somebody else, gets nothing more of it in this tick. With a waiting time of 0 the mission would otherwise begin again at once, and the result would depend on the order of the players.
5. A step got this way is not a completion itself, so it does not spread further.

The bar is not shared: two who hold F are not faster. The first one to finish finishes it for all.

`IMissionWorld` gets `AreTogether(Guid a, Guid b)`, with "no" as the default, so the existing tests and their fake world stay as they are. `FishNetMissions.Know` takes the character from the directory. Nothing changes on the wire; the client already copes with a jump of several steps.

### G8. What the game server tells the party

`PartyPositionsBroadcast`, server to client, reliable, every 15 ticks, only to those who have something to hear. One entry each:

| Entry | Holds |
|---|---|
| Member in the world | flags (dead, connection lost, not protected yet), health in percent, x, y, z in decimetres (2 bytes each), name |
| Split (G6) | flag, seconds left, name. **No position** |

At most 88 bytes for three members. The names travel every time: about 60 bytes, instead of a second message, a numbering of members, and the question which of the two arrived first. When the last entry is gone one empty message is sent.

`ClientParty` feeds one `IMarkerSource`: green with the name on compass and map, grey when dead, dim when the connection is lost. A new connection empties it.

On the HUD, top left (y -28 to -240): name, health, distance, or "dead" / "connection lost". Nothing is drawn without a party.

### G9. P in the game

The same two panels on one screen, opened and closed in `IHudPart.Update` through `GameScreens`, without Ready and Start. An invitation or a friend request shows a line for 8 seconds: "Kalle invites you to a party. Press P."

### G10. Coming back after a lost connection

| What happens | Party | Protection | Missions |
|---|---|---|---|
| Back within 15 s | Same record in the directory, a new body in the same place | Never stopped; the body without a player was protected too | Progress is there. A step done meanwhile is missing and is caught up with the next one |
| Back later | From the ticket's answer | From the first moment | The same |
| Page loaded again | As above; within 30 s of a start the call still counts, else "Go with them" | | |
| Game server restarted | It is in the database | From the first moment. Running 10 seconds are forgotten | Progress is lost, as today |
| API down | Last known state | Goes on | Goes on |
| Play in another window | Same character, same record | Goes on | Goes on |

A lost member stays in the party. The others see "connection lost" for the 15 seconds, then "in the menu" or "offline" on P.

### G11. Beginning side by side

Without it, four friends who start together with new characters stand at different places on the coast.

Rule: a character that begins a **new life right after joining** stands beside the place where the first member of the party did the same within the last 60 seconds. Whether other members are in the world already does not matter, and later arrivals do not prolong the 60 seconds. A respawn after a death, and a saved place that cannot be used any more, go by the normal rule.

It hangs on `FishNetPlayerSpawner.AddChooser` with order 10, before the safe zone. `PartyStarts` knows which body is the first one after joining; `PartyStart` looks for the place at the same height, on ground that a straight line reaches, at least 0.9 m from everybody.


## Answered by the lead

| # | Question | Answer |
|---|---|---|
| A1 | A start needs `ready` only from members who wait in the menu, and not from the leader | Yes, built by the API |
| A2 | `PartyDto.called`: 30 seconds, ends with a new `ready` or a change of party, in memory | Yes, built by the API |
| L1 | A way to play that stays automatic | `ClientJoin.Follow` |
| L2 | New characters side by side (G11) | Yes |

## Tests

| Where | What |
|---|---|
| EditMode, `SocialClient` | called, not called, called twice, "Back to the menu"; old and late answers; no answer; another account in the same browser; waiting for the stash and for another character; two tabs |
| EditMode, `PartyServer` | bullets, pellets, projectile, axe; both directions; zombies and water go through; the 10 seconds at the edge, standing still while the connection is lost; split in the menu; another character; joining in a fight; used entity id |
| EditMode, missions | step and last step with the player list in both orders; behind, ahead, waiting, dead, 60 m, stranger, connection lost; two "Stay" steps in a row; waiting time 0 with completions of two steps in one tick; no crate for one of them; the existing tests unchanged |
| EditMode, codec | round trip, broken bytes, longest names, a split carries no position |
| PlayMode, FishNet | a stranger never gets an entry; the empty message after the last one |
| Real run | API, server, two members, one stranger: lobby, start, fight, mission, reconnect, leave and shoot; pictures; a browser build. The menu does not exist in batch mode, so these clients need windows |

## Questions for the owner, with what happens without an answer

| Question | Default |
|---|---|
| Where does the party appear? | Everybody where they left off. New characters side by side, because of G11 |
| A friend who comes only for the last step | Gets the step and a crate too |
| Do members see each other's health? | Yes |

## Not in this round

Blocks in the game: a block set in the menu has no effect in the game yet, neither on chat nor on trade (see [ADR 016](016-chat.md), "Not in this round"; the owner decides, the lead session owns the work). Names above heads, one bar for all, chat in the lobby, inviting somebody who is not a friend, a sound or a flashing tab when the party starts, several game servers, a new leader when the leader is only away (the others can press Play, or leave and make a new party).

## Consequences

- Every player in the game asks the API every 5 seconds, where today there is silence.
- Anybody can open any crate. One person with four accounts in four windows gets four crates for one mission, if all four characters stay alive beside the place.
- An axe blow meant for a zombie can be caught by a friend who stands in between.
- Server and web page are deployed together (join hash part `party`), after the API.

## The review

One independent agent tried to break the first draft against the code and found 19 points. Changed because of it: the start is decided by the API instead of guessed by the page; late answers are thrown away; the 10 seconds stand still while a connection is lost; joining in a fight; the split is told by the game server; another account in the same browser; the ticks of "Stay" steps and the waiting time 0 in G7; G11 moved out and corrected; a memory for used entity ids removed as not needed. The changed text has not been reviewed a second time.

Two independent agents read the finished code and found 11 points, none of them a way around the protection, a second crate or a position told to a stranger. Ten are put right, with tests for most: the leader goes in too when the own character still stands in the world; leaving the party ends a call; another login in another tab loads the right characters and repeats no click as somebody else; a "not ready" that got lost is said again; the words of the one who logged out are gone; no close button on P, because a browser gives the mouse back at a key only; a saved place that cannot be used is no new beginning; the 10 seconds only for two whom this server saw in the party together, and forgotten after an hour; a reward that goes wrong is not tried again in every tick.

Found when the safe zone was joined in, and closed by the inspection of the whole branch (task 5): `PartyServer.Allows` remembered a hit as a fight although a later rule might refuse it, so two who shot at each other across the edge of a safe zone, or at an admin in god mode, and then joined one party were unprotected for up to 10 seconds. Now `IDamageRule` has `Landed`: `DamageRules` first asks every rule, and only when all of them said yes tells every rule that the hit landed. `Allows` remembers nothing, so the order of the rules never matters (`DamageRuleOrderTests`: party, safe zone with its edge setting and god mode, in all six orders).

## Results

Real run on 2026-12-17: the API of `feat/social-api` (1eaefaf) with its own database, the Linux server (saving, grey box with three test places for T03) and three Windows clients, driven through their own buttons and keys.

| Tried | Result |
|---|---|
| Ask, accept, invite, join, ready, start | All through the panels. "Start together" can only be pressed when everybody is ready. The other member's menu goes in by itself |
| Beginning side by side | Two new characters, 1.5 m apart |
| Seven pistol hits on a member | Seven refused by the server, no damage |
| Mission T03 | Step 1 by one, step 2 by the other, step 3 by the first: all counted for both, a crate for each. A stranger beside them: nothing |
| Stranger | Gets no entry and no marker, shoots a member dead |
| Connection lost, "Go with them" | Same place, same party; the other one sees "connection lost" meanwhile |
| Leaving the party | Both are warned for 10 seconds; after that they can kill each other |
| A player in the browser (WebGL, Chromium) and one on Windows | Login, friend, invite, join, ready; the page goes in by itself when the other one starts; party list and the panels on P |
| Server | Journal 70 of 70 stored, no problems or errors |

Seen and not changed here: the grey connection panel (`NetConnectPanel`) lies over the party list for as long as the mouse is free.

After the API part was merged in, all EditMode tests ran again (1,476 of 1,489 passed, 13 skipped, none failed) and the web page was built and opened. The real run was not repeated. It used the API of 1eaefaf; since then the contracts changed in their comments only, but the API itself got a fix for calls left over after a join (42d5e47), which the game has not been run against.

Not checked: the mouse going back to the game after P in a browser (the test browser was hidden, and a hidden page may not capture the mouse; that such a refusal shows no error box was seen), the compass (its picture is in another package), the bought HUD and the real map.
