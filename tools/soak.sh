#!/bin/bash
# Long randomized co-op sessions, no game needed: the CoopHarden fuzz and the CoopSoak suite over many seeds, in parallel.
# Prints only failures (each with the command that reruns that seed) and a summary line per part.
#
#   tools/soak.sh            300 seeds of each
#   tools/soak.sh 2000       2000 seeds of each (about 4 minutes per 1000 on one core per part)
set -uo pipefail
cd "$(dirname "$0")/.."
N="${1:-300}"
tools/test.sh --build >/dev/null || exit 2
out=$(mktemp -d)
COOP_TEST_PORT_OFFSET=3000 COOP_FUZZ_SEEDS="$N" mono bin/test.exe CoopHarden > "$out/harden.txt" 2>&1 & p1=$!
COOP_TEST_PORT_OFFSET=4000 COOP_SOAK_SEEDS="$N" mono bin/test.exe CoopSoak > "$out/soak.txt" 2>&1 & p2=$!
wait $p1; r1=$?; wait $p2; r2=$?
grep -hE "^FAIL|^     |PASSED \(|FAILED$" "$out/harden.txt" "$out/soak.txt" | grep -v "^ALL SUITES"
grep -h "^FAIL \[harden\] fuzz seed" "$out/harden.txt" | sed -E 's/.*fuzz seed ([0-9]+).*/  rerun: COOP_FUZZ_ONLY=\1 mono bin\/test.exe CoopHarden/' | sort -u
rm -rf "$out"
[ $r1 -eq 0 ] && [ $r2 -eq 0 ]
