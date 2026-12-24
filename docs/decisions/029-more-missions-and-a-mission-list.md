# ADR 029: Ten more missions and a list of them

| | |
|---|---|
| **Status** | Accepted |
| **Date** | 2026-12-22 |
| **Deciders** | Project owner (rewards, times). Design by Claude Code. |
| **Roadmap item** | Phase 7 "Missions" |
| **Builds on** | ADR 013 (missions), ADR 018 (map and compass), ADR 019 game half, G7 (a party shares steps), ADR 020 (quest giver) |

## Context

The island has places for 31 missions and two of them worked. `DISTRICTS.md`, the artist's design proposal in the owner's checkout, describes the others. With two missions a player found them by the map's signs; with twelve that is not enough: which one is easy, where is it, and which have I done?

## Decisions

**L1. Ten more missions, the easy ones first.** In the order of the catalog, which is on the wire: Camp Juniper, Reedwater landing, North shore cabin, North wood, Western pasture, East wood (risk 1), Moss Orchard, Flax farm, County water (risk 2), Mill End (risk 3). They are data only: no new rule, no new kind of step.

**L2. The table's actions as our two kinds of step.** Everything done with the hands is a *Hold*, longer with the risk (1.5 to 5 s). Two actions are waiting by nature and are a *Stay* within 4 m: listening to the ranger channel (8 s) and waiting for the water test (10 s). Where the table lets something come at a sound, the step is loud (30 to 90 m, a rifle shot is about 100). The table's special zombies are not there: the ordinary ones hear the noise.

*Corrected 2026-12-24:* these metres are now what a normal zombie hears (ADR 033, "Loud steps since 2026-12-24"). A rifle shot has 110 as its number but is heard at 44 m.

**L3. Rewards: things from the loot tables of such places, about two or three loot places' worth.** Risk 1 gives food, water, bandages, a small backpack or an axe. Risk 2 more of it and pistol or shotgun rounds. Risk 3 also rifle rounds and a medkit. No gun, no armour: those stay with the loot and Fort Kestrel. All numbers are the owner's in `Tools > Mission Editor`.

**L4. The risk comes from the map, not from the mission.** A mission has the risk of the most dangerous zone that one of its places lies in (`MissionZones`). A second number in the mission could disagree with the sign on the map. Places in two zones (Fort Kestrel and Western pasture overlap) count for the more dangerous one, also in "Missions here".

**L5. One order everywhere** (`MissionList`): started, then open from low to high risk, then those that must wait, the soonest first. The map and the quest giver use the same one. Distance does not count, or rows would change places under the mouse of a player who walks.

**L6. The list is the lower half of the map's panel.** Seven rows, each with the risk in colour and number, the name, the place with its square, the next step, and the distance or "Done, again in 42 minutes". A click follows the mission, a second click stops. Wheel or "More" for the rest. A click on a place of the map shows only the missions there. A row that changed while the button was down does nothing.

**L7. In a narrow window** (below about 3:2) the panel has no room. There a button "Missions" lays it over the western half of the map. Before, such a window had no list at all.

**L8. Names on the map only where they help.** Twelve names of missions covered the names of the places. Now a sign has its name when it is the followed mission, when its row is pointed at, or from two times zoom on.

**L9. Following is still only on this client** (ADR 020). The server hears nothing of it, and it is gone after a lost connection.

## The limits with twelve missions

| Limit | Now | Room for |
|---|---|---|
| Signs on the compass: 8 | 1 mission (the followed or nearest one) + 3 party members | no change with more missions |
| Signs on the map: 32 | 12 missions + 1 quest giver + 3 party members = 16 | 28 missions; a test fails before there are more |
| Message when a player comes in | at most 98 bytes, usually 2 to 40 | 255 missions, by the byte that counts them |
| Message when something changes | 5 to 8 bytes per mission that changed | the same |
| Party | a finished step counts for members within 60 m, per mission | the same |

## Progress that survives a server restart (not built)

Today progress and waiting times live in the server's memory (ADR 013 M3, M5): a restart clears both. How it could be done:

1. A table `character_missions` (character id, mission id, step, open again at, version). The mission by its id text, not its number.
2. The API sends it with the character when a player comes in, beside the items, and `MissionServer.Join` takes it instead of an empty record. A mission or step that no longer exists starts anew.
3. The game server reports a finished step in the same journal as the items, so that it is repeated after an outage. The last step and the crate must be one entry: else a crash in between gives the crate twice, or takes the mission without a crate.
4. Waiting times as a time of day, not in server ticks.

About as much work as the food and water values were. It is worth it once restarts are frequent or rewards get valuable.

## Checked (2026-12-22)

- **Twelve bots, one per mission, no zombies:** all twelve finished in 316 s, walking from the map's own player starts.
- **The same with 150 zombies:** all twelve finished in 617 s. The bots do not fight: 10 of them died, 11 deaths in all, and went on after coming back.
- **A party of two** (`-devParty`) at Flax farm: every step counted for both, and one bot's log shows the crate's things taken.
- **Cost on the server:** 12 bots walking about, missions on against off: 1.34 to 1.48 ms against 1.30 to 1.39 ms per tick in the middle. Ticks of 20 to 100 ms happen in both.
- **Every place on foot:** the test walks from the edge of the safe zone to each mission and from station to station, stands there, sees the place, and F offers that mission. No bad place.
- **The list in a browser build** with real key and mouse events, 1920 x 1080 and 1080 x 1080: open, point, follow, "More", wheel, compass, and the quest giver's list. The pictures showed two faults that the tests had not: the second line of every row was not drawn, and the map shone through the panel in a narrow window. Both are fixed; `TheList_IsReallyDrawn` guards the first.
- **All EditMode tests:** 2054 of 2058 pass, 4 skipped, none fail.
- **Not checked:** real players, and how hard the missions feel with a weapon in hand.

## After the owner's playtest

The owner decided on 2026-12-22: make the missions work now, improve them once they have been played. Ideas kept for then:

- Rewards, hold times, noise and waiting times, from what players really do. All are values in the Mission Editor.
- The special zombies of the design table (30 looks are ready), one for each mission.
- Own sounds: bell, pump, motor, radio, alarm.
- What is in the crate, in the list and at the quest giver, before one goes there.
- Progress that survives a server restart, as described above.
- The other 19 missions. Before there are more than 28, raise the number of signs on the map.
