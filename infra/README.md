# infra/ - hosting, deploy, backups

Everything server-side runs on one Ubuntu VM (Ubuntu 26.04.1 LTS at one.com) with Docker Compose:
`proxy` (Caddy, the only service with public ports), `api` (ASP.NET Core), `postgres`,
`gameserver-1` (headless Unity Linux build) and, for load tests, `bots`. Rules are in
[`CLAUDE.md`](CLAUDE.md). The overall plan is in [`../docs/roadmap.md`](../docs/roadmap.md).

| Script | Runs on | What it does |
|---|---|---|
| `scripts/setup-vm.sh` | VM | One-time VM setup: Docker, .NET SDK 10, git, sparse clone, `infra/.env` with generated secrets. Safe to re-run. |
| `scripts/deploy-gameserver.ps1` | PC | Packs `client/Builds/LinuxServer`, uploads it, switches `builds/current`, restarts game servers. Also `-Rollback` and `-Status`. |
| `scripts/gameserver-release.sh` | VM | The VM half of the deploy (sent over ssh by the PS script). Can be run by hand: `status`, `rollback`, `restart`, and `before-reboot` / `after-boot` (section 6). |
| `scripts/deploy-web.ps1` | PC | Puts `client/Builds/WebGL` online as the web page. Also `-Rollback` and `-Status` (section 2, "WebGL client"). |
| `scripts/web-release.sh` | VM | The VM half of that. By hand: `status`, `rollback`. |
| `scripts/deploy-common.ps1`, `scripts/release-common.sh` | PC, VM | What the two pairs share; not commands. Both must lie next to the scripts that use them. |
| `scripts/backup-db.sh` | VM | `pg_dump` -> gzip, verified, with rotation by count. Meant for a nightly cron job. |
| `scripts/restore-db.sh` | VM | Restores a dump into a scratch database first; replaces the real database only with `--confirm`. |
| `gameserver/entrypoint.sh`, `gameserver/run-bots.sh` | in the `zgz-gameserver` image | Start the server / the bot processes from the mounted build (section 6). |

The shell scripts need LF line endings (`scripts/.gitattributes` enforces that) and are
run with `bash`, so they work even if the executable bit got lost on a Windows clone.
`setup-vm.sh` deliberately does not `chmod +x` them on the VM: a local mode change would make
the next `git pull` fail. (They are committed as `100755`; for a new script use
`git add --chmod=+x infra/scripts/<name>.sh`.)

---

## 1. Set up the VM (once)

On a fresh Ubuntu 24.04 or 26.04 VM, logged in as your normal user (not root, the script uses `sudo`).
On 26.04 the script prints a "written for Ubuntu 24.04" warning and carries on; that is expected.

```bash
# The repo is not cloned yet, so fetch just the setup script.
# Private repo: copy the file over with scp instead, or clone over SSH by hand first.
curl -fsSLO https://raw.githubusercontent.com/<owner>/<repo>/main/infra/scripts/setup-vm.sh
bash setup-vm.sh --repo-url git@github.com:<owner>/<repo>.git
```

Cloning a private repo over SSH needs a deploy key or your GitHub key on the VM first
(`ssh-keygen -t ed25519 && cat ~/.ssh/id_ed25519.pub`, add it on GitHub).

What it does (every step is skipped when already done):

1. `apt-get install` git, curl, ca-certificates, gnupg, openssl, util-linux, gzip, cron.
2. Docker Engine + `docker compose` plugin from Docker's official apt repo
   (`/etc/apt/sources.list.d/docker.sources`), and adds you to the `docker` group.
3. `dotnet-sdk-10.0` from Ubuntu's own archive (Microsoft no longer publishes .NET for
   Ubuntu 24.04 in packages.microsoft.com). If an older image lacks the package it adds
   `ppa:dotnet/backports`.
4. Sparse clone into `~/ZombieGrandZ`:
   `git clone --filter=blob:none --sparse <url>` + `git sparse-checkout set backend infra shared docs .github .config`
   (no `client/`, no Unity needed). On a re-run it only adds missing folders.
5. Creates `infra/.env` from `infra/.env.example` if it does not exist: every `*PASSWORD*`,
   `*SECRET*`, `*TOKEN*`, `*_KEY` entry (and any `change-me` placeholder) gets
   `openssl rand -hex 32`. File mode 600. An existing `.env` is never touched.
6. Prints the next steps.

Options: `--dir PATH`, `--branch NAME`, `--authorized-key "<ssh public key line>"`,
`--backup-cron`, `--reboot-service` (section 6, "Before a reboot"), `--skip-docker`, `--skip-dotnet`. See `bash infra/scripts/setup-vm.sh --help`.

If Docker is already installed (as on our VM, where it also runs RustDesk), use `--skip-docker`.
Otherwise the script removes packages that conflict with Docker CE and reinstalls it. With
`--skip-docker` it does not touch Docker and does **not** add you to the `docker` group: check
`id -nG | grep -w docker`, and if needed run `sudo usermod -aG docker $USER` and log in again.

Then:

```bash
newgrp docker                                   # or log out and back in
curl -fsSL https://claude.ai/install.sh | bash  # Claude Code on the VM
```

### SSH access from the PC

The deploy script uses key-based SSH. On the PC (PowerShell):

```powershell
ssh-keygen -t ed25519                     # only if you have no key yet
type $env:USERPROFILE\.ssh\id_ed25519.pub | ssh <user>@<vm-host> "mkdir -p ~/.ssh && chmod 700 ~/.ssh && cat >> ~/.ssh/authorized_keys && chmod 600 ~/.ssh/authorized_keys"
ssh <user>@<vm-host> "echo ok"            # must not ask for a password
```

Optional, so you can type `-VmHost zgz-vm` without `-VmUser`: add to `%USERPROFILE%\.ssh\config`

```
Host zgz-vm
    HostName <vm-ip-or-name>
    User <user>
    IdentityFile ~/.ssh/id_ed25519
```

---

## 2. Run the dev stack (VM)

```bash
cd ~/ZombieGrandZ && git pull
cd infra
docker compose config --quiet        # validates docker-compose.yml + .env
docker compose up -d --build         # postgres (18), api (built from backend/), proxy (Caddy),
                                     # + gameserver-1 when COMPOSE_PROFILES=gameserver (section 6)
docker compose ps                    # postgres, api, gameserver-1 "(healthy)", proxy "Up" (no healthcheck)
docker compose logs -f api           # follow the API log
curl -fsS http://localhost:8000/api/health   # through the proxy (PROXY_HTTP_PORT in .env)
curl -fsS https://<PUBLIC_HOST>/api/health   # the TLS site (PUBLIC_HOST, section 2.1)
```

`/api/health` returns 200 when the API and the database are OK, 503 when the API is up but cannot
reach postgres.

Only the proxy publishes ports; `postgres`, `api` and the game servers live on the internal
network. For a database shell: `docker compose exec postgres psql -U zgz -d zgz` (values from `.env`).

| Host port | Container | What | Who may reach it (one.com firewall) |
|---|---|---|---|
| `PROXY_HTTP_PORT` (8000) | proxy :8000 | plain-HTTP dev site (`/api`, `/play/1`, WebGL) | the owner's IP only |
| `PROXY_HTTPS_BIND` (VM: 443) | proxy :443 | HTTPS site `PUBLIC_HOST` | everyone |
| `PROXY_ACME_BIND` (VM: 80) | proxy :80 | Let's Encrypt HTTP-01 challenge, redirect to HTTPS | everyone |

All three are published on all interfaces on the VM and protected only by the one.com cloud panel
firewall: ufw is inactive, and Docker-published ports bypass ufw anyway, so never rely on ufw.
Port 7770 (game server) is never published. On the PC the defaults put 443 on `127.0.0.1:8443` and
80 on a random `127.0.0.1` port, so nothing new is reachable from the network.

Stop without losing data: `docker compose down` (the bots need `docker compose stop bots` or
`docker compose --profile '*' down`, see section 6). **Never** `docker compose down -v`: `-v` deletes
the Postgres volume. Destructive actions need Sam's explicit OK (see `CLAUDE.md`).

Offline on the PC: Docker Desktop can run the same stack (`cd infra; docker compose up -d --build`)
after you create `infra/.env` from `.env.example` by hand (`copy .env.example .env`, then
replace the `change-me-*` values). An `.env` made from the Phase 0 example still has
`PUBLIC_HOST=game.example.com` and `ACME_EMAIL=admin@example.com`: empty `PUBLIC_HOST` (`ACME_EMAIL` is no longer used), or Caddy
keeps trying (and failing) to get a Let's Encrypt certificate for game.example.com. Leave `PUBLIC_HOST`, `PROXY_HTTPS_BIND`,
`PROXY_ACME_BIND` and `COMPOSE_PROFILES` empty there: the TLS site then becomes
`https://zgz.localhost:8443/` with a certificate from Caddy's own local CA (the browser warns;
there is no Let's Encrypt traffic from the PC).

### 2.1 TLS on the VM (Let's Encrypt, sslip.io)

The VM has no domain of its own, so it uses the free wildcard DNS name `<vm-ip-with-dashes>.sslip.io`
(for example `203-0-113-10.sslip.io` resolves to 203.0.113.10 by itself; this README calls it `<PUBLIC_HOST>`). Caddy gets a Let's Encrypt certificate for it
automatically and renews it; certificates live in the `caddy-data` volume (never delete it, or the
next start hits Let's Encrypt rate limits).

1. one.com cloud panel firewall: allow TCP **80 and 443 from everyone** (Let's Encrypt validates
   over port 80; players use 443). Keep 8000 restricted to the owner's IP. Do not open 7770/7771.
2. In `~/ZombieGrandZ/infra/.env` on the VM (an existing `.env` is never rewritten by
   `setup-vm.sh`, so set these by hand, replacing the Phase 0 placeholder `game.example.com` and deleting the
   unused `ACME_EMAIL` line; keep a single line per variable):

   ```
   PUBLIC_HOST=<vm-ip-with-dashes>.sslip.io
   PROXY_HTTPS_BIND=443
   PROXY_ACME_BIND=80
   ```

3. `cd ~/ZombieGrandZ/infra && docker compose up -d proxy`, then watch
   `docker compose logs -f proxy` for `certificate obtained successfully`.
4. `curl -fsS https://<PUBLIC_HOST>/api/health` and open `https://<PUBLIC_HOST>/`.
   The WebGL client connects to `wss://<PUBLIC_HOST>/play/1`, which Caddy forwards to
   `gameserver-1:7770`.

If the certificate fails: check that 80 is open to everyone (`curl -I http://<PUBLIC_HOST>/`
from outside must answer with a redirect) and the proxy log. Caddy retries by itself with back-off.

### 2.2 Content publishing (admin token)

The Weapon Creator publishes content with `POST /api/admin/content/weapons` (ADR 005 W15). It needs
`CONTENT_ADMIN_TOKEN` from `infra/.env`. The public HTTPS site answers 404 for `/api/admin`, so the
editor goes through an SSH tunnel to the `:8000` site.

1. A new `.env` from `setup-vm.sh` already has a random token. An older one needs the line added once,
   on the VM (it prints nothing):

   ```bash
   cd ~/ZombieGrandZ/infra
   grep -q '^CONTENT_ADMIN_TOKEN=' .env || printf '\nCONTENT_ADMIN_TOKEN=%s\n' "$(openssl rand -hex 32)" >> .env
   ```

2. Recreate the proxy first (so the public site blocks `/api/admin`), then the API:

   ```bash
   docker compose up -d --no-deps --force-recreate proxy
   docker compose up -d --build api
   curl -s -o /dev/null -w '%{http_code}\n' -X POST https://<PUBLIC_HOST>/api/admin/content/weapons   # 404
   curl -s -o /dev/null -w '%{http_code}\n' --path-as-is -X POST 'https://<PUBLIC_HOST>/api/x%2Fy/../admin/content/weapons'   # 404; 401 = the API does not see X-Public-Site
   curl -s -o /dev/null -w '%{http_code}\n' -X POST http://localhost:8000/api/admin/content/weapons    # 401; 503 = no usable token
   ```

3. On the PC, open the tunnel in PowerShell: `ssh -N -L 8001:localhost:8000 <user>@<vm-host>`. The API
   base URL is then `http://localhost:8001`. Give the Weapon Creator the token from `infra/.env`
   (editor preferences or an environment variable), never in a file under `client/Assets/`, a chat or a log.

Without a token, or with the `change-me` placeholder, the API works but publishing answers 503. To
replace the token, change the line in `.env` and run `docker compose up -d api`.
The published versions, with their notes and `publishedBy` name, are readable by everyone at
`/api/content/versions`: use a nickname there, not an e-mail address.

### 2.3 Developer dashboard (ADR 022)

A read-only page inside the API: game servers and their runs, players, items and their history, refused
save batches, the moderation log, content versions and table sizes. It changes nothing; bans, mutes and
roles stay the commands in "Admins, bans and mutes", which the page shows ready to copy.

1. A new `.env` from `setup-vm.sh` already has `OPS_TOKEN`. An older one needs the line added once, on the
   VM (it prints nothing), and the API restarted:

   ```bash
   cd ~/ZombieGrandZ/infra
   grep -q '^OPS_TOKEN=' .env || printf '\nOPS_TOKEN=%s\n' "$(openssl rand -hex 32)" >> .env
   bash scripts/backup-db.sh             # live data: back up before every API release
   docker compose up -d --build api      # the dashboard is part of the API image
   curl -s -o /dev/null -w '%{http_code}\n' https://<PUBLIC_HOST>/api/admin/ops                    # 404
   curl -s -o /dev/null -w '%{http_code}\n' http://localhost:8000/api/admin/ops/data/overview      # 401; 503 = no usable key
   ```

2. On the PC, open the tunnel in PowerShell: `ssh -N -L 8001:localhost:8000 <user>@<vm-host>`, then open
   `http://localhost:8001/api/admin/ops` in a browser.

3. Paste the key when the page asks. Read it on the VM with `grep '^OPS_TOKEN=' ~/ZombieGrandZ/infra/.env`, in
   your own SSH window, never in a chat or a log. The browser keeps it in that tab only.

The key must differ from the other three secrets, or the dashboard answers 503 (and so does the other
route group). Each dashboard change is an API release: a restart stalls joins for a few seconds, so
deploy it when nobody plays.

### 2.4 Server snapshot, alerts and the weekly restore test (ADR 022 phase 2)

The dashboard's "Server" page and its alerts read two files in `infra/ops-host/`, which the API sees
read-only: `host.json` (disk, memory, containers, releases, backups and each game server's newest stats
line, written every minute by `scripts/ops-snapshot.sh`) and `restore-test.json` (the weekly test of the
newest backup by `scripts/restore-test.sh`, into a scratch database that is dropped again).

1. Install both cron jobs once (re-runnable; keeps every other cron line, and leaves a job you commented out
   paused). `setup-vm.sh` also checks its base packages first, so it asks for your sudo password:

   ```bash
   cd ~/ZombieGrandZ/infra
   bash scripts/setup-vm.sh --skip-docker --skip-dotnet --ops-cron
   bash scripts/ops-snapshot.sh && ls -l ops-host/     # host.json, written now
   bash scripts/restore-test.sh                        # the first restore test by hand (a minute or two)
   ```

   Their output goes to `~/backups/zombiegrandz/ops-snapshot.log` and `restore-test.log`.
   `bash scripts/ops-snapshot.sh --print` shows the file without writing it.

2. Alerts are shown on the overview and the server page either way. To also get them on your phone, put an
   https URL that takes a POST into `.env` and restart the API (`docker compose up -d api`):

   ```bash
   ALERT_WEBHOOK_URL=https://...     # a Discord or Slack webhook, or an ntfy topic; a secret, never in git
   ALERT_WEBHOOK_FORMAT=discord      # text (ntfy, the default), discord or slack
   ```

   The API checks every minute and posts once when a problem starts and once when it is solved, only the
   titles (never a player's name). Nothing is sent while the API itself is down: for that, point an uptime
   service at `https://<PUBLIC_HOST>/api/health`.
   A game server that crashed and was started again is told once per server and hour, and never as solved. Crashes
   without players are seen by `ops-snapshot.sh`, so the VM needs its newest version (`git pull`).

### WebGL client through the proxy

The proxy serves the WebGL build at `/` (with the `Content-Encoding: br` headers Unity's Brotli
build needs). Build it with **Tools → Build → WebGL**, then:

- **PC:** set `WEBGL_BUILD_DIR=../client/Builds/WebGL` in `infra/.env`, `docker compose up -d`, and
  open `http://localhost:8000/`.
- **VM:** from the repo root on the PC, in PowerShell, then open `https://<PUBLIC_HOST>/` (section 2.1):

  ```powershell
  .\infra\scripts\deploy-web.ps1 -VmHost <vm-host> -VmUser <user> -DryRun     # checks the build, touches nothing
  .\infra\scripts\deploy-web.ps1 -VmHost <vm-host> -VmUser <user>
  .\infra\scripts\deploy-web.ps1 -VmHost <vm-host> -VmUser <user> -Status
  .\infra\scripts\deploy-web.ps1 -VmHost <vm-host> -VmUser <user> -Rollback   # the page before; again: forward
  ```

  **Page and game server go together**: deploy both, or roll both back. The other parameters are those of `deploy-gameserver.ps1` (section 3).
  Brotli only works over HTTPS or on localhost, so the plain-HTTP site on 8000 needs an SSH tunnel
  from another machine. Open the tunnel **in PowerShell
  on the PC, never in a VM shell**: `ssh -N -L 8001:localhost:8000 <user>@<vm-host>`, then open
  `http://localhost:8001/` (local port 8001, because 8000 may be taken by the PC's own Docker
  Desktop stack). Started inside a VM shell, a tunnel does nothing useful, and with local port 8000
  (`-L 8000:…`) it takes the proxy's port so the proxy cannot start.

What `deploy-web.ps1` does:

1. On the PC: the build must have `index.html`, the four files in `Build/` that it asks for, `TemplateData/` and `licenses/` (the FishNet
   NOTICE and the Bayou/SimpleWebTransport licences must ship with the public build).
2. It uploads to `infra/webgl-builds/`, beside the live page and never into it, and unpacks to `webgl-builds/<UTC time>`. The checksum of every
   file is compared with the PC. A connection that breaks off changes nothing online.
3. A page that somebody copied into `infra/webgl` by hand is kept as a release first, so the first rollback works too.
4. It makes a copy ready and moves it into `infra/webgl` with renames, `index.html` last. Old and new are mixed for a few milliseconds. The
   folder itself stays, because the proxy has it mounted; so does `.gitkeep`, and any other name that begins with a dot.
5. It keeps the newest `-Keep` (3) releases, and always the one online and the one before.

If the VM loses power in just those milliseconds, `webgl-builds/.switching` is left and `-Status` says so. The next deploy or rollback finishes it, or
by hand `bash infra/scripts/web-release.sh prepare`. The script refuses when `WEBGL_BUILD_DIR` in `infra/.env` is not `./webgl`.

**Never copy a build straight into `infra/webgl` with `scp`:** every file is online while it is still being written, and a broken connection leaves a page
that does not start. The file names are the same in every build, so browsers ask with the ETag whether their copy is current; Caddy makes it from the
date and the size of the file. The script gives the files new dates, so it also works with a proxy that still runs with a Caddyfile from before 2026-12-24.

---

## 3. Deploy a game-server build (PC -> VM)

1. In Unity: `Tools > Build > Linux Server` (writes `client/Builds/LinuxServer/`, containing
   `GameServer.x86_64`, `GameServer_Data/`, `UnityPlayer.so`; the name is fixed in `BuildTools.cs`
   because infra starts that file).
2. From the repo root on the PC, in PowerShell:

```powershell
# see what would happen, touch nothing
.\infra\scripts\deploy-gameserver.ps1 -VmHost <vm-host> -VmUser <user> -DryRun

# deploy
.\infra\scripts\deploy-gameserver.ps1 -VmHost <vm-host> -VmUser <user>

# what is deployed
.\infra\scripts\deploy-gameserver.ps1 -VmHost <vm-host> -VmUser <user> -Status

# back to the previous build (run it again to roll forward)
.\infra\scripts\deploy-gameserver.ps1 -VmHost <vm-host> -VmUser <user> -Rollback
```

If script execution is blocked: `powershell -ExecutionPolicy Bypass -File .\infra\scripts\deploy-gameserver.ps1 ...`

Parameters: `-VmHost` (required), `-VmUser`, `-SshPort` (22), `-SshKey <file>`,
`-RemoteRepoPath` (`~/ZombieGrandZ`), `-BuildPath` (`client/Builds/LinuxServer`),
`-ExecutableName` (default: the only `*.x86_64` in the build), `-Keep` (3), `-DryRun` / `-WhatIf`.

What a deploy does:

1. Checks the build folder, the `*.x86_64` executable and its `_Data` folder.
2. `ssh ... prepare`: checks the repo path on the VM, creates `infra/gameserver/builds/`, checks free disk space.
3. `tar.exe -czf %TEMP%\gameserver-<UTC yyyyMMdd-HHmmss>.tar.gz -C <build> .`
4. `scp` the archive to `infra/gameserver/builds/.upload-<id>.tar.gz`.
5. `ssh ... activate`:
   - extracts into `builds/.incoming-<id>`, then renames it to `builds/<id>` (never half-extracted),
   - `chmod +x` the executable, writes `builds/<id>/.release` (id, executable, time, user),
   - `previous` -> old `current`, then `current` -> `<id>` (each via `ln -sfn` to a temp link + `mv -T`, atomic),
   - deletes the oldest release folders beyond `-Keep`, never `current` or `previous`,
   - deletes leftovers of earlier failed deploys older than 60 minutes (`.upload-*.tar.gz`
     after an scp that was cut off or an activate that never connected, `.incoming-*`);
     `prepare` does the same, so they cannot pile up,
   - recreates every **running** `gameserver*` and `bots` compose service with
     `docker compose up -d --no-deps --force-recreate` (a bind-mounted symlink is resolved
     when a container is created, so a plain `restart` would keep the old build).
     If none is running it prints how to start them and exits 0 (first deploy: section 6).
     While they are stopped, their names are in `builds/.restart-pending`. If the start fails (it is tried twice) or the VM
     goes down just then, the script ends with "THE GAME SERVER IS OFF", and the next deploy, `-Rollback`, `restart` or
     `after-boot` starts them. A server that you stopped yourself stays stopped.
6. Deletes the local archive.

Every ssh/scp/tar call is checked; any failure stops the script with exit code 1.
The VM half (`gameserver-release.sh` with `release-common.sh`) is sent from the PC inside the ssh command, so the VM
does not need a `git pull` for deploy changes to take effect.
A deploy takes a lock on the VM (`builds/.deploy.lock`), so two deploys cannot overlap.

Layout on the VM (git-ignored):

```
infra/gameserver/builds/
  20261213-101500/      previous build
  20261213-114200/      newest build
  current  -> 20261213-114200
  previous -> 20261213-101500
```

On the VM directly:

```bash
bash ~/ZombieGrandZ/infra/scripts/gameserver-release.sh status
bash ~/ZombieGrandZ/infra/scripts/gameserver-release.sh rollback
bash ~/ZombieGrandZ/infra/scripts/gameserver-release.sh restart
```

---

## 4. Database backups (VM)

```bash
bash ~/ZombieGrandZ/infra/scripts/backup-db.sh                     # keep newest 14
bash ~/ZombieGrandZ/infra/scripts/backup-db.sh --keep 30
bash ~/ZombieGrandZ/infra/scripts/backup-db.sh --tag pre-migration  # label in the file name
```

- Runs `pg_dump` inside the `postgres` service (`docker compose exec -T postgres ...`) with
  that container's `POSTGRES_USER` / `POSTGRES_DB`, so no password is needed on the host.
- Writes `~/backups/zombiegrandz/zgz-<db>-<UTC yyyymmddThhmmssZ>[-<tag>].sql.gz` (folder mode 700,
  file mode 600). Override with `--dir` or `BACKUP_DIR`. Backups live **outside** the git checkout.
- The dump is written to `.partial`, checked with `gzip -t` and for pg_dump's completion
  marker, and only then renamed. A failed run leaves no file and deletes nothing.
- Rotation keeps the newest `--keep` (or `BACKUP_KEEP`, default 14) files of this database and
  only ever deletes files that match `zgz-<db>-<timestamp>*.sql.gz`.

Options: `--keep N`, `--tag TAG` (a-z, 0-9, '-'), `--dir DIR`, `--compose-dir DIR`,
`--service NAME`. See `--help`.

Nightly at 03:30 (installed by `setup-vm.sh --backup-cron`, or by hand with `crontab -e`):

```
30 3 * * * bash /home/<user>/ZombieGrandZ/infra/scripts/backup-db.sh >> $HOME/backups/zombiegrandz/backup.log 2>&1
```

The line uses `bash` on purpose: the scripts do not rely on the executable bit (see the top of
this file). Re-running `setup-vm.sh --backup-cron` replaces an older line for this script.
If you add the line by hand, run `mkdir -p ~/backups/zombiegrandz` first: the log redirect needs
the folder before the script runs.

Copy the backup folder off the VM regularly (e.g. from the PC:
`scp <user>@<vm-host>:backups/zombiegrandz/*.sql.gz D:\Backups\zgz\`); a backup on the same disk
does not survive losing the VM.

## 5. Restore (VM)

Always test first. Without `--confirm` the real database is never touched:

```bash
# restore test: newest backup of the compose database -> scratch DB zgz_restore_scratch,
# sanity summary, drop scratch. 'latest' only considers zgz-<POSTGRES_DB>-<timestamp>*.sql.gz
# (newest by the timestamp in the name), never dumps of another database.
bash ~/ZombieGrandZ/infra/scripts/restore-db.sh latest

# a specific file, keep the scratch DB to look around in it
bash ~/ZombieGrandZ/infra/scripts/restore-db.sh ~/backups/zombiegrandz/zgz-<db>-<stamp>.sql.gz --keep-scratch
docker compose -f ~/ZombieGrandZ/infra/docker-compose.yml exec postgres psql -U <POSTGRES_USER> -d zgz_restore_scratch
```

Replace the real database (needs Sam's OK):

```bash
bash ~/ZombieGrandZ/infra/scripts/restore-db.sh latest --confirm
```

With `--confirm` it restores into the scratch database and runs the checks exactly as above,
then stops `api` (started again afterwards, also on failure), and in one transaction renames
the real database to `<db>_prerestore_<UTC timestamp>` and the scratch database to the real
name. Nothing is deleted: when you are sure, drop the old copy yourself
(`cd ~/ZombieGrandZ/infra && docker compose exec postgres dropdb -U <POSTGRES_USER> <db>_prerestore_<stamp>`).

Options: `--scratch-db NAME` (must contain `scratch` or `restore`), `--keep-scratch`, `--dir`,
`--compose-dir`, `--service`, `--api-service`.

---

## 6. Game server and bots (VM)

`gameserver-1` runs the deployed Linux Dedicated Server build (`builds/current/GameServer.x86_64`,
mounted read-only) in the `zgz-gameserver:dev` image (`gameserver/Dockerfile`: ubuntu:24.04,
non-root user). It starts as
`GameServer.x86_64 -batchmode -nographics -logFile - -server -port 7770 -serverId 1 -dummies <n> -statsInterval <s>`
(`gameserver/entrypoint.sh`; the values come from `GAMESERVER_*` in `.env`). Players reach it only
through the proxy at `/play/1` (`wss://<PUBLIC_HOST>/play/1`); 7770 is not published.

Both game-server services are behind compose profiles, so the PC and CI never need a build:

- `gameserver` profile: `gameserver-1`. Set `COMPOSE_PROFILES=gameserver` in the VM's `infra/.env`
  **after the first deploy**, so every `docker compose up -d` keeps it running. After a VM reboot Docker starts it again
  (`restart: unless-stopped`), unless it was stopped by a command before: see "Before a reboot".
- `bots` profile: `bots` (and `gameserver-1`). Only started by hand.

First start (once):

```bash
# 1. on the PC: deploy a build (section 3), then on the VM:
cd ~/ZombieGrandZ/infra
echo 'COMPOSE_PROFILES=gameserver' >> .env      # or edit the existing COMPOSE_PROFILES= line
docker compose up -d --build gameserver-1       # builds zgz-gameserver:dev, starts the server
docker compose ps gameserver-1                  # "(healthy)" once it listens on 7770 (start-up up to ~60 s)
```

Without a deployed build the container cannot be created:
`bind source path does not exist: .../infra/gameserver/builds/current`. Deploy first. If `current`
exists but holds no usable `GameServer.x86_64`, the container log says so and the container keeps
restarting until a good build is deployed.

Every later deploy (`deploy-gameserver.ps1`) or rollback recreates the running `gameserver-1` and
`bots` containers by itself. After changing files in `infra/gameserver/` rebuild the image:
`docker compose up -d --build gameserver-1`.

### Before a reboot

At a reboot, and when Docker itself is restarted, Docker stops all containers at once. The game server then finds no API to
store its last state in: players come back as they were up to a minute before, and item changes of the last second are missing.
`depends_on` does not help, it only counts for `docker compose stop` and `down`. So the game server has to stop first. Install this once
(re-runnable; it does not touch a running game server):

```bash
cd ~/ZombieGrandZ && git pull && cd infra
bash scripts/setup-vm.sh --skip-docker --skip-dotnet --reboot-service
systemctl status zgz-gameserver-reboot      # "active (exited)" is right
journalctl -u zgz-gameserver-reboot         # what it stopped and started
```

From then on `sudo reboot`, a shutdown and an update of Docker stop the running `gameserver*` services first, while API and database
still run, and start exactly those again afterwards, once the API is healthy. A server that you had stopped stays stopped; bots
are never started. The unit is `/etc/systemd/system/zgz-gameserver-reboot.service`; to remove it: `sudo systemctl disable` it (without `--now`,
which would stop the game server) and delete the file. It cannot help against a power cut.

**Without the unit**, type it yourself, also before updates that restart Docker:

```bash
bash scripts/gameserver-release.sh before-reboot
sudo reboot
# log in again; Docker does NOT start a server that was stopped by a command:
bash scripts/gameserver-release.sh after-boot
```

### Saved characters

With `GAMESERVER_API_URL=http://api:8080` in `.env` the server saves characters through the API (ADR 011), and players
need an account. `JWT_SECRET` and `GAMESERVER_SERVICE_TOKEN` must be real random values (`openssl rand -hex 32`, all
different), else the server does not start. Back up the database first (section 4), then
`docker compose up -d api gameserver-1`. The log shows `[Save]` lines: the run it registered, and everything that fails.

- The server lets nobody in while the API does not answer, and the players in it play on. It sends what it kept as soon
  as the API is back.
- When the API refuses its run it sends everybody away and exits; the container starts it again.
- `docker compose stop gameserver-1` saves everybody first (up to 8 s of the 15 s it has). `kill` does not: then
  characters come back as they were up to a minute before, with every item as it was about a second before.
- Empty the variable again to play without accounts. The stored characters stay.
- `STASH_SLOTS` (default 200) must be 1 to 254, else the API does not start and its log says why.

### Rolling the API back

An older API may not know every kind of item change the running game servers send (for example `trade`, ADR 021).
It would refuse their next batch, and a refused batch stops a game server on purpose. So, in `infra/`:

1. Stop the game servers cleanly first, so they send their last batch to the API that still takes it:
   `docker compose stop gameserver-1` (never `kill`).
2. Back up the database (section 4).
3. Roll the API back: check out the older commit, then `docker compose up -d --build api`, and
   `curl -fsS http://localhost:8000/api/health`.
4. Start the game servers again: `docker compose up -d gameserver-1`. A new run asks the API what it takes, and
   trading stays off until an API that knows it is back.

**To an API from before the parts on weapons (ADR 034, migration `WeaponParts`): roll the game server back too**, in
step 4, to a release of the same time (`deploy-gameserver.ps1 -Rollback` for the last one). The newer game server names
the parts in every item change, and an older API refuses fields it does not know, so nothing would be saved. The
database keeps its new columns: never undo a migration. **A character that owns a part**, on a weapon or
in the backpack, cannot join while the older pair runs, because that game server does not know the item: nothing is lost,
but such a player waits until the newer version is back. So look for a fault early, or go forward instead of back.

**To an API from before mission progress (ADR 039):** nothing more than the steps above. The game server stops sending
missions after the first answer of the older API. Players keep what was saved before; steps done meanwhile are not saved.

A running game server also reads the list in every journal answer, so an API rolled back under it turns trading off at
its next stored batch. Only trades still waiting in its queue would be refused, which is why step 1 comes first.

### Admins, bans and mutes

Who may use the admin panel (ADR 017), and bans and mutes for who is not in the game (ADR 019). Run in `infra/`:

```bash
docker compose exec api dotnet Api.dll role <account name> admin
docker compose exec api dotnet Api.dll role <account name> player
docker compose exec api dotnet Api.dll ban <account or character> <minutes> <reason>
docker compose exec api dotnet Api.dll unban <account or character>
docker compose exec api dotnet Api.dll mute <account or character> <minutes> <reason>
docker compose exec api dotnet Api.dll unmute <account or character>
```

- The account name is what somebody logs in with. If a name is one player's account and another player's
  character, the command refuses and says what to write instead (`account:Name` or `character:Name`).
- The last line says which account it was, with its characters. Each change is in the table `moderation_log`.
- Players of a run before a server restart can only be banned or muted with these commands. Ending is easier: an admin in
  the game sees every ban and mute that still lasts, and can end each of them there (ADR 045). A mute or ban of a player
  who is in the game reaches the game server within about 2 seconds.
- Admins cannot be banned or muted: take the role away first.
- Optional settings: `FRIEND_REQUESTS_PER_MINUTE` (default 20), `NEW_ACCOUNTS_PER_HOUR` (accounts really made per address, default 10) and
  `NEW_ACCOUNT_FAILED_TRIES_PER_HOUR` (tries beyond them, default 60). After a change: `docker compose up -d api`.
- Deploy order for party and social changes: API first, then game server and WebGL build together.

### Places, the invite code and the flood guard

- `GAMESERVER_MAX_PLAYERS` (24; 0 = no limit): how many may play at the same time. Admins, and players whose body still
  stands, always get in. More bots than that need a larger number.
- `GAMESERVER_CONTENT_VERSION` (0 = the weapon numbers of the build, a number = that published version, `latest`; ADR 040).
  With a version the game server opens its port only once the API gave it that version (normally within 2 s of its start).
  Without an answer it waits 3 minutes, then plays with the numbers of its build: look for `[Content]` in its log.
  With `latest` every restart takes whatever was published last. The admin panel's page "Weapons" (ADR 045) needs `latest`:
  it publishes, counts down and restarts the server by itself. With a number that page only shows why it cannot.
- `REGISTRATION_CODE`: with one, only people who have it can make an account. Players who have an account do not notice.
  Change it to stop people who know it.
- After a change: `docker compose up -d api` and `docker compose --profile gameserver up -d gameserver-1`.
- `[Guard]` lines in the game server's log say who was cut off or refused and why. To loosen a limit:
  `GAMESERVER_ARGS="-guardMessages 600"`; 0 switches it off.
- Weather (ADR 044): `GAMESERVER_WEATHER` in `.env`. `off` (default) = always clear and admins cannot change it, `auto` = by the
  map's plan, or one kind (`overcast`, `mist`, `rain`, `storm`, `snow`) that stays; an unknown word = off.
  `GAMESERVER_WEATHER_PROFILE` chooses the plan: `usual`, `calm`, `stormy`, `winter`.
- Time of day (ADR 048): `GAMESERVER_TIME`. `off` (default) = the map's own evening for ever and admins cannot change it, `auto` =
  days and nights, or a time that stands still (`21:30`). `GAMESERVER_DAY_MINUTES` (60) and `GAMESERVER_NIGHT_MINUTES` (20) are real
  minutes, `GAMESERVER_NIGHT_LIGHT` (100) is in percent. What an admin changes in the game lasts until the next restart. After a change: `docker compose up -d gameserver-1`.
- Where alerts go is `ALERT_WEBHOOK_URL`: the owner enters it on the VM.

### Logs and stats lines

```bash
docker compose logs -f --tail 100 gameserver-1                         # everything (Unity log on stdout)
docker compose logs -f --no-log-prefix gameserver-1 | grep --line-buffered -F '{"'   # only the JSON stats lines
```

Every `GAMESERVER_STATS_INTERVAL` seconds (default 5) the server writes one JSON line: players,
dummies, tick time p50/p99/max (ms), ticks per second (target 30), bytes in/out per second (total
and per client), GC allocations and memory. For a load test set `GAMESERVER_DUMMIES=50` (or more) in
`.env`, or `GAMESERVER_ZOMBIES=150` for zombies, and run `docker compose up -d gameserver-1` to apply it. `GAMESERVER_ARGS` is appended after
the defaults and the last occurrence of a flag wins (e.g. `GAMESERVER_ARGS=-statsInterval 1`).
The container log is rotated (5 x 20 MB). With 20 players that is a few hours. Packed copies of the logs of `gameserver-1`, `api` and `proxy`, every three hours, kept 14 days in `~/logs/zombiegrandz` (install once, re-runnable):

```bash
bash scripts/setup-vm.sh --skip-docker --skip-dotnet --logs-cron
bash scripts/keep-logs.sh                                             # now, by hand
zcat ~/logs/zombiegrandz/zgz-gameserver-1-*.log.gz | grep '\[Guard\]'
```

A deploy stops the game server, packs its log and then makes the new container, because the container goes with its log. Any other command that recreates the container (`up -d` after a change of `.env`) does not: `docker compose stop gameserver-1` and `keep-logs.sh` before it. In `keep-logs.log`, "Docker had thrown it away" means: run it more often; "made anew" means that a container was replaced without this. The folder stays below 1 GB (the oldest go), and with less than 2 GB free on the disk nothing is packed. The copies hold players' addresses and places; only this user can read them.

### Bots (load test)

```bash
cd ~/ZombieGrandZ/infra
docker compose up -d bots                      # BOT_COUNT bots against ws://gameserver-1:7770
BOT_COUNT=10 docker compose up -d bots         # one-off count (or set BOT_COUNT in .env)
docker compose logs -f bots                    # every line is prefixed [bot-01], [bot-02], ...
docker compose stop bots                       # stop them (they are not restarted after a reboot)
docker compose rm -sf bots                     # stop and remove the container
```

- All bots run in one container (`gameserver/run-bots.sh`), each as its own Unity process started
  with `-bot -connect $BOT_CONNECT` and then `BOT_ARGS` (a flag repeated in `BOT_ARGS` wins). The first `BOT_STRAFE_COUNT` bots also get
  `-strafe` (5 m/s strafing targets for the hit-validation test).
- A bot process that exits is restarted after 5 s (doubling to 60 s while it keeps failing).
- Each bot is a full Unity player (roughly 100+ MB RAM): watch `docker stats` before raising
  `BOT_COUNT`.
- A plain `docker compose down` does not stop the bots (their profile is not enabled):
  use `docker compose stop bots` first, or `docker compose --profile '*' down`.
- `{n}` in `BOT_ARGS` becomes the bot's number (`-account Bot{n}`). Bots with accounts only in a test
  stack: `docker-compose.test.yml`. The whole evening without Docker, on the PC:
  `tools/alpha-rehearsal.sh` (ADR 043).

### Network conditions (tc netem)

`gameserver-1` has `NET_ADMIN`, so latency/loss can be added to its traffic (bots included,
since they talk to it over the Docker network). `tc` needs root inside the container:

```bash
docker compose exec -u root gameserver-1 tc qdisc add dev eth0 root netem delay 100ms 20ms loss 1%
docker compose exec -u root gameserver-1 tc qdisc show dev eth0
docker compose exec -u root gameserver-1 tc qdisc del dev eth0 root     # back to normal
```

A recreate (deploy, `up -d`) also removes it.

---

## Troubleshooting

| Symptom | Fix |
|---|---|
| `permission denied ... docker.sock` | Log out/in (or `newgrp docker`) after `setup-vm.sh` added you to the `docker` group. |
| Deploy asks for a password | The PC's public key is not in `~/.ssh/authorized_keys` on the VM (section 1). |
| `no infra/ folder in repo path` | Wrong `-RemoteRepoPath`, or the VM has no clone yet. |
| `$'\r': command not found` on the VM | A `.sh` file has CRLF endings: `sed -i 's/\r$//' infra/scripts/*.sh`. |
| `compose service 'postgres' is not running` | `cd ~/ZombieGrandZ/infra && docker compose up -d postgres`. |
| proxy fails with `address already in use` on 8000 | An `ssh -L 8000:…` tunnel started on the VM, or another process, holds the port. Find it with `ss -ltnp \| grep :8000` and close it; run tunnels on the PC. |
| proxy fails with `address already in use` on 80/443 (or 8443 on the PC) | Another web server holds it (`ss -ltnp \| grep -E ':(80\|443) '`). On the PC, set `PROXY_HTTPS_BIND=127.0.0.1:<free port>` in `.env`. |
| `bind source path does not exist: .../gameserver/builds/current` | No game-server build deployed yet: run `deploy-gameserver.ps1` (section 3), then `docker compose up -d gameserver-1`. |
| `wss://.../play/1` gives 502 | `gameserver-1` is not running or not listening yet: `docker compose ps gameserver-1`, `docker compose logs gameserver-1`. |
| "THE GAME SERVER IS OFF" after a deploy | The new container could not start (the message says why, often a full disk). Repair that, then `bash infra/scripts/gameserver-release.sh restart`, or `-Rollback`. |
| The game server is off after a reboot | `bash infra/scripts/gameserver-release.sh status`, then `after-boot`. If nothing was noted: `docker compose up -d gameserver-1`. |
| No certificate, `https://` fails | Section 2.1: 80 must be open to everyone; see `docker compose logs proxy`. |
