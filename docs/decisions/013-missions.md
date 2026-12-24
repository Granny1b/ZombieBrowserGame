# ADR 013: Missions on the map

| | |
|---|---|
| **Status** | Proposed |
| **Date** | 2026-12-17 |
| **Roadmap item** | Phase 7 "Missions" |
| **Builds on** | ADR 007 (items), ADR 008 (maps), ADR 009 (zombie hearing), ADR 011 (saved characters), ADR 012 (editors) |
| **Changed by** | [ADR 019, game half](019-party-in-the-game.md) G7 (M3: a party shares the steps) |

## Context

Alder Vale Island has places for 31 missions: markers with names such as "T03-1 Recover donated food". The game did nothing with them. The map is paid art and exists only on the owner's PC, so nothing committed may point into it.

The first slice is two missions: **For Whom It Rings** (St Brigid, three steps) and **Last Signal** (Fort Kestrel, four steps).

## Decisions

**M1. The server decides everything.** A client sends one thing: "I hold F for mission N" or "I let go". The server knows which step is next and checks every tick that the player is alive, near enough (horizontal distance and the same floor) and has no wall in between, and it measures the time itself. `MissionServer` is in a server-only assembly, so no client contains it.

**M2. Two kinds of step.** *Hold*: keep F pressed at the place; letting go, leaving or dying starts the bar again. *Stay*: be within a distance of the place; the time pauses outside. A mission always begins with a Hold, so nobody starts one by walking past. F has to be pressed anew for each step. Things on the ground beside the place have F only while the player looks at them (since 2026-12-23): a crate that did not fit into a full backpack kept the player from the step.

**M3. Progress belongs to the character and lives in the server's memory.** It survives death and a lost connection, and is gone after a server restart. Where nothing is saved, it belongs to the connection. There are no groups: two players can do the same mission side by side and each gets a crate. *Changed by [ADR 019, game half](019-party-in-the-game.md) G7 (noted 2026-12-18): party members nearby share the moment a step is done, a member who is behind catches up, and each gets an own crate (master plan correction 17).*

**M4. The reward is a crate in the world.** After the last step the server makes a crate in front of the player (`IInventoryServer.DropCrate`) through the same `InventoryWorld` commit as loot (reason `LootSpawn`). So it is journaled, saved and checked like every other item, and neither the API nor the database changed. Anyone can open it. It disappears when it is empty or after 10 minutes, like a body. When no crate can be made, the last step stays open instead of the reward being lost.

**M5. The waiting time is per character and mission** (60 minutes by default), counted from the reward. It is in memory too: a server restart clears it. That is acceptable while restarts are rare and only the owner does them.

**M6. Loud steps.** A step can have a distance at which zombies hear it. The server makes the sound every 2 seconds while the bar runs, through the same hearing as shots.

*Changed 2026-12-24:* the distance is now the one at which a normal zombie really hears it. Before, it was taken like a weapon's noise radius, of which a zombie hears 40 % (ADR 009), so every loud step reached less than half of what the editor said. What that does in play: ADR 033.

**M7. Data.** `MissionDefinition` assets in `Content/Missions`, listed in `MissionCatalog` (its order is on the wire: append only). The catalog's hash is part of the join check, so a client with other missions is told to load the page again. `Tools > Mission Editor` changes them in plain words. A server build fails on a broken mission, on a reward that does not exist, and on a map that lacks a place a mission needs.

**M8. The map and the missions meet in names only.** The map generator puts a `MissionStation` (id and position) for every marker in a root `Missions` of the generated, git-ignored scene. A mission step names the id. A scene without stations, like the grey box, has no missions.

**M9. Network.** One reliable broadcast to a player when its state changes (2 bytes plus 3 to 5 per mission), none while a bar runs: the client draws the bar by its own clock from the last message. The adapter `Game.Net.FishNet.Missions` installs itself, like zombies and items.

## Checked

- Local run with the Linux server on Alder Vale: two bots did St Brigid side by side, then Fort Kestrel with 100 zombies, dying on the way; the progress stayed, every mission ended with a crate, the item audit found no problem.
- Both missions played with real key events in a Windows build (pictures looked at), the first step of Fort Kestrel also in the WebGL build.
- Not yet: played by a person, more than two players, a run against a server that saves (covered by a test against the fake API only).

## Not in this round

The other 29 missions, a big map with a mission list, special zombies and the helmet rule at Fort Kestrel, the optional preparations P01 to P03, groups (since built as parties: ADR 019, game half, G7), progress that survives a server restart, own sounds for the bell and the generator.

## Consequences

- Reaches players only with a new server build and web build, deployed together, after the map generator ran again.
- A player can do both missions once an hour on each character. The rewards are values in the Mission Editor.
- A step's place can only be one of the map's markers. A new place needs a marker in the map.
