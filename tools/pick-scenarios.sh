#!/bin/bash
# Prints the PC scenarios to run, affected ones first and coop-marathon always last (one name per line, then "# names" hints on stderr).
#   tools/pick-scenarios.sh                 changed files = git diff against origin/main (plus uncommitted)
#   tools/pick-scenarios.sh --affected      only the affected scenarios (plus the marathon)
#   tools/pick-scenarios.sh --files a b ... use these paths instead of git diff
#   tools/pick-scenarios.sh --no-marathon   leave the marathon out
# The map is tools/scenario-map.txt (shared with tools/windows/run-scenarios.ps1 -Changed).
set -euo pipefail
cd "$(dirname "$0")/.."
only=0; marathon=1; files=()
while [ $# -gt 0 ]; do
  case "$1" in
    --affected) only=1 ;;
    --no-marathon) marathon=0 ;;
    --files) shift; while [ $# -gt 0 ]; do files+=("$1"); shift; done; break ;;
    *) echo "pick-scenarios: unknown option $1" >&2; exit 2 ;;
  esac
  shift
done
if [ ${#files[@]} -eq 0 ]; then
  base=origin/main; git rev-parse --verify -q "$base" >/dev/null || base=main
  while IFS= read -r f; do [ -n "$f" ] && files+=("$f"); done < <({ git diff --name-only "$base"...HEAD; git diff --name-only HEAD; } 2>/dev/null | sort -u)
fi
SUITE=" coop-features coop-contest coop-client-actions coop-two coop-joinedge coop-ux coop-lifecycle "
DEFAULT="smoke-solo coop-suite coop-systems coop-three coop-four coop-soak"
picked=()
add() { local s="$1"; case "$SUITE" in *" $s "*) s=coop-suite ;; esac
  [ "$s" = coop-marathon ] && return 0
  local p; for p in "${picked[@]:-}"; do [ "$p" = "$s" ] && return 0; done; picked+=("$s"); }
for f in "${files[@]:-}"; do
  [ -n "$f" ] || continue
  while IFS=$'\t' read -r rx targets; do
    case "$rx" in ''|'#'*) continue ;; esac
    if [[ "$f" =~ $rx ]]; then
      if [ "$targets" = "@1" ]; then n="${BASH_REMATCH[1]}"; [ -f "tests/scenarios/$n.txt" ] && add "$n"
      else IFS=, read -ra ts <<<"$targets"; for t in "${ts[@]}"; do add "$t"; done; fi
      break   # first matching rule wins
    fi
  done < tools/scenario-map.txt
done
out=("${picked[@]:-}")
if [ "$only" = 0 ]; then for d in $DEFAULT; do add "$d"; done; out=("${picked[@]}"); fi
for s in "${out[@]:-}"; do [ -n "$s" ] && echo "$s"; done
[ "$marathon" = 1 ] && echo coop-marathon
exit 0
