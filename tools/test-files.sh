#!/bin/bash
# The source files of the game-free test build (test.exe), one per line, sorted: every src/Core/*.cs and
# src/Core/Net/*.cs, every tests/*.cs, except what is excluded here. tools/test.sh builds from this list.
#
#   tools/test-files.sh             the files that go into test.exe
#   tools/test-files.sh --excluded  the files left out on purpose, each with its reason
#
# museum/src/OpTable.cs (which permission each Museum action needs) is game-free and is in the list.
# src/Mod/ (the game's side) is never in it. SteamTransport.cs is in the list: it is wrapped in #if !NOSTEAM and
# the tests build with -d:NOSTEAM, so it compiles to nothing.
set -euo pipefail
cd "$(dirname "$0")/.."
EXCLUDED=(
  "tests/GameApiStubs.cs|stubs of game types; not ported (nothing game-free needs them)"
)
if [ "${1:-}" = "--excluded" ]; then
  for e in "${EXCLUDED[@]}"; do echo "${e%%|*} ${e#*|}"; done
  echo "src/Mod/ the game's side: names game, Unity and Harmony types"
  exit 0
fi
skip() { local e; for e in "${EXCLUDED[@]}"; do [ "${e%%|*}" = "$1" ] && return 0; done; return 1; }
{
  for f in src/Core/*.cs src/Core/Net/*.cs src/Core/Coop/*.cs museum/src/OpTable.cs tests/*.cs; do
    [ -f "$f" ] || continue
    skip "$f" || echo "$f"
  done
} | LC_ALL=C sort -u
