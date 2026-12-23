#!/usr/bin/env bash
# keep-logs.sh - packs the containers' logs away before Docker throws them out (ADR 043). Runs on the VM from cron, installed by
# setup-vm.sh --logs-cron, and before a deploy replaces the game server's container (its log goes with it).
#
#   bash infra/scripts/keep-logs.sh             # what is new since the last copy, of every service
#   bash infra/scripts/keep-logs.sh --days 30
#   zcat ~/logs/zombiegrandz/zgz-gameserver-1-*.log.gz | grep '\[Guard\]'
#
# Each run writes one file per service, <dir>/zgz-<service>-<from>-<to>.log.gz (UTC, from "start" for the first one), with the
# time in front of every line. Together the files have no gap and no line twice. When Docker had thrown lines away before this
# run could pack them, it says so and exits with 1: then run it more often. A failed run leaves nothing behind, and the next one
# begins where the last good one ended.
#
# These logs hold players' addresses and places. So only this user can read them, and what is older than --days is deleted.
# Only files with exactly that name pattern are ever deleted.
#
# Options:
#   --dir DIR           where the copies go (default: $LOGS_DIR or ~/logs/zombiegrandz)
#   --days N            how long they are kept (default: $LOGS_DAYS or 14)
#   --service NAME      only this one; may be given more than once (default: gameserver-1 api proxy)
#   --compose-dir DIR   folder with the compose file (default: infra/ next to this script)
#   -h | --help

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
LOGS_DIR="${LOGS_DIR:-$HOME/logs/zombiegrandz}"
DAYS="${LOGS_DAYS:-14}"
COMPOSE_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
SERVICES=()
readonly GAP_SECONDS=60 # the game server writes every few seconds; a longer silence at the beginning means lost lines

log() { printf '%s [keep-logs] %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*"; }
die() { printf '%s [keep-logs] ERROR: %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*" >&2; exit 1; }
usage() { sed -n '2,27p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; }

while [[ $# -gt 0 ]]; do
  case "$1" in
    --dir)         [[ $# -ge 2 ]] || die "$1 needs a value"; LOGS_DIR="$2"; shift 2 ;;
    --days)        [[ $# -ge 2 ]] || die "$1 needs a value"; DAYS="$2"; shift 2 ;;
    --service)     [[ $# -ge 2 ]] || die "$1 needs a value"; SERVICES+=("$2"); shift 2 ;;
    --compose-dir) [[ $# -ge 2 ]] || die "$1 needs a value"; COMPOSE_DIR="$2"; shift 2 ;;
    -h|--help)     usage; exit 0 ;;
    *) die "unknown argument: $1 (see --help)" ;;
  esac
done
[[ ${#SERVICES[@]} -gt 0 ]] || SERVICES=(gameserver-1 api proxy)

[[ "$DAYS" =~ ^[1-9][0-9]{0,3}$ ]] || die "--days must be a whole number from 1 (got '$DAYS')"
for s in "${SERVICES[@]}"; do [[ "$s" =~ ^[a-z0-9][a-z0-9-]*$ ]] || die "not a service name: '$s'"; done
[[ -d "$COMPOSE_DIR" ]] || die "compose folder not found: $COMPOSE_DIR"
command -v docker >/dev/null 2>&1 || die "docker not found"
command -v flock >/dev/null 2>&1 || die "flock not found (apt-get install util-linux)"

umask 077
mkdir -p "$LOGS_DIR"
chmod 700 "$LOGS_DIR"
exec 9>"$LOGS_DIR/.lock"
flock -w 600 9 || die "another run holds $LOGS_DIR/.lock"

compose() { (cd "$COMPOSE_DIR" && docker compose "$@" </dev/null); }
seconds() { date -u -d "$1" +%s; }
stamp() { date -u -d "@$1" +%Y%m%dT%H%M%SZ; }

partial=""
trap 'if [[ -n "$partial" ]]; then rm -f -- "$partial"; fi' EXIT
failed=0

keep() {
  local service="$1" state="$LOGS_DIR/.until-$1" since="" container started from until final first
  container="$(compose ps -aq "$service" | head -n 1)"
  if [[ -z "$container" ]]; then log "$service: has no container, nothing to keep"; return 0; fi
  if [[ -s "$state" ]]; then since="$(<"$state")"; fi
  [[ -z "$since" || "$since" =~ ^[0-9]+$ ]] || { log "ERROR: $state is damaged; delete it to begin anew" >&2; return 1; }
  until=$(( $(date -u +%s) - 1 )) # a whole second that is over: nothing is added to it any more
  if [[ -n "$since" ]] && (( until <= since )); then return 0; fi

  from=start
  if [[ -n "$since" ]]; then from="$(stamp "$since")"; fi
  final="$LOGS_DIR/zgz-$service-$from-$(stamp "$until").log.gz"
  partial="$final.partial"
  # The next copy begins at the very moment this one ends.
  docker logs --timestamps ${since:+--since "$since"} --until "$until" "$container" </dev/null 2>&1 | gzip -6 > "$partial" \
    || { log "ERROR: $service: could not be copied" >&2; rm -f -- "$partial"; partial=""; return 1; }
  gzip -t "$partial" || { log "ERROR: $service: the copy is damaged" >&2; rm -f -- "$partial"; partial=""; return 1; }
  first="$(gzip -dc "$partial" | sed -n '1{s/ .*//;p;q}' || true)"
  if [[ -z "$first" ]]; then
    rm -f -- "$partial"
  else
    mv -f -- "$partial" "$final"
    log "$service: $(du -h "$final" | cut -f1) in $(basename "$final")"
  fi
  partial=""
  printf '%s\n' "$until" > "$state.new"
  mv -f -- "$state.new" "$state"

  # A game server is never silent for long. A copy that begins later than it should: Docker threw the lines before it away.
  if [[ "$service" == gameserver* && -n "$first" ]]; then
    started="$(seconds "$(docker inspect -f '{{.State.StartedAt}}' "$container")")" || return 1
    local expected="${since:-0}"
    if (( started > expected )); then expected=$started; fi
    if (( $(seconds "$first") - expected > GAP_SECONDS )); then
      log "WARNING: $service: the log before $first is lost; Docker had thrown it away already. Run this more often" >&2
      return 1
    fi
  fi
}

for service in "${SERVICES[@]}"; do keep "$service" || failed=1; done

oldest="$(stamp $(( $(date -u +%s) - DAYS * 86400 )))"
while IFS= read -r file; do
  until="${file%.log.gz}"
  until="${until##*-}"
  if [[ "$until" < "$oldest" ]]; then
    log "older than $DAYS days: $file"
    rm -f -- "${LOGS_DIR:?}/$file"
  fi
done < <(find "$LOGS_DIR" -maxdepth 1 -type f -name 'zgz-*.log.gz' -printf '%f\n' | grep -E '^zgz-[a-z0-9-]+-(start|[0-9]{8}T[0-9]{6}Z)-[0-9]{8}T[0-9]{6}Z\.log\.gz$' || true)
exit "$failed"
