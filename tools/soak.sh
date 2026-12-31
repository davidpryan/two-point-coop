#!/bin/bash
# Long randomized co-op sessions, no game needed: every seeded suite over many seeds, cut into pieces that run at the same
# time (one per core). Prints only failures (each with the command that reruns its seed) and a summary line per suite.
#
#   tools/soak.sh                 300 seeds of each suite from seed 1
#   tools/soak.sh 2000 50001      2000 seeds of each from seed 50001 (new ground: use a start nobody ran yet)
#   SUITES="SessionStress" tools/soak.sh 1000     only the named suites
#   JOBS=2 tools/soak.sh          fewer at once (default: one per core)
#   COOP_STRESS_LONG=10 SUITES=SessionStress tools/soak.sh 1     adds one 10-hour simulated session (default here: none)
set -uo pipefail
cd "$(dirname "$0")/.."
N="${1:-300}"; FROM="${2:-1}"; JOBS="${JOBS:-$(nproc)}"
SUITES="${SUITES:-SessionStress CoopSoak CoopHarden CoopFour P2PSession SnapChain Internet WireFuzz TcpChaos}"
tools/test.sh --build >/dev/null || exit 2
out=$(mktemp -d); trap 'rm -rf "$out"' EXIT
# suite: its seed variables' prefix, seeds per piece, and a divisor for the slow ones
plan() {
  case "$1" in
    SessionStress) echo "COOP_STRESS 25 1";; CoopSoak) echo "COOP_SOAK 50 1";; CoopHarden) echo "COOP_FUZZ 50 1";; CoopFour) echo "COOP_FOUR 50 1";;
    P2PSession) echo "COOP_P2P 25 4";; SnapChain) echo "COOP_SNAP 200 1";; Internet) echo "COOP_NET 5 10";; WireFuzz) echo "COOP_WIRE 1 50";; TcpChaos) echo "COOP_TCP 2 50";;
    *) echo "soak.sh: no seeds known for suite $1" >&2; exit 2;;
  esac
}
piece() {   # number suite prefix from count out
  env COOP_TEST_PORT_OFFSET=$((1000 + ($1 % 40) * 100)) COOP_STRESS_LONG="${COOP_STRESS_LONG:-0}" "$3_FROM=$4" "$3_SEEDS=$5" mono bin/test.exe "$2" > "$6/$2.$4.txt" 2>&1 || echo "$2 from $4" >> "$6/failed"
}
export -f piece
k=0
for s in $SUITES; do
  p=$(plan "$s") || exit 2; read -r pre per div <<< "$p"
  n=$((N / div)); [ "$n" -gt 0 ] || n=1
  for ((i = 0; i < n; i += per)); do c=$((n - i < per ? n - i : per)); printf '%s\0' "$((k++)) $s $pre $((FROM + i)) $c $out"; done
done | xargs -0 -P "$JOBS" -I{} bash -c 'piece $1' _ {}
for s in $SUITES; do
  ok=$(cat "$out/$s".*.txt | grep -c '^ok'); bad=$(cat "$out/$s".*.txt | grep -c '^FAIL')
  echo "$s: $ok checks passed, $bad failed"
done
[ -f "$out/failed" ] || { echo "SOAK CLEAN ($N seeds from $FROM)"; exit 0; }
grep -hE '^FAIL|^     ' "$out"/*.txt | grep -vE '^     \[(inet|perf)\]' | cut -c1-400 | head -"${SOAK_LINES:-80}"
sort "$out/failed"
exit 1
