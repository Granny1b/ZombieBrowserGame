#!/usr/bin/env bash
# keep-logs.sh - packs the containers' logs away before Docker throws them out (ADR 043). Runs on the VM from cron, installed by
# setup-vm.sh --logs-cron, and before a deploy replaces the game server's container (its log goes with it).
#
#   bash infra/scripts/keep-logs.sh             # what is new since the last copy, of every service
#   bash infra/scripts/keep-logs.sh --days 30
#   zcat ~/logs/zombiegrandz/zgz-gameserver-1-*.log.gz | grep '\[Guard\]'
#
# Each run writes one file per service, <dir>/zgz-<service>-<from>-<to>.log.gz (UTC, from "start" for the first one), with the
# time in front of every line, and no line twice. A failed run leaves nothing behind, and the next one begins where the last good
# one ended.
#
# Lost lines are told, with exit code 1:
#   - Docker threw away what came after the last copy (then run this more often);
#   - the container was made anew, and its log went with it. Not when it had been stopped before the last copy, as a deploy does.
# What cannot be told: what api and proxy lost before their very first copy, because they may simply have been silent, and what a
# container wrote that was stopped, copied, started again and then replaced, all between two runs.
#
# These logs hold players' addresses and places. So only this user can read them. What is older than --days is deleted, and the
# oldest copies go when the folder grows above 1 GB. Only files with exactly that name pattern are ever deleted. With less than
# 2 GB free on the disk nothing is packed, and the exit code is 1.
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
readonly GAP_SECONDS=600                # a game server that writes nothing for so long after it was made: lines are missing
readonly MAX_BYTES=$((1000 * 1000 * 1000)) # of the whole folder
readonly MIN_FREE_KB=$((2 * 1000 * 1000))
readonly NAME_RE='zgz-[a-z0-9-]+-(start|[0-9]{8}T[0-9]{6}Z)-[0-9]{8}T[0-9]{6}Z\.log\.gz'

log() { printf '%s [keep-logs] %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*"; }
die() { printf '%s [keep-logs] ERROR: %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*" >&2; exit 1; }
usage() { sed -n '2,/^$/p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; }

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

# The file .until-<service> remembers the last copy: <up to when> <container> <1: it had written something> <1: it had ended>
keep() {
  local service="$1" state="$LOGS_DIR/.until-$1" since="" known="" seen=0 ended=0
  local container facts running created finished from until final first oldest="" lost=""
  # Asked by itself: inside "keep || failed=1" the shell does not stop at a failure.
  if ! container="$(compose --profile '*' ps -aq "$service")"; then
    log "ERROR: $service: 'docker compose ps' failed in $COMPOSE_DIR" >&2
    return 1
  fi
  container="${container%%$'\n'*}"
  if [[ -z "$container" ]]; then log "$service: has no container, nothing to keep"; return 0; fi
  if [[ -s "$state" ]]; then
    [[ "$(<"$state")" =~ ^([0-9]+)\ ([A-Za-z0-9-]+)\ ([01])\ ([01])$ ]] || { log "ERROR: $state is damaged; delete it to begin anew" >&2; return 1; }
    since="${BASH_REMATCH[1]}" known="${BASH_REMATCH[2]}" seen="${BASH_REMATCH[3]}" ended="${BASH_REMATCH[4]}"
  fi
  facts="$(docker inspect -f '{{.State.Running}} {{.Created}} {{.State.FinishedAt}}' "$container" </dev/null)" \
    && read -r running created finished <<<"$facts" && created="$(seconds "$created")" && finished="$(seconds "$finished")" \
    || { log "ERROR: $service: 'docker inspect' failed" >&2; return 1; }

  until=$(( $(date -u +%s) - 1 )) # a whole second that is over: nothing is added to it any more
  if [[ "$running" != true ]] && (( until <= finished && finished - until < 5 )); then
    sleep $(( finished - until + 1 )) # stopped just now: its last lines belong into this copy
    until=$(( finished + 1 ))
  fi
  if [[ -n "$since" ]] && (( until <= since )); then return 0; fi

  if [[ -n "$known" && "$known" != "$container" ]]; then
    if [[ "$ended" == 0 ]]; then
      lost="the container was made anew at $(stamp "$created"); what the old one wrote after $(stamp "$since") is lost"
    fi
    seen=0
  elif [[ "$seen" == 1 || ( -z "$since" && "$service" == gameserver* ) ]]; then
    oldest="$(docker logs --timestamps "$container" </dev/null 2>&1 | sed -n '1{s/ .*//;p;q}' || true)"
    if [[ -n "$oldest" ]]; then
      oldest="$(seconds "$oldest" 2>/dev/null)" || { log "ERROR: $service: could not read the oldest line" >&2; return 1; }
      # It had written something before the last copy. If nothing of that is there any more, Docker's rotation has passed it.
      if (( oldest > ${since:-$((created + GAP_SECONDS))} )); then
        lost="the log before $(stamp "$oldest") is lost; Docker had thrown it away already. Run this more often"
      fi
    fi
  fi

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
    seen=1
    mv -f -- "$partial" "$final" || { log "ERROR: $service: could not write $final" >&2; return 1; }
    log "$service: $(du -h "$final" | cut -f1) in $(basename "$final")"
  fi
  partial=""
  ended=0
  if [[ "$running" != true ]]; then ended=1; fi
  { printf '%s %s %s %s\n' "$until" "$container" "$seen" "$ended" > "$state.new" && mv -f -- "$state.new" "$state"; } \
    || { log "ERROR: $service: could not write $state" >&2; return 1; }

  if [[ -n "$lost" ]]; then
    log "WARNING: $service: $lost" >&2
    return 1
  fi
}

# Our own files only, the oldest first (by the time at the end of the name): "<that time> <bytes> <name>"
copies() {
  find "$LOGS_DIR" -maxdepth 1 -type f -name 'zgz-*.log.gz' -printf '%s %f\n' | grep -E "^[0-9]+ $NAME_RE\$" \
    | sed -E 's/^(.*-([0-9TZ]+)\.log\.gz)$/\2 \1/' | sort || true
}

prune() {
  local oldest until bytes file total
  oldest="$(stamp $(( $(date -u +%s) - DAYS * 86400 )))"
  total="$(find "$LOGS_DIR" -maxdepth 1 -type f -printf '%s\n' | awk '{ n += $1 } END { printf "%d", n }')"
  while read -r until bytes file; do
    if [[ "$until" < "$oldest" ]]; then
      log "older than $DAYS days: $file"
    elif (( total > MAX_BYTES )); then
      log "the folder is above $((MAX_BYTES / 1000000)) MB, the oldest goes: $file"
    else
      continue
    fi
    rm -f -- "${LOGS_DIR:?}/$file"
    total=$(( total - bytes ))
  done < <(copies)
}

# What a hard kill left. The lock is held, so nobody is writing them.
while IFS= read -r file; do
  log "left by a run that was killed: $file"
  rm -f -- "${LOGS_DIR:?}/$file"
done < <(find "$LOGS_DIR" -maxdepth 1 -type f -name 'zgz-*.partial' -printf '%f\n' | grep -E "^$NAME_RE\.partial\$" || true)

prune
free="$(df -Pk "$LOGS_DIR" | awk 'NR==2 {print $4}')"
[[ "$free" =~ ^[0-9]+$ ]] || die "cannot tell how much of the disk is free"
(( free >= MIN_FREE_KB )) || die "only $((free / 1000)) MB free on the disk: nothing was packed"
for service in "${SERVICES[@]}"; do keep "$service" || failed=1; done
prune
exit "$failed"
