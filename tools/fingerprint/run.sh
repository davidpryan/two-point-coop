#!/bin/bash
# Usage:
#   tools/fingerprint/run.sh make  <Managed> [version=1.30.0]   regenerate hooks/fingerprints-<version>.txt (needs bin/TwoPointCoop.dll; runs hook-inventory and reflect-check first)
#   tools/fingerprint/run.sh check <Managed> [version]           did the patch change hooked code? exit 1 if anything is missing or its signature changed
#   tools/fingerprint/run.sh suggest <Managed> [version]         write bin/fingerprint/suggestions.md: likely new targets for missing/changed hooks (never edits source)
# Needs mono, mcs and Mono.Cecil (mono-devel / libmono-cil-dev). See docs/RELEASING.md "After a game update".
set -euo pipefail
MODE="$1"; MANAGED="$2"; VERSION="${3:-1.30.0}"
cd "$(dirname "$0")/../.."
OUT=bin/fingerprint; mkdir -p "$OUT"
CECIL="$(find /usr/lib/mono -name Mono.Cecil.dll 2>/dev/null | sort | tail -1 || true)"
[ -n "$CECIL" ] || { echo "fingerprint: Mono.Cecil.dll not found (install mono-devel)" >&2; exit 2; }
cp "$CECIL" "$OUT/"
mcs -langversion:6 -r:"$OUT/Mono.Cecil.dll" -out:"$OUT/fingerprint.exe" tools/fingerprint/Fingerprint.cs
FP="hooks/fingerprints-$VERSION.txt"
case "$MODE" in
  make)
    tools/hook-inventory/run.sh "$MANAGED" "$VERSION" >/dev/null
    tools/reflect-check/run.sh "$MANAGED" >/dev/null || true
    mono "$OUT/fingerprint.exe" make "$MANAGED" "$FP" "$VERSION" bin/hook-inventory/targets.txt bin/reflect-check/targets.txt ;;
  check) mono "$OUT/fingerprint.exe" check "$FP" "$MANAGED" "$OUT/check.md" ;;
  suggest) mono "$OUT/fingerprint.exe" suggest "$FP" "$MANAGED" "$OUT/suggestions.md" ;;
  *) echo "mode: make|check|suggest" >&2; exit 2 ;;
esac
