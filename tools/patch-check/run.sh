#!/bin/bash
# Usage: tools/patch-check/run.sh [--skip-if-missing] [<TPH_Data/Managed>]
# Builds the Hospital mod and applies every hook to the real game code under plain Mono, no PC and no game running (about 5 s).
# Run it after any change to a Harmony patch, before a PC turn. Unity's native calls are answered with defaults (Stubber.cs).
# It proves that hooks go on, not that they do the right thing. The game's files stay in bin/ (gitignored): never commit them.
# Needs Mono.Cecil (apt-get install libmono-cecil-private-cil), the game's DLLs and local/lib/net472/0Harmony.dll (docs/CONTEXT.md).
set -euo pipefail
cd "$(dirname "$0")/../.."
SKIP=0; [ "${1:-}" = "--skip-if-missing" ] && { SKIP=1; shift; }
missing() { [ $SKIP = 1 ] && { echo "patch-check: skipped ($1)"; exit 0; }; echo "patch-check: $1" >&2; exit 2; }
MANAGED="${1:-${TPH_MANAGED:-}}"
for d in /mnt/user-data/uploads/TPH/TPH_Data/Managed /mnt/project-files/.ref/tph-1.30.0-managed; do [ -z "$MANAGED" ] && [ -f "$d/Assembly-CSharp.dll" ] && MANAGED=$d; done
[ -n "$MANAGED" ] && [ -f "$MANAGED/Assembly-CSharp.dll" ] || missing "no game DLLs; pass the Managed folder or set TPH_MANAGED"
HARMONY="${HARMONY_DLL:-$PWD/local/lib/net472/0Harmony.dll}"; [ -f "$HARMONY" ] || missing "no 0Harmony.dll at $HARMONY"
CECIL="$(find /usr/lib/mono -name Mono.Cecil.dll 2>/dev/null | sort -V | tail -1 || true)"; [ -n "$CECIL" ] || missing "no Mono.Cecil (apt-get install libmono-cecil-private-cil)"
O=bin/patch-check; rm -rf "$O"; mkdir -p "$O"
tools/build-mod.sh "$MANAGED" "$HARMONY" > "$O/build.log" 2>&1 || { cat "$O/build.log"; exit 1; }
cp "$CECIL" "$HARMONY" "$O/"
mcs -langversion:6 -r:"$O/Mono.Cecil.dll" -out:"$O/stubber.exe" tools/patch-check/Stubber.cs
mcs -langversion:6 -r:"$O/0Harmony.dll" -out:"$O/patch-check.exe" tools/patch-check/PatchCheck.cs
mono "$O/stubber.exe" "$MANAGED" "$O/game" /usr/lib/mono/4.5
mono "$O/patch-check.exe" bin/TwoPointCoop.dll "$O/game" bin/ref 2>&1 | tail -60 | cut -c1-600
