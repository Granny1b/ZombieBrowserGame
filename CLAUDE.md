# CLAUDE.md — project root (read by every session, PC and VM)

Infestation-style, persistent, third-person zombie loot-and-shoot PvP game.
Browser (Unity WebGL) + desktop client. Authoritative dedicated servers on a self-hosted Linux VM. PostgreSQL behind an ASP.NET Core API.
The plan lives in `docs/roadmap.md`. Read it before starting larger work, and keep it updated when a phase item is done.

## Which machine am I on?
- **PC (Windows, Unity installed):** work in `client/` and `shared/`. Unity MCP is available. See `client/CLAUDE.md`.
- **VM (Linux, sparse checkout, no `client/` folder):** work in `backend/`, `infra/`, `shared/`. See `backend/CLAUDE.md` and `infra/CLAUDE.md`.
- If a task needs changes on the *other* machine, do your side, then write exactly what remains in the PR description under "Other side".

## Non-negotiable rules
1. **Server authoritative.** Clients send *inputs and requests*, never results. Hits, damage, loot rolls and inventory moves are decided on the game server and persisted by the API.
2. **Nobody but the API touches PostgreSQL.** Game servers call the API with a service token. Clients call the API with a JWT.
3. **Item instances have a UUID and exactly one owner** (stash | character | world). Ownership changes happen only inside API transactions and are written to `item_audit`.
4. **Paid assets never enter git.** Code and data reference assets by string ID (`weapon.ak47`, `zombie.walker_01`). Never add files under `client/Assets/Synty/` or `client/Assets/ThirdParty/` to git and never reference them directly from committed prefabs or scenes.
5. **Data-driven content.** Weapon, item, loot-table and zombie values live in definitions, edited with dev tools, never hard-coded.
6. **No secrets in git or in client builds.** Use `infra/.env` (git-ignored) and keep `infra/.env.example` complete: every variable `infra/docker-compose.yml` uses must be listed there with a placeholder (CI builds its `.env` from it).

## Shared contracts (`shared/Contracts`)
- `netstandard2.1`, DTOs and enums only, no dependencies on Unity or ASP.NET.
- Used by the API (ProjectReference) and Unity (local package via `file:` path).
- A breaking contract change goes in the same branch as the API change, and the PR lists the Unity follow-up.

## Naming
- `*Definition`: static content data (`WeaponDefinition`, `ItemDefinition`, `ZombieDefinition`)
- `*Instance`: runtime/persistent state (`ItemInstance`)
- `*Service`: server/API logic. `*Dto`: contract types. `*Request` / `*Response`: API messages.

## Git
- Short-lived branches: `feat/<area>-<thing>`, `fix/...`, `chore/...`.
- `git pull` before starting. Small commits. Open PRs with a summary, test notes and an "Other side" section if relevant.
- Architecture decisions go in `docs/decisions/NNN-title.md`.

## Definition of done
- Builds/compiles, tests pass, roadmap checkbox ticked if it completes an item, and the dev tool for any new tunable data exists or is ticketed.
