#!/usr/bin/env bash
# backup-db.sh - pg_dump of the game database with rotation. Runs on the VM (nightly via cron).
#
#   bash infra/scripts/backup-db.sh            # dump, verify, keep the newest 14
#   bash infra/scripts/backup-db.sh --keep 30
#   bash infra/scripts/backup-db.sh --dir /mnt/backups/zgz --tag pre-migration
#
# The dump runs inside the 'postgres' compose service (docker compose exec -T postgres
# pg_dump ...), using that container's own POSTGRES_USER / POSTGRES_DB, so no password
# is needed here. Output: <dir>/zgz-<POSTGRES_DB>-<UTC yyyymmddThhmmssZ>[-<tag>].sql.gz
# (plain SQL, gzip). A dump is written to a .partial file, checked (gzip -t and the
# pg_dump completion marker) and only then renamed into place, so a failed run never
# leaves a broken backup and never triggers rotation.
#
# Rotation only ever deletes files in <dir> that match the zgz-<db>-<timestamp>*.sql.gz
# pattern for this database; everything else in the folder is left alone.
#
# Options:
#   --dir DIR           backup folder (default: $BACKUP_DIR or ~/backups/zombiegrandz)
#   --keep N            how many backups of this database to keep (default: $BACKUP_KEEP or 14)
#   --tag TAG           optional label added to the file name ([a-z0-9-])
#   --compose-dir DIR   folder with the compose file (default: infra/ next to this script)
#   --service NAME      compose service name (default: postgres)
#   -h | --help

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BACKUP_DIR="${BACKUP_DIR:-$HOME/backups/zombiegrandz}"
KEEP="${BACKUP_KEEP:-14}"
TAG=""
COMPOSE_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
SERVICE="postgres"

log() { printf '%s [backup-db] %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*"; }
die() { printf '%s [backup-db] ERROR: %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*" >&2; exit 1; }
usage() { sed -n '2,24p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; }

while [[ $# -gt 0 ]]; do
  case "$1" in
    --dir)         [[ $# -ge 2 ]] || die "$1 needs a value"; BACKUP_DIR="$2"; shift 2 ;;
    --keep)        [[ $# -ge 2 ]] || die "$1 needs a value"; KEEP="$2"; shift 2 ;;
    --tag)         [[ $# -ge 2 ]] || die "$1 needs a value"; TAG="$2"; shift 2 ;;
    --compose-dir) [[ $# -ge 2 ]] || die "$1 needs a value"; COMPOSE_DIR="$2"; shift 2 ;;
    --service)     [[ $# -ge 2 ]] || die "$1 needs a value"; SERVICE="$2"; shift 2 ;;
    -h|--help)     usage; exit 0 ;;
    *) die "unknown argument: $1 (see --help)" ;;
  esac
done

[[ "$KEEP" =~ ^[0-9]+$ && "$KEEP" -ge 1 ]] || die "--keep must be an integer >= 1 (got '$KEEP')"
[[ -z "$TAG" || "$TAG" =~ ^[a-z0-9][a-z0-9-]{0,39}$ ]] || die "--tag may only contain a-z, 0-9 and '-'"
[[ -d "$COMPOSE_DIR" ]] || die "compose folder not found: $COMPOSE_DIR"
command -v docker >/dev/null 2>&1 || die "docker not found"
command -v flock >/dev/null 2>&1 || die "flock not found (apt-get install util-linux)"

compose() { (cd "$COMPOSE_DIR" && docker compose "$@"); }

mkdir -p "$BACKUP_DIR"
chmod 700 "$BACKUP_DIR"
exec 9>"$BACKUP_DIR/.lock"
flock -w 600 9 || die "another backup/restore holds $BACKUP_DIR/.lock"

if ! compose ps --status running --services </dev/null | grep -x "$SERVICE" >/dev/null; then
  die "compose service '$SERVICE' is not running in $COMPOSE_DIR (cd $COMPOSE_DIR && docker compose up -d $SERVICE)"
fi

# shellcheck disable=SC2016  # $POSTGRES_* must expand inside the container, not here
DB_NAME="$(compose exec -T "$SERVICE" sh -c 'printf %s "${POSTGRES_DB:-$POSTGRES_USER}"' </dev/null)"
[[ "$DB_NAME" =~ ^[A-Za-z0-9_]+$ ]] || die "unexpected database name from the container: '$DB_NAME'"

stamp="$(date -u +%Y%m%dT%H%M%SZ)"
name="zgz-${DB_NAME}-${stamp}${TAG:+-$TAG}.sql.gz"
final="$BACKUP_DIR/$name"
partial="$final.partial"
trap 'rm -f -- "$partial"' EXIT

log "Dumping database '$DB_NAME' -> $final"
umask 077
# shellcheck disable=SC2016  # $POSTGRES_* must expand inside the container, not here
compose exec -T "$SERVICE" sh -c 'pg_dump -U "$POSTGRES_USER" -d "${POSTGRES_DB:-$POSTGRES_USER}" --no-password --encoding=UTF8' </dev/null \
  | gzip -6 > "$partial"

gzip -t "$partial" || die "gzip check failed for $partial"
if ! gzip -dc "$partial" | tail -n 20 | grep 'PostgreSQL database dump complete' >/dev/null; then
  die "dump is incomplete (no 'PostgreSQL database dump complete' marker)"
fi
mv -f -- "$partial" "$final"
trap - EXIT
log "OK: $(du -h "$final" | cut -f1) written"

# Rotation: newest first by the timestamp in the name; only our own files for this DB.
pattern="^zgz-${DB_NAME}-[0-9]{8}T[0-9]{6}Z(-[a-z0-9-]+)?\.sql\.gz$"
mapfile -t backups < <(find "$BACKUP_DIR" -maxdepth 1 -type f -name "zgz-${DB_NAME}-*.sql.gz" -printf '%f\n' \
  | grep -E "$pattern" | sort -r || true)
if [[ ${#backups[@]} -gt $KEEP ]]; then
  for old in "${backups[@]:$KEEP}"; do
    log "Rotating out $old"
    rm -f -- "${BACKUP_DIR:?}/$old"
  done
fi
log "Done. ${#backups[@]} backup(s) before rotation, keeping at most $KEEP in $BACKUP_DIR"
