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
#   before-reboot                            stop the running gameserver* services, so that everybody is stored while API and
#                                            database still run, and remember which ones ran
#   after-boot                               start exactly those again. Both are run by the systemd unit that setup-vm.sh
#                                            --reboot-service installs
#
# Between the stop and the start of a game server a note lies in builds/ (.restart-pending or .reboot-pending). If the start fails
# or the VM goes down in between, the next activate, rollback, restart or after-boot starts what the note names. A server that
# the owner stopped is in no note and stays stopped.
#
# Options (before the command):
#   --repo <path>   repo root on the VM (default: two levels above this script; '~/' is expanded)

set -euo pipefail

readonly RELEASE_NAME=gameserver-release SCRIPT="${BASH_SOURCE[0]}"
if ! declare -F read_arguments >/dev/null; then # sent from the PC it is above already
  # shellcheck source-path=SCRIPTDIR source=release-common.sh
  . "$(dirname "$SCRIPT")/release-common.sh"
fi

readonly EXE_RE='^[A-Za-z0-9._-]+$'
# Compose services that run the game-server build and are recreated after a deploy/rollback.
readonly GAMESERVER_SERVICES_RE='^(gameserver.*|bots)$'

read_arguments "$@"
readonly INFRA CMD
readonly BUILDS="$INFRA/gameserver/builds"
readonly RESTART_NOTE="$BUILDS/.restart-pending" # stopped by a deploy: needs a new container
readonly REBOOT_NOTE="$BUILDS/.reboot-pending"   # stopped for a reboot: its container is still the right one

# ---------------------------------------------------------------- helpers
compose() { (cd "$INFRA" && docker compose "$@" </dev/null); }

find_compose_file() {
  local f
  for f in compose.yaml compose.yml docker-compose.yaml docker-compose.yml; do
    if [[ -f "$INFRA/$f" ]]; then printf '%s\n' "$INFRA/$f"; return 0; fi
  done
  return 1
}

noted() {
  # Prints the services of a note that still have to be started. One that was started after the note was written needs nothing:
  # if it does not run now, the owner stopped it.
  local note="$1" service container started
  [[ -f "$note" ]] || return 0
  while IFS= read -r service; do
    [[ "$service" =~ $GAMESERVER_SERVICES_RE ]] || continue
    container="$(compose --profile '*' ps -aq "$service" 2>/dev/null)" || container=""
    container="${container%%$'\n'*}"
    if [[ -n "$container" ]] \
      && started="$(docker inspect -f '{{.State.StartedAt}}' "$container" </dev/null 2>/dev/null)" \
      && started="$(date -u -d "$started" +%s 2>/dev/null)" && (( started > $(stat -c %Y "$note") )); then
      continue
    fi
    printf '%s\n' "$service"
  done < "$note"
}

docker_is_here() {
  if ! command -v docker >/dev/null 2>&1; then
    log "Docker is not installed here, so there are no game-server containers to restart."
    return 1
  fi
  if ! find_compose_file >/dev/null; then
    log "No compose file in $INFRA yet, so there are no game-server containers to restart."
    return 1
  fi
}

running_services() {
  # Prints the running services that match <regex>.
  local out
  out="$(compose ps --services 2>&1)" || die "'docker compose ps' failed in $INFRA (no game server was touched; a switch of the build is done):
$out
Is this user in the docker group (log out/in after setup-vm.sh)? Does infra/.env exist?"
  printf '%s\n' "$out" | grep -E "$1" || true
}

up() {
  # docker compose up -d with these arguments, and once more when it fails. Its output goes to the caller's "out".
  local try
  for try in 1 2; do
    if out="$(compose up -d "$@" 2>&1)"; then return 0; fi
    [[ $try == 2 ]] || sleep 3
  done
  return 1
}

recreate() {
  # Stops these services, packs their logs and makes new containers.
  # Recreate matters: Docker resolves a bind-mounted symlink (builds/current)
  # when the container is created, so a plain restart would keep the old build.
  #
  # A new container begins with an empty log, and the old one's goes with it. So: stop, pack the log with its last lines
  # ("everything is stored"), recreate. Each step before the last has a time limit, and its failure never stops a deploy.
  # From the stop on nothing is printed and a hang-up is ignored: with the connection to the PC gone, printing would end this
  # script and leave the server stopped.
  local out server notes="" servers=() running
  mapfile -t servers < <(printf '%s\n' "$@" | grep '^gameserver' || true)
  log "Recreating game-server services: $*"
  trap '' HUP
  if write_note "$RESTART_NOTE" "$@"; then
    rm -f -- "$REBOOT_NOTE" # what it named is in the other one now
  else
    # Without a note a running server is not stopped. One that is off can only win by a try, and the note that named it is still there.
    running="$(running_services '^gameserver')"
    [[ -z "$running" ]] || die "cannot write $RESTART_NOTE (is the disk full?). Not touched, and still with the build it was started with: ${running//$'\n'/ }"
    notes+="cannot write $RESTART_NOTE (is the disk full?)"$'\n'
  fi
  for server in "${servers[@]}"; do
    out="$(cd "$INFRA" && timeout -k 10 60 docker compose stop "$server" </dev/null 2>&1)" \
      || notes+="$server did not stop cleanly: $out"$'\n'
    out="$(timeout -k 10 60 bash "$INFRA/scripts/keep-logs.sh" --service "$server" </dev/null 2>&1)" \
      || notes+="the log of $server could not be kept completely: $out"$'\n'
  done
  up --no-deps --force-recreate "$@" \
    || die "'docker compose up -d --force-recreate $*' failed twice, so THE GAME SERVER IS OFF (current already points at the new build):
$out
The next deploy, rollback or 'gameserver-release.sh restart' starts it. To leave it off, delete $RESTART_NOTE and $REBOOT_NOTE."
  rm -f -- "$RESTART_NOTE" "$REBOOT_NOTE"
  trap - HUP
  printf '%s\n' "$out"
  if [[ -n "$notes" ]]; then warn "${notes%$'\n'}"; fi
  compose ps "$@" || true
}

restart_gameservers() {
  # Recreate (not just restart) every *running* gameserver* compose service, and the
  # "bots" service (profile "bots"), which runs the same build. And those that an earlier run stopped and could not start.
  docker_is_here || return 0
  local out running=() missing=() defined=()
  out="$(running_services "$GAMESERVER_SERVICES_RE")" # by itself: a failure in here ends the script
  if [[ -n "$out" ]]; then mapfile -t running <<<"$out"; fi
  mapfile -t missing < <({ noted "$RESTART_NOTE"; noted "$REBOOT_NOTE"; } | sort -u \
                           | grep -vxF -f <(printf '%s\n' "${running[@]}") || true)
  if [[ ${#missing[@]} -gt 0 ]]; then
    log "Stopped by an earlier run that did not get to start it again, so it is started now: ${missing[*]}"
    running+=("${missing[@]}")
  fi

  if [[ ${#running[@]} -eq 0 ]]; then
    rm -f -- "$RESTART_NOTE" "$REBOOT_NOTE"
    if out="$(compose --profile '*' config --services 2>/dev/null)"; then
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

  recreate "${running[@]}"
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
  write_release_file "$staging" "$id" "EXECUTABLE=$exe"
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

cmd_before_reboot() {
  # Docker stops all containers at the same moment when the machine goes down, and then there is no API to store the players in.
  docker_is_here || return 0
  mkdir -p "$BUILDS"
  exec 9>"$BUILDS/.deploy.lock"
  flock -w 20 9 || warn "a deploy is running; not waiting for it, the machine goes down" # cut off now, it leaves its own note
  local out running=() names=()
  out="$(running_services '^gameserver')"
  if [[ -z "$out" ]]; then log "No game server is running, nothing to stop."; return 0; fi
  mapfile -t running <<<"$out"
  mapfile -t names < <({ printf '%s\n' "$out"; noted "$REBOOT_NOTE"; } | sort -u)
  trap '' HUP
  write_note "$REBOOT_NOTE" "${names[@]}" || warn "cannot write $REBOOT_NOTE: start the game server by hand after the reboot"
  out="$(cd "$INFRA" && timeout -k 10 60 docker compose stop "${running[@]}" </dev/null 2>&1)" \
    || die "did not stop cleanly: ${running[*]}
$out"
  log "Stopped: ${running[*]}. 'after-boot' starts it again."
}

cmd_after_boot() {
  docker_is_here || return 0
  mkdir -p "$BUILDS"
  take_lock 60
  local out fresh=() same=()
  # Never the bots: they are started by hand.
  mapfile -t fresh < <(noted "$RESTART_NOTE" | grep '^gameserver' || true)
  mapfile -t same < <(noted "$REBOOT_NOTE" | grep '^gameserver' || true)
  if [[ ${#fresh[@]} -gt 0 ]]; then
    log "The VM went down in the middle of a deploy"
    mapfile -t fresh < <(printf '%s\n' "${fresh[@]}" "${same[@]}" | grep . | sort -u)
    recreate "${fresh[@]}"
  elif [[ ${#same[@]} -gt 0 ]]; then
    # Waits until the API is healthy. The containers stay the ones they were, with their logs.
    up --no-recreate "${same[@]}" \
      || die "'docker compose up -d ${same[*]}' failed twice, so THE GAME SERVER IS OFF:
$out
Try again with: bash $INFRA/scripts/gameserver-release.sh after-boot"
    log "Started again after the reboot: ${same[*]}"
  else
    log "No game server was stopped for a reboot, nothing to start."
  fi
  rm -f -- "$RESTART_NOTE" "$REBOOT_NOTE"
}

cmd_status() {
  if [[ ! -d "$BUILDS" ]]; then log "Nothing deployed yet ($BUILDS does not exist)."; return 0; fi
  show_releases
  if docker_is_here >/dev/null; then
    local missing
    missing="$({ noted "$RESTART_NOTE"; noted "$REBOOT_NOTE"; } | sort -u | paste -sd ' ')"
    if [[ -n "$missing" ]]; then warn "stopped by a deploy or for a reboot and not started again yet: $missing ('restart' starts it)"; fi
    (compose ps 2>&1 | grep -E '^(NAME|.*(gameserver|bots))' ) || log "no game-server containers running"
  fi
}

case "$CMD" in
  prepare)       cmd_prepare ;;
  activate)      cmd_activate "${ARGS[@]}" ;;
  rollback)      cmd_rollback ;;
  status)        cmd_status ;;
  restart)       mkdir -p "$BUILDS"; take_lock; restart_gameservers ;;
  before-reboot) cmd_before_reboot ;;
  after-boot)    cmd_after_boot ;;
  *) die "unknown command '$CMD' (prepare | activate | rollback | status | restart | before-reboot | after-boot)" ;;
esac
