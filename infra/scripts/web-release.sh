#!/usr/bin/env bash
# web-release.sh - VM side of putting the web page (the WebGL client) online.
#
#   infra/webgl/                    the page that is online; the proxy has this very folder mounted
#   infra/webgl-builds/20261224-101500/   one folder per release (UTC time), each a whole page
#   infra/webgl-builds/current  -> 20261224-101500   (the release that infra/webgl is a copy of)
#   infra/webgl-builds/previous -> 20261223-090000   (rollback target)
#
# deploy-web.ps1 (on the PC) uploads a .tar.gz and runs this script over ssh. By hand on the VM:
#
#   bash infra/scripts/web-release.sh status
#   bash infra/scripts/web-release.sh rollback
#
# Commands:
#   prepare                               create webgl-builds/ and print BUILDS_DIR=<abs path>
#   activate <archive> <release-id> <keep>   unpack, compare every checksum, put online, prune
#   rollback                              put the previous release online (again: back to the newer one)
#   status                                show the releases and whether the page online is still the current one
#
# The new page is made ready beside the live one and then moved in by renames, index.html last, so old and new are mixed for some
# milliseconds only. If the VM goes down in just that moment, the note webgl-builds/.switching is left, and the next prepare,
# activate or rollback puts that release online completely. A page that somebody copied into infra/webgl by hand is kept as a
# release before it is replaced. Names that begin with a dot are not part of the page and stay where they are (.gitkeep).
#
# Options (before the command):
#   --repo <path>   repo root on the VM (default: two levels above this script; '~/' is expanded)

set -euo pipefail

readonly RELEASE_NAME=web-release SCRIPT="${BASH_SOURCE[0]}"
if ! declare -F read_arguments >/dev/null; then # sent from the PC it is above already
  # shellcheck source-path=SCRIPTDIR source=release-common.sh
  . "$(dirname "$SCRIPT")/release-common.sh"
fi

read_arguments "$@"
readonly INFRA CMD
readonly BUILDS="$INFRA/webgl-builds"
readonly LIVE="$INFRA/webgl"
readonly SWITCHING="$BUILDS/.switching"
readonly SPARE_KB=20480 # stays free after the copy
export LC_ALL=C # one order of names everywhere

# ---------------------------------------------------------------- helpers
check_folders() {
  local value=""
  [[ -d "$LIVE" && -w "$LIVE" ]] || die "$LIVE is not a folder that $(id -un) can write to"
  # Only this one line of .env is looked at: the rest is secret.
  if [[ -e "$INFRA/.env" ]]; then
    [[ -r "$INFRA/.env" ]] || die "cannot read $INFRA/.env, so it is not known which folder the proxy serves"
    value="$(grep -E '^[[:space:]]*(export[[:space:]]+)?WEBGL_BUILD_DIR=' "$INFRA/.env" | tail -n 1 | tr -d '\r' \
               | sed -E 's/^[^=]*=//; s/[[:space:]]+#.*$//; s/^[[:space:]]+//; s/[[:space:]]+$//; s/^"(.*)"$/\1/; s/^'\''(.*)'\''$/\1/' || true)"
  fi
  value="${value:-./webgl}"
  [[ "$(cd "$INFRA" && cd -- "$value" 2>/dev/null && pwd -P)" == "$(cd "$LIVE" && pwd -P)" ]] \
    || die "WEBGL_BUILD_DIR in infra/.env is '$value', so the proxy does not serve infra/webgl. Set it to ./webgl first."
  mkdir -p "$BUILDS"
  [[ -w "$BUILDS" ]] || die "$BUILDS is not writable by $(id -un)"
  [[ "$(stat -c %d "$BUILDS")" == "$(stat -c %d "$LIVE")" ]] || die "$BUILDS and $LIVE are on different disks; a page can only be renamed on one"
}

entries() { find "$1" -mindepth 1 -maxdepth 1 ! -name '.*' -printf '%f\n'; }

page_files() { (cd "$1" && find . -mindepth 1 -path './.*' -prune -o -type f -print | sort); }

write_checksums() {
  # Of every file of the page, as "sha256sum" writes them. deploy-web.ps1 makes the same list on the PC.
  (cd "$1" && find . -mindepth 1 -path './.*' -prune -o -type f -print0 | sort -z | xargs -0 sha256sum > .sha256)
}

differences() {
  # differences <page> <checksums>: prints what is not as the list says; nothing = the same files with the same contents.
  local page="$1" list="$2"
  [[ -f "$list" ]] || { echo "no list of checksums"; return 0; }
  diff <(sed -E 's/^\\?[0-9a-f]{64} [ *]//' "$list" | sort) <(page_files "$page") | sed -n 's/^< /missing: /p; s/^> /not in the list: /p' || true
  (cd "$page" && sha256sum --quiet -c "$list" 2>&1) || true
}

missing_part() {
  # Prints what this folder lacks to be a page that starts; nothing = whole.
  local page="$1" part file found
  [[ -s "$page/index.html" ]] || { echo "index.html"; return 0; }
  for part in loader.js framework.js data wasm; do
    found=""
    while IFS= read -r file; do
      if grep -qF -- "/$file\"" "$page/index.html"; then found="$file"; fi
    done < <(find "$page/Build" -maxdepth 1 -type f -size +0 \( -name "*.$part" -o -name "*.$part.br" \) -printf '%f\n' 2>/dev/null)
    [[ -n "$found" ]] || { echo "Build/*.$part with the name that index.html asks for"; return 0; }
  done
}

free_kb() { df -Pk "$BUILDS" | awk 'NR==2 {print $4}'; }

clean_half_switch() { rm -rf -- "$BUILDS/.next" "$BUILDS/.gone"; }

go_live() {
  # Puts a release online and sets current/previous. Can be repeated: the release itself is only copied, never moved.
  local id="$1" next="$BUILDS/.next" gone="$BUILDS/.gone" cur name wrong need free new=() old=()
  [[ -d "$BUILDS/$id" ]] || die "release $id does not exist"
  clean_half_switch
  need="$(du -sk "$BUILDS/$id" | cut -f 1)"
  free="$(free_kb)"
  (( free >= need + SPARE_KB )) \
    || die "only $((free / 1024)) MB are free, and the page needs $((need / 1024 + SPARE_KB / 1024)) (the page online was not touched)"
  trap clean_half_switch EXIT # the database may be on the same disk
  mkdir "$gone"
  cp -a "$BUILDS/$id" "$next"
  wrong="$(differences "$next" "$BUILDS/$id/.sha256")"
  [[ -z "$wrong" ]] || die "release $id is damaged (the page online was not touched):
$wrong"
  # Browsers ask with a mark made from date and size whether their copy is still good. So a page that comes back gets new dates.
  find "$next" -exec touch {} +
  chmod -R u+rwX,go+rX,go-w "$next" # Caddy reads as another user
  mapfile -t new < <(entries "$next" | grep -vx index.html)
  mapfile -t old < <(entries "$LIVE" | grep -vx index.html)
  for name in "${old[@]}"; do
    [[ ! -d "$LIVE/$name" || -w "$LIVE/$name" ]] || die "$LIVE/$name belongs to somebody else and cannot be moved (the page online was not touched)"
  done
  sync -f "$next" 2>/dev/null || true # a power cut after the renames must not leave empty files

  # From here until the note is gone nothing is printed and no signal ends it: a lost connection must not stop it in the middle.
  trap '' HUP INT TERM
  write_note "$SWITCHING" "$id" || die "cannot write $SWITCHING (is the disk full?). The page online was not touched."
  trap - EXIT
  { [[ ${#old[@]} -eq 0 ]] || mv -f -- "${old[@]/#/"$LIVE/"}" "$gone/"; } \
    && mv -f -- "${new[@]/#/"$next/"}" "$LIVE/" \
    && mv -fT -- "$next/index.html" "$LIVE/index.html" \
    || die "THE PAGE ONLINE IS NOT WHOLE: the switch to $id broke off. 'web-release.sh prepare' tries again."
  cur="$(link_target current)"
  if [[ "$cur" != "$id" ]]; then
    if [[ -n "$cur" && -d "$BUILDS/$cur" ]]; then swap_link previous "$cur"; fi
    swap_link current "$id"
  fi
  rm -f -- "$SWITCHING"
  trap - HUP INT TERM
  clean_half_switch
}

finish_broken_switch() {
  [[ -f "$SWITCHING" ]] || return 0
  local id
  id="$(<"$SWITCHING")"
  if [[ "$id" =~ $RELEASE_RE && -d "$BUILDS/$id" && -z "$(differences "$BUILDS/$id" "$BUILDS/$id/.sha256")" ]]; then
    warn "an earlier run broke off while it switched to $id; putting that page online completely"
    go_live "$id"
  else
    warn "an earlier run broke off while it switched to '$id', which is gone or damaged. Until a deploy or a rollback the page online may not be whole."
    rm -f -- "$SWITCHING"
  fi
}

keep_page_put_there_by_hand() {
  # What is online but is not the current release becomes one, so that a rollback can bring it back.
  local cur missing time id incoming
  [[ -n "$(entries "$LIVE")" ]] || return 0
  cur="$(link_target current)"
  if [[ -n "$cur" && -z "$(differences "$LIVE" "$BUILDS/$cur/.sha256")" ]]; then return 0; fi
  missing="$(missing_part "$LIVE")"
  if [[ -n "$missing" ]]; then
    warn "the page online is not whole (it lacks $missing), so no copy of it is kept"
    return 0
  fi
  time="$(stat -c %Y "$LIVE/index.html")"
  while id="$(date -u -d "@$time" +%Y%m%d-%H%M%S)"; [[ -e "$BUILDS/$id" ]]; do time=$((time + 1)); done
  incoming="$BUILDS/.incoming-$id"
  rm -rf -- "$incoming"
  mkdir "$incoming"
  entries "$LIVE" | while IFS= read -r name; do cp -a -- "$LIVE/$name" "$incoming/"; done
  write_checksums "$incoming"
  write_release_file "$incoming" "$id" "BY_HAND=yes"
  mv -T "$incoming" "$BUILDS/$id"
  if [[ -n "$cur" && -d "$BUILDS/$cur" ]]; then swap_link previous "$cur"; fi
  swap_link current "$id"
  log "The page that was online had been put there by hand. It is kept as release $id."
}

# ---------------------------------------------------------------- commands
cmd_prepare() {
  check_folders
  take_lock
  finish_broken_switch
  clean_half_switch
  clean_stale_uploads
  printf 'BUILDS_DIR=%s\n' "$BUILDS"
  printf 'FREE_KB=%s\n' "$(free_kb)"
}

cmd_activate() {
  [[ $# -eq 3 ]] || die "usage: activate <archive> <release-id> <keep>"
  local archive="$1" id="$2" keep="$3" wrong name
  [[ "$id" =~ $RELEASE_RE ]] || die "release id '$id' must look like YYYYMMDD-HHMMSS"
  [[ "$keep" =~ ^[0-9]+$ && "$keep" -ge 1 ]] || die "keep must be an integer >= 1 (got '$keep')"
  [[ -f "$archive" ]] || die "archive not found: $archive"
  check_folders
  take_lock
  finish_broken_switch

  local dest="$BUILDS/$id" staging="$BUILDS/.incoming-$id"
  [[ ! -e "$dest" ]] || die "release $id already exists at $dest"

  # On any failure: remove the half-extracted staging folder and the upload.
  # shellcheck disable=SC2064  # expand now: the locals are gone when the trap fires
  trap "rm -rf -- $(printf '%q' "$staging"); rm -f -- $(printf '%q' "$archive")" EXIT
  rm -rf -- "$staging"
  mkdir "$staging"

  log "Unpacking $(basename "$archive") into webgl-builds/$id"
  tar -xzf "$archive" -C "$staging" --no-same-owner
  [[ -z "$(find "$staging" ! -type f ! -type d -print -quit)" ]] || die "the archive holds something that is neither a file nor a folder"
  wrong="$(differences "$staging" "$staging/.sha256")"
  [[ -z "$wrong" ]] || die "the build did not arrive as it was sent (the page online was not touched):
$wrong"
  wrong="$(missing_part "$staging")"
  [[ -z "$wrong" ]] || die "the build lacks $wrong (the page online was not touched)"
  for name in TemplateData licenses; do
    [[ -n "$(find "$staging/$name" -type f -print -quit 2>/dev/null)" ]] || die "the build lacks $name/ (the page online was not touched)"
  done
  write_release_file "$staging" "$id"
  mv -T "$staging" "$dest"
  rm -f -- "$archive"
  trap - EXIT

  keep_page_put_there_by_hand
  go_live "$id"
  local prev
  prev="$(link_target previous)"
  log "Online: $id${prev:+ (previous -> $prev)}"
  prune_releases "$keep"
  clean_stale_uploads
}

cmd_rollback() {
  [[ -d "$BUILDS" ]] || die "no releases at $BUILDS (nothing was put online with deploy-web.ps1 yet)"
  check_folders
  take_lock
  finish_broken_switch
  keep_page_put_there_by_hand
  local prev
  prev="$(link_target previous)"
  [[ -n "$prev" ]] || die "there is no 'previous' page to go back to"
  [[ -d "$BUILDS/$prev" ]] || die "previous points at '$prev', which no longer exists"
  go_live "$prev"
  log "Rolled back: online is $prev (previous -> $(link_target previous); run rollback again to undo)"
}

cmd_status() {
  if [[ ! -d "$BUILDS" ]]; then log "Nothing was put online with deploy-web.ps1 yet ($BUILDS does not exist)."; return 0; fi
  show_releases
  local cur
  cur="$(link_target current)"
  if [[ -f "$SWITCHING" ]]; then
    warn "a switch to $(<"$SWITCHING") broke off: the page online may not be whole. 'web-release.sh prepare' finishes it."
  elif [[ -n "$cur" && -z "$(differences "$LIVE" "$BUILDS/$cur/.sha256")" ]]; then
    log "The page online is release $cur."
  else
    warn "the page online is not the current release: somebody changed infra/webgl by hand"
  fi
}

case "$CMD" in
  prepare)  cmd_prepare ;;
  activate) cmd_activate "${ARGS[@]}" ;;
  rollback) cmd_rollback ;;
  status)   cmd_status ;;
  *) die "unknown command '$CMD' (prepare | activate | rollback | status)" ;;
esac
