# ADR 035: Settings, server choice and the invite field

| | |
|---|---|
| **Status** | Accepted (the plan's brief 4, `docs/wave-3.md`) |
| **State** | Built and measured 2026-12-23 on `wave3/client-menu`. Not online |
| **Date** | 2026-12-23 |
| **Deciders** | Project owner (order of 2026-12-23: "do the next up and bigger actions"). Draft by Claude Code |
| **Roadmap item** | Main menu: settings and server choice; brief 4 of [wave 3](../wave-3.md). The API's side is [ADR 036](036-server-protects-itself.md) |

## Decision

1. **Players get a settings page.** It opens from the login, the characters, the pause menu and the connect panel. What is changed counts at once.
2. **"Medium" is exactly today's picture and the default.** With the defaults nothing is touched.
3. **The menu shows where Play leads:** name, players, places. A list opens only when there is another server.
4. **The field for an invite code appears only when the API asks for one.**

## 1. What is stored

`Core/GameSettings.cs` is one plain class with limits and a version. It is stored as one text: in the browser under `zgz.settings` (`Core/Plugins/WebGL/Settings.jslib`), on a desktop in `PlayerPrefs`. It is never sent. Nothing in the rules of the game may read it.

- A broken text or a missing value gives the default. A value outside the limits is moved to the nearest one. A text of a newer version keeps what this version knows.
- A server, a bot, a test and the benchmark have the defaults and store nothing (`UseUnsaved`), so nobody's own settings can change a measurement. `picture=low|medium|high` in the benchmark's address chooses a level on purpose.
- The volume groups "effects" and "music" are stored from the start. The page shows only one volume, because there is no music yet.

## 2. The settings

| Setting | Range | How it works |
|---|---|---|
| Mouse speed | 0.1 to 4, 1 = as before | The camera rig multiplies it into the look |
| Mouse speed in a scope | 0.1 to 4 | On top of the other, faded in with the scope's picture |
| Mouse up looks down | off | Only the mouse is turned round (`PlayerInputSampler.PitchFrom`), not the recoil |
| Volume | 0 to 100 % | Squared, so that half way sounds like half. Which sounds get a voice when there are too many does not depend on it |
| Picture | Low, Medium, High | See below |
| Sharpness | 60 to 100 % of the window's points | Choosing a picture level sets it back to that level's own |
| Screen effects | on | Off: no split colours, red edge or fading colours (as `?post=off`). The map's own colours stay |
| Show the frame rate | off | A line on the HUD (`FrameRatePart`), not an overlay of its own |
| Full screen, vsync | desktop only | Unity itself remembers the full screen |

Keys cannot be chosen: they are read in about twelve files. The page lists them.

## 3. The picture levels

`Player/PictureSettings.cs` draws with a copy of the build's render settings, and makes the copy only when something differs. Nothing writes to `Assets/Settings`; in the editor everything comes back when play mode ends. The levels are shares of what the build has, so they also fit Windows, whose own values are higher.

| | Low | Medium (today) | High |
|---|---|---|---|
| Points drawn (browser) | 60 % | 80 % | 100 % |
| Detail far away (`lodBias`) | 1.2 | 2 | 3 |
| Shadow picture | 1024 | 2048 | 4096 |
| Shadow distance | 64 m | 64 m | 64 m |
| Zombies moving in full | 5, up to 17 m | 10, up to 25 m | 16, up to 35 m |
| New zombie poses per picture | 4 | 8 | 12 |
| Zombies with a shadow | 12, up to 14 m | 40, up to 20 m | 40, up to 30 m |

- **Shadows are never off** (the build has no shader for that), and their distance does not change: at 40 m the sun shines through the walls of the mall, and it saves nothing (ADR 027).
- **Only looks.** How many zombies there are, where they stand and when they strike is the same for everybody.

**Measured** 2026-12-23 with `tools/bench` in Chrome, 1920 x 1080, RTX 3090, 40 zombies, release build: milliseconds of work for one picture.

| Place, computer | Low | Medium | High |
|---|---|---|---|
| Town, this PC (one run) | 4.7 | 5.7 | 8.3 |
| Mall, this PC (one run) | 5.0 | 6.1 | 8.0 |
| Town, four times slower (three runs) | 31.2 (29.2 to 32.6) | 47.9 (44.6 to 50.9) | 52.5 (51.5 to 53.3) |
| Mall, four times slower (three runs) | 28.4 (24.8 to 32.1) | 46.2 (41.9 to 53.3) | 50.7 (46.8 to 53.5) |
| Pictures per second, four times slower | 29 to 39 | 18 to 23 | 18 to 21 |

**Low takes about a third less work than Medium on a slow computer**: from about 20 to about 30 pictures per second. It draws 410 instead of 599 things in the town. High costs little more than Medium there, but the single runs differ by up to 10 ms, so small differences mean nothing. Pictures of all three were compared in the town and in the mall: no light through the walls on any level.

## 4. The game servers

`Account/ServerChoice.cs` asks `GET /api/servers` every 10 seconds, only while the page with the characters or the list is open. An older API answers 404: then the line stays empty, and the page asks once a minute.

- **Choosing** changes the server of the tickets (`AccountClient.UseServer`) and the path of the connection (`/play/<id>`, `ApiAddress.To`) together, never while a character plays. Only ids that the API itself would take become part of an address.
- **A party's start** takes the waiting members to the leader's server, once for each start. An older start moves nobody by itself: the API still names its server, but the members may play elsewhere by now.
- **"Go with them"** goes to the server of the last start, if that one is in the list of running servers; otherwise the chosen one stays. **Known limit:** the API does not tell on which server a member stands. Who changed the server after the start is not found this way.
- **When the chosen server is gone** the menu says so and offers the others. It never changes by itself: that could be a restart of ten seconds.
- The choice lasts until the page is loaded again, with one exception: **a character that still stands in the world.** Only its own server takes it back. The browser therefore remembers which character played last and where (`Account/LastWorld.cs`, `zgz.world`; `PlayerPrefs` on a desktop), and the menu starts with that server while the character is still there. The words "Play takes you back at once" appear only when the chosen server is that one, or when there is only one. The API could tell the server's id later (a new field beside `inWorld`); then a character that played on another computer is found too.
- A full server can be chosen all the same: who still stands in it gets in. For the others the page says "The server is full" and tries again by itself.

## 5. The invite code

Making an account sends an empty code first. After `invite_needed` or `invite_wrong` the field appears and keeps name and password. The code is forgotten after it worked, and never logged. Logging in needs none.

Bots make their accounts without a code, so they cannot make new ones on a server that asks for it.

## Checked

- **Tests:** the full EditMode run, 2404 passed, 0 failed, 4 skipped (they need a graphics card and concern weapon and map pictures). New ones: limits, broken texts and other versions of the stored settings; that the build's render settings are never written to and come back; the zombies of each level; the server list with a 404, one server, two, and the chosen one gone; ticket and address changing together; old and new party starts; the invite code; the body after a reload; both directions of the mouse; which sounds are heard at a low volume.
- **In Chrome, with a real database, the API of ADR 036, two game servers and two bots on this PC** (release build): settings from the login and from the pause menu; the values were there after the page was loaded again; Reset; Escape one step back each time; `invite_needed`, a wrong code typed without a click, the right one; a new character; a full first server ("2 / 2 players full"); the second one chosen, joined with a ticket for 2 over `/play/2`; in the game all three levels and the frame rate; then the page loaded again: the menu stood on server 2, and Play took the character back.
- **Medium is today's picture:** the benchmark's log names the build's own `WebGL_RPAsset` for Medium (scale 0.8, detail 2, 64 m) and a copy for the other two; a test compares every value.

## Not checked

- A build from before this branch beside this one: "Medium is unchanged" rests on the log and the test above.
- The Windows program: full screen, vsync, `PlayerPrefs`. Only the tests ran there.
- A really slow computer or a laptop's graphics chip. The benchmark slows the processor down, not the graphics card, and Low saves on both.
- In a browser: an API without the server list (404), and a game server that refuses because it is full. Both have tests; the servers of the run did not have the limit of ADR 036 yet.
- A party start across two servers with two real players; the rule itself has tests.
- What volume and mouse speed feel like: nobody has played with them yet.

## Consequences

- A new setting is a field in `GameSettings` with a default, a limit, a line on the page and a reader. A stored name is never changed.
- Whoever adds music plays it in `SoundGroup.Music` and adds the second volume to the page.
- A new key belongs into the list in `SettingsScreen`.
