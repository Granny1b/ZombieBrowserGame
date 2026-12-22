#!/usr/bin/env bash
# Runs one command (a batch Unity, a load test) while holding one of three slots shared by every worktree on this PC,
# so parallel sessions do not overload it. Waits its turn; the exit code is the command's own.
#   tools/unity-slot.sh "$UNITY" -batchmode ...
#   tools/unity-slot.sh --short <command>     a few minutes at most (chosen tests, a generator): goes before a waiting --alone
#   tools/unity-slot.sh --alone <command>     nothing else runs: for measurements that need a quiet PC
# While an --alone waits it holds no slot, but no new long job starts. Short ones do, for as long as a long job
# is still running anyway, and otherwise for 20 minutes.
set -u
root="${ZGZ_SLOT_DIR:-$HOME/.zgz-unity-slots}"
count=3
patience="${ZGZ_ALONE_PATIENCE:-1200}"
kind=long
case "${1:-}" in --alone) kind=alone; shift ;; --short) kind=short; shift ;; esac
[ $# -gt 0 ] || { echo "usage: unity-slot.sh [--short|--alone] command..." >&2; exit 2; }
mkdir -p "$root"
held=()
drop() { rm -f "$1/pid" "$1/short"; rmdir "$1" 2>/dev/null; }
release() { for s in ${held[@]+"${held[@]}"}; do drop "$s"; done; held=(); }
trap release EXIT
trap 'exit 130' INT TERM

# Takes a lock: slot1..slot3, or "alone" (the measurement whose turn is next).
take() {
  local slot="$root/$1" pid
  if mkdir "$slot" 2>/dev/null; then [ $kind = short ] && : > "$slot/short"; echo $$ > "$slot/pid"; held+=("$slot"); return 0; fi
  pid=$(cat "$slot/pid" 2>/dev/null || true)
  # The owner is gone (killed): free the slot. The rename lets only one waiter do it.
  if [ -n "$pid" ] && ! kill -0 "$pid" 2>/dev/null && mv "$slot" "$slot.dead.$$" 2>/dev/null; then
    drop "$slot.dead.$$"
  fi
  return 1
}

# A waiting measurement goes first.
must_wait() {
  local pid since i
  pid=$(cat "$root/alone/pid" 2>/dev/null) || return 1
  kill -0 "$pid" 2>/dev/null || return 1
  [ $kind = long ] && return 0
  for i in $(seq 1 $count); do [ -e "$root/slot$i/pid" ] && [ ! -e "$root/slot$i/short" ] && return 1; done
  since=$(stat -c %Y "$root/alone/pid" 2>/dev/null) || return 1
  [ $(($(date +%s) - since)) -gt "$patience" ]
}

said=0
wait_turn() { [ $said = 1 ] || { echo "[slot] waiting for a free slot in $root" >&2; said=1; }; sleep 2; }
if [ $kind = alone ]; then
  until take alone; do wait_turn; done
  while :; do
    n=0
    for i in $(seq 1 $count); do if take "slot$i"; then n=$((n + 1)); fi; done
    [ $n = $count ] && break
    for s in "${held[@]:1}"; do drop "$s"; done # all or none: the first is "alone"
    held=("$root/alone")
    wait_turn
  done
else
  while [ ${#held[@]} = 0 ]; do
    if ! must_wait; then for i in $(seq $count -1 1); do take "slot$i" && break; done; fi
    [ ${#held[@]} -gt 0 ] || wait_turn
  done
fi
"$@"
