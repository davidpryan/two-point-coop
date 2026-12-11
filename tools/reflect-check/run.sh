#!/bin/bash
# Usage: tools/reflect-check/run.sh "<TPH_Data/Managed>"
# Scans src/Mod for string-named reflection lookups, resolves each against the real game assemblies and reports mismatches.
# Reflection only (nothing of the game runs). Exit 1 on any FAIL; 0 otherwise. Skips with exit 0 if the game DLLs are absent
# and the caller passed --skip-if-missing. See docs/MOD.md.
set -euo pipefail
SKIP=0; [ "${1:-}" = "--skip-if-missing" ] && { SKIP=1; shift; }
MANAGED="${1:-${TPH_MANAGED:-}}"
[ -z "$MANAGED" ] && [ -f /mnt/user-data/uploads/TPH/TPH_Data/Managed/Assembly-CSharp.dll ] && MANAGED=/mnt/user-data/uploads/TPH/TPH_Data/Managed
cd "$(dirname "$0")/../.."
if [ -z "$MANAGED" ] || [ ! -f "$MANAGED/Assembly-CSharp.dll" ]; then
  [ $SKIP = 1 ] && { echo "reflect-check: skipped (no game DLLs; pass the Managed folder or set TPH_MANAGED)"; exit 0; }
  echo "usage: tools/reflect-check/run.sh [--skip-if-missing] <TPH_Data/Managed>" >&2; exit 2
fi
HARMONY="${HARMONY_DLL:-$PWD/local/lib/net472/0Harmony.dll}"
if [ ! -f "$HARMONY" ]; then
  [ $SKIP = 1 ] && { echo "reflect-check: skipped (no 0Harmony.dll at $HARMONY)"; exit 0; }
  echo "0Harmony.dll not found at $HARMONY" >&2; exit 2
fi
OUT=bin/reflect-check; mkdir -p "$OUT"
mcs -langversion:6 -nowarn:0168,0219 -out:"$OUT/reflect-check.exe" tools/reflect-check/ReflectCheck.cs
mono "$OUT/reflect-check.exe" "$MANAGED" "$PWD/src/Mod" "$PWD/tools/reflect-check/hints.txt" "$HARMONY" "$PWD/$OUT/targets.txt"
