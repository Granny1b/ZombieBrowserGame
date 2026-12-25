#!/usr/bin/env bash
# setup-vm.sh - one-time (and safe to re-run) setup of the Linux VM. Ubuntu 24.04 LTS.
#
# Installs Docker Engine + compose plugin (Docker's official apt repo), .NET SDK 10
# (Ubuntu's own archive; falls back to the ppa:dotnet/backports feed), git and a few
# tools; adds you to the docker group; makes the sparse clone of the repo; creates
# infra/.env from infra/.env.example with freshly generated secrets. Never needs Unity.
#
# Run it as your normal user (it uses sudo where needed), not as root:
#
#   curl -fsSLO https://raw.githubusercontent.com/<owner>/<repo>/main/infra/scripts/setup-vm.sh
#   bash setup-vm.sh --repo-url git@github.com:<owner>/<repo>.git
#
# or, once the repo is cloned:   bash ~/ZombieGrandZ/infra/scripts/setup-vm.sh
#
# Options:
#   --repo-url URL         git URL to clone (required only if --dir is not a clone yet)
#   --dir PATH             checkout folder (default: ~/ZombieGrandZ)
#   --branch NAME          branch to check out on first clone (default: the remote's default)
#   --authorized-key KEY   append this SSH public key line (the PC's ~/.ssh/id_ed25519.pub)
#                          to ~/.ssh/authorized_keys if it is not there yet
#   --backup-cron          install a nightly 03:30 cron job for infra/scripts/backup-db.sh
#   --ops-cron             install the developer dashboard's cron jobs (ADR 022): ops-snapshot.sh every
#                          minute, restore-test.sh on Sundays at 04:30
#   --logs-cron            pack the containers' logs away every three hours, keep them 14 days (ADR 043): keep-logs.sh
#   --reboot-service       install a systemd unit that stops the game server before a reboot, while API and database still
#                          run, and starts it again afterwards: gameserver-release.sh before-reboot and after-boot
#   --skip-docker | --skip-dotnet
#   -h | --help

set -euo pipefail

SPARSE_DIRS=(backend infra shared docs .github .config)

log()  { printf '\n\033[1;36m==> %s\033[0m\n' "$*"; }
info() { printf '    %s\n' "$*"; }
warn() { printf '\033[1;33mWARNING:\033[0m %s\n' "$*" >&2; }
die()  { printf '\033[1;31mERROR:\033[0m %s\n' "$*" >&2; exit 1; }

usage() { sed -n '2,30p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; }

REPO_URL=""
CHECKOUT_DIR="$HOME/ZombieGrandZ"
BRANCH=""
AUTHORIZED_KEY=""
BACKUP_CRON=0
OPS_CRON=0
LOGS_CRON=0
REBOOT_SERVICE=0
SKIP_DOCKER=0
SKIP_DOTNET=0
NEED_RELOGIN=0

while [[ $# -gt 0 ]]; do
  case "$1" in
    --repo-url)       [[ $# -ge 2 ]] || die "$1 needs a value"; REPO_URL="$2"; shift 2 ;;
    --dir)            [[ $# -ge 2 ]] || die "$1 needs a value"; CHECKOUT_DIR="$2"; shift 2 ;;
    --branch)         [[ $# -ge 2 ]] || die "$1 needs a value"; BRANCH="$2"; shift 2 ;;
    --authorized-key) [[ $# -ge 2 ]] || die "$1 needs a value"; AUTHORIZED_KEY="$2"; shift 2 ;;
    --backup-cron)    BACKUP_CRON=1; shift ;;
    --ops-cron)       OPS_CRON=1; shift ;;
    --logs-cron)      LOGS_CRON=1; shift ;;
    --reboot-service) REBOOT_SERVICE=1; shift ;;
    --skip-docker)    SKIP_DOCKER=1; shift ;;
    --skip-dotnet)    SKIP_DOTNET=1; shift ;;
    -h|--help)        usage; exit 0 ;;
    *) die "unknown argument: $1 (see --help)" ;;
  esac
done

# shellcheck disable=SC2088  # matching a literal "~/" on purpose
case "$CHECKOUT_DIR" in "~/"*) CHECKOUT_DIR="$HOME/${CHECKOUT_DIR#\~/}" ;; esac

# ------------------------------------------------------------------ preflight
[[ $EUID -ne 0 ]] || die "run this as your normal user (it calls sudo itself), not as root"
command -v sudo >/dev/null 2>&1 || die "sudo is required"
command -v apt-get >/dev/null 2>&1 || die "this script is for Ubuntu (apt-get not found)"

# shellcheck source=/dev/null
. /etc/os-release
if [[ "${ID:-}" != "ubuntu" ]]; then
  die "this script supports Ubuntu only (found ID=${ID:-unknown})"
fi
if [[ "${VERSION_ID:-}" != "24.04" ]]; then
  warn "written for Ubuntu 24.04 LTS, this is ${PRETTY_NAME:-unknown}; continuing"
fi
CODENAME="${UBUNTU_CODENAME:-${VERSION_CODENAME:-}}"
[[ -n "$CODENAME" ]] || die "cannot work out the Ubuntu codename from /etc/os-release"

log "Asking for sudo once up front"
sudo -v

export DEBIAN_FRONTEND=noninteractive
APT_GET=(sudo env DEBIAN_FRONTEND=noninteractive apt-get -y -o Dpkg::Options::=--force-confold)

pkg_installed() { dpkg-query -W -f='${Status}' "$1" 2>/dev/null | grep -q 'install ok installed'; }

generate_env_file() {
  # generate_env_file <.env.example> <.env>
  # Copies the example. Every KEY=value whose key looks like a secret (PASSWORD, SECRET,
  # TOKEN, *_KEY) or whose whole value is a placeholder (change-me, changeme, change-me-db) gets its
  # own fresh random value (openssl rand -hex 32). If a placeholder value belonged to exactly
  # one secret and also appears inside another, non-secret value (e.g. a connection string),
  # it is replaced there with the same new value so the file stays consistent.
  local example="$1" dest="$2" tmp line key value unquoted lc_value new i old
  local -a lines=() generated=()
  local -A is_secret=() ph_count=() ph_new=()
  local placeholder_re='^(change|replace)[-_]?me([-_.][a-z0-9_.-]*)?$'

  while IFS= read -r line || [[ -n "$line" ]]; do
    line="${line%$'\r'}"
    if [[ "$line" =~ ^[[:space:]]*(export[[:space:]]+)?([A-Za-z_][A-Za-z0-9_]*)=(.*)$ ]]; then
      key="${BASH_REMATCH[2]}"
      value="${BASH_REMATCH[3]}"
      unquoted="${value%\"}"; unquoted="${unquoted#\"}"; unquoted="${unquoted%\'}"; unquoted="${unquoted#\'}"
      lc_value="$(printf '%s' "$unquoted" | tr '[:upper:]' '[:lower:]')"
      if [[ "$key" =~ (PASSWORD|SECRET|TOKEN|_KEY$|^KEY$) || "$lc_value" =~ $placeholder_re ]]; then
        new="$(openssl rand -hex 32)"
        line="${key}=${new}"
        generated+=("$key")
        is_secret[${#lines[@]}]=1
        if [[ -n "$unquoted" && "$lc_value" =~ $placeholder_re ]]; then
          ph_count["$unquoted"]=$(( ${ph_count["$unquoted"]:-0} + 1 ))
          ph_new["$unquoted"]="$new"
        fi
      fi
    fi
    lines+=("$line")
  done < "$example"

  for i in "${!lines[@]}"; do
    [[ -z "${is_secret[$i]:-}" ]] || continue
    for old in "${!ph_new[@]}"; do
      [[ "${lines[$i]}" == *"$old"* ]] || continue
      if [[ "${ph_count[$old]}" -eq 1 ]]; then
        lines[i]="${lines[$i]//"$old"/"${ph_new[$old]}"}"
      else
        warn ".env line $((i + 1)) contains placeholder '$old', shared by several secrets; edit it by hand"
      fi
    done
  done

  tmp="$(mktemp "$(dirname "$dest")/.env.tmp.XXXXXX")"
  chmod 600 "$tmp"
  printf '%s\n' "${lines[@]}" > "$tmp"
  mv "$tmp" "$dest"
  info "created $dest (mode 600) from $(basename "$example")"
  if [[ ${#generated[@]} -gt 0 ]]; then
    info "generated random values for: ${generated[*]}"
  fi
  info "review the non-secret values (public host name, Let's Encrypt e-mail, ports) before starting the stack"
}

# ------------------------------------------------------------------ base packages
log "Base packages (git, curl, ca-certificates, gnupg, openssl, util-linux, gzip, cron)"
"${APT_GET[@]}" update
"${APT_GET[@]}" install ca-certificates curl gnupg git openssl util-linux gzip cron
info "git $(git --version | awk '{print $3}')"

# ------------------------------------------------------------------ Docker Engine
if [[ $SKIP_DOCKER -eq 0 ]]; then
  log "Docker Engine + compose plugin (download.docker.com apt repo)"
  conflicting=()
  for p in docker.io docker-doc docker-compose docker-compose-v2 docker-buildx podman-docker containerd runc; do
    if pkg_installed "$p"; then conflicting+=("$p"); fi
  done
  if [[ ${#conflicting[@]} -gt 0 ]]; then
    info "Removing packages that conflict with Docker CE (per Docker's install guide): ${conflicting[*]}"
    "${APT_GET[@]}" remove "${conflicting[@]}"
  fi

  sudo install -m 0755 -d /etc/apt/keyrings
  sudo curl -fsSL https://download.docker.com/linux/ubuntu/gpg -o /etc/apt/keyrings/docker.asc
  sudo chmod a+r /etc/apt/keyrings/docker.asc
  sudo tee /etc/apt/sources.list.d/docker.sources >/dev/null <<EOF
Types: deb
URIs: https://download.docker.com/linux/ubuntu
Suites: ${CODENAME}
Components: stable
Architectures: $(dpkg --print-architecture)
Signed-By: /etc/apt/keyrings/docker.asc
EOF
  # An older one-line .list for the same repo would make apt complain about duplicate sources.
  if [[ -f /etc/apt/sources.list.d/docker.list ]]; then
    sudo mv /etc/apt/sources.list.d/docker.list /etc/apt/sources.list.d/docker.list.disabled
  fi
  "${APT_GET[@]}" update
  "${APT_GET[@]}" install docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
  sudo systemctl enable --now docker.service containerd.service >/dev/null
  info "$(sudo docker --version)"
  info "$(sudo docker compose version)"

  if id -nG "$USER" | tr ' ' '\n' | grep -qx docker; then
    info "$USER is already in the docker group"
  else
    sudo usermod -aG docker "$USER"
    NEED_RELOGIN=1
    info "Added $USER to the docker group (log out and back in for it to apply)"
  fi
else
  info "Skipping Docker (--skip-docker)"
fi

# ------------------------------------------------------------------ .NET SDK 10
if [[ $SKIP_DOTNET -eq 0 ]]; then
  log ".NET SDK 10.0"
  if command -v dotnet >/dev/null 2>&1 && dotnet --list-sdks 2>/dev/null | grep -q '^10\.'; then
    info "already installed: $(dotnet --list-sdks | grep '^10\.' | head -n1)"
  else
    if [[ -n "$(compgen -G '/etc/apt/sources.list.d/microsoft-prod*' || true)" ]]; then
      warn "packages.microsoft.com is configured; Microsoft no longer ships .NET there for Ubuntu 24.04,"
      warn "and mixing feeds breaks dotnet. See https://learn.microsoft.com/dotnet/core/install/linux-package-mixup"
    fi
    # Ubuntu 24.04 ships dotnet-sdk-10.0 in its own archive (noble-updates). Older point
    # releases may not have it yet: then use the Ubuntu .NET backports PPA, as Microsoft documents.
    candidate="$(apt-cache policy dotnet-sdk-10.0 2>/dev/null | awk '/Candidate:/ {print $2}')"
    if [[ -z "$candidate" || "$candidate" == "(none)" ]]; then
      info "dotnet-sdk-10.0 is not in the Ubuntu archive here; adding ppa:dotnet/backports"
      "${APT_GET[@]}" install software-properties-common
      sudo add-apt-repository -y ppa:dotnet/backports
      "${APT_GET[@]}" update
    fi
    "${APT_GET[@]}" install dotnet-sdk-10.0
    info "installed: $(dotnet --list-sdks | grep '^10\.' | head -n1)"
  fi
else
  info "Skipping .NET (--skip-dotnet)"
fi

# ------------------------------------------------------------------ sparse clone
log "Repository (sparse checkout: ${SPARSE_DIRS[*]})"
if [[ -d "$CHECKOUT_DIR/.git" || -f "$CHECKOUT_DIR/.git" ]]; then
  info "$CHECKOUT_DIR is already a git checkout; leaving branch and history alone"
  if [[ "$(git -C "$CHECKOUT_DIR" config --bool core.sparseCheckout || echo false)" == "true" ]]; then
    mapfile -t have < <(git -C "$CHECKOUT_DIR" sparse-checkout list 2>/dev/null || true)
    missing=()
    for d in "${SPARSE_DIRS[@]}"; do
      if ! printf '%s\n' "${have[@]}" | grep -qx -- "$d"; then missing+=("$d"); fi
    done
    if [[ ${#missing[@]} -gt 0 ]]; then
      info "adding to sparse checkout: ${missing[*]}"
      git -C "$CHECKOUT_DIR" sparse-checkout add "${missing[@]}"
    else
      info "sparse checkout already covers: ${SPARSE_DIRS[*]}"
    fi
  else
    warn "$CHECKOUT_DIR is a full (non-sparse) checkout; leaving it as it is"
  fi
elif [[ -e "$CHECKOUT_DIR" && -n "$(ls -A "$CHECKOUT_DIR" 2>/dev/null)" ]]; then
  die "$CHECKOUT_DIR exists, is not empty and is not a git checkout; pick another --dir"
else
  [[ -n "$REPO_URL" ]] || die "--repo-url is required for the first clone (e.g. git@github.com:<owner>/<repo>.git)"
  clone_args=(--filter=blob:none --sparse)
  [[ -n "$BRANCH" ]] && clone_args+=(--branch "$BRANCH")
  if ! git clone "${clone_args[@]}" "$REPO_URL" "$CHECKOUT_DIR"; then
    die "git clone failed. For a private GitHub repo over SSH, add this VM's key (ssh-keygen -t ed25519; cat ~/.ssh/id_ed25519.pub) to GitHub first, or use an HTTPS URL with a token."
  fi
  git -C "$CHECKOUT_DIR" sparse-checkout set "${SPARSE_DIRS[@]}"
  info "cloned into $CHECKOUT_DIR"
fi

INFRA_DIR="$CHECKOUT_DIR/infra"
[[ -d "$INFRA_DIR" ]] || die "$INFRA_DIR is missing after the checkout"
# No chmod +x on the scripts here: that would be a local change in the checkout and make
# the next `git pull` fail. Everything (README, cron) runs them through `bash` instead.

# ------------------------------------------------------------------ infra/.env
log "infra/.env"
ENV_FILE="$INFRA_DIR/.env"
ENV_EXAMPLE="$INFRA_DIR/.env.example"
if [[ -f "$ENV_FILE" ]]; then
  info "exists already; not touching it ($ENV_FILE)"
elif [[ ! -f "$ENV_EXAMPLE" ]]; then
  warn "$ENV_EXAMPLE not found; create infra/.env by hand once it exists"
else
  generate_env_file "$ENV_EXAMPLE" "$ENV_FILE"
fi

# ------------------------------------------------------------------ SSH key from the PC
if [[ -n "$AUTHORIZED_KEY" ]]; then
  # shellcheck disable=SC2088  # just a heading
  log "~/.ssh/authorized_keys"
  [[ "$AUTHORIZED_KEY" =~ ^(ssh-(ed25519|rsa)|ecdsa-sha2-nistp(256|384|521)|sk-ssh-ed25519@openssh.com)[[:space:]]+[A-Za-z0-9+/=]+ ]] \
    || die "--authorized-key does not look like an SSH public key line"
  install -d -m 700 "$HOME/.ssh"
  touch "$HOME/.ssh/authorized_keys"
  chmod 600 "$HOME/.ssh/authorized_keys"
  key_body="$(printf '%s' "$AUTHORIZED_KEY" | awk '{print $2}')"
  if grep -qF -- "$key_body" "$HOME/.ssh/authorized_keys"; then
    info "key already present"
  else
    printf '%s\n' "$AUTHORIZED_KEY" >> "$HOME/.ssh/authorized_keys"
    info "key added"
  fi
fi

# ------------------------------------------------------------------ nightly backup cron
if [[ $BACKUP_CRON -eq 1 ]]; then
  log "Nightly database backup (cron, 03:30)"
  # Run through bash so a lost executable bit cannot break the nightly backup.
  cron_line="30 3 * * * bash $INFRA_DIR/scripts/backup-db.sh >> \$HOME/backups/zombiegrandz/backup.log 2>&1"
  mkdir -p "$HOME/backups/zombiegrandz"
  current_cron="$(crontab -l 2>/dev/null || true)"
  if printf '%s\n' "$current_cron" | grep -qxF -- "$cron_line"; then
    info "cron job already installed"
  else
    # Replace any older line for this script (e.g. one without 'bash'), keep everything else.
    other_cron="$(printf '%s\n' "$current_cron" | grep -vF -- "$INFRA_DIR/scripts/backup-db.sh" || true)"
    { [[ -n "$other_cron" ]] && printf '%s\n' "$other_cron"; printf '%s\n' "$cron_line"; } | crontab -
    info "installed: $cron_line"
  fi
fi

# ------------------------------------------------------------------ other cron jobs
install_cron() {
  # Installs each line, in place of an older one for the same script; keeps everything else.
  local line script current_cron new_cron
  current_cron="$(crontab -l 2>/dev/null || true)"
  new_cron="$current_cron"
  for line in "$@"; do
    script="${line#*bash }"
    script="${script%% *}"
    # A commented-out line means the job was paused on purpose: leave it so.
    if printf '%s\n' "$current_cron" | grep -F -- "$script" | grep -q '^[[:space:]]*#'; then
      info "left alone: $script is commented out in the crontab (paused); delete that line to install it again"
      continue
    fi
    new_cron="$(printf '%s\n' "$new_cron" | grep -vF -- "$script" || true)"
    new_cron="${new_cron:+$new_cron$'\n'}$line"
    info "installed: $line"
  done
  printf '%s\n' "$new_cron" | crontab -
}

if [[ $OPS_CRON -eq 1 ]]; then
  log "Developer dashboard (ADR 022): server snapshot every minute, restore test on Sundays 04:30"
  mkdir -p "$HOME/backups/zombiegrandz"
  install_cron \
    "* * * * * bash $INFRA_DIR/scripts/ops-snapshot.sh >> \$HOME/backups/zombiegrandz/ops-snapshot.log 2>&1" \
    "30 4 * * 0 bash $INFRA_DIR/scripts/restore-test.sh >> \$HOME/backups/zombiegrandz/restore-test.log 2>&1"
fi

if [[ $LOGS_CRON -eq 1 ]]; then
  log "Packed copies of the logs (ADR 043), every three hours, kept 14 days"
  # With 20 players Docker keeps about seven hours of the game server's log, so once a night would be too seldom.
  (umask 077 && mkdir -p "$HOME/logs/zombiegrandz")
  install_cron "17 */3 * * * bash $INFRA_DIR/scripts/keep-logs.sh >> \$HOME/logs/zombiegrandz/keep-logs.log 2>&1"
fi

# ------------------------------------------------------------------ planned reboots
if [[ $REBOOT_SERVICE -eq 1 ]]; then
  unit=zgz-gameserver-reboot.service
  log "Everybody is stored before a reboot ($unit)"
  systemctl cat docker.service >/dev/null 2>&1 || die "there is no docker.service on this machine"
  # - After= and Requires=: systemd stops this unit first, and Docker, with the API and the database, only when ExecStop is done.
  #   A restart of Docker (an update) goes the same way, and WantedBy=docker.service brings the unit back with Docker.
  # - "-": a unit whose start failed would not run its ExecStop at the next reboot.
  sudo tee "/etc/systemd/system/$unit" >/dev/null <<EOF
[Unit]
Description=ZombieGrandZ: stop the game server before Docker stops, start it again afterwards
After=docker.service
Requires=docker.service
RequiresMountsFor="$INFRA_DIR"

[Service]
Type=oneshot
RemainAfterExit=yes
User=$USER
ExecStart=-/bin/bash "$INFRA_DIR/scripts/gameserver-release.sh" after-boot
ExecStop=/bin/bash "$INFRA_DIR/scripts/gameserver-release.sh" before-reboot
TimeoutStartSec=15min
TimeoutStopSec=2min

[Install]
WantedBy=multi-user.target docker.service
EOF
  sudo systemctl daemon-reload
  # "start", never "restart": that would stop the game server now.
  sudo systemctl enable "$unit" >/dev/null 2>&1
  sudo systemctl start "$unit"
  info "installed; what it did: journalctl -u $unit"
fi

# ------------------------------------------------------------------ next steps
log "Done. Next steps"
if [[ $NEED_RELOGIN -eq 1 ]]; then
  echo "  0. Log out and back in (or run 'newgrp docker') so the docker group membership applies."
fi
cat <<EOF
  1. Install Claude Code on the VM:
       curl -fsSL https://claude.ai/install.sh | bash
     then run 'claude' inside $CHECKOUT_DIR and log in.
  2. Allow the PC to deploy over SSH. On the PC (PowerShell), if you have no key yet:
       ssh-keygen -t ed25519
     then copy the public key to this VM:
       type \$env:USERPROFILE\\.ssh\\id_ed25519.pub | ssh $USER@<vm-host> "mkdir -p ~/.ssh && chmod 700 ~/.ssh && cat >> ~/.ssh/authorized_keys && chmod 600 ~/.ssh/authorized_keys"
     (or re-run this script with --authorized-key "<contents of id_ed25519.pub>")
  3. Check infra/.env, then start the dev stack:
       cd $INFRA_DIR && docker compose up -d && docker compose ps
  4. Nightly DB backups: re-run with --backup-cron (or see infra/README.md).
  5. Developer dashboard snapshot and weekly restore test: re-run with --ops-cron (infra/README.md 2.4).
  6. Packed copies of the logs, kept 14 days: re-run with --logs-cron.
  7. Store everybody before a reboot: re-run with --reboot-service (infra/README.md section 6).
EOF
