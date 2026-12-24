#!/usr/bin/env bash
# ops-snapshot.sh - the server's own facts for the developer dashboard (ADR 022 D6). Runs on the VM once a minute (cron,
# installed by setup-vm.sh --ops-cron).
#
#   bash infra/scripts/ops-snapshot.sh             # writes infra/ops-host/host.json
#   bash infra/scripts/ops-snapshot.sh --print     # prints it instead (to look at it)
#
# Only reads: /proc, df, the backups, the game-server releases, `docker compose ps`, and of each game server its newest stats
# line and whether Docker started it again. Never reads .env, never changes a container. The file is written next to itself and
# then renamed, so the API (which sees the folder read-only at /run/zgz-ops) never reads half a file. A part that cannot be
# read is left out and named in "errors"; the file is still written.
#
# Options:
#   --out DIR           where host.json goes (default: infra/ops-host next to this script)
#   --backup-dir DIR    the backups (default: $BACKUP_DIR or ~/backups/zombiegrandz)
#   --compose-dir DIR   folder with the compose file (default: infra/ next to this script)
#   --print             write to stdout, not to the file
#   -h | --help

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
COMPOSE_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
OUT_DIR="$COMPOSE_DIR/ops-host"
BACKUP_DIR="${BACKUP_DIR:-$HOME/backups/zombiegrandz}"
PRINT=0
MAX_LINE=262144 # the API reads stats lines up to 256 KB

die() { printf '%s [ops-snapshot] ERROR: %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*" >&2; exit 1; }
usage() { sed -n '2,20p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; }

while [[ $# -gt 0 ]]; do
  case "$1" in
    --out)         [[ $# -ge 2 ]] || die "$1 needs a value"; OUT_DIR="$2"; shift 2 ;;
    --backup-dir)  [[ $# -ge 2 ]] || die "$1 needs a value"; BACKUP_DIR="$2"; shift 2 ;;
    --compose-dir) [[ $# -ge 2 ]] || die "$1 needs a value"; COMPOSE_DIR="$2"; shift 2 ;;
    --print)       PRINT=1; shift ;;
    -h|--help)     usage; exit 0 ;;
    *) die "unknown argument: $1 (see --help)" ;;
  esac
done

[[ -d "$COMPOSE_DIR" ]] || die "compose folder not found: $COMPOSE_DIR"

if [[ $PRINT -eq 0 ]]; then
  umask 022 # the API container runs as another user and needs to read it; nothing in it is secret (no positions)
  mkdir -p "$OUT_DIR"
  # Before any slow call: a run that is late must not overwrite a newer file with older facts.
  exec 8>"$OUT_DIR/.snapshot.lock"
  flock -n 8 || exit 0 # the run before is still busy
fi

compose() { (cd "$COMPOSE_DIR" && timeout 20 docker compose "$@" </dev/null); }

ERRORS=()
error() { ERRORS+=("$*"); }

# A JSON string. Backslash and quote escaped, tab and newline written as \t and \n, other control characters dropped.
js() {
  local s="$1"
  s="${s//\\/\\\\}"
  s="${s//\"/\\\"}"
  s="${s//$'\t'/\\t}"
  s="${s//$'\r'/}"
  s="${s//$'\n'/\\n}"
  s="$(printf '%s' "$s" | LC_ALL=C tr -d '\000-\010\013\014\016-\037')"
  printf '"%s"' "$s"
}

# A whole number, or 0.
int() { [[ "$1" =~ ^[0-9]+$ ]] && printf '%s' "$1" || printf '0'; }

# A decimal number, or 0.
dec() { [[ "$1" =~ ^[0-9]+(\.[0-9]+)?$ ]] && printf '%s' "$1" || printf '0'; }

# Drops bytes that are not UTF-8 (a cut name, a strange file name): the API refuses a whole file for one of them.
# iconv exits 1 when it dropped something, which is the point, so that is not a failure.
utf8() { iconv -c -f UTF-8 -t UTF-8 || true; }

# Joins its arguments with commas.
join() { local IFS=,; printf '%s' "$*"; }

iso() { date -u -d "@$1" +%Y-%m-%dT%H:%M:%SZ; }

# Careful with "[[ ... ]] && x" inside loops: with set -e a false test as the last command of a loop body ends the script.

# ------------------------------------------------------------------ the machine
read -r up _ </proc/uptime || up=0
read -r l1 l5 l15 _ </proc/loadavg || { l1=0; l5=0; l15=0; }
cpus="$(nproc 2>/dev/null || echo 0)"
read -r mem_total mem_avail < <(awk '/^MemTotal:/{t=$2} /^MemAvailable:/{a=$2} END{printf "%.0f %.0f\n", t*1024, a*1024}' /proc/meminfo) \
  || { mem_total=0; mem_avail=0; error "memory: /proc/meminfo could not be read"; }

# ------------------------------------------------------------------ disks: /, Docker's data and the backups
paths=(/)
docker_root="$(timeout 10 docker info --format '{{.DockerRootDir}}' 2>/dev/null || true)"
if [[ -n "$docker_root" && -d "$docker_root" ]]; then paths+=("$docker_root"); fi
if [[ -d "$BACKUP_DIR" ]]; then paths+=("$BACKUP_DIR"); fi
disks=()
while read -r target size avail; do
  disks+=("{\"path\":$(js "$target"),\"totalBytes\":$(int "$size"),\"freeBytes\":$(int "$avail")}")
done < <(df -B1 --output=target,size,avail -- "${paths[@]}" 2>/dev/null | tail -n +2 | sort -u || true)
[[ ${#disks[@]} -gt 0 ]] || error "disks: df gave nothing"

# A game server that Docker has started again in the last day, as JSON fields for its container; nothing for any other. Docker
# counts a planned restart too (the process ends by itself, ADR 045): then its last words are that everything is stored.
restart_of() {
  local service="$1" id count started at last well known="$OUT_DIR/.restart-$1"
  id="$(compose ps -aq "$service" 2>/dev/null | head -n 1)" || return 1
  read -r count started < <(timeout 10 docker inspect -f '{{.RestartCount}} {{.State.StartedAt}}' "$id" </dev/null 2>/dev/null) || return 1
  [[ "$count" =~ ^[0-9]+$ ]] || return 1
  [[ "$count" -gt 0 ]] || return 0
  at="$(date -u -d "$started" +%s 2>/dev/null)" || return 1
  [[ $(($(date +%s) - at)) -lt 86400 ]] || return 0
  # Judged once and remembered: a busy day pushes the last words out of Docker's log, and that is no crash.
  well="$(awk -v key="$id $started" '$1 " " $2 == key { print $3 }' "$known" 2>/dev/null || true)"
  if [[ "$well" != true && "$well" != false ]]; then
    # Only the seconds before the start: a server that stayed up for a while is started again at once.
    last="$(timeout 10 docker logs --since $((at - 15)) --until $((at + 1)) "$id" </dev/null 2>&1)" || return 1
    [[ -n "$last" ]] || return 0 # its last words are gone already: nobody can say
    if [[ "$last" == *'everything is stored; the server ends'* ]]; then well=true; else well=false; fi
    if [[ $PRINT -eq 0 ]]; then printf '%s %s %s\n' "$id" "$started" "$well" >"$known.new" && mv -f -- "$known.new" "$known"; fi
  fi
  printf ',"restarts":%s,"startedAt":"%s","endedWell":%s' "$count" "$(iso "$at")" "$well"
}

# ------------------------------------------------------------------ containers of this compose project
containers=()
game_services=()
if ps_out="$(compose ps -a --format '{{.Service}}|{{.State}}|{{.Health}}|{{.Status}}' 2>/dev/null)"; then
  while IFS='|' read -r service state health status; do
    [[ -n "$service" ]] || continue
    restart=""
    if [[ "$service" == gameserver* ]]; then
      restart="$(restart_of "$service")" || { restart=""; error "restarts of $service: docker inspect or docker logs failed"; }
    fi
    containers+=("{\"service\":$(js "$service"),\"state\":$(js "$state"),\"health\":$(js "$health"),\"status\":$(js "$status")$restart}")
    if [[ "$service" == gameserver* && "$state" == running ]]; then game_services+=("$service"); fi
  done <<<"$ps_out"
else
  error "containers: docker compose ps failed"
fi

# ------------------------------------------------------------------ game-server releases (gameserver-release.sh)
builds="$COMPOSE_DIR/gameserver/builds"
release_re='^[0-9]{8}-[0-9]{6}$'
link_name() {
  local target
  target="$(readlink -- "$builds/$1" 2>/dev/null || true)"
  target="${target%/}"
  target="${target##*/}"
  [[ "$target" =~ $release_re ]] && js "$target" || printf 'null'
}
releases='null'
if [[ -d "$builds" ]]; then
  all=()
  while read -r name; do
    if [[ "$name" =~ $release_re ]]; then all+=("$(js "$name")"); fi
  done < <(find "$builds" -mindepth 1 -maxdepth 1 -type d -printf '%f\n' 2>/dev/null | sort -r | head -n 20)
  releases="{\"current\":$(link_name current),\"previous\":$(link_name previous),\"all\":[$(join "${all[@]}")]}"
fi

# ------------------------------------------------------------------ backups (backup-db.sh names them zgz-<db>-<time>*.sql.gz)
backups=()
if [[ -d "$BACKUP_DIR" ]]; then
  while read -r mtime size name; do
    backups+=("{\"name\":$(js "$name"),\"bytes\":$(int "$size"),\"at\":\"$(iso "${mtime%.*}")\"}")
  done < <(find "$BACKUP_DIR" -maxdepth 1 -type f -name 'zgz-*.sql.gz' -printf '%T@ %s %f\n' 2>/dev/null | sort -rn | head -n 60)
else
  error "backups: no folder $BACKUP_DIR"
fi

# ------------------------------------------------------------------ the newest stats line of each running game server
game=()
for service in "${game_services[@]}"; do
  # The line comes from a call without --timestamps: Docker stores a line longer than 16 KB in parts and joins them
  # again only then (with --timestamps every part gets its own time, in the middle of the JSON). The time comes from a
  # second call; it may be the line after, 5 s later, which does not matter here.
  stats="$(compose logs --no-log-prefix --since 5m "$service" 2>/dev/null \
    | grep -F '{"type":"server-stats"' | tail -n 1 || true)"
  at="$(compose logs --no-log-prefix --timestamps --since 5m "$service" 2>/dev/null \
    | grep -F '{"type":"server-stats"' | tail -n 1 | cut -d' ' -f1 || true)"
  if [[ -z "$stats" ]]; then
    game+=("{\"service\":$(js "$service"),\"statsAt\":null,\"statsLine\":null}")
    continue
  fi
  stats="{${stats#*\{}"     # from the first {
  # Every player's position is in "perClient": it stays in the container log and never goes into this file (ADR 022).
  # The game server writes "gc" right after it (FishNetServerStats.BuildLine).
  if [[ "$stats" == *'"perClient":['* ]]; then
    if [[ "$stats" == *'],"gc":'* ]]; then
      stats="${stats%%\"perClient\":\[*}\"perClient\":[],\"gc\":${stats#*\],\"gc\":}"
    else
      stats=""
      error "stats of $service: the line has a format this script does not know; left out"
    fi
  fi
  at="${at%%.*}"            # Docker's time, e.g. 2026-12-18T10:00:00.123456789Z
  at="${at%Z}Z"
  [[ "$at" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$ ]] || at=""
  [[ ${#stats} -le $MAX_LINE ]] || stats=""
  game+=("{\"service\":$(js "$service"),\"statsAt\":$([[ -n "$at" ]] && printf '"%s"' "$at" || printf 'null'),\"statsLine\":$(js "$stats")}")
done

# ------------------------------------------------------------------ write
errors=()
for e in "${ERRORS[@]}"; do errors+=("$(js "$e")"); done

json="{\"version\":1,\"writtenAt\":\"$(date -u +%Y-%m-%dT%H:%M:%SZ)\",\"uptimeSeconds\":$(int "${up%.*}"),\"cpus\":$(int "$cpus"),\
\"load\":[$(dec "$l1"),$(dec "$l5"),$(dec "$l15")],\"memory\":{\"totalBytes\":$(int "$mem_total"),\"availableBytes\":$(int "$mem_avail")},\
\"disks\":[$(join "${disks[@]}")],\"containers\":[$(join "${containers[@]}")],\"releases\":$releases,\
\"backups\":[$(join "${backups[@]}")],\"gameServers\":[$(join "${game[@]}")],\"errors\":[$(join "${errors[@]}")]}"

if [[ $PRINT -eq 1 ]]; then
  printf '%s\n' "$json" | utf8
  exit 0
fi

tmp="$(mktemp "$OUT_DIR/.host.json.XXXXXX")"
trap 'rm -f -- "$tmp"' EXIT
printf '%s\n' "$json" | utf8 >"$tmp"
chmod 644 "$tmp"
mv -f -- "$tmp" "$OUT_DIR/host.json"
