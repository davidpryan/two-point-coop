#!/bin/bash
# Builds bin/mac/UnityModManager.dll and bin/mac/TwoPointCoopLoader.dll, the Mac-only parts of the Hospital package.
# Usage: tools/build-mac-loader.sh "<Managed folder>" <unpacked BepInEx 5 folder> [0Harmony.dll]
# Run tools/build-mod.sh first (it writes bin/TwoPointCoop.dll). tools/package.sh hospital-mac packs the result.
set -euo pipefail
MANAGED="${1:?usage: build-mac-loader.sh <Managed folder> <BepInEx folder> [0Harmony.dll]}"
BEPINEX="${2:?give the unpacked BepInEx 5 macOS folder}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
HARMONY="${3:-$ROOT/local/lib/net472/0Harmony.dll}"
OUT="$ROOT/bin/mac"; mkdir -p "$OUT"
BASE=(-langversion:6 -target:library -nostdlib -noconfig -r:"$MANAGED/mscorlib.dll" -r:"$MANAGED/System.dll" -r:"$MANAGED/System.Core.dll")
mcs "${BASE[@]}" -out:"$OUT/UnityModManager.dll" "$ROOT/mac/src/UnityModManager.cs"
REFS=()
for f in "$MANAGED"/UnityEngine*.dll; do REFS+=("-r:$f"); done
mcs "${BASE[@]}" "${REFS[@]}" -r:"$HARMONY" -r:"$BEPINEX/BepInEx/core/BepInEx.dll" -r:"$OUT/UnityModManager.dll" -r:"$ROOT/bin/TwoPointCoop.dll" \
    -out:"$OUT/TwoPointCoopLoader.dll" "$ROOT/mac/src/Loader.cs"
echo "Built $OUT/UnityModManager.dll and $OUT/TwoPointCoopLoader.dll"
