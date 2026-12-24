# infra/CLAUDE.md — hosting & deploy (VM)

Everything runs on one Linux VM with Docker Compose.

## Services (`docker-compose.yml`)
- `proxy`: Caddy (`proxy/Caddyfile`). Two sites with the same routes, except `/api/admin` and `/api/gameserver`: the plain-HTTP dev site `http://:8000` (host port `PROXY_HTTP_PORT`) and the HTTPS site `{$PUBLIC_HOST}` (Let's Encrypt on the VM, Caddy's local CA for `zgz.localhost` on the PC). Routes: `/api/admin*` and `/api/gameserver*` → 404 on the HTTPS site only (admin tools use the `:8000` site through an SSH tunnel, game servers call `api:8080` directly), `/api*` → `api:8080`, `/play/1` and `/play/1/*` → `gameserver-1:7770` (WebSocket), everything else → the static WebGL build. Later: desktop download.
- `api`: the ASP.NET Core backend.
- `postgres`: data on a named volume. **Never** `docker compose down -v` without an explicit request.
- `gameserver-1` (profiles `gameserver`, `bots`): the headless Unity Linux build (`GameServer.x86_64`), image `zgz-gameserver:dev` from `gameserver/Dockerfile`, build bind-mounted read-only from `infra/gameserver/builds/current`. Port 7770 (Bayou WebSocket) is internal only. `GAMESERVER_ID=1`, dummies, zombies and stats interval from `.env`. `cap_add: NET_ADMIN` for `tc netem` tests. A future `gameserver-<n>` gets its own service, `GAMESERVER_ID`, and `/play/<n>` handle in the Caddyfile.
- `bots` (profile `bots`, started by hand): `BOT_COUNT` headless bot clients from the same build against `ws://gameserver-1:7770` (`gameserver/run-bots.sh`, log lines prefixed `[bot-NN]`).
- Profiles: `.env.example` has `COMPOSE_PROFILES=` empty, so the PC and CI start only postgres, api, proxy. The VM sets `COMPOSE_PROFILES=gameserver` once a build is deployed. Without a deployed build `gameserver-1` cannot be created ("bind source path does not exist"; `create_host_path: false`, so Docker never creates a root-owned `builds/current`).

## Files
- `.env` is git-ignored and holds secrets. Keep `.env.example` complete, with dummy values (PC/CI defaults; the VM values are in its comments).
- `scripts/setup-vm.sh`: one-time, re-runnable VM setup (packages, sparse clone, `.env` with generated secrets). On this VM run it with `--skip-docker`; `--backup-cron` installs the nightly backup, `--reboot-service` the systemd unit that stops the game server before Docker stops (README, "Before a reboot").
- `scripts/deploy-gameserver.ps1` (runs on the PC): packs `client/Builds/LinuxServer`, copies it to the VM, switches `builds/current`, recreates running `gameserver*` and `bots` containers.
- `scripts/gameserver-release.sh`: the VM half of the deploy. By hand: `bash infra/scripts/gameserver-release.sh status|rollback|restart|before-reboot|after-boot`. What it stopped and has to start again is noted in `builds/.restart-pending` (needs a new container) or `.reboot-pending` (same container); a server the owner stopped is in neither and stays stopped.
- `scripts/deploy-web.ps1` (PC) and `scripts/web-release.sh` (VM): the web page, with releases in `webgl-builds/`, checksums, `-Rollback`, `-Status`. Never copy a build into `webgl/` by hand. Page and game server go together, also back.
- `scripts/deploy-common.ps1` and `scripts/release-common.sh`: shared by the two pairs. `release-common.sh` is sent in front of the VM script, so the VM scripts must work both as one file and side by side.
- `scripts/backup-db.sh`: `pg_dump` with rotation; nightly once the cron job is installed (`setup-vm.sh --backup-cron`). `scripts/restore-db.sh`: restore into a scratch DB first.
- `scripts/ops-snapshot.sh` (every minute) and `scripts/restore-test.sh` (Sundays 04:30), installed by `setup-vm.sh --ops-cron` (ADR 022 phase 2): write `ops-host/host.json` and `ops-host/restore-test.json` for the dashboard. They only read the machine; the folder's contents are git-ignored.
- `gameserver/`: `Dockerfile` (ubuntu:24.04, non-root uid 10001), `entrypoint.sh` (`server` | `bots`; fails clearly when the build is missing), `run-bots.sh`. `builds/` is git-ignored (deploy target). Rebuild the image after changing these files: `docker compose build gameserver-1`.
- `proxy/Caddyfile`: proxy sites and routes.
- `webgl/`: the WebGL build served at `/` on the VM (contents git-ignored, put there by `deploy-web.ps1`; the proxy has the folder mounted, so never replace the folder itself: `index.html`, `Build/`, `TemplateData/` and `licenses/`, which must ship with the public build).
- Commands and details: `README.md`.

## Rules
- Within the `zgz` compose project only the proxy publishes ports. On the VM: 80 and 443 (open to everyone in the one.com firewall; 80 only answers ACME challenges and redirects to HTTPS), and `PROXY_HTTP_PORT` 8000 (plain-HTTP dev site, open to the owner's IP only). SSH is the only other open port. Postgres, the API's internal endpoints and the game-server ports (7770 ws, 7771 udp) stay on the internal Docker network: Bayou trusts `X-Forwarded-For`, so 7770 must never be published.
- The one.com cloud panel firewall is the only firewall: ufw on the VM is inactive, and Docker-published ports bypass ufw anyway.
- On the PC the defaults keep 443/80 on 127.0.0.1 (`PROXY_HTTPS_BIND` default `127.0.0.1:8443`, `PROXY_ACME_BIND` default a random 127.0.0.1 port). Never default them to all interfaces.
- The VM also runs unrelated RustDesk containers (Docker was installed for them first). They are not part of this project: never stop, change or remove them.
- Keep game-server and web-page deploys rollback-able: keep the previous build next to `current`.
- Before a reboot or a restart of Docker the game server is stopped first (the unit, or `gameserver-release.sh before-reboot`): Docker stops all containers at once then, and players could not be stored.
- Changes to ports, env vars or service names must be mirrored in `.env.example` and noted in the PR. A new service that runs the game-server build must match `^(gameserver.*|bots)$` (`GAMESERVER_SERVICES_RE` in `gameserver-release.sh`) so deploys recreate it.
- CI (`.github/workflows/backend.yml`, job "Docker Compose stack") runs `docker compose up -d --wait` with `.env.example`: it must keep working without a game-server build, so game-server services stay behind profiles.
- Keep `API_ENVIRONMENT=Production` in compose: Development turns on the developer exception page.
- Destructive actions (dropping volumes, deleting backups, resetting the DB) need an explicit OK from Sam first.
- Never route `/api/admin` or `/api/gameserver` on the public HTTPS site, and keep `X-Public-Site` in the Caddyfile: it is what stops odd spellings of those paths (the API refuses them). A new site must pass `true` or `false` to `zgz_routes`. `CONTENT_ADMIN_TOKEN` may be missing (the API then answers 503 on the admin endpoints), so it has no `:?` in compose; never print it or send it over plain HTTP outside the SSH tunnel.
- `REGISTRATION_CODE` (ADR 036, a secret, empty = off): new accounts need it, logging in never does. `GAMESERVER_NAME` and `GAMESERVER_MAX_PLAYERS` go to both the API (server list) and the game server: after a change recreate both. `GAMESERVER_CONTENT_VERSION` (0 = the numbers of the build) is the published version a game server plays with; it tells the API, which names it in the join ticket.
- `OPS_TOKEN` (ADR 022): the developer dashboard's key, optional like `CONTENT_ADMIN_TOKEN` (no `:?`). The dashboard lives under `/api/admin/ops`, so the public site's 404 for `/api/admin` covers it; never route it on the public site, never print the key.
- The API mounts `./ops-host` read-only and nothing else of the machine: never `docker.sock`, never `.env` (ADR 022). `ALERT_WEBHOOK_URL` is a secret (whoever has it can post there): empty in `.env.example`, never printed.
- `JWT_SECRET` and `GAMESERVER_SERVICE_TOKEN` (ADR 010): with a placeholder the API starts and answers 503 on the player or game-server routes. The four secrets (with `OPS_TOKEN`) must all be different. `GAMESERVER_API_URL` (empty = nothing is saved) switches saving on; the game server then gets `GAMESERVER_SERVICE_TOKEN` too, and does not start when it is a placeholder. Never give either to `bots`.
- Tests of our scripts: `python3 -B infra/tests/test_scripts.py` (Linux or WSL, with stand-ins for Docker and the game). A change to `run-bots.sh`, `keep-logs.sh`, `gameserver-release.sh` or `web-release.sh` gets a test there.
- `docker-compose.test.yml` lifts the limits on new accounts: only for a test stack (`-p zgz-test`), never on the live server, and never turn it into a variable in `.env`.
- Logs (ADR 043): every container but postgres keeps 100 MB; `scripts/keep-logs.sh` packs them every three hours (`setup-vm.sh --logs-cron`) and on a deploy (stop, pack, recreate), 14 days and at most 1 GB, in `~/logs/zombiegrandz`. They hold addresses and places: never copy them off the VM or into an issue.

## Checks after a change
- `docker compose config --quiet` is valid (also with a VM-like env file: `--env-file <tmp>`, never by editing `infra/.env` for a test); `caddy validate` passes for both a public `PUBLIC_HOST` and `zgz.localhost` (`docker run --rm -e PUBLIC_HOST=... -v <Caddyfile>:/etc/caddy/Caddyfile:ro caddy:2 caddy validate --config /etc/caddy/Caddyfile`); new shell scripts pass `shellcheck`.
- `docker compose ps` shows postgres and api `(healthy)`, proxy `Up` (no healthcheck), and on the VM gameserver-1 `(healthy)` (it listens on 7770).
- `curl -fsS http://localhost:8000/api/health` (the `PROXY_HTTP_PORT` value) returns 200; on the VM also `curl -fsS https://<PUBLIC_HOST>/api/health`. A 503 means the API cannot reach postgres.
- After a `Caddyfile` change: `docker compose up -d --no-deps --force-recreate proxy` (without `--no-deps` it may recreate the API and the database too; compose does not notice a changed file, and `admin off` means no `caddy reload`), then `curl -s -o /dev/null -w '%{http_code}\n' -X POST https://<PUBLIC_HOST>/api/admin/content/weapons` prints 404 (also for `/api/gameserver/runs`), and so does `--path-as-is 'https://<PUBLIC_HOST>/api/x%2Fy/../admin/content/weapons'`; the same request to `http://localhost:8000` prints 401 (or 503 without a token).
- The WebGL client at `https://<PUBLIC_HOST>/` connects to `wss://<PUBLIC_HOST>/play/1`; `docker compose logs gameserver-1` shows the connect and the JSON stats lines.
