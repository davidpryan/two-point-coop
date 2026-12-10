#!/bin/bash
# Builds the player zips in dist/ from DLLs that are already built. Never builds and never needs the game.
#
#   tools/package.sh hospital [dir]   dir holds TwoPointCoop.dll (default bin/, what tools/build-mod.sh writes)
#       -> dist/TwoPointCoop-<v>-Windows.zip     (the name the host's "update your mod" message tells players to get)
#          TwoPointCoop/TwoPointCoop.dll, TwoPointCoop/Info.json, TwoPointCoop/coop.cfg.example, TwoPointCoop/README.txt
#          Install it with Unity Mod Manager's Mods tab (drop the zip in) or unzip into <game>\Mods\.
#
#   tools/package.sh museum <dir>     dir holds TpmCoop.dll and TpmCoopPreloadFix.dll (dotnet build -c Release output)
#       -> dist/TwoPointMuseumCoop-<v>-Windows.zip
#          BepInEx/plugins/TpmCoop/TpmCoop.dll, BepInEx/patchers/TpmCoopPreloadFix.dll, coop.cfg.example, README-coop.txt
#          Unzip into the game folder (next to TPM.exe), over a working BepInEx 6 IL2CPP install.
#
# The version comes from tools/version.sh (run tools/version.sh --check first). Each zip gets a line in dist/SHA256SUMS.txt.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
WHAT="${1:?usage: package.sh hospital [dir] | museum <dir>}"
DIST="${DIST:-$ROOT/dist}"
STAGE="$(mktemp -d)"; trap 'rm -rf "$STAGE"' EXIT
need() { [ -f "$1" ] || { echo "package.sh: missing $1" >&2; exit 1; }; }
stamp() { sed -e "s/@VERSION@/$VER/g" -e "s/@DATE@/$(date -u +%Y-%m-%d)/g" "$1" > "$2"; }

case "$WHAT" in
  hospital)
    SRC="${2:-$ROOT/bin}"; VER="$("$ROOT/tools/version.sh" hospital)"
    need "$SRC/TwoPointCoop.dll"
    M="$STAGE/TwoPointCoop"; mkdir -p "$M"
    cp "$SRC/TwoPointCoop.dll" "$M/"
    cp "$ROOT/Info.json" "$M/Info.json"     # always the repo's, so the zip and the DLL's version agree with version.sh
    cp "$ROOT/packaging/hospital/coop.cfg.example" "$M/"
    stamp "$ROOT/packaging/hospital/README.txt" "$M/README.txt"
    ZIP="TwoPointCoop-$VER-Windows.zip" ;;
  museum)
    SRC="${2:?usage: package.sh museum <dir with TpmCoop.dll and TpmCoopPreloadFix.dll>}"; VER="$("$ROOT/tools/version.sh" museum)"
    need "$SRC/TpmCoop.dll"; need "$SRC/TpmCoopPreloadFix.dll"
    mkdir -p "$STAGE/BepInEx/plugins/TpmCoop" "$STAGE/BepInEx/patchers"
    cp "$SRC/TpmCoop.dll" "$STAGE/BepInEx/plugins/TpmCoop/"
    cp "$SRC/TpmCoopPreloadFix.dll" "$STAGE/BepInEx/patchers/"
    cp "$ROOT/packaging/museum/coop.cfg.example" "$STAGE/"
    stamp "$ROOT/packaging/museum/README.txt" "$STAGE/README-coop.txt"
    ZIP="TwoPointMuseumCoop-$VER-Windows.zip" ;;
  *) echo "package.sh: hospital or museum" >&2; exit 2 ;;
esac

mkdir -p "$DIST"; rm -f "$DIST/$ZIP"
# Fixed timestamps and sorted entries: the same inputs give the same zip.
find "$STAGE" -exec touch -d '2020-01-01 00:00:00' {} +
if command -v zip >/dev/null 2>&1; then
  (cd "$STAGE" && find . -type f | sed 's|^\./||' | LC_ALL=C sort | zip -q -X -@ "$DIST/$ZIP")
else
  python3 - "$STAGE" "$DIST/$ZIP" <<'PY'
import os, sys, zipfile
src, out = sys.argv[1], sys.argv[2]
files = sorted(os.path.relpath(os.path.join(d, f), src).replace(os.sep, "/") for d, _, fs in os.walk(src) for f in fs)
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for f in files:
        z.write(os.path.join(src, f), f)
PY
fi
SUMS="$DIST/SHA256SUMS.txt"; touch "$SUMS"
grep -v "  $ZIP\$" "$SUMS" > "$SUMS.tmp" || true; mv "$SUMS.tmp" "$SUMS"
(cd "$DIST" && sha256sum "$ZIP" >> SHA256SUMS.txt)
echo "$DIST/$ZIP"
