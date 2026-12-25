# Architecture Decision Records (ADRs)

An ADR records one significant architecture decision: its context, the options we considered, the choice, and the consequences. The roadmap (`docs/roadmap.md`, section 12) and the root `CLAUDE.md` require an ADR for each architecture decision.

## Index

| ADR | Title | Status | Date |
|---|---|---|---|
| [001](001-netcode-library.md) | Netcode library: FishNet vs Netcode for GameObjects | Proposed | 2026-12-13 |
| [002](002-backend-stack.md) | Backend stack (ASP.NET Core API + PostgreSQL) | Proposed | 2026-12-13 |
| [003](003-third-person-character.md) | Third-person character: input/state model, posture, aim, fire origin and animation | Proposed | 2026-12-13 |
| [004](004-player-collision.md) | Player-vs-player collision: soft separation, pushed on the server | Proposed | 2026-12-13 |
| [005](005-weapons-and-combat.md) | Weapons and combat: predicted weapon state, server shot authority, damage, content pipeline and Weapon Creator | Proposed | 2026-12-15 |
| [006](006-zombies-limb-loss.md) | Zombies with limb loss: server-owned crowd, per-limb health, lag-compensated limb hits, crowd replication and presentation (rules 2 to 4 of Z3 and the limb half of Z-Q2 changed by [ADR 015](015-limbs-helmets-armor.md)) | Proposed | 2026-12-15 |
| [007](007-inventory-and-loot.md) | Inventory and loot: item instances, carry limits, ammo as items, loot tables, bodies | Proposed | 2026-12-15 |
| [008](008-playable-maps.md) | Playable maps made from paid packs: a generated local scene, collision-only on the server | Proposed | 2026-12-16 |
| [009](009-aim-senses-and-feel.md) | True aim, one-shot headshots, zombies that hear and find the way, sound and effects (item 1 changed by [ADR 015](015-limbs-helmets-armor.md)) | Proposed | 2026-12-16 |
| [010](010-persistence.md) | Persistence: accounts, characters, stash, join flow, the item journal and crash safety (P6 changed by [ADR 021](021-trade.md); P8 built by [ADR 020](020-safe-zone-stash-quest-giver.md)) | Proposed | 2026-12-16 |
| [011](011-saved-characters-in-the-game.md) | The game uses the saved characters: joining, saving, leaving, the menu | Proposed | 2026-12-17 |
| [012](012-content-editors.md) | The Loot Editor and the Weapon Creator: percentages, placed loot spots, own weapons, models and sounds | Proposed | 2026-12-17 |
| [013](013-missions.md) | Missions on the map: steps at stations, progress on the server, a reward crate, the Mission Editor (M3 changed by [ADR 019, game half](019-party-in-the-game.md) G7) | Proposed | 2026-12-17 |
| [014](014-connection-points.md) | Connection points for party, chat, admin, safe zone, map and trade | Proposed | 2026-12-17 |
| [015](015-limbs-helmets-armor.md) | One shot takes a limb, helmets stop one shot, soldiers wear armor | Proposed | 2026-12-17 |
| [016](016-chat.md) | Chat in the game | Proposed | 2026-12-17 |
| [017](017-admin.md) | Admin accounts and the admin panel | Proposed | 2026-12-17 |
| [018](018-map-and-compass.md) | A map on M and markers on the compass | Proposed | 2026-12-17 |
| [019](019-friends-party-lobby.md) | ADR 019, API half: friends, party, lobby and moderation in the API | Proposed | 2026-12-17 |
| [019](019-party-in-the-game.md) | ADR 019, game half: friends, party and lobby in the game | Proposed | 2026-12-17 |
| [020](020-safe-zone-stash-quest-giver.md) | Safe zone, the stash in the world, and a quest giver | Proposed | 2026-12-17 |
| [021](021-trade.md) | Trade between players | Proposed | 2026-12-17 |
| [022](022-developer-dashboard.md) | The developer dashboard: read-only pages inside the API, behind its own key, through the SSH tunnel; the server's facts, alerts and a weekly restore test (phase 2) | Proposed | 2026-12-18 |
| [023](023-survival-layer.md) | The survival layer: bleeding, bandages and medkits, food and water, timed use | Proposed | 2026-12-18 |
| [024](024-breakable-windows.md) | Breakable windows: a glass layer movement never sees, attacks pass and break panes, server-owned state with repair | Proposed | 2026-12-18 |
| [025](025-more-zombies.md) | More zombies on the server and the wire: refill, sleep, wire version 3, limits as launch options | Accepted | 2026-12-22 |
| [026](026-zombie-crowd-cost.md) | What a crowd of zombies may cost in the browser: who is skinned, baked, shadowed, and lighter meshes far away | Accepted | 2026-12-22 |
| [027](027-web-speed.md) | Speed in the browser: one benchmark, compiler settings and the browser's own render settings | Accepted | 2026-12-23 |
| [028](028-the-hunters-look.md) | The Hunter's look: worn gear is seen, weapons hang on fitted mounts, the artist's draw, aim, fire, reload and steps | Accepted | 2026-12-23 |
| [029](029-more-missions-and-a-mission-list.md) | Ten more missions, the risk from the map's zones, a mission list on the map and at the quest giver | Accepted | 2026-12-22 |
| [030](030-model-manager-and-weapon-creator-2.md) | The Model Manager, and the Weapon Creator's second round | Accepted | 2026-12-22 |
| [031](031-weapon-customization.md) | Weapon customization and scopes: looking through a scope, attachments as data with added-up effects, mounted parts belong to the weapon | Accepted | 2026-12-22 |
| [032](032-zombie-zones.md) | Painted zombie zones and the Zombie Spawn Editor: how many live where, each zone comes back at its own rate, only servers have the layout | Accepted | 2026-12-23 |
| [033](033-thirty-missions.md) | Eighteen more missions, 30 in all; a mission is listed where its places lie; the lists and the map hold them | Accepted | 2026-12-23 |
| [034](034-weapon-parts.md) | Weapon parts: finding, fitting, taking off and saving them | Accepted | 2026-12-23 |
| [035](035-settings-and-server-choice.md) | Settings, three picture levels, the choice of a server and the invite field | Accepted | 2026-12-23 |
| [036](036-server-protects-itself.md) | The server protects itself, has a number of places, and says how it is | Accepted | 2026-12-23 |
| [037](037-firing-range.md) | The firing range: targets as a crowd on the editor's host, measured beside `TtkModel` | Accepted | 2026-12-23 |
| [038](038-mission-guards-and-far-sight.md) | Guards that missions ask for (eight characters with a look of their own), and players and zombies up to 160 m away through a strong scope | Accepted | 2026-12-23 |
| [039](039-mission-progress.md) | Mission progress is saved with the journal and survives a restart; a step can ask for guards | Accepted | 2026-12-23 |
| [040](040-weapon-numbers-without-a-build.md) | Weapon numbers without a build: published versions, one set of numbers on server and client | Accepted | 2026-12-23 |
| [041](041-bug-reports.md) | Bug reports from players: F8, a sentence, picture and log, read on the dashboard | Accepted | 2026-12-23 |
| [042](042-fair-play.md) | Who plays oddly, and blocks that count in the game | Accepted | 2026-12-23 |
| [043](043-the-evening-rehearsed-by-bots.md) | The evening with 20 players is played by bots first | Accepted | 2026-12-23 |
| [044](044-weather.md) | Weather, the same for everybody on a server: state and schedule on the server, light, fog and our own shaders, a World page for admins | Stage 1 built, online, off by default | 2026-12-23 |
| [045](045-weapon-changes-from-the-admin-panel.md) | Weapon changes from the admin panel, a restart with a countdown, and better tools for admins | Accepted | 2026-12-24 |
| [046](046-hunter-handling-and-movement.md) | The Hunter's handling and movement: every weapon kicks, aims and folds in its own way, slow steps, hills, landings, stops | Accepted | 2026-12-24 |
| [047](047-zombies-by-danger-and-safe-starts.md) | Zombies by danger, lone ones in the woods, every life begins at a fairly safe start | Accepted | 2026-12-25 |
| [048](048-day-and-night-and-more-weather.md) | Day and night, rain, storms and snowfall, with profiles, all from the admin panel | Accepted, off by default | 2026-12-25 |

Keep this table up to date whenever an ADR is added or changes status.

025 to 037, 039, 040 and 042 were accepted by the lead on 2026-12-23, after the owner left the general design to them; not online yet.

013 to 021 are merged to `main` and live since 2026-12-18. They stay `Proposed` until the owner says otherwise.

The number 019 was given twice by mistake: the API half (`019-friends-party-lobby.md`) and the game half (`019-party-in-the-game.md`). Both keep their file names, because other files link to them; write "ADR 019, API half" or "ADR 019, game half" when you mean one of them. 038 to 043 belong to the second round of [wave 3](../wave-3.md), 044 to the weather; the next free number is 047.

## Rules

- **One decision per file.** Name it `NNN-kebab-case-title.md`, using the next free three-digit number. Never reuse a number.
- **Statuses:** `Proposed` → `Accepted`, or `Rejected`. Later, a decision can become `Deprecated` or `Superseded by NNN`.
- **Accepted ADRs are not rewritten.** To change a decision, write a new ADR and set the old one to `Superseded by NNN`. You may still fix typos and links, and append results such as spike measurements.
- **Facts need sources.** Link every factual claim, and give the date you checked it. Mark opinions as **Judgement:**.
- **The owner decides.** Claude Code may draft ADRs and leave them as `Proposed`. Only the project owner sets `Accepted`.
- **Link back.** When an ADR completes a roadmap item, mention the ADR next to that roadmap checkbox. If an ADR changes the rules in a `CLAUDE.md`, update that file in the same PR.

## Template

Copy this into `NNN-title.md`:

```markdown
# ADR NNN: <Title>

| | |
|---|---|
| **Status** | Proposed |
| **Date** | YYYY-MM-DD |
| **Deciders** | <who makes the call> |
| **Roadmap item** | <phase + checkbox text, if any> |
| **Supersedes / superseded by** | none |

## Context
What problem are we solving? Which constraints apply (roadmap, CLAUDE.md rules, budgets)?

## Requirements
| # | Requirement | Weight (1-5 or Gate) |
|---|---|---|

## Options
### Option A: ...
Facts, each with a link. Versions and dates.

### Option B: ...

## Comparison
Table of options vs requirements. Scores are judgement; say so.

## Decision
What we will do, stated precisely (versions, configuration).

## Consequences
Positive, negative and risks. Follow-up work. Triggers for revisiting this decision.

## Validation
How we confirm the decision (spike, test, measurement), with pass/fail criteria.
Append results here once available.

## Sources
Links, with access date.
```
