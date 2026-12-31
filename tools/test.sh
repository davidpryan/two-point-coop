#!/bin/bash
# The game-free test suite: builds bin/test.exe from tools/test-files.sh with mcs (-d:NOSTEAM) and runs it with mono.
# Run it from anywhere. Set COOP_TEST_PORT_OFFSET (1000, 2000, ...) to run several copies at once.
#
#   tools/test.sh            build and run the whole suite
#   tools/test.sh --build    build bin/test.exe only
set -euo pipefail
cd "$(dirname "$0")/.."
mkdir -p bin
FILES=()
while IFS= read -r __l; do FILES+=("$__l"); done < <(tools/test-files.sh)
[ ${#FILES[@]} -gt 0 ] || { echo "test.sh: tools/test-files.sh listed no files" >&2; exit 2; }
mcs -nowarn:0162,0168,0219,0414,0649,0169 -d:NOSTEAM -out:bin/test.exe "${FILES[@]}"
[ "${1:-}" = "--build" ] && exit 0
mono bin/test.exe "$@"
# Reflection check of the bridge against the real game DLLs (TPH_MANAGED or the usual cloud path); skips quietly without them.
if [ $# -eq 0 ]; then tools/reflect-check/run.sh --skip-if-missing; fi
# Every hook of the Hospital mod applied to the real game code (about 5 s; skips without the game DLLs).
if [ $# -eq 0 ]; then tools/patch-check/run.sh --skip-if-missing; fi
# Both co-op windows clicked through at random on a stand-in for Unity's interface (about 15 s; needs no game DLLs, so CI runs it too).
if [ $# -eq 0 ]; then tools/ui-check/run.sh 20 1500; fi
# Fingerprint tool self-test on two tiny compiled assemblies (about 1 s; skips without Mono.Cecil).
if [ $# -eq 0 ]; then tools/fingerprint/selftest.sh; fi
# Scenario lint: unknown steps, misspelt options, filtered barriers (no game needed; catches what would otherwise waste a PC run).
if [ $# -eq 0 ]; then python3 tools/scenario-lint.py; fi
# The Mac stand-in for UnityModManager (mac/src) against the reference the mod is built with (CI never builds the mod on it).
if [ $# -eq 0 ]; then python3 tools/umm-standin-check.py; fi
if [ $# -eq 0 ]; then python3 tools/coverage-map.py --stdout >/dev/null && echo "coverage-map: ok (docs/COVERAGE-MAP.md: python3 tools/coverage-map.py [--logs ...])"; fi
