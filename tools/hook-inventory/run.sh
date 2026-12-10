#!/bin/bash
# Usage: tools/hook-inventory/run.sh "<Managed folder>" [game version, default 1.30.0] [0Harmony.dll]
# Needs bin/TwoPointCoop.dll (tools/build-mod.sh). Writes hooks/hooks-<version>.txt; exit 1 if any target is missing.
set -euo pipefail
MANAGED="$1"; VERSION="${2:-1.30.0}"
cd "$(dirname "$0")/../.."
HARMONY="${3:-$PWD/local/lib/net472/0Harmony.dll}"
OUT=bin/hook-inventory; mkdir -p "$OUT"
mcs -langversion:6 -out:"$OUT/hook-inventory.exe" tools/hook-inventory/HookInventory.cs
# 0Harmony and the game DLLs sit beside the exe's search path via the AssemblyResolve handler in the tool
mono "$OUT/hook-inventory.exe" bin/TwoPointCoop.dll "$MANAGED" "$HARMONY" "hooks/hooks-$VERSION.txt" "$VERSION"
