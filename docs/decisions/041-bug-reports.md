# ADR 041: Bug reports from players

| | |
|---|---|
| **Status** | Accepted (the plan's brief 10, `docs/wave-3.md`). Whether pictures may be sent, and for how long they stay, is the owner's question 11 |
| **State** | Built and measured 2026-12-23 on `wave3/reports`. Not online |
| **Date** | 2026-12-23 |
| **Deciders** | Project owner (order of 2026-12-23: "do the next up and bigger actions"). Draft by Claude Code |
| **Roadmap item** | Bug reports; brief 10 of [wave 3](../wave-3.md). Read on the dashboard of [ADR 022](022-developer-dashboard.md) |

## Decision

1. **F8 anywhere, or "Report a problem" in the pause menu.** The picture is taken first, then a small screen opens: a text field, the picture, a tick to leave it out, one sentence about what is sent.
2. **Nothing leaves the computer by itself.** There is no picture without the key, and nothing is sent until the player has seen the picture and pressed Send.
3. **Both sides clean, and the API believes nothing.**
4. **The dashboard only reads.** Old pictures go by themselves.

## 1. In the game (`Game.Reports`)

- **When:** only when somebody is logged in, because the API takes reports from accounts only. Not while somebody types. Servers and bots have none of it.
- **The picture** is what is on the screen, at most 1280 x 720. The graphics card makes it small and hands it over some frames later; then it is packed as a JPG, at a lower quality when it is above 250 KB. If that fails, the report goes without one and the screen says so.
- **The chat is not in the picture.** [ADR 016](016-chat.md) C8 says that chat lines are stored nowhere, and a picture would store them. The HUD's chat is invisible for that one frame. Names of other players (party, kills, trade) can be in it; the player sees that before sending.
- From the pause menu the picture shows the game, not the menu.
- **An open screen of the game closes** (backpack, map, trade), after it is in the picture. They read the mouse by themselves and would take the clicks. A trade that is under way ends by that.
- What was written stays when the screen is closed or nothing arrived, until it is sent or somebody else logs in.
- **A slow line:** a report may take 60 seconds, every other call 10. Without an answer, the screen says that it may work without the picture.
- **Never twice:** the game gives a report its id when the screen opens. When the answer got lost and the player sends again, the API knows the id and stores nothing new. Closing and opening the screen begins another report.
- Escape closes only the report, not the settings under it.
- **The log** (`Core/LogRing`) is the last 200 lines, in memory only. A line is cleaned before it is kept, then cut to 400 characters. An error that comes with every frame is one line with a number. Errors have the first four lines of where they happened.
- **Also sent:** character, server, map and place, the build, the hash of its content, graphics card, browser, window size and picture level, pictures per second.

## 2. Cleaning

`ReportCleaner.cs` is one file on both sides; only the namespace differs, and a test compares them. It takes out internet addresses, web addresses, e-mails, long random strings, what stands behind words like "password" or "token" (`password = ...` and `"password":"..."` too, in quotes up to the closing quote), and the user's name in a folder.

- The game cleans every log line and the text, the API cleans everything again. The game logs no password, token or ticket to begin with: every line it logs was looked through for that.
- There are no regular expressions, and no method calls itself. **The first version did, and a text of "bearer bearer bearer ..." could have stopped the whole API.** A test found it. Another kind of text took more than a second. Now a word of more than 400 characters is taken out whole, and the worst log takes 25 ms.
- It is no promise: a player can always write a name or a street. The sentence on the screen says who reads it.

## 3. The API

| Limit | Value |
|---|---|
| Reports of one account | 3 in 10 minutes, 10 a day; counted in the database, so a restart gives nobody more |
| Tries of one account, before the body is read | 10 in 10 minutes |
| Tries of one address, with all its accounts, before the body is read | 20 a day; counted in memory, so it starts again with the API |
| Body | 512 KB |
| Text, log | 1000 and 40,000 characters |
| Picture | 250 KB, 1280 x 720, really a JPG |
| Pictures and logs stay | 30 days, and up to 14 more in the backups; never more than 300 pictures and 2000 logs |
| The text stays | 365 days; never more than the newest 20,000 reports |

- **"Really a JPG":** `JpegPicture` walks through the whole file and stores only the parts a picture needs. Comments, camera data and anything behind the end are not kept.
- **Nobody pushes out the others' pictures.** When there are too many, those go first that an account has beyond its newest 3 pictures or 10 logs, oldest first. Only then the oldest of all.
- An id that belongs to somebody else's report is not used: the report gets a new one, and the other is not touched.
- The character must be the account's own. The run of the game server comes from where the API knows the account to be.
- Old pictures and logs are taken away by a job inside the API, two minutes after its start and then every hour, and the rules about how many also run with every new report. So the dashboard needs no button and stays read only.
- The numbers are in `ReportOptions` (section `Reports`) and can be changed with environment variables (`Reports__PictureDays`).

## 4. The dashboard

- **Reports:** a list, and a page for each with text, picture, log and links to the account and the server's run. The overview counts those of the last day.
- **Item changes** of one character over a time span of at most 31 days, from the account's page.
- **The parts of a weapon** in the item pages, before and after every change.
- Everything a player wrote is put on the page as text; a test looks for every way to make HTML from data. The picture has a fixed type (`image/jpeg`) and `nosniff`. Every route only reads; a test asks each one with the other methods.

## Measured (2026-12-23)

**In the browser** (release build with Alder Vale, 1920 x 1080, headless Chrome on the PC with an RTX 3090, one game server, 6 bots, 60 zombies; two runs):

| | Playing | With F8 |
|---|---|---|
| Usual time between two frames | 17 ms | 17 ms |
| Longest | 18 to 19 ms | 23 to 24 ms, two frames in a row |

- Of that, taking the picture is 1 ms (3 to 4 ms the first time), reading it back under 1 ms and packing it 8 to 11 ms. So F8 costs less than one frame, and nobody sees it.
- A picture had 41 to 73 KB at the best quality. A report with one has 85 to 101 KB, without 3 KB.

**In the database** (1,000,000 item changes, 200,000 lines of moderation, 102,000 sessions, 50,000 reports), through the API:

| Page | Time |
|---|---|
| Item changes of a character, one day | 57 to 81 ms (1.1 s the very first time) |
| Item changes, a month | 88 to 112 ms |
| Account | 11 ms |
| Reports | 4 ms |

- The new indexes `ix_item_audit_run_id_id`, `ix_world_sessions_account_id_started_at`, `ix_bug_reports_at_id` and `ix_bug_reports_account_id_at` are used.
- `ix_moderation_log_target_account_id_id` is used when only the target is asked for. The account page asks for "target or actor", and there is no index on the actor, so the database reads that table from the end: 2 ms, at worst 22 ms. Not worth an index today.

**With everything full** (20,000 reports, 300 pictures, 2000 logs): a new report with a picture takes the API 11 to 14 ms (the very first 0.2 s), letting go of the old ones included.

## Checked

- **API tests:** the full run, 633 passed, 0 failed, 1 skipped (it needs Docker). New: every limit; the cleaning; broken, too large and disguised pictures; another player's character; old pictures and logs going, and in which order; the same report sent six times at once; many accounts of one address; the page has no way to make HTML from data; every dashboard route only reads.
- **Unity tests:** the full EditMode run, 2779 passed, 0 failed, 4 skipped. New: the log's 200 lines and its cleaning, F8 while typing and while not logged in, that the picture sent is the one the player saw, the tick, a picture that failed, what was written staying after a failure, the same id when it is sent again, Escape with the settings open, a call's own time limit, the chat and the pause menu not in the picture, the largest possible report under 512 KB.
- **In Chrome with a real database, API, game server and bots:** F8 at the login and in the chat line does nothing. Reports from the menu's screen, in the game, over the open backpack and from the pause page; with and without a picture. The fourth within ten minutes was refused with a sentence. The picture is the right way up, in the right colours and without the chat, although the bots wrote all the time. The log had no address and no chat line. All three reports were on the dashboard with the right pictures.
- **A hostile report** (HTML and a script in the text and the log, a script in the picture's comment): shown as plain text, nothing ran, the comment was gone. A PNG was refused.
- The run found that "Chrome 131.0.0.0" was taken for an internet address. Now only "Chrome 131" is sent; this has a test but no run of its own in the browser.

## Not checked

- What came after the review (60 seconds, the id, the hint without a picture, Escape over the settings) has tests but no run of its own in a browser.
- **Whether the browser gives the mouse back** after the screen closes. Headless Chrome never captures the mouse. The log shows that the game asks for it at Escape and at Back, like every other screen does.
- The Windows program: there the graphics card hands the picture over upside down, and the code turns it. No test can see that.
- A slow computer or a laptop's graphics chip, Firefox and Safari.
- A picture above 250 KB in a real run; the lower qualities have a test with noise.
- Pictures really going after 30 days, except in tests with a moved clock.

## Consequences

- A new HUD part that shows what players write to each other must be hidden in the picture like the chat (`ReportPicture.Chat`).
- A change to `ReportCleaner.cs` is made in both files.
- Whoever limits request bodies in the proxy must let 512 KB through for `/api/reports`.
