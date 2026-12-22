#!/usr/bin/env bash
# Runs one command (a batch Unity, a load test) while holding one of three slots shared by every worktree on this PC,
# so parallel sessions do not overload it. Waits its turn; the exit code is the command's own.
#   tools/unity-slot.sh "$UNITY" -batchmode ...
#   tools/unity-slot.sh --alone <command>     all three slots: for measurements that need a quiet PC
set -u
root="${ZGZ_SLOT_DIR:-$HOME/.zgz-unity-slots}"
count=3
alone=0
if [ "${1:-}" = "--alone" ]; then alone=1; shift; fi
[ $# -gt 0 ] || { echo "usage: unity-slot.sh [--alone] command..." >&2; exit 2; }
mkdir -p "$root"
held=()
release() { for s in ${held[@]+"${held[@]}"}; do rm -f "$s/pid"; rmdir "$s" 2>/dev/null; done; held=(); }
trap release EXIT
trap 'exit 130' INT TERM

take() {
  local slot="$root/slot$1" pid
  if mkdir "$slot" 2>/dev/null; then echo $$ > "$slot/pid"; held+=("$slot"); return 0; fi
  pid=$(cat "$slot/pid" 2>/dev/null || true)
  # The owner is gone (killed): free the slot. The rename lets only one waiter do it.
  if [ -n "$pid" ] && ! kill -0 "$pid" 2>/dev/null && mv "$slot" "$slot.dead.$$" 2>/dev/null; then
    rm -f "$slot.dead.$$/pid"; rmdir "$slot.dead.$$" 2>/dev/null
  fi
  return 1
}

said=0
wait_turn() { [ $said = 1 ] || { echo "[slot] waiting for a free slot in $root" >&2; said=1; }; sleep 2; }
if [ $alone = 1 ]; then
  # Always in the same order, so two of these cannot block each other.
  for i in $(seq 1 $count); do until take "$i"; do wait_turn; done; done
else
  while [ ${#held[@]} = 0 ]; do
    for i in $(seq $count -1 1); do take "$i" && break; done
    [ ${#held[@]} -gt 0 ] || wait_turn
  done
fi
"$@"
