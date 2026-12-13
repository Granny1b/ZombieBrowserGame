#!/usr/bin/env bash
# restore-db.sh - restore a backup-db.sh dump. Always restores into a SCRATCH database first.
#
#   bash infra/scripts/restore-db.sh latest                 # restore test only (safe, default)
#   bash infra/scripts/restore-db.sh ~/backups/zombiegrandz/zgz-zgz-20261213T033000Z.sql.gz
#   bash infra/scripts/restore-db.sh latest --confirm       # replace the real database
#
# Without --confirm (restore test, e.g. for the "nightly backups + restore test" item):
#   1. checks the file (gzip -t + pg_dump completion marker),
#   2. drops/recreates the scratch database (default zgz_restore_scratch) and restores into it
#      in a single transaction with ON_ERROR_STOP,
#   3. prints a sanity summary (tables, estimated rows, last EF migration),
#   4. drops the scratch database again (unless --keep-scratch). The real database is untouched.
#
# With --confirm, after a successful step 1-3:
#   5. stops the 'api' service if it is running (restarted afterwards, also on failure),
#   6. in one transaction renames the real database to <db>_prerestore_<UTC timestamp> and the
#      scratch database to the real name. Nothing is deleted: the old data stays in the
#      _prerestore_ database until you drop it yourself.
#
# Options:
#   --confirm             swap the restored scratch database in as the real database
#   --scratch-db NAME     scratch database name (must contain 'scratch' or 'restore';
#                         default zgz_restore_scratch)
#   --keep-scratch        keep the scratch database after a restore test
#   --dir DIR             where 'latest' (newest zgz-<POSTGRES_DB>-* dump) is looked up
#                         (default: $BACKUP_DIR or ~/backups/zombiegrandz)
#   --compose-dir DIR     folder with the compose file (default: infra/ next to this script)
#   --service NAME        postgres compose service (default: postgres)
#   --api-service NAME    service stopped during --confirm (default: api)
#   -h | --help

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BACKUP_DIR="${BACKUP_DIR:-$HOME/backups/zombiegrandz}"
COMPOSE_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
SERVICE="postgres"
API_SERVICE="api"
SCRATCH_DB="zgz_restore_scratch"
CONFIRM=0
KEEP_SCRATCH=0
SOURCE=""

log() { printf '%s [restore-db] %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*"; }
die() { printf '%s [restore-db] ERROR: %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*" >&2; exit 1; }
usage() { sed -n '2,31p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; }

while [[ $# -gt 0 ]]; do
  case "$1" in
    --confirm)      CONFIRM=1; shift ;;
    --keep-scratch) KEEP_SCRATCH=1; shift ;;
    --scratch-db)   [[ $# -ge 2 ]] || die "$1 needs a value"; SCRATCH_DB="$2"; shift 2 ;;
    --dir)          [[ $# -ge 2 ]] || die "$1 needs a value"; BACKUP_DIR="$2"; shift 2 ;;
    --compose-dir)  [[ $# -ge 2 ]] || die "$1 needs a value"; COMPOSE_DIR="$2"; shift 2 ;;
    --service)      [[ $# -ge 2 ]] || die "$1 needs a value"; SERVICE="$2"; shift 2 ;;
    --api-service)  [[ $# -ge 2 ]] || die "$1 needs a value"; API_SERVICE="$2"; shift 2 ;;
    -h|--help)      usage; exit 0 ;;
    -*) die "unknown option: $1 (see --help)" ;;
    *)  [[ -z "$SOURCE" ]] || die "only one backup file may be given"; SOURCE="$1"; shift ;;
  esac
done
[[ -n "$SOURCE" ]] || { usage; die "missing backup file (or 'latest')"; }
[[ -d "$COMPOSE_DIR" ]] || die "compose folder not found: $COMPOSE_DIR"
command -v docker >/dev/null 2>&1 || die "docker not found"
command -v flock >/dev/null 2>&1 || die "flock not found (apt-get install util-linux)"

compose() { (cd "$COMPOSE_DIR" && docker compose "$@"); }

# ------------------------------------------------------------------ database facts
if ! compose ps --status running --services </dev/null | grep -x "$SERVICE" >/dev/null; then
  die "compose service '$SERVICE' is not running in $COMPOSE_DIR"
fi
# shellcheck disable=SC2016  # $POSTGRES_* must expand inside the container, not here
PG_USER="$(compose exec -T "$SERVICE" sh -c 'printf %s "$POSTGRES_USER"' </dev/null)"
# shellcheck disable=SC2016  # $POSTGRES_* must expand inside the container, not here
REAL_DB="$(compose exec -T "$SERVICE" sh -c 'printf %s "${POSTGRES_DB:-$POSTGRES_USER}"' </dev/null)"
[[ "$PG_USER" =~ ^[A-Za-z0-9_]+$ ]] || die "unexpected POSTGRES_USER in the container: '$PG_USER'"
[[ "$REAL_DB" =~ ^[A-Za-z0-9_]+$ ]] || die "unexpected POSTGRES_DB in the container: '$REAL_DB'"

# ------------------------------------------------------------------ pick + check the file
# Same naming as backup-db.sh: zgz-<db>-<UTC yyyymmddThhmmssZ>[-<tag>].sql.gz
BACKUP_RE="^zgz-${REAL_DB}-[0-9]{8}T[0-9]{6}Z(-[a-z0-9-]+)?\\.sql\\.gz$"
if [[ "$SOURCE" == "latest" ]]; then
  [[ -d "$BACKUP_DIR" ]] || die "backup folder not found: $BACKUP_DIR"
  # Only dumps of THIS database, newest by the timestamp in the name (not by mtime).
  latest="$(find "$BACKUP_DIR" -maxdepth 1 -type f -name "zgz-${REAL_DB}-*.sql.gz" -printf '%f\n' \
    | grep -E "$BACKUP_RE" | sort -r | head -n 1 || true)"
  [[ -n "$latest" ]] || die "no backups of database '$REAL_DB' (zgz-${REAL_DB}-<timestamp>*.sql.gz) in $BACKUP_DIR"
  SOURCE="$BACKUP_DIR/$latest"
fi
[[ -f "$SOURCE" ]] || die "backup file not found: $SOURCE"
if ! basename -- "$SOURCE" | grep -Eq "$BACKUP_RE"; then
  log "WARNING: '$(basename -- "$SOURCE")' is not named like a backup of '$REAL_DB' (zgz-${REAL_DB}-<timestamp>.sql.gz). Restoring it anyway because you named it explicitly."
fi
log "Backup file: $SOURCE ($(du -h "$SOURCE" | cut -f1))"
gzip -t "$SOURCE" || die "gzip check failed: $SOURCE"
if ! gzip -dc "$SOURCE" | tail -n 20 | grep 'PostgreSQL database dump complete' >/dev/null; then
  die "the dump is incomplete (no pg_dump completion marker); refusing to restore it"
fi

[[ "$SCRATCH_DB" =~ ^[a-z_][a-z0-9_]{0,62}$ ]] || die "scratch DB name must be lower-case [a-z0-9_], max 63 chars"
[[ "$SCRATCH_DB" == *scratch* || "$SCRATCH_DB" == *restore* ]] \
  || die "scratch DB name must contain 'scratch' or 'restore' (it gets dropped and recreated)"
case "$SCRATCH_DB" in
  "$REAL_DB"|postgres|template0|template1) die "'$SCRATCH_DB' cannot be used as the scratch database" ;;
esac

psql_exec() {
  # psql inside the postgres container; extra args follow. SQL comes from stdin.
  compose exec -T "$SERVICE" psql -X -q -v ON_ERROR_STOP=1 -U "$PG_USER" "$@"
}
db_exists() {
  # psql variables are not expanded in -c, so the query goes through stdin.
  local n
  n="$(printf '%s\n' "SELECT count(*) FROM pg_database WHERE datname = :'name';" \
        | compose exec -T "$SERVICE" psql -X -At -v ON_ERROR_STOP=1 -U "$PG_USER" -d postgres -v name="$1")"
  [[ "$n" == "1" ]]
}

mkdir -p "$BACKUP_DIR"
exec 9>"$BACKUP_DIR/.lock"
flock -w 600 9 || die "another backup/restore holds $BACKUP_DIR/.lock"

# ------------------------------------------------------------------ restore into scratch
log "Recreating scratch database '$SCRATCH_DB'"
psql_exec -d postgres -v scratch="$SCRATCH_DB" <<'SQL'
DROP DATABASE IF EXISTS :"scratch" WITH (FORCE);
CREATE DATABASE :"scratch" TEMPLATE template0;
SQL

log "Restoring into '$SCRATCH_DB' (single transaction, stop on first error)"
if ! gzip -dc "$SOURCE" | psql_exec -d "$SCRATCH_DB" --single-transaction >/dev/null; then
  die "restore into '$SCRATCH_DB' FAILED; the real database '$REAL_DB' was not touched. Scratch DB left for inspection."
fi

log "Sanity check of '$SCRATCH_DB'"
psql_exec -d "$SCRATCH_DB" <<'SQL'
ANALYZE;
\pset footer off
SELECT count(*) AS tables FROM pg_stat_user_tables;
SELECT schemaname || '.' || relname AS "table", n_live_tup AS est_rows
  FROM pg_stat_user_tables ORDER BY n_live_tup DESC, 1 LIMIT 25;
SELECT to_regclass('public."__EFMigrationsHistory"') IS NOT NULL AS has_ef \gset
\if :has_ef
SELECT "MigrationId" AS last_migration FROM public."__EFMigrationsHistory" ORDER BY 1 DESC LIMIT 1;
\else
\echo '(no __EFMigrationsHistory table in this backup)'
\endif
SQL

if [[ $CONFIRM -ne 1 ]]; then
  if [[ $KEEP_SCRATCH -eq 1 ]]; then
    log "Restore test OK. Scratch database '$SCRATCH_DB' kept (--keep-scratch)."
  else
    psql_exec -d postgres -v scratch="$SCRATCH_DB" <<'SQL'
DROP DATABASE IF EXISTS :"scratch" WITH (FORCE);
SQL
    log "Restore test OK. Scratch database dropped. The real database '$REAL_DB' was not touched."
  fi
  log "To replace '$REAL_DB' with this backup, re-run with --confirm."
  exit 0
fi

# ------------------------------------------------------------------ --confirm: swap in
stamp="$(date -u +%Y%m%d%H%M%S)"
OLD_DB="${REAL_DB:0:40}_prerestore_${stamp}"

api_was_running=0
if compose ps --status running --services </dev/null | grep -x "$API_SERVICE" >/dev/null; then
  api_was_running=1
fi
restart_api() {
  if [[ $api_was_running -eq 1 ]]; then
    log "Starting '$API_SERVICE' again"
    compose start "$API_SERVICE" </dev/null || log "WARNING: could not start '$API_SERVICE'; run: cd $COMPOSE_DIR && docker compose start $API_SERVICE"
  fi
}
trap restart_api EXIT
if [[ $api_was_running -eq 1 ]]; then
  log "Stopping '$API_SERVICE' so nothing writes during the swap"
  compose stop "$API_SERVICE" </dev/null
fi

if db_exists "$REAL_DB"; then
  log "Swapping: '$REAL_DB' -> '$OLD_DB', '$SCRATCH_DB' -> '$REAL_DB'"
  psql_exec -d postgres -v real="$REAL_DB" -v old="$OLD_DB" -v scratch="$SCRATCH_DB" <<'SQL'
SELECT count(pg_terminate_backend(pid)) AS terminated_sessions
  FROM pg_stat_activity WHERE datname IN (:'real', :'scratch') AND pid <> pg_backend_pid();
BEGIN;
ALTER DATABASE :"real" RENAME TO :"old";
ALTER DATABASE :"scratch" RENAME TO :"real";
COMMIT;
SQL
  log "Restored. The previous data is kept in database '$OLD_DB'."
  log "When you are sure it is no longer needed (needs Sam's OK), drop it with:"
  log "  cd $COMPOSE_DIR && docker compose exec $SERVICE dropdb -U $PG_USER $OLD_DB"
else
  log "Real database '$REAL_DB' does not exist; renaming '$SCRATCH_DB' -> '$REAL_DB'"
  psql_exec -d postgres -v real="$REAL_DB" -v scratch="$SCRATCH_DB" <<'SQL'
SELECT count(pg_terminate_backend(pid)) AS terminated_sessions
  FROM pg_stat_activity WHERE datname = :'scratch' AND pid <> pg_backend_pid();
ALTER DATABASE :"scratch" RENAME TO :"real";
SQL
  log "Restored into '$REAL_DB'."
fi
