#!/bin/bash
# Prints the PC scenarios to run, affected ones first and coop-marathon always last (one name per line, then "# names" hints on stderr).
#   tools/pick-scenarios.sh                 changed files = git diff against origin/main (plus uncommitted)
#   tools/pick-scenarios.sh --affected      only the affected scenarios (plus the marathon)
#   tools/pick-scenarios.sh --files a b ... use these paths instead of git diff
#   tools/pick-scenarios.sh --no-marathon   leave the marathon out
#   tools/pick-scenarios.sh --game museum  Museum: map museum/tools/scenario-map.txt, last = soak, suites coop-suite and coop-systems
# The map is tools/scenario-map.txt (shared with tools/windows/run-scenarios.ps1 -Changed).
set -euo pipefail
cd "$(dirname "$0")/.."
only=0; marathon=1; files=(); game=hospital
while [ $# -gt 0 ]; do
  case "$1" in
    --affected) only=1 ;;
    --no-marathon) marathon=0 ;;
    --game) shift; game="${1:-}" ;;
    --files) shift; while [ $# -gt 0 ]; do files+=("$1"); shift; done; break ;;
    *) echo "pick-scenarios: unknown option $1" >&2; exit 2 ;;
  esac
  shift
done
if [ ${#files[@]} -eq 0 ]; then
  base=origin/main; git rev-parse --verify -q "$base" >/dev/null || base=main
  while IFS= read -r f; do [ -n "$f" ] && files+=("$f"); done < <({ git diff --name-only "$base"...HEAD; git diff --name-only HEAD; } 2>/dev/null | sort -u)
fi
MAP=tools/scenario-map.txt; SCN=tests/scenarios; LAST=coop-marathon
SUITE=" coop-features coop-contest coop-client-actions coop-two coop-joinedge coop-ux coop-lifecycle "
DEFAULT="smoke-solo coop-suite coop-systems coop-events coop-pairs coop-random coop-plots coop-races coop-gaps coop-dlc coop-career coop-three coop-four coop-soak coop-random-long"   # same as run-scenarios.ps1 (which also puts career-prep before coop-career)
case "$game" in hospital) ;; museum)
  MAP=museum/tools/scenario-map.txt; SCN=museum/tests/scenarios; LAST=soak
  SUITE=" coop-two client-actions staff-actions conflicts "
  DEFAULT="smoke-solo coop-suite coop-systems session-life host-idle" ;;
  *) echo "pick-scenarios: unknown game $game" >&2; exit 2 ;; esac
picked=()
add() { local s="$1"; case "$SUITE" in *" $s "*) s=coop-suite ;; esac
  case "$game:$s" in museum:economy|museum:staff-ops|museum:items|museum:plots-rooms) s=coop-systems ;; esac
  [ "$s" = "$LAST" ] && return 0
  local p; for p in "${picked[@]:-}"; do [ "$p" = "$s" ] && return 0; done; picked+=("$s"); }
for f in "${files[@]:-}"; do
  [ -n "$f" ] || continue
  while IFS=$'\t' read -r rx targets; do
    case "$rx" in ''|'#'*) continue ;; esac
    if [[ "$f" =~ $rx ]]; then
      if [ "$targets" = "@1" ]; then n="${BASH_REMATCH[1]}"; [ -f "$SCN/$n.txt" ] && add "$n"
      else IFS=, read -ra ts <<<"$targets"; for t in "${ts[@]}"; do add "$t"; done; fi
      break   # first matching rule wins
    fi
  done < "$MAP"
done
out=("${picked[@]:-}")
if [ "$only" = 0 ]; then for d in $DEFAULT; do add "$d"; done; out=("${picked[@]}"); fi
for s in "${out[@]:-}"; do [ -n "$s" ] && echo "$s"; done
[ "$marathon" = 1 ] && echo "$LAST"
exit 0
