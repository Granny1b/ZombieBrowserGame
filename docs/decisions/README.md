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
| [006](006-zombies-limb-loss.md) | Zombies with limb loss: server-owned crowd, per-limb health, lag-compensated limb hits, crowd replication and presentation | Proposed | 2026-12-15 |
| [007](007-inventory-and-loot.md) | Inventory and loot: item instances, carry limits, ammo as items, loot tables, bodies | Proposed | 2026-12-15 |
| [008](008-playable-maps.md) | Playable maps made from paid packs: a generated local scene, collision-only on the server | Proposed | 2026-12-16 |
| [009](009-aim-senses-and-feel.md) | True aim, one-shot headshots, zombies that hear and find the way, sound and effects | Proposed | 2026-12-16 |
| [010](010-persistence.md) | Persistence: accounts, characters, stash, join flow, the item journal and crash safety | Proposed | 2026-12-16 |
| [011](011-saved-characters-in-the-game.md) | The game uses the saved characters: joining, saving, leaving, the menu | Proposed | 2026-12-17 |
| [012](012-content-editors.md) | The Loot Editor and the Weapon Creator: percentages, placed loot spots, own weapons, models and sounds | Proposed | 2026-12-17 |
| [013](013-missions.md) | Missions on the map: steps at stations, progress on the server, a reward crate, the Mission Editor | Proposed | 2026-12-17 |
| [014](014-connection-points.md) | Connection points for party, chat, admin, safe zone, map and trade | Proposed | 2026-12-17 |
| 015 | One-shot limbs, helmets and armor on zombies | Planned | |
| 016 | Chat | Planned | |
| 017 | Admin | Planned | |
| 018 | Map and compass | Planned | |
| 019 | Friends, party and lobby | Planned | |
| 020 | Safe zone, stash in the world, quest giver | Planned | |
| 021 | Trade | Planned | |

Keep this table up to date whenever an ADR is added or changes status.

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
