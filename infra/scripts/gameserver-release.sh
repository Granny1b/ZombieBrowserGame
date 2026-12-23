#!/usr/bin/env bash
# gameserver-release.sh - VM side of the game-server deploy.
#
# Manages headless Unity Linux server builds under infra/gameserver/builds/:
#
#   builds/20261213-101500/     one folder per release (UTC timestamp)
#   builds/20261213-114200/
#   builds/current  -> 20261213-114200   (what the gameserver containers mount)
#   builds/previous -> 20261213-101500   (rollback target)
#
# deploy-gameserver.ps1 (on the PC) uploads a .tar.gz and runs this script over
# ssh. You can also run it directly on the VM, e.g. for a rollback or status:
#
#   bash infra/scripts/gameserver-release.sh status
#   bash infra/scripts/gameserver-release.sh rollback
#
# Commands:
#   prepare                                  create builds/ and print BUILDS_DIR=<abs path>
#   activate <archive> <release-id> <exe> <keep>
#                                            extract, switch current/previous, prune, restart
#   rollback                                 swap current <-> previous, restart
#   status                                   show current/previous/releases/game-server services
#   restart                                  recreate running gameserver* (and bots) services only
#
# Options (before the command):
#   --repo <path>   repo root on the VM (default: two levels above this script; '~/' is expanded)

set -euo pipefail

readonly RELEASE_RE='^[0-9]{8}-[0-9]{6}$'
readonly EXE_RE='^[A-Za-z0-9._-]+$'
# Compose services that run the game-server build and are recreated after a deploy/rollback.
readonly GAMESERVER_SERVICES_RE='^(gameserver.*|bots)$'

log()  { printf '[gameserver-release] %s\n' "$*"; }
warn() { printf '[gameserver-release] WARNING: %s\n' "$*" >&2; }
die()  { printf '[gameserver-release] ERROR: %s\n' "$*" >&2; exit 1; }

usage() { sed -n '2,27p' "${BASH_SOURCE[0]}" 2>/dev/null | sed 's/^# \{0,1\}//' || true; }

expand_home() {
  # shellcheck disable=SC2088  # matching a literal "~/" on purpose
  case "$1" in
    "~")   printf '%s\n' "$HOME" ;;
    "~/"*) printf '%s/%s\n' "$HOME" "${1#\~/}" ;;
    *)     printf '%s\n' "$1" ;;
  esac
}

# ---------------------------------------------------------------- arguments
REPO=""
while [[ $# -gt 0 ]]; do
  case "$1" in
    --repo)   [[ $# -ge 2 ]] || die "--repo needs a value"; REPO="$2"; shift 2 ;;
    --repo=*) REPO="${1#--repo=}"; shift ;;
    -h|--help) usage; exit 0 ;;
    --) shift; break ;;
    -*) die "unknown option: $1 (see --help)" ;;
    *) break ;;
  esac
done
[[ $# -ge 1 ]] || { usage; die "missing command"; }
CMD="$1"; shift

if [[ -z "$REPO" ]]; then
  if [[ -f "${BASH_SOURCE[0]}" ]]; then
    REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
  else
    die "--repo is required when the script is not run from a file"
  fi
fi
REPO="$(expand_home "$REPO")"
[[ -d "$REPO/infra" ]] || die "no infra/ folder in repo path '$REPO' (wrong --repo / -RemoteRepoPath? run setup-vm.sh first)"
REPO="$(cd "$REPO" && pwd)"
readonly INFRA="$REPO/infra"
readonly BUILDS="$INFRA/gameserver/builds"

# ---------------------------------------------------------------- helpers
link_target() {
  # Prints the target of builds/<name> if it is a symlink, nothing otherwise.
  local p="$BUILDS/$1"
  if [[ -L "$p" ]]; then readlink "$p"; fi
}

swap_link() {
  # Atomically point builds/<name> at <target> (relative): ln -sfn + mv -T.
  local name="$1" target="$2" tmp
  if [[ -e "$BUILDS/$name" && ! -L "$BUILDS/$name" ]]; then
    die "$BUILDS/$name exists and is not a symlink; move it away by hand first"
  fi
  tmp="$BUILDS/.$name.tmp.$$"
  ln -sfn "$target" "$tmp"
  mv -Tf "$tmp" "$BUILDS/$name"
}

take_lock() {
  command -v flock >/dev/null 2>&1 || die "flock not found (apt-get install util-linux)"
  exec 9>"$BUILDS/.deploy.lock"
  flock -n 9 || die "another deploy/rollback is running on this VM (lock: $BUILDS/.deploy.lock)"
}

find_compose_file() {
  local f
  for f in compose.yaml compose.yml docker-compose.yaml docker-compose.yml; do
    if [[ -f "$INFRA/$f" ]]; then printf '%s\n' "$INFRA/$f"; return 0; fi
  done
  return 1
}

restart_gameservers() {
  # Recreate (not just restart) every *running* gameserver* compose service, and the
  # "bots" service (profile "bots"), which runs the same build.
  # Recreate matters: Docker resolves a bind-mounted symlink (builds/current)
  # when the container is created, so a plain restart would keep the old build.
  if ! command -v docker >/dev/null 2>&1; then
    log "Docker is not installed here, so there are no game-server containers to restart."
    return 0
  fi
  if ! find_compose_file >/dev/null; then
    log "No compose file in $INFRA yet, so there are no game-server containers to restart."
    return 0
  fi

  local out running=() defined=()
  if ! out="$(cd "$INFRA" && docker compose ps --services </dev/null 2>&1)"; then
    die "'docker compose ps' failed in $INFRA (the build switch itself is done):
$out
Is this user in the docker group (log out/in after setup-vm.sh)? Does infra/.env exist?"
  fi
  mapfile -t running < <(printf '%s\n' "$out" | grep -E "$GAMESERVER_SERVICES_RE" || true)

  if [[ ${#running[@]} -eq 0 ]]; then
    if out="$(cd "$INFRA" && docker compose --profile '*' config --services </dev/null 2>/dev/null)"; then
      mapfile -t defined < <(printf '%s\n' "$out" | grep -E '^gameserver' || true)
    fi
    if [[ ${#defined[@]} -gt 0 ]]; then
      log "Game-server services are defined but none is running: ${defined[*]}"
      log "Start them with: cd $INFRA && docker compose up -d ${defined[*]}"
      log "(To start them with every 'docker compose up', set COMPOSE_PROFILES=gameserver in infra/.env.)"
    else
      log "No game-server services are defined in the compose file."
      log "The build is staged at $BUILDS/current and will be used once they exist."
    fi
    return 0
  fi

  # A new container begins with an empty log, and the old one's goes with it. So: stop, pack the log with its last lines
  # ("everything is stored"), recreate. Each step before the last has a time limit, and its failure never stops a deploy.
  # From the stop on nothing is written and a hang-up is ignored: with the connection to the PC gone, writing would end this
  # script and leave the server stopped.
  local server notes="" servers=()
  mapfile -t servers < <(printf '%s\n' "${running[@]}" | grep '^gameserver' || true)
  log "Recreating game-server services: ${running[*]}"
  trap '' HUP
  for server in "${servers[@]}"; do
    out="$(cd "$INFRA" && timeout -k 10 60 docker compose stop "$server" </dev/null 2>&1)" \
      || notes+="$server did not stop cleanly: $out"$'\n'
    out="$(timeout -k 10 60 bash "$INFRA/scripts/keep-logs.sh" --service "$server" </dev/null 2>&1)" \
      || notes+="the log of $server could not be kept completely: $out"$'\n'
  done
  out="$(cd "$INFRA" && docker compose up -d --no-deps --force-recreate "${running[@]}" </dev/null 2>&1)" \
    || die "'docker compose up -d --force-recreate ${running[*]}' failed (current already points at the new build):
$out"
  trap - HUP
  printf '%s\n' "$out"
  if [[ -n "$notes" ]]; then warn "${notes%$'\n'}"; fi
  (cd "$INFRA" && docker compose ps "${running[@]}" </dev/null) || true
}

list_releases() {
  # Newest first. Only folders named like a release id are considered.
  find "$BUILDS" -mindepth 1 -maxdepth 1 -type d -printf '%f\n' 2>/dev/null \
    | grep -E "$RELEASE_RE" | sort -r || true
}

clean_stale_uploads() {
  # Leftovers of failed deploys: an upload whose activate never ran (scp cut off, ssh
  # failed to connect) or a staging folder from a killed extract. Only entries older than
  # 60 minutes, so an upload that is still in progress (its mtime keeps moving) is safe.
  local f
  while IFS= read -r -d '' f; do
    log "Removing stale leftover $(basename "$f")"
    rm -rf -- "$f"
  done < <(find "$BUILDS" -mindepth 1 -maxdepth 1 -mmin +60 \
             \( \( -type f -name '.upload-*.tar.gz' \) -o \( -type d -name '.incoming-*' \) \) -print0 2>/dev/null)
}

prune_releases() {
  local keep="$1" cur prev n=0 r
  cur="$(link_target current)"
  prev="$(link_target previous)"
  while IFS= read -r r; do
    [[ -n "$r" ]] || continue
    n=$((n + 1))
    if [[ $n -le $keep || "$r" == "$cur" || "$r" == "$prev" ]]; then continue; fi
    log "Pruning old build $r"
    rm -rf -- "${BUILDS:?}/$r"
  done < <(list_releases)
}

# ---------------------------------------------------------------- commands
cmd_prepare() {
  mkdir -p "$BUILDS"
  [[ -w "$BUILDS" ]] || die "$BUILDS is not writable by $(id -un)"
  # Cleanup is best effort here: if a deploy holds the lock, it cleans up itself.
  if command -v flock >/dev/null 2>&1 && exec 9>"$BUILDS/.deploy.lock" && flock -n 9; then
    clean_stale_uploads
    exec 9>&-
  fi
  printf 'BUILDS_DIR=%s\n' "$BUILDS"
  printf 'FREE_KB=%s\n' "$(df -Pk "$BUILDS" | awk 'NR==2 {print $4}')"
}

cmd_activate() {
  [[ $# -eq 4 ]] || die "usage: activate <archive> <release-id> <executable> <keep>"
  local archive="$1" id="$2" exe="$3" keep="$4"
  [[ "$id" =~ $RELEASE_RE ]] || die "release id '$id' must look like YYYYMMDD-HHMMSS"
  [[ "$exe" =~ $EXE_RE ]] || die "executable name '$exe' contains unsupported characters"
  [[ "$keep" =~ ^[0-9]+$ && "$keep" -ge 1 ]] || die "keep must be an integer >= 1 (got '$keep')"
  [[ -f "$archive" ]] || die "archive not found: $archive"

  mkdir -p "$BUILDS"
  take_lock

  local dest="$BUILDS/$id" staging="$BUILDS/.incoming-$id"
  [[ ! -e "$dest" ]] || die "release $id already exists at $dest"

  # On any failure: remove the half-extracted staging folder and the upload.
  # shellcheck disable=SC2064  # expand now: the locals are gone when the trap fires
  trap "rm -rf -- $(printf '%q' "$staging"); rm -f -- $(printf '%q' "$archive")" EXIT
  rm -rf -- "$staging"
  mkdir -p "$staging"

  log "Extracting $(basename "$archive") into builds/$id"
  tar -xzf "$archive" -C "$staging" --no-same-owner
  [[ -f "$staging/$exe" ]] || die "server executable '$exe' not found in the archive"
  chmod +x "$staging/$exe"
  {
    printf 'RELEASE_ID=%s\n' "$id"
    printf 'EXECUTABLE=%s\n' "$exe"
    printf 'DEPLOYED_AT=%s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
    printf 'DEPLOYED_BY=%s\n' "$(id -un)"
  } > "$staging/.release"
  mv -T "$staging" "$dest"
  rm -f -- "$archive"
  trap - EXIT

  local old
  old="$(link_target current)"
  if [[ -n "$old" ]]; then
    if [[ -d "$BUILDS/$old" ]]; then
      swap_link previous "$old"
    else
      warn "current pointed at missing build '$old'; previous left unchanged"
    fi
  fi
  swap_link current "$id"
  log "current -> $id${old:+ (previous -> $old)}"

  prune_releases "$keep"
  clean_stale_uploads
  restart_gameservers
  log "Deploy of $id done."
}

cmd_rollback() {
  [[ -d "$BUILDS" ]] || die "no builds folder at $BUILDS (nothing deployed yet)"
  take_lock
  local cur prev
  cur="$(link_target current)"
  prev="$(link_target previous)"
  [[ -n "$prev" ]] || die "there is no 'previous' build to roll back to"
  [[ -d "$BUILDS/$prev" ]] || die "previous points at '$prev', which no longer exists"

  swap_link current "$prev"
  if [[ -n "$cur" && -d "$BUILDS/$cur" ]]; then
    swap_link previous "$cur"
  fi
  log "Rolled back: current -> $prev${cur:+ (previous -> $cur; run rollback again to undo)}"
  restart_gameservers
}

cmd_status() {
  if [[ ! -d "$BUILDS" ]]; then log "Nothing deployed yet ($BUILDS does not exist)."; return 0; fi
  local cur prev r mark
  cur="$(link_target current)"
  prev="$(link_target previous)"
  log "builds:   $BUILDS"
  log "current:  ${cur:-<none>}"
  log "previous: ${prev:-<none>}"
  while IFS= read -r r; do
    [[ -n "$r" ]] || continue
    mark=""
    [[ "$r" == "$cur" ]] && mark=" <- current"
    [[ "$r" == "$prev" ]] && mark=" <- previous"
    log "  $r$mark"
  done < <(list_releases)
  if command -v docker >/dev/null 2>&1 && find_compose_file >/dev/null; then
    (cd "$INFRA" && docker compose ps </dev/null 2>&1 | grep -E '^(NAME|.*(gameserver|bots))' ) || log "no game-server containers running"
  fi
}

case "$CMD" in
  prepare)  cmd_prepare "$@" ;;
  activate) cmd_activate "$@" ;;
  rollback) cmd_rollback "$@" ;;
  status)   cmd_status "$@" ;;
  restart)  mkdir -p "$BUILDS"; take_lock; restart_gameservers ;;
  *) die "unknown command '$CMD' (prepare | activate | rollback | status | restart)" ;;
esac
