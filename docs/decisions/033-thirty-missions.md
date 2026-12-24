# ADR 033: Thirty missions

| | |
|---|---|
| **Status** | Accepted (the plan's brief 2, `docs/wave-3.md`; rewards and times are the owner's to change) |
| **Date** | 2026-12-23 |
| **Deciders** | Project owner (rewards, times). Design by Claude Code. |
| **Roadmap item** | Phase 7 "Missions" |
| **Builds on** | ADR 013 (missions), ADR 018 (map and compass), ADR 020 (quest giver), ADR 029 (the first twelve and their list) |

## Context

Twelve of the island's 31 missions worked (ADR 029). The owner asked for "the next up and bigger actions" on 2026-12-23. The other places, titles, steps and risks are in `DISTRICTS.md`, the artist's design proposal in the owner's checkout.

## Decisions

**M1. Eighteen more, 30 in all, as data only.** Appended to the catalog from low to high risk, because the place in the catalog is on the wire. No new rule, no new kind of step, no change to the messages.

**M2. Mission 21 (Coach camp, "Missing Seats") waits.** Both its places lie in the safe zone, so it has no risk. It needs another place, or the owner makes it a harmless first mission.

**M3. The table's actions as our two kinds of step,** as in ADR 029 L2. What is waiting by nature is a *Stay*: tune the channel, send the warning, call the ferry, charge the circuit, winch the cargo, broadcast the names, call the convoy (8 to 15 s within 4 to 5 m). The rest is a *Hold* of 2 to 6 s. The last or the loudest step is heard 40 to 60 m away at risk 2, 70 to 90 m at risk 3, 70 to 110 m at risk 4 and 120 to 130 m at risk 5.

**M4. Rewards: ammunition, medkits, bandages, food and water, more with the risk.** No gun, armour or weapon part. Fort Kestrel stays the only mission with armour.

| Mission | Place | Risk | Steps | In the crate |
|---|---|---|---|---|
| Collision Report (11) | Jackknife bend | 2 | 2 | 20 9mm, 2 bandages, 1 beans, 1 water |
| One More Order (13) | Relay café | 2 | 2 | 5 beans, 3 water, 10 9mm |
| Keep the Light (15) | West Light | 2 | 2 | 10 12g, 2 beans, 2 water |
| Storm Window (20) | Weather Ridge | 2 | 2 | 25 9mm, 2 bandages, 2 water |
| Dead Air (01) | Signal Peak | 3 | 2 | 30 9mm, 20 5.56, 1 medkit |
| Running on Empty (09) | Last Chance | 3 | 2 | 25 .45, 10 12g, 3 beans, 2 water |
| Loose Load (10) | Timber cut | 3 | 2 | 15 12g, 25 9mm, 1 medkit |
| Flight 07 (17) | Cargo 07 | 3 | 2 | 30 5.56, 10 7.62, 2 beans, 2 bandages |
| Final Boarding (22) | South terminal | 3 | 2 | 20 5.56, 20 .45, 3 beans, 3 water |
| Red Seal (19) | Tide Yard | 4 | 2 | 30 5.56, 40 9mm, 20 .45, 1 medkit |
| Bonded Cargo (06) | Western freight | 4 | 3 | 45 5.56, 30 9mm, 15 12g, 1 medkit |
| No Through Road (14) | Broken Narrows | 4 | 3 | 60 5.56, 15 7.62, 1 medkit, 3 bandages |
| Cold Chain (18) | Birch triage | 4 | 3 | 3 medkits, 6 bandages, 30 .45 |
| Black Start (23) | Power exchange | 4 | 3 | 45 5.56, 20 7.62, 30 .45, 1 medkit |
| Salvage Rights (25) | West Harbour | 4 | 4 | 60 5.56, 20 7.62, 20 12g, 2 medkits, 3 beans |
| Last Dispatch (T01) | Alder Crossing | 5 | 4 | 60 9mm, 60 5.56, 20 12g, 2 medkits |
| The Wrong Lane (07) | East evacuation | 5 | 3 | 75 5.56, 25 7.62, 2 medkits, 4 bandages |
| Shutter Time (24) | Pacific Mall | 5 | 4 | 60 9mm, 60 .45, 20 7.62, 2 medkits, 4 beans, 4 water |

These are the values the missions start with. From now on they are the owner's, in `Tools > Mission Editor`.

**M5. A mission's risk and its home are two questions.** Tide Yard lies inside the edge of West Harbour, which is more dangerous. By ADR 029 L4 its mission counted as one of West Harbour, and a click on Tide Yard said "None here". Now the risk is still the one of the most dangerous zone (4, where the table says 3), but the mission is listed where most of its places lie, and of two such zones in the smaller one (`MissionZones.Home`).

**M6. Room for thirty.** The map holds 40 signs instead of 32 (30 missions, the quest giver and 3 party members are 34). The quest giver shows 8 missions on a page instead of 5, so 4 pages instead of 6. The map's list keeps its 7 rows, wheel and "More". The order (ADR 029 L5) is unchanged.

**M7. A mission's sign sits at the corner of its place's sign.** Nearly every place has a mission now, and its sign hid the symbol or the name. Within 40 units of a place's sign the nearest mission gets the right corner, away from the name; a second one within 25 units gets the left corner. Missions other than the followed one are drawn at 80 %. Beside the map's buttons the sign and its name go to the left. The quest giver's name shows from two times zoom on, and always where the legend does not tell who it is (in a group, or with the panel hidden).

**M8. No text is cut off.** The step texts of the longer titles did not fit in narrow windows (4 rows at 1620 wide, 15 at 1080). They are 18 high now and shrink to 15 when they must. The tests compare the real widths of all 30 missions and every step at 1920, 1620 and 1080 wide.

### Loud steps since 2026-12-24

The distances in M3 (and ADR 029 L2) were meant as real metres, but zombies heard only 40 % of them: 16 to 24 m at risk 2, 28 to 44 m at risk 3 and 4, 48 to 52 m at risk 5. Now a normal zombie hears a step as far as its number says. Only one number was changed: the last step of Last Dispatch from 120 m to 60 m, because the player must stand still for 12 s there, in the middle of the town. So loud steps draw clearly more zombies than anybody has played with:

| Step | Reached before | Reaches now | Zombies in reach before | now |
|---|---|---|---|---|
| One More Order (Relay café), 50 m | 20 m | 50 m | 1 | 2 |
| Dead Air, Running on Empty, 70 m | 28 m | 70 m | 2 | 4 to 6 |
| Second Shift (Mill End), 90 m | 36 m | 90 m | 3 | 13 |
| Bonded Cargo, Salvage Rights, 100 m | 40 m | 100 m | 4 | 13 to 17 |
| Shutter Time, last step, 130 m | 52 m | 130 m | 8 | 21 |
| Last Dispatch, last step, 120 m, now 60 m | 48 m | 60 m | 8 | 8 to 13, estimated (37 with 120 m) |

Calculated, not played: 300 zombies shared out as in the zone layout of the island, for the middle of all places in that zone. Walls do not matter for hearing.

They do not arrive all at once. A normal zombie runs 2.4 m/s, so one 50 m away needs more than 20 s, and one 120 m away almost a minute. The step itself takes 2 to 15 s. Who takes the crate and leaves meets the near ones, as before; who stays at the crate meets all of them. Last Dispatch at Alder Crossing would have been the hardest by far. If another one is too much, its noise in the Mission Editor is the number to lower: 40 % of it is what it was.

## Limits

| What | Before | Now | Limit |
|---|---|---|---|
| Missions | 12 | 30 | 255 on the wire |
| Signs on the map (with the quest giver and a full party) | 16 | 34 | 40 |
| Message to a joining player | 98 bytes | 242 bytes at most | about 250 wanted |
| Pages at the quest giver | 3 | 4 | |

The message grows by 8 bytes per mission. Mission 31 would make it 250; after that the format needs another look.

## Checked (2026-12-23)

- **Places:** `MissionMapTests` walks all 30 missions on the real map: every place can be reached on foot, stood at and seen, and F offers the right mission there. No place on the map had to be changed.
- **Bots, no zombies:** 18 bots on a Linux server, one for each new mission: 18 of 18 finished, the last after 375 s.
- **Bots, 300 zombies:** 18 of 18 finished within 647 s. 28 deaths: 9 before the mission was done, 16 in the first 17 s after it, 3 later. No errors. A server tick took 1.2 ms on average at the end.
- **Party of two:** both finished "Running on Empty" together.
- **Pictures:** the map and the list drawn in the editor with the real island and art, at 1920 and 1080 wide, whole and at 2.2 times zoom.
- **Editor tests:** the mission, map and quest giver tests: 173 run, 172 passed, 0 failed, 1 skipped (it needs a graphics card). After the last changes to the map (M7) the map tests again: 83 run, 82 passed, 0 failed, the same one skipped. The full run follows after the merge of round 1, on all six pieces together.

### Why the bots die right after finishing

The last wave saw the same (8 of 12). In this run no mission bot fired a single shot: `BotMissioner` presses no trigger, and after the last step, which is the loudest, it stays at the crate. 16 of 18 died there. So the numbers say that a player who neither shoots nor leaves dies within seconds. They do not say how hard the missions are for a player who does. Nothing was rebalanced.

## Not checked

- Nobody has played the new missions by hand. Whether the times, the noise and the rewards feel right is open.
- The bots ran the server built before M7 and M8, which change only the client. The browser build with the final map was not made here; the lead makes one after merging.
- At two times zoom a few mission names still lie over the name of a place (Fort Kestrel, Flax farm). Zooming in further parts them.

## Owner later

1. May a mission of risk 4 or 5 give a gun? Today none does.
2. Mission 21: another place outside the safe zone, or a harmless first mission?
3. The rewards and times in the table, after playing.
