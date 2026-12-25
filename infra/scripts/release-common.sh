#!/usr/bin/env bash
# release-common.sh - what gameserver-release.sh and web-release.sh have in common: one folder per release, named by its UTC time,
# the links current and previous, one run at a time. Not a command: the two scripts read it from the folder they lie in, and the
# deploy scripts on the PC send it in front of them.
#
# A script sets RELEASE_NAME (in front of its messages) and SCRIPT (its own path), calls read_arguments "$@" and then sets BUILDS,
# the folder with its releases.

readonly RELEASE_RE='^[0-9]{8}-[0-9]{6}$'

log()  { printf '[%s] %s\n' "$RELEASE_NAME" "$*"; }
warn() { printf '[%s] WARNING: %s\n' "$RELEASE_NAME" "$*" >&2; }
die()  { printf '[%s] ERROR: %s\n' "$RELEASE_NAME" "$*" >&2; exit 1; }

usage() { sed -n '2,/^$/p' "$SCRIPT" 2>/dev/null | sed 's/^# \{0,1\}//' || true; }

expand_home() {
  # shellcheck disable=SC2088  # matching a literal "~/" on purpose
  case "$1" in
    "~")   printf '%s\n' "$HOME" ;;
    "~/"*) printf '%s/%s\n' "$HOME" "${1#\~/}" ;;
    *)     printf '%s\n' "$1" ;;
  esac
}

read_arguments() {
  # [--repo <path>] <command> [arguments of the command]  ->  INFRA, CMD, ARGS
  local repo=""
  while [[ $# -gt 0 ]]; do
    case "$1" in
      --repo)   [[ $# -ge 2 ]] || die "--repo needs a value"; repo="$2"; shift 2 ;;
      --repo=*) repo="${1#--repo=}"; shift ;;
      -h|--help) usage; exit 0 ;;
      --) shift; break ;;
      -*) die "unknown option: $1 (see --help)" ;;
      *) break ;;
    esac
  done
  [[ $# -ge 1 ]] || { usage; die "missing command"; }
  CMD="$1"; shift
  ARGS=("$@")

  if [[ -z "$repo" ]]; then
    [[ -f "$SCRIPT" ]] || die "--repo is required when the script is not run from a file"
    repo="$(cd "$(dirname "$SCRIPT")/../.." && pwd)"
  fi
  repo="$(expand_home "$repo")"
  [[ -d "$repo/infra" ]] || die "no infra/ folder in repo path '$repo' (wrong --repo / -RemoteRepoPath? run setup-vm.sh first)"
  INFRA="$(cd "$repo" && pwd)/infra"
}

link_target() {
  # Prints the target of builds/<name> if it is a symlink, nothing otherwise.
  local p="$BUILDS/$1"
  if [[ -L "$p" ]]; then readlink "$p"; fi
}

swap_link() {
  # Atomically point builds/<name> at <target> (relative): ln -sfn + mv -T.
  local name="$1" target="$2" tmp
  if [[ -e "$BUILDS/$name" && ! -L "$BUILDS/$name" ]]; then
    die "$BUILDS/$name exists and is not a symlink; move it away by hand first"
  fi
  tmp="$BUILDS/.$name.tmp.$$"
  ln -sfn "$target" "$tmp"
  mv -Tf "$tmp" "$BUILDS/$name"
}

write_note() {
  # write_note <file> <line>... - whole or not at all, and on the disk before the script goes on: it is read after a power cut.
  local note="$1"; shift
  { printf '%s\n' "$@" > "$note.new"; } 2>/dev/null || { rm -f -- "$note.new" 2>/dev/null; return 1; }
  sync "$note.new" 2>/dev/null || true
  mv -f -- "$note.new" "$note" 2>/dev/null || return 1
  sync "$(dirname "$note")" 2>/dev/null || true
}

take_lock() {
  # take_lock [seconds to wait, default 0]
  command -v flock >/dev/null 2>&1 || die "flock not found (apt-get install util-linux)"
  exec 9>"$BUILDS/.deploy.lock"
  flock -w "${1:-0}" 9 || die "another deploy/rollback is running on this VM (lock: $BUILDS/.deploy.lock)"
}

list_releases() {
  # Newest first. Only folders named like a release id are considered.
  find "$BUILDS" -mindepth 1 -maxdepth 1 -type d -printf '%f\n' 2>/dev/null \
    | grep -E "$RELEASE_RE" | sort -r || true
}

show_releases() {
  local cur prev r mark
  cur="$(link_target current)"
  prev="$(link_target previous)"
  log "builds:   $BUILDS"
  log "current:  ${cur:-<none>}"
  log "previous: ${prev:-<none>}"
  while IFS= read -r r; do
    [[ -n "$r" ]] || continue
    mark=""
    [[ "$r" == "$cur" ]] && mark=" <- current"
    [[ "$r" == "$prev" ]] && mark=" <- previous"
    log "  $r$mark"
  done < <(list_releases)
}

clean_stale_uploads() {
  # Leftovers of failed deploys: an upload whose activate never ran (scp cut off, ssh
  # failed to connect) or a staging folder from a killed extract. Only entries older than
  # 60 minutes, so an upload that is still in progress (its mtime keeps moving) is safe.
  local f
  while IFS= read -r -d '' f; do
    log "Removing stale leftover $(basename "$f")"
    rm -rf -- "$f"
  done < <(find "$BUILDS" -mindepth 1 -maxdepth 1 -mmin +60 \
             \( \( -type f -name '.upload-*.tar.gz' \) -o \( -type d -name '.incoming-*' \) \) -print0 2>/dev/null)
}

prune_releases() {
  local keep="$1" cur prev n=0 r
  cur="$(link_target current)"
  prev="$(link_target previous)"
  while IFS= read -r r; do
    [[ -n "$r" ]] || continue
    n=$((n + 1))
    if [[ $n -le $keep || "$r" == "$cur" || "$r" == "$prev" ]]; then continue; fi
    log "Pruning old build $r"
    rm -rf -- "${BUILDS:?}/$r"
  done < <(list_releases)
}

write_release_file() {
  # write_release_file <folder> <release-id> [more lines]: who put this release there and when
  local dir="$1" id="$2"; shift 2
  {
    printf 'RELEASE_ID=%s\n' "$id"
    if [[ $# -gt 0 ]]; then printf '%s\n' "$@"; fi
    printf 'DEPLOYED_AT=%s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
    printf 'DEPLOYED_BY=%s\n' "$(id -un)"
  } > "$dir/.release"
}
