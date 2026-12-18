#!/usr/bin/env bash
# restore-test.sh - the weekly restore test (ADR 022 D8). Restores the newest backup into a scratch database with
# restore-db.sh (never into the real one; the scratch database is dropped afterwards) and writes the result to
# infra/ops-host/restore-test.json, which the developer dashboard shows. Installed by setup-vm.sh --ops-cron (Sundays 04:30).
#
#   bash infra/scripts/restore-test.sh
#
# Options:
#   --out DIR           where restore-test.json goes (default: infra/ops-host next to this script)
#   --backup-dir DIR    the backups (default: $BACKUP_DIR or ~/backups/zombiegrandz)
#   --compose-dir DIR   folder with the compose file (default: infra/ next to this script)
#   -h | --help
#
# Exit code: 0 when the restore worked, 1 when it did not (the file says why either way).

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
COMPOSE_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
OUT_DIR="$COMPOSE_DIR/ops-host"
BACKUP_DIR="${BACKUP_DIR:-$HOME/backups/zombiegrandz}"

die() { printf '%s [restore-test] ERROR: %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*" >&2; exit 1; }
usage() { sed -n '2,15p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; }

while [[ $# -gt 0 ]]; do
  case "$1" in
    --out)         [[ $# -ge 2 ]] || die "$1 needs a value"; OUT_DIR="$2"; shift 2 ;;
    --backup-dir)  [[ $# -ge 2 ]] || die "$1 needs a value"; BACKUP_DIR="$2"; shift 2 ;;
    --compose-dir) [[ $# -ge 2 ]] || die "$1 needs a value"; COMPOSE_DIR="$2"; shift 2 ;;
    -h|--help)     usage; exit 0 ;;
    *) die "unknown argument: $1 (see --help)" ;;
  esac
done

# A JSON string (as in ops-snapshot.sh).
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

# Drops bytes that are not UTF-8 (a line cut inside a letter): the API refuses a whole file for one of them, and a failed
# test would then look like no test at all. iconv exits 1 when it dropped something, which is the point.
utf8() { iconv -c -f UTF-8 -t UTF-8 || true; }

umask 022
mkdir -p "$OUT_DIR"
log="$(mktemp)"
trap 'rm -f -- "$log"' EXIT

started="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
ok=false
if bash "$SCRIPT_DIR/restore-db.sh" latest --dir "$BACKUP_DIR" --compose-dir "$COMPOSE_DIR" >"$log" 2>&1; then
  ok=true
fi
finished="$(date -u +%Y-%m-%dT%H:%M:%SZ)"

# What restore-db.sh printed: "Backup file: <path> (<size>)", a psql table with "tables", the last EF migration.
backup="$(sed -n 's/.*Backup file: \(.*\) ([^)]*)$/\1/p' "$log" | head -n 1)"
backup="${backup##*/}"
tables="$(grep -A2 -m1 -E '^ *tables *$' "$log" | tail -n 1 | tr -d ' ' || true)"
[[ "$tables" =~ ^[0-9]+$ ]] || tables=0
migration="$(grep -oE '\b[0-9]{14}_[A-Za-z0-9_]+\b' "$log" | tail -n 1 || true)"
if [[ "$ok" == true ]]; then
  message="Restored into a scratch database, checked and dropped. The real database was not touched."
else
  # Why it failed, without the backup's data: psql quotes values of the backup (a player's name, e-mail, hash) in its
  # ERROR, DETAIL and CONTEXT lines, and a value can run over several lines. So only restore-db.sh's own lines and the
  # first line of each psql ERROR or FATAL are kept, every "quoted" part becomes [...], and each line is cut at 200.
  message="$(grep -E '\[restore-db\]|(ERROR|FATAL): ' "$log" | grep -v -e 'CONTEXT:' -e 'DETAIL:' \
    | sed -E 's/"[^"]*"/[...]/g; s/"[^"]*$/[...]/' | tail -n 8 | cut -c1-200 || true)"
  [[ -n "$message" ]] || message="restore-db.sh failed without saying why; run it by hand to see its output."
fi

json="{\"version\":1,\"startedAt\":\"$started\",\"finishedAt\":\"$finished\",\"ok\":$ok,\"backup\":$(js "$backup"),\
\"lastMigration\":$(js "$migration"),\"tables\":$tables,\"message\":$(js "$message")}"

tmp="$(mktemp "$OUT_DIR/.restore-test.json.XXXXXX")"
trap 'rm -f -- "$log" "$tmp"' EXIT
printf '%s\n' "$json" | utf8 >"$tmp"
chmod 644 "$tmp"
mv -f -- "$tmp" "$OUT_DIR/restore-test.json"
# The cron log gets the same short text, never restore-db.sh's whole output (it can quote the backup's rows and is kept).
printf '%s restore-test: ok=%s backup=%s\n%s\n' "$finished" "$ok" "$backup" "$message" | utf8
if [[ "$ok" == true ]]; then
  exit 0
fi
exit 1
