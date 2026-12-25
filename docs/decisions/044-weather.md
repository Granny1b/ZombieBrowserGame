# ADR 044: Weather, the same for everybody on a server

| | |
|---|---|
| **Status** | Accepted for stage 1 (owner, 2026-12-23) |
| **State** | Stage 1 is built on `wave3/weather` (2026-12-23), off by default, not online: see [Stage 1: what was built and measured](#stage-1-what-was-built-and-measured). The owner chose all defaults (Q1 to Q5). Stage 2 (rain, falling snow) and the time of day came with [ADR 048](048-day-and-night-and-more-weather.md); wet ground and lying snow have not been ordered |
| **Date** | 2026-12-23 |
| **Deciders** | Project owner. Study and draft by Claude Code |
| **Roadmap item** | Phase 7: "Day/night (optional), basic weather (optional)" |
| **Builds on** | [ADR 008](008-playable-maps.md) (the map is local), [ADR 014](014-connection-points.md) (plugging in), [ADR 017](017-admin.md) and 042 (admin panel), [ADR 027](027-web-speed.md) (benchmark), [ADR 035](035-settings-and-server-choice.md) (picture levels) |

Every number is marked: **[M]** measured for this plan on 2026-12-23 or by an earlier ADR, **[C]** read from code or a build log, **[G]** a guess that a stage must check.

## Context

The owner asked for weather that is the same for the whole server, cheap to draw ("maybe shader based snow"), and that admins can change from the panel in the game. It may not take the room that more zombies need. An earlier study left weather out, because the artist's sky, leaves and sea have fixed colours and because darkness is unfair. Both are treated here as problems to solve.

## Decision in short

1. **The server decides the weather** and sends one message of about 25 bytes when it changes. Every client works out the same mix from the server's clock.
2. **Weather is drawn with light, fog, sky and our own shaders. No extra full-screen pass, no particle systems.** Rain and falling snow are one mesh that the graphics chip moves alone.
3. **A picture of the roofs from above** keeps rain and snow out of the mall and the houses.
4. **It starts as pure look.** No weather hides a player the server still sends, and all picture levels get the same weather.
5. **Four stages, each live alone:** (1) clear, overcast, mist and the admin page; (2) rain and thunder; (3) falling snow and wet ground; (4) lying snow, only after a small trial. Weather that changes play is a separate, later decision.

## What was found

### How the browser draws today

- Forward rendering, no depth texture, no copy of the picture, no renderer features (`WebGL_RPAsset.asset:22-23`, `Mobile_Renderer.asset:29,48`) **[C]**. The Windows build differs: Forward+ with ambient occlusion (`PC_Renderer.asset:36,56`) **[C]**. Anything that needs depth or normals must first be switched on for the browser. Normals mean drawing the world a second time, with 405 to 603 draw calls in town **[M]**.
- **Only linear fog is in the web build.** Unity keeps the fog kinds the scenes use (`GraphicsSettings.asset:47`), and the custom shaders in the build log of 2026-12-23 have two variants: without fog and with linear fog **[C]**. Fog colour, start and end can change while playing, for free. The fog *mode* must never change: it would show no fog at all.
- No shader is preloaded (`m_PreloadedShaders: []`) **[C]**. A new variant that first appears in play can cause a stall.
- Bloom, contrast and exposure can be switched off by the player (`ScreenFx.cs`) **[C]**, so weather may not rely on them.
- All shaders together are 1.4 MB before compression **[C]**. A few more do not matter for the download.

### How much room there is

The benchmark (ADR 027) sees only the processor's main thread. For this plan its existing web build (made 08:46 the same day, so before the picture levels) ran on the PC's small built-in graphics chip (AMD, 2 compute units) as a stand-in for a weak laptop. 1920x1080, Medium, other programs using about 25 % of the processor.

| Case | Main thread | Limited to the screen's 60 | Without that limit |
|---|---|---|---|
| Town, no zombies | 3.2 ms | 60 pictures/s | 86/s, 11.5 ms each **[M]** |
| Town, 40 zombies | 6.9 ms | 59/s | 64/s, **15.3 ms each [M]** |
| Field | not run | not run | 127/s, 7.7 ms each **[M]** |

60 pictures a second allow 16.7 ms. **In town with 40 zombies about 1.4 ms is left on such a chip.** That number steers this plan. It is one run on a busy PC, and the pictures without the limit came unevenly (in town without zombies the slowest 5 % took 137 ms or more), so read it as "little room", not as an exact figure. Low draws 0.56 of the points and leaves more; that has not been measured. A real laptop also has slower memory and a slower processor.

### What the ways of drawing cost

A small test page with made-up shapes (no art from the game), 1536x864, which is Medium at 1080p. Time on the graphics chip, median of 20 **[M]**:

| Drawn once over the whole screen | RTX 3090 | Built-in AMD chip |
|---|---|---|
| Ordinary lit surface (to compare with) | 0.02 ms | 0.58 ms |
| The same with snow and wetness in its shader | 0.03 | 0.82 (**+0.24**) |
| Full-screen snow pass, including the depth copy it needs | 0.03 | **0.81** |
| A sky with four layers of cloud noise, like today's | 0.03 | 1.36 |
| Rain, 4000 drops, one draw call, roofs checked | < 0.01 | **0.04** |
| Rain, 8000 drops | < 0.01 | 0.08 |
| Snowflakes, 4000 | < 0.01 | 0.02 |

The drops covered 0.4 to 2.8 % of the picture. Denser rain costs more. In the game, surfaces lie behind each other, so +0.24 becomes perhaps 0.3 to 0.5 ms **[G]**.

### The art

Map `aldervale`, read from the newest local copy, nothing changed. All **[C]**:

- 2,373 visible renderers with 160 materials, but **few shader families**: leaves (897 renderers), the pack's general shader (889), Unity's simple lit shader (383), signs, lamp glass, and one terrain. Four families are almost everything.
- The fixed colours are real: the sky's shader has all its colours written in and no fog; the leaves have a fixed ambient colour, only their sunlit part follows the sun; the sea is entirely fixed, with a painted sun reflection. They are small text shaders, so a tool can make changed **local copies**.
- The scene's light is one sun with shadows (strength 0.84), three ambient colours and 42 lamps. **No baked light**, so changing the sun and the ambient colours changes everything else.
- The game never changes `RenderSettings` while playing. `ValeWeb.cs` already swaps materials for copies while building (order 100): the way to do it exists.
- The bought packs contain rain and snow as particle systems (3000 drops plus 2000 splashes). Unity moves those on the processor, the busiest part in the browser.
- **There are no sounds** of rain, wind or thunder in the project or the packs, and `GameAudio` cannot play a loop (`GameAudio.cs:16`: 28 voices, one-shots).

## Which weather

| Weather | What the player sees | How | Cost on a weak chip | From the artist | Work |
|---|---|---|---|---|---|
| **Clear** | exactly today's evening | nothing | 0 | nothing | - |
| **Overcast** | grey-violet sky without stars, soft shadows, flatter light | sun, ambient, fog colour, sky | about 0; can be less than today, because hidden stars and clouds are not calculated **[G]** | one look at the colours | small |
| **Mist** | pale air, the far town fades | the same, nearer fog | 0 | same | small |
| **Rain** | streaks, slanted by wind, splashes, sound | one mesh | 0.04 to 0.1 ms **[M]** | nothing | medium |
| **Thunderstorm** | rain, a flash, a late rumble | the same plus light | same | nothing | small after rain |
| **Snowfall** | slow flakes, pale light | the mesh of the rain | 0.02 to 0.1 ms **[M]** | nothing | small after rain |
| **Wet ground** | darker, shinier streets | surface shaders | 0.3 to 0.5 ms **[G]** | one look | large |
| **Lying snow** | white ground, roofs, branches | the same shaders | in the same 0.3 to 0.5 ms **[G]** | snow colour, one look per place | large, together with wet ground |
| Wind | slant of rain, sound | in the above | 0 | - | small |
| Swaying trees | - | must be changed in the shadows too | small **[G]** | - | not planned |
| Thick fog | you see 40 m | only with the server's help, see "Fair play" | 0, possibly a gain | - | later decision |
| Time of day | light later or earlier in the evening | same light values | about 0 | a sky per mood | slot reserved, not planned; no real night |

**Most for least: overcast, mist, rain, snowfall.** Wet ground and lying snow need by far the most work.

## Options

| | A. Surface shaders **(recommended)** | B. One full-screen pass | C. Light and bought particles |
|---|---|---|---|
| Overcast, mist | light, fog, sky | same | same |
| Rain, snowfall | own mesh moved by the graphics chip | same | particle systems |
| Lying snow, wet ground | four families of surface shaders read global values, on local material copies | drawn over the finished picture from depth | none |
| Graphics chip, weak | +0.24 ms **[M]**, 0.3 to 0.5 in the game **[G]**, only while wet or white | +0.81 ms **[M]**, only while wet or white | 0 |
| Main thread | +1 to 2 draw calls | +2 to 4 passes, depth switched on | moves 5000 particles every picture **[G: 0.5 to 2 ms]** |
| Looks right | yes: real light and shadow, zombies and players stay without snow | light must be imitated; bodies must be kept free of snow; fog must be added again; glass is wrong | no snow on the ground |
| Bought art | the tool copies materials and swaps shaders locally | nothing touched | prefabs through the registry |
| Work | large (stages 3 and 4), little for 1 and 2 | medium | small |

**A.** B would use more than half of the 1.4 ms, exactly in the scene with zombies in it. C puts work on the busiest part and never gives lying snow. A costs most work, but only in the last two stages, and those can be stopped without losing the first two. If the trial before stage 3 fails (below), B is the way back, on all levels: on Low it has 0.56 of the points, so about 0.45 ms **[G]**. Leaving snow out on Low is no way out, because dark bodies stand out on white ground, and the level would then decide how well one sees them. Decals were rejected: they need the same depth and normals and add a draw per place.

## Design

### W1. The state and the clock

`WeatherState` holds: revision, seed, start tick, length, up to four weather kinds with their shares at the start, the kind it goes to, strength from and to, wetness and snow cover at the start, wind direction, and whether an admin holds it. About 25 bytes.

- Every client calculates "how far is this change" from the server's tick (`FishNetSession.cs:99`). Nothing is sent in between. Somebody who joins in the middle, or comes back to a sleeping browser tab, calculates the same value at once.
- **Shares, not "from A to B"**: when an admin changes the weather in the middle of a change, the server takes the present mix as the new start. Nothing jumps. With more than four kinds the smallest joins the largest.
- **Wetness and snow cover are part of the state.** Snow grows over minutes and outlasts the snowfall. If every client let it grow by itself, somebody who joined late would see bare ground. The state holds the value at the start; the definition holds the speed; the rest is a formula.
- Lightning comes from seed and tick, so everybody sees the same flash. Single drops are not the same for everybody, and nothing depends on them.
- Times go to the shader shortened to a repeating period, or drops would start to jerk after some hours.

### W2. The message

Its own small package, `Net/FishNet.Weather/`, made like `FishNet.Windows`: it starts itself, remembers per client which revision was sent, and so gives newcomers the state without extra code. Reliable, only on a change. With changes every 20 minutes that is nothing next to the player states. The message version and the definitions' hash go into `SharedContent` as `weather`: **an old page is refused and asked to reload**, as today.

Bots and servers without a screen draw nothing, and bots ignore the message. The server checks the schedule once a second.

### W3. The schedule

`Content/Weather/Maps/<map>.asset`: the kinds allowed on this map, a weight for each, shortest and longest time, length of a change, and pairs that may not follow each other. The server draws the next one from its seed. Every server has its own seed, so two servers differ. A restart starts with the map's first kind; nothing is saved.

Launch option `-weather off | auto | <kind>` and `GAMESERVER_WEATHER`, **default `off` = always clear**. Each stage can then go online unused and be switched on later, and `off` is the way back without a new build.

### W4. Light, fog and sky

- **Clear is what the scene has.** The game reads the scene's own sun, ambient colours and fog when it starts and returns exactly to them. No copy of these numbers is kept anywhere.
- **Zero means today.** Every value our shaders read is a *difference* from today's picture. A value nobody has set is zero in a shader, so a forgotten value gives today's look and never a black world.
- **The sun is dimmed, never switched off**, and keeps its shadows. Switching it off would select another shader variant: a stall, or one that is not in the build.
- **No weather makes the ambient light darker than clear.** The town is already dark. Overcast gives 20 to 35 % more ambient light **[G]** and takes it from the sun; more would light up the inside of the mall.
- The tool makes local copies of the three evening shaders (sky, leaves, sea) and adds one line to each. It looks for an exact place in the text that must exist once. If the artist sends another version, the tool stops and says which file. The copies are git-ignored, made by an `ILocalLook`, and put into the scene by a build step after `ValeWeb` (order 110).
- The sky takes the fog's colour near the horizon. Otherwise far bodies would show as pale shapes against a clear sky.

### W5. Rain and falling snow

One mesh with 4000 thin quads, made by code at the start (no download, about 0.3 MB of memory). The vertex shader places them in a box around the camera, moves them by time and wind, looks up the roof picture and folds away every drop under a roof. Walls hide the rest through the ordinary depth test. One draw call, no keywords except fog. It is drawn once, empty, while the game loads, so the first rain causes no stall.

**All picture levels get the same number of drops.** At 0.04 ms there is nothing to save, and fewer drops would mean a clearer view.

### W6. The picture of the roofs

A picture from above, 2048 x 2048, one byte per point: 0 = open sky, otherwise the height of the highest solid thing. For Alder Vale one point is about 0.8 m. 4.2 MB of graphics memory; **about 0.25 MB of download** (254 kB with 4000 made-up houses over 23 % of the area **[M]**, the real one is not made).

- **Open or covered:** something is under the sky when it is not more than 0.75 m below the height in the picture. So it is dry under a bridge and wet on top of it, and the same for overhangs.
- **Made by rays from above against the colliders**, not from the visible models. That works without a graphics card, leaves are no roof, and it is what players stand on and what the map's fingerprint already covers (`ZombieZoneMap.cs:111`). Roofs without a collider are a risk: the tool shows the picture over the map, and lists large visible flat things without one.
- **Edges:** 0.8 m is coarse. For falling drops the highest of four neighbours counts, so rain ends a little *outside* the wall and never falls inside. Lying snow uses the exact point.
- **Who makes it:** a button in `Tools > Weather`, on the map as it is. The map is **not** generated again: the owner's copy has changes by hand. The picture is local, like the map, and carries the map's fingerprint.
- **A changed map or no picture:** the release build stops if the map's schedule contains rain or snow and the picture is missing or old. In the editor and in development builds there is a warning, and nothing falls or lies.

### W7. Wet ground and lying snow

Our own versions of four shader families, with the same property names as the originals, on local copies of the materials. A normal pointing up, open sky in the roof picture, and the global cover decide where snow lies. One `if` on a global value, no keyword: no new variants, and no roof lookup in dry weather. Players, zombies and items keep their shaders, so they never turn white.

**The trial that must come first (one day at most, throwaway):** make only the pack's general shader, take the benchmark pictures of town, mall and field with the original and with ours at zero cover, and compare. Mall with 80 zombies belongs to it. Go on when no picture differs visibly and town with 40 zombies on the weak chip gets at most 0.5 ms slower with full cover, 0.1 ms without. Otherwise B, or stop after falling snow.

### W8. Admin panel

Planned on top of `wave3/fair-play` (read at `6d7d77f`), which is not touched here:

- **One command for all world settings, not one for weather:** `AdminAction.World = 13` (12 is the last there) with a new field group `World = 64` (32 is the last): *setting* (0 = weather, 1 = time of day, reserved), *value* (two bytes), *strength* 0 to 100, *seconds* for the change, and *hold* or *back to automatic*. `AdminCodec.Version` goes up by one.
- The panel does not know weather. A setting registers itself with a name, its choices, its present value and what to do (`IWorldSetting`). Time of day later needs no new message and no new page.
- The panel is full (1560 x 880), so it gets two tabs: **Players** and **World**. World shows for each setting: now, next, held by the admin or automatic, the choices as buttons, strength, length (10 s, 1 min, 3 min), and "Back to automatic".
- **On the server**, through what exists: the role is checked when the message arrives and again when it is carried out, five requests a second per admin (`AdminServer.cs:21`), one log line with who, what and for how long. New: one world change per second for the whole server, and no change shorter than 2 s. An unknown setting or a kind the map does not allow is answered with "wrong".
- A held weather stays until an admin lets go or the server restarts.

### W9. Data and tool

`WeatherDefinition` in `Content/Weather/Resources`: light, fog, sky, drops, wind, cover, sounds by id, limits. No values in code. `Tools > Weather`: the list of kinds, their fields, a slider that shows any mix in the Scene view and puts everything back when the window closes, the map's schedule with "a sample of three hours", the roof picture, and a list of problems in words.

### W10. Sound

Needed: rain outside (loop), rain on a roof (loop), wind (loop), three or four thunder claps. About 0.7 MB **[G]**. `GameAudio` gets two reserved looping voices; one ray upwards four times a second decides between outside and roof. Until there are sounds the weather is silent. **Downloading sounds needs the owner's yes for each source.** Rain stays quiet enough that steps are heard, and it has no volume of its own: a player who could turn it off would hear more than the others.

## Fair play

What the server sends today **[C]**: players up to 80 m, plus 10 % before they are hidden again (`NetInterest.cs:10,16`), and zombies within 40 to 80 m. `wave3/special-zombies` adds up to 160 m through a scope (`ScopeSight.cs:13`). Zombies see 25 m (`ZombieSettings.cs:94`).

- Fog is calculated in every surface shader, not in a screen effect. It is therefore the same on Low, with effects off and at any sharpness.
- A changed client can always remove fog, today's too. **So nobody may rely on fog as cover while the server still sends who stands in it.** Rule for pure look, checked by a test over all definitions: at 88 m at most half of a body's colour is fog, and at 160 m at most 90 %. Clear has 19 % and 42 % today. Mist from 15 to 190 m gives 42 % and 83 %.
- Fog here follows the depth straight ahead, not the distance, so things at the edge of the picture are a little clearer. That is so today and is the same for everybody.
- **Real thick fog** comes only together with a shorter range on the server (`NetInterest`, scopes, and the zombies' sight through `rangeScale` in `ZombieBrain.cs:573`). Then nobody can see through it, because the data is not there.
- Rain that covers noise would be decided on the server alone, where shots and running are heard (`ZombieServer.cs:252,274`). Cold (ADR 023) is not proposed: it would punish everybody for something nobody chose.
- Flashes: at most one every 8 seconds, no flicker, and a setting for softer flashes.

## Budget

| | Limit for all weather together | How it is measured |
|---|---|---|
| Main thread | 0.1 ms, 0.4 ms at 4x slowed processor; +2 draw calls | `tools/bench`, town 0 and 40, mall 40 and 80, field; before and after in turns, three runs |
| Graphics chip, Low (0.56 of Medium's points) | 0.5 ms | new in the bench: `--gpu weak --unlimited`, at two sizes |
| Graphics chip, Medium | 0.7 ms | same |
| Graphics chip, High | 1.1 ms (1.6 times Medium's points) | same |
| Stage 1 and 2 only, any level | 0.3 ms | same |
| Memory | 20 MB (today 592 to 621 MB **[M]**): roof picture 4.2, sounds up to 12 **[G]** | the bench's memory column |
| Download | 1.5 MB: roof picture 0.25, sounds 0.7, shaders 0.2, spare | size of the build |
| Longest picture when weather starts | no picture over 50 ms more than without | the bench's 99 % column with a change in the middle |

Memory and download are the same on all levels. The page has 89.4 million bytes; with 4 reserved for zombie looks, 1.5 leaves about 5 under the limit of 100.

**The bench got three small additions:** the weak chip (`--gpu weak`, Chrome's `--force_low_power_gpu`), `weather=<kind>` as a switch, in benchmark mode only, and `--unlimited`: as many pictures as the PC can draw, so that the time from one picture to the next is the graphics chip's time where the chip is the slower part. The plan wanted the browser's own [timer for the graphics chip](https://registry.khronos.org/webgl/extensions/EXT_disjoint_timer_query_webgl2/). It does not measure the chip here: 7.18 ms at 480x270 and 7.17 ms at 1536x864 **[M]**.

## Stages

Each can go online alone and starts switched off (W3). The running threads own files until they are joined; "lead" is everything not given to a thread in [wave-3.md](../wave-3.md).

| | 1. Sky and light | 2. Rain and thunder | 3. Falling snow, wet ground | 4. Lying snow |
|---|---|---|---|---|
| **Gives** | clear, overcast, mist, schedule, admin page, tool | rain, storm, roof picture, sound if approved | snowfall; streets that shine | white ground and roofs |
| **Size** | medium | medium | snowfall small, wet ground large | medium, after 3 |
| **New files** | `Weather/`, `Weather/Server/`, `Weather/Editor/`, `Net/FishNet.Weather/`, `Content/Weather/` | drops shader, roof picture tool | four shaders, material step | snow in the same shaders |
| **Files of others** | `Admin/`, `Net/FishNet.Admin/` (**fair-play**); `infra/docker-compose.yml`, `.env.example` (**rehearsal**); `tools/bench`, `DevTools/Bench*`, map generator's list of steps (lead) | `Core/GameAudio*` (lead); setting for flashes: `UI/` settings (lead) | build step only | none |
| **Wait for** | fair-play joined (owner, 2026-12-23). The two `infra/` files followed when rehearsal was joined | stage 1 | the trial in W7 | stage 3, the owner's eyes |
| **Does not wait for** | special-zombies: nothing in `Zombies/` or `NetInterest` changes | | | |

Stage 1 begins with two checks of half an hour: that the three ambient colours take effect at once in a web build when changed in play (if not, the ambient values are written directly), and that the pictures of "clear" before and after are equal. Snowfall in stage 3 can go out before wet ground.

A later decision, not a stage: weather that changes play. It touches `Zombies/` and `NetInterest` (**special-zombies**).

## Tests

- **EditMode:** the same mix for two clients at the same tick, whatever they saw before; joining at 0, 1, 50 and 100 % of a change; five admin changes in a row without a jump; snow cover for a late joiner; schedule: same seed same list, weights over 10,000 draws, forbidden pairs; message: every field at its limits, cut off, random bytes; unknown kind = clear.
- **Rules over all definitions:** fog at 88 and 160 m, ambient not below clear, sun never at zero, flashes, every kind in a schedule exists.
- **Admin:** a player who is not admin, a role taken away between arriving and carrying out, too many requests, a kind the map does not allow, hold and let go, the log line.
- **Roof picture:** small test scene with house, bridge, overhang, slope; drops at the wall; a moved house makes the fingerprint old.
- **Art tool:** the place in the text is missing, or there twice: it stops and changes nothing; running it twice gives the same.
- **Whole game:** server with 20 bots in WSL, tick times as before; two browsers side by side in the middle of a change; bench pictures of all three places in every weather.

## Stage 1: what was built and measured

Clear, overcast and mist; the server's schedule; the World page; `Tools > Weather`; `-weather`, `GAMESERVER_WEATHER`, and for tests `-weatherSeed N` and `-weatherFast N` (the schedule's time runs N times faster). All of this is **[M]**, 2026-12-23, on `wave3/weather`.

**Different from the plan**

- The state has no fields for wetness, snow, wind and lightning yet. They come with the stage that needs them and raise the message's version; page and server go online together anyway.
- The three shader copies are put on *copies* of the materials in the scene while it is built (`WeatherSceneProcessor`, order 110). Nothing in the saved map changes, and the lead's list of map steps did not need a line.
- `AdminCodec.Version` stays 2: fair-play's version 2 was never online.
- The World page offers changes over 5 s, 30 s, 2 and 5 minutes, and does not show what comes next.

**The checks before the start**

| Check | Result |
|---|---|
| Ambient colours changed in play take effect in the web build | Yes. Floor near the camera in the mall, no fog and hardly any sun there: overcast adds 7.9 / 8.4 / 8.7 of 255 in the browser, 7.3 / 8.0 / 7.6 in the editor |
| Clear is today's picture, editor | 0 pixels differ in 5 views of the island, also after weather and back. The test (`WeatherPictureTests`) first proves that its pictures show the sky, the leaves, the sea and the glitter, and takes "today" before anything of the weather exists |
| Clear is today's picture, browser | The same commit built with and without the shader copies, each photographed twice at 1920x1080. Town and field: no pixel differs by more than 5 of 255, which is as much as one build differs from itself (film grain). Mall: 7 of 2 million pixels differ more, by up to 35, every time. All seven lie on edges where two parts of the building meet, none in the sky, leaves or sea. Probably the order of drawing; not proven |

**With a real server**

- Two browsers during a change of 30 s: after 14 s the ground in one picture had gone 48 % of its way, in the other 47 %. A third came in 6.5 s after the start, began in the middle and ended with the others.
- Admin: overcast at 60 % is carried out, held and logged. A second change within a second is refused. A player who is not an admin gets no answer. On a server with weather off the answer is "off". Tried by hand in the browser too: the World page shows the choice, counts the seconds down, and "Let the server decide" goes back to clear.
- The picture of a bug report (ADR 041) with weather on is right.
- 20 bots, 100 zombies, 60 s, two turns each: a tick's middle value is 1.85 and 1.87 ms with weather off, 1.88 and 1.86 ms with a schedule that changes nine times in 80 s; its 99 % value 2.6 and 2.9 against 3.0 and 2.9. The highest single tick was 11.3 ms, in a stretch with weather on but not changing; apart from the first seconds after the bots joined, the other three runs stayed under 5.4.

**Cost**

1920x1080, Medium, one PC to itself, three turns in mixed order; the middle one, ms per picture. "Without" is the same commit without the shader copies.

| | Without | Clear | Overcast |
|---|---|---|---|
| Processor, town, 0 zombies | 3.01 | 2.99 | 3.03 |
| Processor, town, 40 | 5.84 | 5.79 | 5.77 |
| Processor, field, 40 | 5.42 | 5.53 | 5.49 |
| Processor slowed 4 times, town, 0 | 15.8 | 15.7 | 15.7 |
| Processor slowed 4 times, town, 40 | 32.8 | 32.4 | 32.4 |
| Processor slowed 4 times, field, 40 | 29.8 | 29.9 | 29.9 |
| Weak graphics chip, town | 11.18 | 11.02 | 11.22 |
| Weak graphics chip, mall | 18.8 | 18.6 | 18.1 |
| Weak graphics chip, field | 7.55 | 7.50 | 7.60 |

- No cost can be seen. How sure that is: turns of the same build differ by 0.1 to 0.4 ms at full speed, by up to 2 ms with the slowed processor, and on the weak chip by 0.1 to 0.3 ms (mall: up to 1.1). So the graphics budget of 0.3 ms is shown for town and field, not for the mall.
- The weak chip is the one inside a Ryzen 9 7950X. At a quarter of the points the time falls to about half (town 5.3, mall 8.4, field 3.0), so it is the chip that is measured.
- Draw calls are the same (405, 298 and 193 without zombies), memory too (593 MB in the town). The download grows by 5.8 kB, the code by nothing.
- While the weather changes (one page on a real server, no zombies, 1600x905, two changes of 2 minutes ordered on the World page): 2.93 and 2.88 ms per picture against 2.92 before and 2.84 after, so about 0.04 ms. The longest picture in the stretch where a change began was 4.9 and 5.6 ms. Not measured with a slowed processor.

## Trying to break this plan

| Case | What went wrong | What changed in the plan |
|---|---|---|
| **Weak laptop** | About 1.4 ms is left in town with 40 zombies. The full-screen pass, first the easier choice, uses 0.8 of it. Raindrops cost almost nothing | Surface shaders instead of the pass; a budget per level; the bench must see the graphics chip; wet ground and snow last and behind a trial |
| **Mall with 80 zombies** | Not measured on the weak chip; with 40, the mall already costs the processor as much as the town. Drops around the camera would fall through the roof, and near windows 0.8 m inside | Drops under a roof are folded away before drawing, so inside they cost less than the 0.04 ms outside; the highest of four neighbours counts at edges. The snow part of the surface shaders is paid inside too while it is wet or white, because each point must ask whether it is under a roof. **So mall with 80 becomes a case of the bench, for stage 2 and for the trial** |
| **Joining in the middle of a change** | "From kind A to B" was wrong when an admin had interrupted a change, and snow cover depended on when you joined | Shares, wetness and cover are in the state; everything is a formula of the tick |
| **Old client** | It would not know the message or a new kind | Refused by the join check, asked to reload. Server and page go online together. Inside one version an unknown kind is drawn as clear |
| **Map without a roof picture** | Rain inside every house | Nothing falls or lies without it; the release build stops if the schedule wants rain. The grey box gets clear, overcast and mist |
| **Changed map** | New house, old picture: rain in the living room | Fingerprint of the colliders in the picture; release build stops, tool says "make it again" |
| **New art from the artist** | The added line no longer fits, sky or sea stay as they are | Exact search, stops loudly, old copies stay |
| **Forgotten or not yet sent value** | Zero from the shader = black leaves | All values are differences from today |
| **Effects off, Low, other sharpness** | Would remove a fog or a dimming made as a screen effect. The first draft also left lying snow out on Low, but bodies stand out on white ground | Nothing of the weather is a screen effect, and no level leaves anything out |
| **First rain** | New shader, new variant: a stall in the middle of a fight | Same variants all the time, sun never off, one empty draw while loading |
| **Player changes the picture level in the rain** | The render settings are replaced (`PictureSettings.cs`) | Weather holds nothing in them; tested in stage 2 |
| **Admin presses buttons quickly** | A message to everybody per press | One change a second for the server, at least 2 s long |
| **Two worlds of light** | Lamps, windows and the painted sun on the sea stay as they are under a grey sky | The sea's sun fades with the sky (one of the three copies). Lamps in the rain look right as they are |
| **Development build** | `ValeWeb` skips those; a step that relied on it would behave differently | Our step works on the scene with or without it |

**Still weak after this:** how close our copy of the pack's shader comes to the original is unknown until the trial. The room on a real weak laptop is unknown; the built-in chip is a stand-in. Whether overcast *looks* good in this evening palette can only be judged by eye.

## Questions for the owner (answered 2026-12-23: the default for all five)

| # | Question | Default = the answer |
|---|---|---|
| Q1 | How often should the weather change? | Mostly today's evening: clear about 60 % of the time, 15 to 40 minutes each, changes over 2 minutes |
| Q2 | Only look, or should it also change the play? | Only look at first. Rain that covers noise and real thick fog are decided after you have seen it |
| Q3 | Lying snow: ordinary weather, or something special? | Only when an admin chooses it, for example a winter event. The evening's colours are made without snow |
| Q4 | May I look for free sounds of rain, wind and thunder and show you the sources? | A list with licences first, no download without your yes. Silent until then |
| Q5 | Time of day in the same page? | Place reserved, not built. If later: lighter or darker evening, never real night |

## Consequences

- One more thing every map has: a schedule and, for rain, a roof picture. Without them it works and is always clear.
- The PC that builds the page must run the local looks and have a roof picture that fits; the release build checks both.
- With stage 3 we own copies of four shader families. A new version of the pack or of Unity's renderer means checking them again. That is the lasting price of A.
- The benchmark can then see the graphics chip, which helps every later decision about looks.

## Sources

Read 2026-12-23: [timer queries for the graphics chip in WebGL 2](https://registry.khronos.org/webgl/extensions/EXT_disjoint_timer_query_webgl2/); [Unity 6000.3, full-screen pass](https://docs.unity.com/en-us/engine/6000.3/manual/post-processing-and-full-screen-effects/urp/custom-post-processing/renderer-feature-full-screen-pass); [Tatarchuk, rain with a height picture from above](https://advances.realtimerendering.com/s2006/Tatarchuk-Rain.pdf); [wet surfaces](https://www.fxguide.com/?p=43362) and [rain](https://www.fxguide.com/?p=42356) (fxguide). Technique only; no code was taken.
