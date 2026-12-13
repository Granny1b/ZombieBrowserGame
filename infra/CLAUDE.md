# infra/CLAUDE.md — hosting & deploy (VM)

Everything runs on one Linux VM with Docker Compose.

## Services (`docker-compose.yml`)
- `proxy`: Caddy (`proxy/Caddyfile`). Today: plain HTTP, `/api` and the static WebGL build (see "Dev stack today" below). Later: TLS via Let's Encrypt (Phase 9, template commented at the end of the Caddyfile), `/play/<server-id>` → the matching game server (WebSocket upgrade, Phase 1), desktop download.
- `api`: the ASP.NET Core backend.
- `postgres`: data on a named volume. **Never** `docker compose down -v` without an explicit request.
- `gameserver-<n>` (Phase 1, not in `docker-compose.yml` yet): headless Unity Linux build mounted from `infra/gameserver/builds/current`. Each instance gets its own port, server ID and service token via env.

## Files
- `.env` is git-ignored and holds secrets. Keep `.env.example` complete, with dummy values.
- `scripts/setup-vm.sh`: one-time, re-runnable VM setup (packages, sparse clone, `.env` with generated secrets). On this VM run it with `--skip-docker`; `--backup-cron` installs the nightly backup.
- `scripts/deploy-gameserver.ps1` (runs on the PC): packs `client/Builds/LinuxServer`, copies it to the VM, switches `builds/current`, restarts game-server containers.
- `scripts/gameserver-release.sh`: the VM half of the deploy. By hand: `bash infra/scripts/gameserver-release.sh status|rollback|restart`.
- `scripts/backup-db.sh`: `pg_dump` with rotation; nightly once the cron job is installed (`setup-vm.sh --backup-cron`). `scripts/restore-db.sh`: restore into a scratch DB first.
- `proxy/Caddyfile`: proxy routes (dev HTTP block + commented Phase 9 TLS block).
- `webgl/`: the WebGL build served at `/` on the VM (contents git-ignored, copied from the PC).
- Commands and details: `README.md`.

## Rules
- Within the `zgz` compose project only the proxy publishes a port (today `PROXY_HTTP_PORT`, default 8000; from Phase 9 80/443). SSH is the only other open port for this project. Postgres and the API's internal endpoints stay on the internal Docker network.
- The VM also runs unrelated RustDesk containers (Docker was installed for them first). They are not part of this project: never stop, change or remove them.
- Keep game-server deploys rollback-able: keep the previous build next to `current`.
- Changes to ports, env vars or service names must be mirrored in `.env.example` and noted in the PR.
- Destructive actions (dropping volumes, deleting backups, resetting the DB) need an explicit OK from Sam first.

## Dev stack today (until Phase 9 TLS)
- The proxy serves plain HTTP on `PROXY_HTTP_PORT` (default 8000; 8080 is taken by Unity MCP on the PC). The only firewall is the one.com cloud panel firewall, where that port is open to the owner's IP only. Restrict it there: ufw on the VM is inactive, and Docker-published ports bypass ufw anyway.
- `/api/*` → `api:8080`; everything else is the WebGL build from `WEBGL_BUILD_DIR`, served with `Content-Encoding: br` for `*.br`. Browsers only accept Brotli over HTTPS or on localhost.
- Keep `API_ENVIRONMENT=Production` in compose: Development turns on the developer exception page.

## Checks after a change
- `docker compose config --quiet` is valid; `docker compose ps` shows postgres and api `(healthy)` and proxy `Up` (the proxy has no healthcheck); `curl -fsS http://localhost:8000/api/health` (use the `PROXY_HTTP_PORT` value from `infra/.env`; later `https://<host>/api/health`) returns 200. A 503 means the API cannot reach postgres. From Phase 1, a test client can connect to a game server over wss.
