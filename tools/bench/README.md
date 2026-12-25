# The common browser benchmark (ADR 027)

Measures how long the browser works on each picture, at fixed places on Alder Vale, with a fixed crowd of zombies.
No server, no account and no network are used, so two builds can be compared.

**1. Build** (repo root, Git Bash; about 15 minutes; needs the local art):

    UNITY="/c/Program Files/Unity/Hub/Editor/6000.3.13f1/Editor/Unity.exe"
    tools/unity-slot.sh "$UNITY" -batchmode -nographics -quit -projectPath client -buildTarget WebGL -logFile build.log \
      -executeMethod Game.DevTools.Editor.BuildTools.BuildWebGL -map aldervale -bench

This makes `client/Builds/WebGL-bench`: a release build plus the measuring tools. Never deploy it. Rename the folder to keep it
beside the next one. (`-devBuild` has the tools too, but its engine code is slower than what players get.)

**2. Measure** (nothing else may run on the PC, so always with `--alone`):

    tools/unity-slot.sh --alone node tools/bench/run.mjs --build before=client/Builds/WebGL-before --build after=client/Builds/WebGL-bench --repeat 3

| Switch | Meaning |
|---|---|
| `--build name=folder` | once for each build to compare |
| `--cases town:0,town:40` | `place:zombies:players`; places are `town`, `mall`, `field`. Default `all` = `town:0,town:40,town:80,mall:40,field:40` |
| `--seconds 20 --settle 5` | how long each case is measured, and how long it runs before that |
| `--cpu 1,4` | also with a processor slowed 4 times, as a stand-in for a weak laptop (its graphics card is not imitated) |
| `--repeat 3` | loads the page so many times; the table shows the median and how far the runs lie apart |
| `--switches "shadow=40&lod=1.5"` | shadow distance and detail bias for this run, without a new build; also `post=off`, and `picture=low\|medium\|high` for a picture level (ADR 035; without it Medium, whatever this browser has stored), `weather=overcast` or another kind (ADR 044; without it clear), and `time=0` to `23.9` (ADR 048; without it the map's own evening) |
| `--pictures folder` | one picture of each case |
| `--gpu weak` | the graphics chip inside the processor instead of the card, as a stand-in for a weak laptop's; the line `[Bench] ready` names the one that drew |
| `--unlimited` | as many pictures as this PC can draw instead of 60 a second, and one more column at the end, `picture ms`: the time from one picture to the next. It is the graphics chip's time only where the chip is the slower part: measure two `--size`s, and trust it only if it grows clearly with the size. Use it with `--gpu weak` (3.0 ms at 960x540, 7.9 ms at 1920x1080 in the field); a fast card waits for the processor instead. The page waits for the chip inside its own work, so `mean ms`, `95%` and `99%` mean nothing in this mode. (The browser's own graphics timer is of no use here: it gave the same 7.2 ms for 480x270 and 1536x864.) |
| `--out file.json`, `--log file` | all numbers, and the browser's console |
| `--size 1920x1080`, `--port 7920`, `--chrome path` | |

**Reading the table.** `mean ms`, `95%` and `99%` are main-thread work per picture; 60 pictures per second leave 16.7 ms.
`outside` is the same mean measured by the page instead of the game: they must agree. A difference between two builds
smaller than `spread` says nothing. `seen`, `moving`, `frozen`, `bakes` and `animators` come from `Core/CrowdDrawStats.cs`;
they are `-` while the build's zombie code does not fill it.

With `--cpu 4` compare two builds with care once they fall below 60 pictures per second. Some work belongs to the second, not to the
picture (a zombie's new pose, server messages). A slower build does more of it in each picture, so its `mean ms` grows by more than its
own slowness. Trust the rows at full speed for "how much faster", and `pictures/s` for "how it feels".

**On another computer** (a real laptop, same home network):

    node tools/bench/run.mjs --serve --lan --build client/Builds/WebGL-bench

Open the address it prints in Chrome on the laptop, on mains power, leave the page in front for about two and a half minutes, and take a
picture of the table that appears. Windows asks once whether node may use the network: allow it for private networks.

In Development and benchmark builds without `?bench=` the game writes the same numbers to the console every 10 s (`[Frame] ...`).

The page the game stands on has tests that need no build and no browser: `node --test tools/bench/page.test.mjs`.
