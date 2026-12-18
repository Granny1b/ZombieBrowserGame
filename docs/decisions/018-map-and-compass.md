# ADR 018: A map on M and markers on the compass

| | |
|---|---|
| **Status** | Proposed |
| **Date** | 2026-12-17 |
| **Deciders** | Project owner (what it must do, the look). Design by Claude Code. |
| **Roadmap item** | Master plan, package P4 |
| **Supersedes / superseded by** | none. Builds on ADR 014 (connection points) and ADR 013 (missions). |

**State: built** on 2026-12-17 (`Game.MapUI`), not yet played by the owner. What was measured is under "Results".

## Asked for

"I want a map of the game when you press M", and a party "sees on the compass where other party members are".

## What was there

- The owner has a finished map screen for Alder Vale Island (local, paid art): a square map on the left, a panel about the chosen place on the right, dark steel frame, 31 places with risk colours. It shows the look we want.
- The screen itself cannot be used as it is. It is a prefab of 659 objects with its own canvas, its own click system and its own copy of the missions, and committed code may not refer to it.
- Its picture fits the game: a view from straight above, north up, world zero in the middle, 1650 m wide. I checked by eye that the runway, the harbour and the south terminal lie where the formula puts them.
- The map has 31 population zones. Each belongs to one of the 31 places in the art: same centre within 4 m (one: 32 m) and the same risk, 1 to 5. Only the names differ: a zone is called "Crash" or "Alder air service", the place "Jackknife bend" or "Fort Kestrel". *Note 2026-12-18:* since [ADR 020](020-safe-zone-stash-quest-giver.md) the map has 30 population zones and the Coach camp safe zone, which replaced the Coach camp's population zone: still 31 zones for the 31 places.

## Decision

### The screen

1. **We build the look again in code**, as the inventory does: on the HUD (in a canvas of its own inside it, so that moving the map does not make the rest of the HUD be drawn anew), built the first time M is pressed, with its own handling of the mouse. Frame, screws, stripes, arrow and icons come by ID from the local registry. The fonts are in the game already.
2. **M opens it, M or Escape closes it.** It opens only from play: not while typing, not from another screen. The player can still walk, as in the inventory. The background is dark but not black, so somebody coming is seen, and damage arrows are drawn on top.
3. **The map alone can do everything.** The panel on the right only tells more. In a window narrower than about 3:2 the panel goes away and the map takes the height, instead of both getting too small to read.

| On the map | Panel |
|---|---|
| Picture, grid A-H and 1-8 as in the art, north arrow, scale | Name of the place, square, distance |
| You: arrow and view cone in the camera's direction | Risk in colour **and** number, or "Safe zone" |
| Every zone: icon, risk colour, name | Missions there: title, next step, distance |
| Safe zones: also a ring in their real size | What the signs mean |
| Every mission at its next step, and every marker of other packages | |
| Buttons: closer, farther, to me, names on/off, close | |

4. **Moving about.** The wheel zooms at the pointer, 1 to 5 times; dragging moves; the map never leaves its frame. The first time, the whole island shows; after that it opens at the last zoom with the player in the middle. It follows the player until dragging or the wheel moves it somewhere else; "To me" brings it back.
5. **Names make room for each other.** Where two would overlap, the more important one stays (safe zone, then risk, then size) and the other comes back when zoomed in. Pins are always there. This is worked out only when the zoom changes.
6. **Right click opens a small menu at that place** with the actions on offer, such as "Teleport here" for an admin. This differs from the plan, which runs the first action at once: one slip of the mouse would move an admin across the island, and a second action could never be reached. Without an action on offer nothing opens.

### The compass

7. **Markers hang under the strip**: a sign and the distance, where the art had its own waypoint. What is outside the view waits at the nearer edge with an arrow. Where distances would overlap, only the nearest one is written; the signs all stay. Room for 8 markers, nearest first.
8. The direction is measured from the **camera**, because the needle is the camera's: a marker under the needle is in the middle of the screen also at 5 m. The distance is measured from the feet, like the mission panel's.
9. `FieldKitView` tells where its strip is and how wide a degree is (`CompassStrip`, a small new file in `Game.UI`). The markers are an ordinary HUD part on it, so **no line in `GameHud` is needed**. Without the Field Kit art the same part draws a small plain compass first.

### Data

10. `Content/Map/Resources/MapPictures.asset`, one entry per map: map id, title, picture id, width in metres, centre, and for each zone the name players read and its icon's name. A zone that is not listed shows its own name. Its inspector shows the picture with the zones on it and says what is wrong: an unknown or missing zone, a double id, a picture that is not square, a size of 0.
11. **One formula**, in one class: `u = 0.5 + (x - centre.x) / width`, `v = 0.5 + (z - centre.z) / width`. Pins, arrow, right click and tests all use it.
12. **Missions**: the compass shows the one `MissionChoice.Find` gives, so panel, compass and, later, the followed mission agree. One exception: while the player stands at the station of another mission, the panel shows that one, and the compass changes when F is pressed. The map shows all of them. One that cannot be done again yet has no marker.
13. **Local art**: `LocalMapLook` (an `ILocalLook`, so `LocalHudSetup` is not touched) writes `ui.map.aldervale` (the picture) and `ui.map.look` (all small parts in one picture, so the frame costs few draw calls).

### Without the art or on another map

14. Without a picture: a dark square with the grid. Without an entry for the map: 400 m wide around zero. Pins are then coloured squares with the risk number, the frame is a plain line. Everything works the same, so a clean clone can run all tests but those about the real map and the art, which are skipped there.

## The size of the picture

Measured on the owner's `Island.png` (1536 x 1536), compressed as a browser build does it. The download is an estimate with a similar method (zlib).

| Picture | In memory | Download | Zoomed in 4 times |
|---|---|---|---|
| 1024 (the plan) | 0.5 MB | about 0.4 MB | roads and field lines blur, runway marks are gone |
| **1536** (chosen) | 1.2 MB | about 0.9 MB | runway marks and small sheds can be read |

Half a megabyte on 76 MB is worth it, because zooming in is the point of a big map. Back to 1024 is one value.

## Security

The map shows only what the client already has: its own place, the zones of its own scene, its missions, and markers that other packages put there. Other players appear only if the server sent their place, for a party to its members. A map action is a request like any other, and the server decides.

## How it will be proven

| What | How |
|---|---|
| The place is right | 1. There and back through the formula. 2. With the local map: thousands of places, under the sea or not, against blue or not in the picture. The agreement must be best at a shift of 0 m, and worse when shifted, mirrored, turned or scaled. 3. Start the game at known sites (runway, harbour, bridge, crossing, south terminal) and look. |
| The compass is right | Markers at 0, 90, 180, 359 and 1 degrees, both edges, straight behind, on top of the player. |
| It costs little | No garbage per frame with the map open or closed. Browser: frame time with the map open against closed, aim: at most 1 ms more. Build: at most 2 MB more, and under the 150 MB check. |
| It can be read | Pictures at 1280 x 720, 1366 x 768, 1920 x 1080, 1440 x 1080 (4:3), 2560 x 1080 and a square window, with and without the art. |
| It behaves | Closes at death, at a lost connection and when another screen opens. M does nothing while typing. Nothing fires when it closes. |

## Results

Measured on 2026-12-17 with a browser build of the island against a local server.

| What | Result |
|---|---|
| Land and sea | 99.3 % of the places agree. Less in every other position: 98.9 to 99.1 % when shifted 5 m, 97 % at 20 m, 98.1 and 98.7 % when 1 % smaller or larger, 85 % when mirrored or turned. |
| Known sites | Runway, harbour, bridge, crossing and south terminal: place and direction are right. |
| Download | 80.24 MB, 0.92 MB more than the build without the map. |
| Time per frame | No difference that can be told from the noise (below 0.5 ms), also zoomed in and walking. Measured on a fast PC only. |
| Mouse | M, Escape and X give it back to the game and nothing fires. The X closes when the button goes **down**: a browser captures the mouse only at the next key or button event, and that is the button coming up. |

Not measured: a slow PC, a touchpad, a real group on the compass (P7), a real admin action (P3).

## Not chosen

- **The owner's prefab as it is**: see above. Also, one wrong copy of the missions is enough.
- **A live picture from a camera above the player**: always up to date, but it draws the whole island again.
- **A small map in the corner**: not part of this package. It can use the same picture, formula and pins.
- **Own marks on the map, a filter for risk, a button to follow a mission.** The first two can come later. Following belongs to the quest giver (P6); the panel keeps the place for its button.

## Consequences

- The picture does not change by itself. After larger changes to the island it must be taken again with the owner's art tool. The land and sea test finds a moved coast, not a new house.
- A new zone shows its working name until it gets a line in `MapPictures.asset`. The inspector and a test say so.
