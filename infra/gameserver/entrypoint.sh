#!/usr/bin/env bash
# gameserver-entrypoint - ENTRYPOINT of the zgz-gameserver image (infra/gameserver/Dockerfile).
#
#   server [extra args]   run the dedicated server (service gameserver-1)
#   bots   [extra args]   run BOT_COUNT headless bot clients (service bots, see run-bots.sh)
#   <anything else>       exec it as is (e.g. "bash" for debugging)
#
# Server settings come from the environment (docker-compose.yml / infra/.env):
#   GAMESERVER_ID (1), GAMESERVER_PORT (7770), GAMESERVER_DUMMIES (0),
#   GAMESERVER_STATS_INTERVAL (5 s, decimals allowed), GAMESERVER_MAX_PLAYERS (24, 0 = no limit), GAMESERVER_CONTENT_VERSION (0),
#   GAMESERVER_WEATHER (off), GAMESERVER_WEATHER_PROFILE (the map's first), GAMESERVER_TIME (off), GAMESERVER_DAY_MINUTES (60),
#   GAMESERVER_NIGHT_MINUTES (20), GAMESERVER_NIGHT_LIGHT (100), GAMESERVER_ARGS (extra arguments, split on spaces).
# They are passed as command-line arguments (-serverId, -port, -dummies, -statsInterval) and
# stay in the environment as the game's documented fallback. GAMESERVER_ARGS and the container
# command's arguments come after them, and the game uses the last occurrence of a flag, so
# e.g. GAMESERVER_ARGS="-statsInterval 1" overrides the default.

set -euo pipefail

die() { printf '[gameserver] ERROR: %s\n' "$*" >&2; exit 1; }

GAME_DIR="${GAMESERVER_DIR:-/srv/gameserver/current}"
EXE="$GAME_DIR/${GAMESERVER_EXECUTABLE:-GameServer.x86_64}"
export GAMESERVER_EXE="$EXE"

check_build() {
  # docker-compose.yml mounts infra/gameserver/builds/current with create_host_path: false,
  # so without a deploy the container is not even created. This covers a wrong or partial build.
  [[ -d "$GAME_DIR" ]] \
    || die "no game-server build at $GAME_DIR. Deploy one from the PC: .\\infra\\scripts\\deploy-gameserver.ps1 -VmHost <vm-host>"
  [[ -f "$EXE" ]] \
    || die "$EXE not found. Is infra/gameserver/builds/current a Linux Dedicated Server build (Tools > Build > Linux Server)? Contents: $(find "$GAME_DIR" -mindepth 1 -maxdepth 1 -printf '%f ' 2>/dev/null | head -c 300)"
  [[ -x "$EXE" ]] \
    || die "$EXE is not executable. Redeploy, or on the VM: chmod +x infra/gameserver/builds/current/$(basename "$EXE")"
}

is_uint() { [[ "$1" =~ ^[0-9]+$ ]]; }
is_seconds() { [[ "$1" =~ ^[0-9]+(\.[0-9]+)?$ ]]; }

mode="${1:-server}"
case "$mode" in
  server)
    shift || true
    check_build
    id="${GAMESERVER_ID:-1}"
    port="${GAMESERVER_PORT:-7770}"
    dummies="${GAMESERVER_DUMMIES:-0}"
    stats="${GAMESERVER_STATS_INTERVAL:-5}"
    is_uint "$id"      || die "GAMESERVER_ID must be a whole number (got '$id')"
    is_uint "$port"    || die "GAMESERVER_PORT must be a whole number (got '$port')"
    is_uint "$dummies" || die "GAMESERVER_DUMMIES must be a whole number (got '$dummies')"
    is_seconds "$stats" || die "GAMESERVER_STATS_INTERVAL must be a number of seconds, e.g. 5 or 2.5 (got '$stats')"
    extra=()
    if [[ -n "${GAMESERVER_ARGS:-}" ]]; then read -r -a extra <<< "$GAMESERVER_ARGS"; fi
    release="$(sed -n 's/^RELEASE_ID=//p' "$GAME_DIR/.release" 2>/dev/null || true)"
    printf '[gameserver] starting build %s: server id %s, port %s, dummies %s, stats every %ss\n' \
      "${release:-<unknown>}" "$id" "$port" "$dummies" "$stats"
    exec "$EXE" -batchmode -nographics -logFile - \
      -server -port "$port" -serverId "$id" -dummies "$dummies" -statsInterval "$stats" \
      "${extra[@]}" "$@"
    ;;
  bots)
    shift || true
    check_build
    exec /usr/local/bin/run-bots "$@"
    ;;
  *)
    exec "$@"
    ;;
esac
