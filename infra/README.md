# infra/ - hosting, deploy, backups

Everything server-side runs on one Ubuntu VM (Ubuntu 26.04.1 LTS at one.com) with Docker Compose:
`proxy` (Caddy, the only service with public ports), `api` (ASP.NET Core), `postgres`, and
from Phase 1 the `gameserver-<n>` containers (headless Unity Linux build). Rules are in
[`CLAUDE.md`](CLAUDE.md). The overall plan is in [`../docs/roadmap.md`](../docs/roadmap.md).

| Script | Runs on | What it does |
|---|---|---|
| `scripts/setup-vm.sh` | VM | One-time VM setup: Docker, .NET SDK 10, git, sparse clone, `infra/.env` with generated secrets. Safe to re-run. |
| `scripts/deploy-gameserver.ps1` | PC | Packs `client/Builds/LinuxServer`, uploads it, switches `builds/current`, restarts game servers. Also `-Rollback` and `-Status`. |
| `scripts/gameserver-release.sh` | VM | The VM half of the deploy (sent over ssh by the PS script). Can be run by hand: `status`, `rollback`, `restart`. |
| `scripts/backup-db.sh` | VM | `pg_dump` -> gzip, verified, with rotation by count. Meant for a nightly cron job. |
| `scripts/restore-db.sh` | VM | Restores a dump into a scratch database first; replaces the real database only with `--confirm`. |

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
`--backup-cron`, `--skip-docker`, `--skip-dotnet`. See `bash infra/scripts/setup-vm.sh --help`.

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
docker compose up -d --build         # postgres (18), api (built from backend/), proxy (Caddy)
docker compose ps                    # postgres and api "(healthy)", proxy "Up" (no healthcheck)
docker compose logs -f api           # follow the API log
curl -fsS http://localhost:8000/api/health   # through the proxy (PROXY_HTTP_PORT in .env)
```

`/api/health` returns 200 when the API and the database are OK, 503 when the API is up but cannot
reach postgres.

Only the proxy publishes a port; `postgres` and `api` live on the internal network. For a
database shell: `docker compose exec postgres psql -U zgz -d zgz` (values from `.env`).

The proxy port (8000) is published on all interfaces. It is protected only by the one.com cloud
panel firewall, where it is open to the owner's IP only. ufw is inactive, and Docker-published
ports bypass ufw anyway, so never rely on ufw for it.

Stop without losing data: `docker compose down`. **Never** `docker compose down -v`: `-v` deletes
the Postgres volume. Destructive actions need Sam's explicit OK (see `CLAUDE.md`).

Offline on the PC: Docker Desktop can run the same stack (`cd infra; docker compose up -d --build`)
after you create `infra/.env` from `.env.example` by hand (`copy .env.example .env`, then
replace the `change-me-*` values).

### WebGL client through the proxy

The proxy serves the WebGL build at `/` (with the `Content-Encoding: br` headers Unity's Brotli
build needs). Build it with **Tools → Build → WebGL**, then:

- **PC:** set `WEBGL_BUILD_DIR=../client/Builds/WebGL` in `infra/.env`, `docker compose up -d`, and
  open `http://localhost:8000/`.
- **VM:** the VM has no `client/` folder, so copy the build from the repo root on the PC:
  `scp -r client/Builds/WebGL/index.html client/Builds/WebGL/Build client/Builds/WebGL/TemplateData <user>@<vm-host>:ZombieGrandZ/infra/webgl/`
  (the folder's contents are git-ignored). Brotli only works over HTTPS or on localhost, so from
  another machine it needs the Phase 9 TLS setup or an SSH tunnel. Open the tunnel **in PowerShell
  on the PC, never in a VM shell**: `ssh -N -L 8001:localhost:8000 <user>@<vm-host>`, then open
  `http://localhost:8001/` (local port 8001, because 8000 may be taken by the PC's own Docker
  Desktop stack). Started inside a VM shell, a tunnel does nothing useful, and with local port 8000
  (`-L 8000:…`) it takes the proxy's port so the proxy cannot start.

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
   - recreates every **running** `gameserver*` compose service with
     `docker compose up -d --no-deps --force-recreate` (a bind-mounted symlink is resolved
     when a container is created, so a plain `restart` would keep the old build).
     Until Phase 1 adds those services it prints that and exits 0.
6. Deletes the local archive.

Every ssh/scp/tar call is checked; any failure stops the script with exit code 1.
The VM half (`gameserver-release.sh`) is sent from the PC inside the ssh command, so the VM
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

## Troubleshooting

| Symptom | Fix |
|---|---|
| `permission denied ... docker.sock` | Log out/in (or `newgrp docker`) after `setup-vm.sh` added you to the `docker` group. |
| Deploy asks for a password | The PC's public key is not in `~/.ssh/authorized_keys` on the VM (section 1). |
| `no infra/ folder in repo path` | Wrong `-RemoteRepoPath`, or the VM has no clone yet. |
| `$'\r': command not found` on the VM | A `.sh` file has CRLF endings: `sed -i 's/\r$//' infra/scripts/*.sh`. |
| `compose service 'postgres' is not running` | `cd ~/ZombieGrandZ/infra && docker compose up -d postgres`. |
| proxy fails with `address already in use` on 8000 | An `ssh -L 8000:…` tunnel started on the VM, or another process, holds the port. Find it with `ss -ltnp \| grep :8000` and close it; run tunnels on the PC. |
