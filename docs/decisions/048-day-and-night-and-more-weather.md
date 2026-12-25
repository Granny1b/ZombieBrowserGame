# ADR 048: Day and night, rain, storms and snowfall, with profiles, all from the admin panel

| | |
|---|---|
| **Status** | Accepted (ordered by the owner, 2026-12-25: "build day and night cycler and weathers with profiles etc. make it adjustable from the admin panel as well") |
| **State** | Built on `feat/day-night-weather`. Off by default: a server says nothing about the time until `GAMESERVER_TIME` is set |
| **Date** | 2026-12-25 |
| **Builds on** | [ADR 044](044-weather.md) (the weather's state, look and World page; this carries out its stage 2 and the time of day it left a place for), [ADR 017](017-admin.md), [ADR 027](027-web-speed.md) |

## Decision in short

1. **The server has a clock.** One message of 19 bytes, sent when somebody joins or the clock is changed, never while it runs. Every client works out the time from the server's tick.
2. **A day is data**: ten moments from midnight to night. One of them, half past six in the evening, *is* the map as the artist made it.
3. **Three new kinds of weather**: rain, thunderstorm, snowfall. With lightning and sounds, and nothing falls through a roof.
4. **Weather profiles**: Alder Vale has four plans (Changing, Calm, Stormy, Winter), and a server or an admin chooses one.
5. **The World page has six rows**: weather, weather profile, time of day, daylight, night, light at night. The page did not have to learn what they are.
6. **Night is dark blue, not black.** The light may never fall under two fifths of the evening's, and no time and no weather hides a player whom the server still sends.

## D1. The clock

`DayState` says: at this tick it was this time, light takes so many real minutes and night so many. `DayState.At(tick)` is the only place that works out a time, on the server and in the page. From 06:00 to 20:00 the clock runs at one speed and from 20:00 to 06:00 at another, so that nights can be short. Moving to another time goes the shorter way round in some seconds, and then the clock goes on or stands still.

A server that decides by itself takes the time from the real clock, so a restart carries on where the day was. Default: 60 minutes of light, 20 of night.

## D2. How a time of day looks

`DayProfile` holds the moments; between two of them everything is mixed. `DayLook` (pure) makes one `SceneLight` of it, and the weather works on top of that as it did on the evening.

- **The sun** goes through exactly the place it has in the map's own picture. Its light is never flatter than there, or shadows would be endless.
- **The moon** takes over the same light at −6°, when there is next to none: the scene never has a second shadow and never none, so no other shader variant is needed.
- **The sky** is the artist's while it is evening; at other hours our own colours are mixed over it, with the artist's clouds and stars. These are numbers in the local copies of the shaders (ADR 044 W4). 0 = the artist's sky. The leaves, the terrain's grass, the sea, painted signs, smoke and dust follow in the same way.
- **Lamps** shine a little more at night and less at noon.

At its own hour the day gives the map's own picture. That is a test: at most 1 % of the pixels may differ, by the edges of shadows.

## D3. What a server may be told

| Setting | Default | |
|---|---|---|
| `GAMESERVER_TIME` / `-time` | `off` | `off` = the evening for ever, and admins cannot change it; `auto`; or a time that stands still, `21:30` |
| `GAMESERVER_DAY_MINUTES` / `-dayMinutes` | 60 | real minutes from 06:00 to 20:00 |
| `GAMESERVER_NIGHT_MINUTES` / `-nightMinutes` | 20 | real minutes from 20:00 to 06:00 |
| `GAMESERVER_NIGHT_LIGHT` / `-nightLight` | 100 | percent of the light, 50 to 200 |
| `GAMESERVER_WEATHER_PROFILE` / `-weatherProfile` | the map's first | `usual`, `calm`, `stormy`, `winter` |

What an admin changes lasts until the next restart, like the weather.

## D4. Rain, storms, snow

- **Drops** are one mesh of 6000 for rain and the same for snow, in a box around the camera, moved by the graphics chip. Everybody has the same number on every picture level: fewer would be an advantage.
- **Roofs**: while the map is built, rays from above find the highest solid thing over each square of 0.8 m. A drop under it is not drawn. A build stops when it finds no roof at all; a map without the picture has no rain.
- **Lightning** follows from the tick, so everybody sees the same one. At most one in each span of ten seconds and never two within four, a single swell that fades in half a second, never a flicker. Weaker for those who switched screen effects off.
- **The colours of clouds** follow the time of day, so rain at noon is grey and at midnight dark blue.

## D5. Admin panel

`IWorldSetting` got three things: what is chosen now, extra choices of its own (a strength for weather, "goes on" or "stands still" for a time), and whether it takes time. Each row begins at what there is now, `<` and `>` go one step, `Change` sends it, `Automatic` gives it back to the server: a weather or a time that the settings hold still is let go too, and the plan or the clock runs until the next restart. The crate with items and the removal of zombies moved to a page of their own, **Things**.

The rules of ADR 044 hold: the server checks every number, one change a second, everything is written down as an admin's action.

## D6. Sound

Rain outside, rain on a roof, wind and two claps of thunder are worked out from noise when the first weather comes: nothing to download, no licence, no seam in the loops. Thunder comes later the farther away it is. They follow the volume of effects. How they sound is for a person to judge.

## Not part of this

- Wet ground and lying snow: they need the trial in ADR 044 W7.
- Anything that changes the game: more zombies at night, zombies that hear less in the rain, torches. Night and weather are only looks and sounds now.
- The time or the weather kept over a restart when an admin chose it.

## Measured

Benchmark of ADR 027 (2026-12-25), 40 zombies, median of two or three runs. "Before" is the build of 24 December. The work per picture on the main thread, ms, of 16.7:

| | Town | Field |
|---|---|---|
| before | 5.02 | 5.07 |
| now, no weather and no clock | 5.05 | 4.96 |
| overcast | 5.11 | 5.07 |
| rain | 5.30 | 5.27 |
| thunderstorm | 5.47 | 5.44 |
| snowfall | 5.41 | 5.29 |
| midnight | 5.27 | 4.98 |
| noon | 5.04 | 4.86 |

On the chip inside the processor, as a stand-in for a weak laptop, the time from one picture to the next in ms (town / field): before 13.6 / 9.8, now 13.9 / 9.8, thunderstorm 14.0 / 10.0, snowfall 14.0 / 9.8, midnight 14.0 / 10.1, noon 13.9 / 10.1. The clock stood still in all of these; while it runs, the light is set four times a second.

The page is as large as before (81 MB). The rays for the roofs take 0.9 s of a build; 5.6 % of Alder Vale is under something.

A Linux server with 340 zombies and 8 bots: a tick is 1.2 to 1.4 ms (p50) and 1.5 to 4.2 ms (p99) with weather and clock on. A real browser on it: an admin changed the time and the weather from the panel, and the world followed.

## Known limits

- Nobody has played it. How dark a night may be, how long, and how loud rain is are for people to say; all of it can be changed from the panel or in `Tools > Weather`.
- A real clock that is set back moves the world's clock back when the server restarts.
- The sea's foam keeps some of its own colour at night.
- Balconies and bridges: only the highest thing over a square counts, so it does not rain on a road under a bridge, and also not on the ground under a tree with a solid crown.
