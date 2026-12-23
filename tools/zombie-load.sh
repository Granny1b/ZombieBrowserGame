#!/usr/bin/env bash
# A game server and headless bots of the same Linux build on one machine (WSL or Linux), for the numbers of ADR 025.
#   tools/zombie-load.sh <build folder> <output folder> <zombies> <bots> <seconds> [server options...]
# Ports: ws 7900, udp 7901 (PORT, UDP). BOT_ARGS: options for every bot. SPAWN=x,z,radius: where they start; default
# Alder Crossing on the island; SPAWN=none: the map's own places. Then: tools/zombie-load.py <output folder>...
# SNIPERS=5: the first 5 bots stand still and look for somebody to shoot through a scope (ADR 038). TARGETS=1: the others only strafe.
# From the PC, with the PC quiet:  tools/unity-slot.sh --alone wsl -e bash tools/zombie-load.sh ...
set -u
build=$1 out=$2 zombies=$3 bots=$4 seconds=$5; shift 5
port=${PORT:-7900} udp=${UDP:-7901} spawn=${SPAWN:--20,-60,60}
weapons=(ar_carbine ar_carbine shotgun_pump ar_battle ar_carbine pistol_light sniper_bolt pistol_heavy)
[ -n "${WEAPONS:-}" ] && read -r -a weapons <<< "$WEAPONS"
mkdir -p "$out"; rm -f "$out"/*.log "$out"/ss-* "$out"/first "$out"/last
out=$(cd "$out" && pwd)
cd "$build" || exit 1
game="./GameServer.x86_64 -batchmode -nographics"
place=(); [ "$spawn" = none ] || place=(-spawnNear "$spawn")
pids=()
stop() { [ ${#pids[@]} -gt 0 ] && kill "${pids[@]}" 2>/dev/null; sleep 1; kill "$server" 2>/dev/null; wait 2>/dev/null; }
trap stop EXIT
$game -port "$port" -udpPort "$udp" -serverId 1 -statsInterval 5 -allowDevLoadout -zeroSpread -maxPlayers 0 -zombies "$zombies" "${place[@]}" "$@" \
  -logFile - > "$out/server.log" 2>&1 &
server=$!
for _ in $(seq 60); do grep -q 'server-stats' "$out/server.log" && break; sleep 0.5; done
for i in $(seq "$bots"); do
  weapon=${weapons[$((i % ${#weapons[@]}))]} kind=()
  if [ "$i" -le "${SNIPERS:-0}" ]; then weapon=sniper_bolt; kind=(-botSniper -botLoot off); elif [ -n "${TARGETS:-}" ]; then kind=(-strafe); fi
  # shellcheck disable=SC2086
  $game -bot -connect "ws://127.0.0.1:$port" -botWeapon "weapon.$weapon" ${kind[@]+"${kind[@]}"} -statsInterval 10 ${BOT_ARGS:-} \
    -logFile - > "$out/bot$i.log" 2>&1 &
  pids+=($!); sleep 0.3
done
sleep 10
ss -tinH "sport = :$port" > "$out/ss-1" 2>/dev/null; date +%s.%N >> "$out/ss-1"
grep -c server-stats "$out/server.log" > "$out/first"
sleep "$seconds"
ss -tinH "sport = :$port" > "$out/ss-2" 2>/dev/null; date +%s.%N >> "$out/ss-2"
grep -c server-stats "$out/server.log" > "$out/last"
