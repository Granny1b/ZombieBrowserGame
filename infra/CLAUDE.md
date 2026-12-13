# infra/CLAUDE.md — hosting & deploy (VM)

Everything runs on one Linux VM with Docker Compose.

## Services (`docker-compose.yml`)
- `proxy`: Caddy or nginx. TLS (Let's Encrypt), `/api` → `api`, `/play/<server-id>` → the matching game server (WebSocket upgrade), static WebGL build + desktop download.
- `api`: the ASP.NET Core backend.
- `postgres`: data on a named volume. **Never** `docker compose down -v` without an explicit request.
- `gameserver-<n>`: headless Unity Linux build mounted from `infra/gameserver/builds/current`. Each instance gets its own port, server ID and service token via env.

## Files
- `.env` is git-ignored and holds secrets. Keep `.env.example` complete, with dummy values.
- `scripts/deploy-gameserver.ps1` (runs on the PC): packs `client/Builds/LinuxServer`, copies it to the VM, switches `builds/current`, restarts game-server containers.
- `scripts/backup-db.sh`: nightly `pg_dump` with rotation. `scripts/restore-db.sh`: restore into a scratch DB first.

## Rules
- Only the proxy exposes ports publicly (80/443, plus SSH). Postgres and the API's internal endpoints stay on the internal Docker network.
- Keep game-server deploys rollback-able: keep the previous build next to `current`.
- Changes to ports, env vars or service names must be mirrored in `.env.example` and noted in the PR.
- Destructive actions (dropping volumes, deleting backups, resetting the DB) need an explicit OK from Sam first.

## Dev stack today (until Phase 9 TLS)
- The proxy serves plain HTTP on `PROXY_HTTP_PORT` (default 8000; 8080 is taken by Unity MCP on the PC). Firewall that port to trusted hosts on the VM.
- `/api/*` → `api:8080`; everything else is the WebGL build from `WEBGL_BUILD_DIR`, served with `Content-Encoding: br` for `*.br`. Browsers only accept Brotli over HTTPS or on localhost.
- Keep `API_ENVIRONMENT=Production` in compose: Development turns on the developer exception page.

## Checks after a change
- `docker compose config` is valid, `docker compose ps` shows everything healthy, `curl http://localhost:${PROXY_HTTP_PORT}/api/health` (later `https://<host>/api/health`) returns OK, and (from Phase 1) a test client can connect to a game server over wss.
