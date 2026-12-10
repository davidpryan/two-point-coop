#!/bin/bash
# Builds bin/TwoPointCoop.dll with Mono's mcs (no .NET SDK needed).
# Usage: tools/build-mod.sh "<Managed folder with Assembly-CSharp.dll>" [path to 0Harmony.dll] [path to UnityModManager.dll]
# Harmony default: local/lib/net472/0Harmony.dll (gitignored; get Lib.Harmony 2.x from NuGet).
# Without a UMM dll it compiles against tools/UnityModManagerRef.cs, built as a separate stand-in assembly.
# Also compiles src/Core/**/*.cs and src/Mod/Testing/**/*.cs when those folders exist.
set -euo pipefail
MANAGED="${1:?usage: build-mod.sh <Managed folder> [0Harmony.dll] [UnityModManager.dll]}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
HARMONY="${2:-$ROOT/local/lib/net472/0Harmony.dll}"
UMM="${3:-}"
OUT="$ROOT/bin"; mkdir -p "$OUT/ref"
[ -f "$HARMONY" ] || { echo "0Harmony.dll not found at $HARMONY"; exit 1; }
if [ -z "$UMM" ]; then
  mcs -langversion:6 -target:library -nostdlib -noconfig -out:"$OUT/ref/UnityModManager.dll" \
      -r:"$MANAGED/mscorlib.dll" -r:"$MANAGED/System.dll" -r:"$MANAGED/System.Core.dll" "$ROOT/tools/UnityModManagerRef.cs"
  UMM="$OUT/ref/UnityModManager.dll"
fi
ARGS=(-langversion:6 -target:library -nostdlib -noconfig -nowarn:1591 -out:"$OUT/TwoPointCoop.dll" -r:"$HARMONY" -r:"$UMM"
      -r:"$MANAGED/mscorlib.dll" -r:"$MANAGED/System.dll" -r:"$MANAGED/System.Core.dll"
      -r:"$MANAGED/Assembly-CSharp.dll" -r:"$MANAGED/Assembly-CSharp-firstpass.dll")
for f in "$MANAGED"/UnityEngine*.dll; do ARGS+=("-r:$f"); done
for f in "$MANAGED"/com.rlabrecque.steamworks.net.dll "$MANAGED"/Unity.TextMeshPro.dll "$MANAGED"/Rewired_Core.dll; do [ -f "$f" ] && ARGS+=("-r:$f"); done
cd "$ROOT"
# Test-bot scenarios (tests/scenarios/*.txt) are embedded as resources "scenario.<name>.txt".
for f in tests/scenarios/*.txt; do [ -f "$f" ] && ARGS+=("-resource:$f,scenario.$(basename "$f")"); done
SRC=()
while IFS= read -r f; do SRC+=("$f"); done < <(find src/Mod -name '*.cs' -not -path 'src/Mod/Testing/*' | sort)
for d in src/Core src/Mod/Testing; do
  [ -d "$d" ] && while IFS= read -r f; do SRC+=("$f"); done < <(find "$d" -name '*.cs' | sort)
done
mcs "${ARGS[@]}" "${SRC[@]}"
cp Info.json "$OUT/Info.json"
echo "Built $OUT/TwoPointCoop.dll (${#SRC[@]} source files)"
