# ADR 017: Admin accounts and the admin panel

| | |
|---|---|
| **Status** | Proposed |
| **State** | Built and tested on `test/master-plan`, not live and not merged to `main`. Built on `feat/admin` |
| **Date** | 2026-12-17 |
| **Deciders** | Project owner. Draft and implementation by Claude Code. |
| **Roadmap item** | Master plan P3 (game side). The API side (role, mute, ban, records) is package B, [ADR 019, API half](019-friends-party-lobby.md) and master plan F12 |
| **Supersedes / superseded by** | none |

## Context

The owner wants accounts that are admins. An admin opens a panel in the game and can switch on god mode, teleport on the map, move and help players, and throw out people who cheat or misbehave. The game is online with real players, so the panel is part of the normal web page that everybody downloads. Nothing in the page can be trusted or kept secret.

So there is one rule above all others: **the client only asks. The game server looks up the role of the sender, in its own list, for every single request.** Hiding the panel from other players is only tidiness.

What was run and what was not is under [Validation](#validation). Agents attacked the draft and then the code; see [Review](#review).

## Design

### A1. Who is an admin

- The role lives in `accounts.role` and is only changed by a command on the API's machine (F12). It comes to the game server with the join answer and then every 2 s with the standing poll (F2), into `PlayerDirectory` (F1).
- The server finds the sender by the connection the message came in on, never by anything written in the message: connection → `Directory.TryGetClient` → `Standing.Role == Admin`. No record, a record without this client, or an unknown role means: not an admin.
- Nothing about the role is remembered by this package. A role taken away works on the next request after the poll, and everything that lasts (god mode, the player list) is checked again each time it is used.
- Without an answer from the API the last known role stays (F2). So a role cannot be taken away while the API is down; then stop the game server.
- `-devAdmin` (F10) makes everybody admin, for tests. The foundation ignores it on a server that saves.

### A2. Requests and answers

Two messages, both reliable, with our own bytes (`AdminCodec`, tested without the network): `AdminRequestBroadcast` (client → server, only for authenticated clients) and `AdminStateBroadcast` (server → one admin). A message that is too short or has an unknown kind is decoded as "not valid" and dropped; decoding never throws. Bytes behind a complete message are not read.

| Request | Carries | Server checks besides the role |
|---|---|---|
| Watch | on/off | none. The player list is sent once a second while on |
| God mode | on/off | only for oneself |
| Heal | player | alive |
| Teleport to a place | x, z | A5 |
| Teleport to a player | player | both alive, A5 |
| Bring a player | player | both alive, the player is still connected, A5 |
| Spawn zombies | type, 1 to 10 | type exists, zombies are on, room, not in a safe zone |
| Supply crate | which one | it exists, the admin is alive, fewer than 10 admin crates in the last ten minutes |
| Kick | player | not an admin |
| Mute, ban | player, minutes (0 = end it), reason | not an admin; then the API decides (A7) |

- **Players are named by their character id**, not by client id. Client ids are given to somebody else as soon as they are free, so a ban confirmed a moment too late would hit the next one who joined. Only admins are sent these ids, and they open nothing.
- Every request has a small number and gets one answer (done, or why not), shown in the panel. Mute and ban are answered later, when the API has spoken. The server keeps the asking admin's character id with the request, and looks up that character's connection and role again before it sends the answer. Never the old connection: it may be somebody else's by then.
- At most 5 requests per second with a burst of 10, for each connection, counted before anything else is done. This count and the warning below are cleared when the connection goes.
- God mode belongs to the character, so it is still on after a reconnect, and the server says so again then. A new body changes nothing in it.
- A request of somebody who is not an admin does nothing and gets no answer. It is counted, and the first one of each connection is one warning in the log. More would let anybody fill the log.
- The list holds for each player: character id, client id, name, place, health, alive, god mode, admin, muted. It also holds the characters that left in the last 10 minutes, for mute and ban only: people who misbehave leave at once. Up to 128, and 6 of one account: its first ones stay, so nobody gets rid of a name by coming back as another character. That one is shown as "Bob (now Rob)". It is sent to a connection only while that connection is an admin's at that moment.

### A3. The log

One line per accepted command, `[Admin] "Anna" (account …) ban "Bob" (account …) 60 min: reason`. Mute and ban are written when the API said yes. Names and reasons first lose control characters, the Unicode line separators and the characters that turn text direction, and quotes are escaped, so nobody can write a false line. Mute and ban are also in the API's `moderation_log`. Kicks, teleports and crates are only in the server log.

### A4. God mode

- Kept by character id. Only valid while that character's record says admin. It ends when the record goes (15 s after leaving, or at once when the server stops) or the role goes.
- `IDamageRule.Allows` is false when the victim has god mode: bullets, pellets, projectiles, axe, zombies and drowning all pass through it. `IsPrey` is false, so zombies lose interest.
- It does not stop the admin from hurting others.
- **A fall out of the world** would never end, because drowning ends it today. A player with god mode who is below the drown height with no ground under them is moved to a start point by a teleport. Walking on the sea bed stays possible.

### A5. Teleport

#### Where to

- **A place on the map**: `FishNetPlayerSpawner.TryFindGround(x, z)` (F10): a ray from above, then room for a standing player. On a house that is the roof. Refused: not a number, no ground, no room, or under the drown height.
- **A player** (teleport to a player, and bring): a place on the ground about 1 m beside the other one, on the same floor and not through a wall, where a standing player fits (`TryStandAgain` of the spawner, in eight directions). Only where it is too narrow for that, the same place; then they push each other apart. Refused with "no room" when there is none: the other one is in a tunnel, in the middle of a vault, high in the air, or below the drown height. So nobody is brought onto the sea bed or into a fall: an admin with god mode can stand where others die.

#### When

The server queues each request as it arrives (`AdminServer.Receive`) and carries them all out in the foundation's hook `FishNetSession.ServerBeforeStates`, once per tick. `FishNetPredictedMotor.ServerTeleport(Vector3 feet)` moves the player at once, and must only be called there:

```text
tick T   inputs of T run (position, weapon, shots)        old place
         hit validation, zombies, damage, deaths          old place
         HOOK: the queued requests are done
         player states sent to the others (tick T)        new place
         each player: reconcile built (tick T)            new place
         each player: pose recorded for rewinds (tick T)  new place
```

So the state sent, the state recorded and the state the owner is corrected to are the same one. It never happens inside the simulation step, so a replay never does it again. Somebody who died in this tick is not moved. Two teleports in one tick: the last one counts. The role is looked up again here, so a role that went between the message and the tick does nothing.

What is set: position, both velocities 0, on the ground, no vault, no sprint; the body is moved with `IMotorBody.Teleport`. Posture, stamina, weapon, magazine, reload and view direction stay. (Every place has room for somebody who stands.) The view direction belongs to the mouse and comes with the next input, so the server cannot turn a player.

#### The player who is moved

- They learn it from the ordinary reconcile, which always carries the whole position. FishNet puts them there and plays the inputs they have sent since again, from the new place. No extra message, and nothing to lose: the next reconcile says the same.
- Until then they still see the old place. That is one round trip; below 50 frames per second FishNet sends fewer corrections, and it can take up to about a quarter of a second longer. Shots from that time start at the new place on the server, in the direction they aimed. They can only hit a player their client was already sent and has acknowledged (`SentStateLog`), and a zombie it was sent (`CrowdServices.Server.CanHit`), so never anybody at a far place that they have not seen.
- A vault ends at once on the server, while the owner still predicts it for that time.
- **Picture.** `NetworkTickSmoother` would slide the picture, and the camera with it, through the map for one tick. Calling its `Teleport()` during the reconcile does not help: its post-tick puts the picture back where it was before the tick. So every frame, in `Update` (FishNet's ticks run before all other `Update`s): when the picture is more than 8 m from the body, the smoother's `Teleport()` is called. Not in `LateUpdate`: the camera and the motor both work there in no fixed order, and the camera could still use the old picture for one frame. Normal play stays under half a metre. The camera has no position smoothing of its own.
- It counts as one big correction in F3 and in a bot's `[Bot]` line.

#### What the others see, and shots at the moved player

- Between tick T-1 (old place) and T (new place) everybody blends the two. A blend over 900 m would draw the player, and place the hitboxes, somewhere on the line between. `PoseInterpolation.Feet` is the one function that clients and the server's rewind both use. **When the two places are more than 8 m apart it takes the earlier one before half-way and the later one after it**, the same rule as for posture. Both sides get the same numbers from the same received values, so the rewind stays exact.
- 8 m in one tick is 240 m/s. Nobody runs, falls or is pushed that fast. Zombies use the same function over at most 6 ticks, under 1 m.
- A teleport of 8 m or less is blended over one tick, alike on both sides.
- `CharacterAnimationMath.SampleRemote` takes the speed from two drawn places. It would see 27,000 m/s for one tick, with a landing sound and wild legs. It gets the same 8 m rule: speed 0.
- Who is sent whom is refreshed by FishNet within about half a second. In that time old neighbours are still sent the new place, and the new ones do not see the player yet. A player cannot be hit by somebody who does not see them. A changed client could read the new place in that half second; that is accepted.
- Loot around the new place comes with the next tick. Zombies come at most 8 every 3 ticks, so 40 of them take about half a second.
- A shot fired at the player before they vanished still counts where the shooter saw them, as with any player who runs behind a wall.

#### Everything else that looks at the place

Checked by the server every tick or at each request already, so a teleport ends it: an open crate or body (2.5 m), a mission step that is held, later stash and trade. The saved place of the character is the new one.

**Zombies.** Left alone, a zombie that chased the player would follow the new place for 3 s and chase on for up to 10 s, with long and costly path searches across the map. So for two seconds after a teleport `IDamageRule.IsPrey` is false for that player. A zombie looks for its target every 3 ticks (6 when far), finds it is no prey, and forgets it. One that is in the middle of a blow decides only when the blow is over, 1 s later; that is why it is two seconds and not one. That blow still lands where the player stands now, if they are still within its reach. The time also covers the time in which the zombies at the new place are not on the screen yet. It is no protection: damage still counts, and shots and steps are heard as usual.

### A6. Zombies and crates

- Zombies: the admin picks a type from the catalog. They appear on the ground 6 m ahead and around that point, through `ICrowdServer.TrySpawn` (F7). They are ordinary zombies and count for the server's number.
- Crate: `IInventoryServer.DropCrate` (missions). It is a normal crate for anybody, gone when empty or after ten minutes. At most 10 from admins in ten minutes, so a repeated click cannot fill the map and the save journal. Items are never put straight on a character. So every item is made by the same code as loot and goes through the journal.
- What is in which crate is data: `Content/Admin/Resources/AdminCrates.asset`, with plain names and an inspector that shows weight and mistakes. A test checks that every item exists.

### A7. Kick, mute and ban

- **Kick**: told with `JoinRefusal.Kicked = 9` and disconnected. The client does not come back by itself and the menu says why. Pressing Play works again: it is a warning, not a ban. The body stands for 15 s as for everybody who leaves.
- **Mute, ban**: the server sends `POST …/moderation` with the admin's account id **from its own directory**. The API checks again that the actor is an admin with an open session in this run and that the target is not an admin, and writes the change and `moderation_log` in one transaction. The game server changes nothing itself; the standing poll brings the result within about 2 s and sends a banned player away.
- No answer, or a refusal: the panel says so. Without an answer it may have worked all the same, and the panel says that too. The API does it only to who is or was in this run of the server, and never to an admin. So after a restart of the server, players of the run before can only be banned or muted with the commands on the machine (`ban`, `unban`, `mute`, `unmute`, `infra/README.md`); when the API refuses, the panel names the one for what was asked. Nothing is tried again by itself. It can never stop the save journal, which has its own connection (F2).
- On a server that does not save there are no accounts: mute and ban answer that.
- Admins cannot kick, mute or ban each other. One stolen admin login then cannot shut out the owner.
- A ban or a mute can be ended in the panel only while the player is still in the list of those who left. Later the commands `unban` and `unmute` on the API's machine do it.

### A8. The panel

- F10 or the key left of 1 opens and closes it (there is no close button: a browser gives the mouse back to the game only with a key), only with `ClientPlayers.LocalRole == Admin`, only while no text field is in use. It is an `IHudPart` and an `IGameScreen` (F8), built with `UiKit` on first use.
- Left: the players. Right: what can be done with the chosen one, and below for oneself and the place. Kick and ban ask once more; choosing another player ends that question, and a fast double click does not count. Lines keep their place while the panel is open, so none moves away under the mouse. Names are shown without rich text.
- "Teleport here" is an `IMapAction`, offered to admins only. The panel also has a button for each zone of the map.
- While god mode is on, a small line in the HUD says so, also with the panel closed.
- When the role goes, the panel closes.

### A9. Where the code is

| Place | Holds | In |
|---|---|---|
| `S/Admin` (`Game.Admin`) | messages, codec, the client's copy, crate data | all |
| `S/Admin/Server` (`Game.Admin.Server`) | `AdminServer`: role, limits, every check, god mode, log. Knows the game only through `IAdminWorld`, so all rules are tested without the network | server and editor only, created by type name |
| `S/Admin/UI` (`Game.Admin.UI`) | panel, HUD line, map action | client |
| `S/Net/FishNet.Admin` | messages to and from FishNet, `IAdminWorld` on top of motor, spawner, zombies and items | all |
| `S/Net/FishNet/FishNetPredictedMotor.Teleport.cs` | A5 | all |

`BotAdmin` (`-botAdmin x,z`) is a bot that sends every request in turn and logs the answers, with or without the role: the player who tries everything.

`SharedContent.Set("admin", …)` covers the message version and the crate list.

## What this needs from others

| What | From |
|---|---|
| The hook of A5: after `RunCombat` of the tick, before `FishNetPlayerStates.Send` | foundation |
| `FishNetPlayerSpawner`: `TryStandAgain` public (a standing place near given feet), and a public way to get a start point | foundation |
| `-devAdmin` is ignored on a server that saves | foundation |
| `Heal` also changes the health the owner sees (`FishNetPlayerCombat._health`), not only the damage service | foundation |
| Leave to change `SampleRemote` in `Player/CharacterAnimation.cs` (one condition: speed 0 when the two places are more than 8 m apart) | lead |
| `DropCrate` | missions |
| An upper limit for `minutes`; mute and ban also work on an account that has left the run | social API |
| Commands beside `role` that ban, mute or end either for somebody who is not in the game: `ban`, `unban`, `mute`, `unmute` (done) | social API |

## Options that were not taken

- **A separate admin page or client.** Safer to hide, but the server check is needed anyway, and the owner wants it in the game.
- **A teleport as a new object** (despawn and spawn, as after a death). It needs no care with prediction, but it loses reloads, opens a second way into the inventory and shows a death-like cut.
- **A message "you were teleported".** A second truth that can arrive before or after the reconcile.
- **A "teleported" flag in the player state.** All eight bits are used; a ninth costs a byte per player and tick for something that happens a few times a day. The distance says the same.
- **Teleport inside the simulation step.** A replay would have to know about it.

## Consequences

- Every player can read in the page what admins can do. That is accepted.
- An admin sees where everybody is and can make any item in the crate list. Both are what the role is for. Crates show in the item records as loot; who made them is only in the server log.
- Whoever gets into an admin's account has all of this. Admins need a long password of their own.
- Ending a ban or a mute later, or banning or muting somebody who is not in the game, is not possible from the panel. The commands `ban`, `unban`, `mute` and `unmute` on the API's machine do it; they are written in `moderation_log` like a request from the game, without an admin.
- A ban is for the account. A new account gets around it, as long as anybody can make one.
- A kick allows an immediate return.

## Validation

| Check | Passes when |
|---|---|
| A normal player sends every request, also with the ids of others | nothing changes, no answer, one warning |
| The role is taken away while the panel is open and god mode is on | within 5 s requests do nothing, god mode is off, the list stops |
| A client id is used again by somebody else | no right and no god mode comes with it |
| God mode against bullet, pellets, projectile, axe, zombie, water, a fall out of the world | no damage; back on the ground |
| Teleport at 0, 60, 120 and 250 ms with loss, while running, jumping, vaulting, crouched, reloading | one correction, then none; from one round trip after it (0.25 s more at low frame rates) the weapon comparison shows no difference; the same place on both sides |
| Blend across a teleport: client and server for the same view time | bit-identical, never between the two places |
| Bring and teleport to somebody on the sea bed, in the air, in a tunnel, in a vault | "no room", or solid ground on the same floor |
| A teleport away from 20 zombies that chase | all have forgotten the player within 6 ticks, those in the middle of a blow when it is over; server tick time without a jump |
| An admin leaves while a ban is on its way, and the connection number is given to somebody else | the other one gets no answer |
| A shot at the old place before, at and after T | hits only where the shooter saw them |
| Kick | no return by itself; Play works |
| A made-up actor, a target that is admin, sent to the real API | refused, nothing written |
| API does not answer | the panel says so; saving stays `Ready` |
| A real run: server, real API, admin, normal player; then a browser build | the above; F10 and the other key in Chrome and Firefox |

### Results, 2026-12-17

| What | Result |
|---|---|
| All EditMode tests | 1585 passed, 0 failed, 14 skipped (with the moderation API, chat and the armoured zombies merged in) |
| Windows server, real API and PostgreSQL, a player who sends every request | No answer, nothing happened, one warning for each connection |
| The same run, an admin | All requests worked and are in the log of the server; mute, ban and kick are in `moderation_log` with the right actor and target. A kicked or banned player does not come back by itself |
| The role taken away during play | Requests ignored within about 2 s |
| Teleport at 60 ms each way and 3 % loss, UDP and WebSocket | One correction of the prediction, then none |
| `-devAdmin` on a server that saves | Ignored |
| Mute and ban of a player who was not in this run, with the API that is merged in | Refused (403 `not_allowed`), and the panel gives the reason |
| Browser build (greybox map) in a headless Chrome 1600 x 900 | God mode, teleport to a player, zombies, crate and ban by clicking; text in the reason field; an ordinary player gets nothing for either key |

The browser run found that **F10 is the menu key of Chrome**: every second press went to the browser, and the pause menu opened. For an admin the page now keeps that key (`BrowserKey.jslib`); 14 presses in a row were right after that.

**Not tested:** Firefox; a real mouse lock (the headless Chrome had a stand-in for it); the places of "Go to" and "Teleport here" on the real map, because the greybox map has no zones; many zombies behind an admin who teleports; delays of 120 and 250 ms; a teleport in the middle of a vault, a jump or a reload in the real game (the EditMode tests cover the blend and the rewind only).

## Review

**The draft, 2026-12-17.** One agent tried to break the draft against the code, by reading only. It found no way for an ordinary client to become admin, as long as three things stay true: the sender is found only by connection, the messages need an authenticated client, and `-devAdmin` is ignored on a server that saves. The order of the tick, the reconcile, the rewind, the 8 m rule and the saved place agreed with the code.

Wrong or missing in the draft, changed above:

1. "Bring" could put a player on the sea bed or under the map, where the admin survives and the other one drowns. Now a checked place on the ground.
2. Teleport to somebody in the air set "on the ground" in mid-air. Same change.
3. Zombies chase 10 s, not 3 s, with costly paths. Now they forget at their next decision.
4. A late mute or ban answer could reach whoever got the connection next.
5. The list of those who left could be flooded.
6. The picture has to be moved in `Update`, not just "every frame".
7. Zombies at the new place need about half a second, not one tick.
8. The weapon comparison cannot agree during the first round trip.
9. Crates had no limit.
10. The log could still be forged with Unicode line separators.
11. The way back after a fall out of the world is now the start point of master plan correction 10.

**The code, 2026-12-17.** Two agents, again by reading: one as a player who wants to become an admin, one for mistakes.

The attacker found no way to have a request carried out, to get god mode or to see the list, and no way to crash or fill the server. Tried without success: requests before the login and after the role was gone, a connection number used again, two connections of one account, `-devAdmin`, broken and huge messages, text in names that looks like a log line, coming back with an old ticket during a ban.

Found and changed:

1. Who came back as another character disappeared from the list of those who left, and so escaped a ban from the panel. Now all of them stay, and the list says who it is now.
2. 32 accounts that come and go could push somebody out of that list. Now 128, with a limit for each account.
3. "Sure?" stayed when another player was chosen, so one click could ban the wrong one.
4. "Nothing has changed" after no answer from the API could be wrong.
5. Who had left never showed as muted.
6. "Bring" put both on the same spot.
7. "Done" when only some of the zombies had room; "nobody can stand there" on a server without zombies.
8. A mistake in one request would have repeated the others every tick.
9. A wide name ran over the next column; the close button could have opened the pause menu in a browser.

Known and left: names like `Ian` and `lan` look alike, as everywhere in the game. When a player in the list above leaves, the lines below move up; the name beside the buttons is the one that counts.
