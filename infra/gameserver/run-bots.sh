#!/usr/bin/env bash
# run-bots - runs BOT_COUNT headless bot clients from the game-server build (service "bots",
# compose profile "bots"). Started by gameserver-entrypoint ("bots" command).
#
# Every bot is the same Linux Dedicated Server build started with
#   -batchmode -nographics -logFile - -bot -connect <BOT_CONNECT> [-strafe] <BOT_ARGS> [args]
# Its output is forwarded to the container log with a "[bot-NN] " prefix. A bot that exits
# is restarted after BOT_RESTART_DELAY seconds (doubling up to 60 s while it keeps failing
# quickly). The bots reconnect by themselves after a server restart; a process restart is
# only the fallback.
#
# Environment (docker-compose.yml / infra/.env):
#   GAMESERVER_EXE      path of the executable (set by the entrypoint)
#   BOT_COUNT           number of bot processes, 1..200 (default 3); more than the server has places: GAMESERVER_MAX_PLAYERS
#   BOT_STRAFE_COUNT    how many of them (bot-01 first) run as strafing targets (-strafe), default 0
#   BOT_CONNECT         server URL (default ws://gameserver-1:7770, the container network)
#   BOT_ARGS            extra arguments for every bot, split on spaces (e.g. "-statsInterval 5").
#                       {n} in them becomes the bot's number, so "-account Bot{n}" gives each its own account (ADR 043).
#                       They come after the fixed ones and the game uses the last occurrence of a
#                       flag, so BOT_ARGS="-connect wss://host/play/1" overrides BOT_CONNECT.
#   BOT_START_DELAY     seconds between bot starts (default 1; spreads Unity start-up load)
#   BOT_RESTART_DELAY   first restart delay in seconds (default 5)

set -uo pipefail

log() { printf '[bots] %s\n' "$*"; }
die() { printf '[bots] ERROR: %s\n' "$*" >&2; exit 1; }

EXE="${GAMESERVER_EXE:-/srv/gameserver/current/GameServer.x86_64}"
BOT_COUNT="${BOT_COUNT:-3}"
BOT_STRAFE_COUNT="${BOT_STRAFE_COUNT:-0}"
BOT_CONNECT="${BOT_CONNECT:-ws://gameserver-1:7770}"
BOT_START_DELAY="${BOT_START_DELAY:-1}"
BOT_RESTART_DELAY="${BOT_RESTART_DELAY:-5}"
readonly MAX_RESTART_DELAY=60

uint_in_range() {
  # uint_in_range <value> <min> <max>: a whole number (no sign) within [min, max].
  [[ "$1" =~ ^[0-9]{1,6}$ ]] || return 1
  (( 10#$1 >= $2 && 10#$1 <= $3 ))
}

[[ -x "$EXE" ]] || die "bot executable $EXE is missing or not executable"
if ! uint_in_range "$BOT_COUNT" 1 200; then
  die "BOT_COUNT must be a whole number from 1 to 200 (got '$BOT_COUNT')"
fi
BOT_COUNT=$((10#$BOT_COUNT))
if ! uint_in_range "$BOT_STRAFE_COUNT" 0 "$BOT_COUNT"; then
  die "BOT_STRAFE_COUNT must be a whole number from 0 to BOT_COUNT (got '$BOT_STRAFE_COUNT')"
fi
BOT_STRAFE_COUNT=$((10#$BOT_STRAFE_COUNT))
if ! uint_in_range "$BOT_RESTART_DELAY" 1 3600; then
  die "BOT_RESTART_DELAY must be a whole number of seconds from 1 to 3600 (got '$BOT_RESTART_DELAY')"
fi
BOT_RESTART_DELAY=$((10#$BOT_RESTART_DELAY))
[[ "$BOT_START_DELAY" =~ ^[0-9]+(\.[0-9]+)?$ ]] || die "BOT_START_DELAY must be a number of seconds (got '$BOT_START_DELAY')"
[[ "$BOT_CONNECT" =~ ^wss?://[^[:space:]]+$ ]] || die "BOT_CONNECT must be a ws:// or wss:// URL (got '$BOT_CONNECT')"

common_args=()
if [[ -n "${BOT_ARGS:-}" ]]; then read -r -a common_args <<< "$BOT_ARGS"; fi
common_args+=("$@")

run_bot() {
  # Runs one bot forever (until the container stops). Runs in a background subshell.
  local n="$1" tag started rc delay="$BOT_RESTART_DELAY"
  local -a args=(-batchmode -nographics -logFile - -bot -connect "$BOT_CONNECT")
  tag="$(printf 'bot-%02d' "$n")"
  if (( n <= BOT_STRAFE_COUNT )); then args+=(-strafe); fi
  args+=("${common_args[@]//\{n\}/$n}")
  while true; do
    printf '[%s] starting: %s %s\n' "$tag" "$(basename "$EXE")" "${args[*]}"
    started=$SECONDS
    "$EXE" "${args[@]}" 2>&1 | sed -u "s/^/[$tag] /"
    rc=${PIPESTATUS[0]}
    if (( SECONDS - started >= MAX_RESTART_DELAY )); then delay="$BOT_RESTART_DELAY"; fi
    printf '[%s] exited with code %s after %ss; restarting in %ss\n' "$tag" "$rc" "$((SECONDS - started))" "$delay"
    sleep "$delay"
    delay=$(( delay * 2 > MAX_RESTART_DELAY ? MAX_RESTART_DELAY : delay * 2 ))
  done
}

# shellcheck disable=SC2329  # invoked by the trap below
stop() {
  # docker stop / Ctrl+C: ignore further signals here, then stop every bot loop, Unity
  # process and sed in this process group, and wait for them.
  trap '' TERM INT
  log "stopping ${BOT_COUNT} bot(s)"
  kill -TERM 0 2>/dev/null
  wait
  log "stopped"
  exit 0
}
trap stop TERM INT

log "starting ${BOT_COUNT} bot(s) against ${BOT_CONNECT} (${BOT_STRAFE_COUNT} strafing)"
for (( i = 1; i <= BOT_COUNT; i++ )); do
  run_bot "$i" &
  if (( i < BOT_COUNT )); then sleep "$BOT_START_DELAY"; fi
done

# The loops never end by themselves. wait returns early when a signal arrives (stop() exits);
# if it returns otherwise, every loop was killed from outside: exit so Docker restarts us.
wait
log "all bot loops ended unexpectedly"
exit 1
