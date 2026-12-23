#!/usr/bin/env bash
# The evening with 20 players, played by bots before (ADR 043). One command, about seven minutes, ends by itself:
#   tools/alpha-rehearsal.sh                 [--players 20] [--zombies 500] [--keep] [--help for the rest]
# All join at once; the server restarts; the API is away for a minute; a bad line; a kick, a ban and a flood. Then a verdict for
# each check; the exit code is 0 only when all are well. When something failed, the logs and the database are kept.
# Everything runs on this PC: a throw-away PostgreSQL, the API as a program, server and bots in WSL. Nothing of it reaches the
# live server. It needs a Linux server build of this checkout (client/Builds/LinuxServer) and waits until no other Unity work
# runs (tools/unity-slot.sh --alone), because it measures.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
case " $* " in *" --help "*|*" -h "*) exec python "$here/rehearsal/stack.py" --help ;; esac
(cd "$here/../backend" && dotnet build Api/Api.csproj -v q --nologo >/dev/null) || { echo "cannot start: the API does not build" >&2; exit 2; }
PYTHONDONTWRITEBYTECODE=1 exec "$here/unity-slot.sh" --alone python "$here/rehearsal/stack.py" "$@"
