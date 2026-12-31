#!/bin/bash
# Builds the player zips in dist/ from DLLs that are already built. Never builds and never needs the game.
#
#   tools/package.sh hospital [dir]   dir holds TwoPointCoop.dll (default bin/, what tools/build-mod.sh writes)
#       -> dist/TwoPointCoop-<v>-Windows.zip     (the name the host's "update your mod" message tells players to get)
#          TwoPointCoop/TwoPointCoop.dll, TwoPointCoop/Info.json, TwoPointCoop/coop.cfg (documented template, player keys only),
#          TwoPointCoop/README-PLAYERS.txt, the double-click installer (TwoPointCoop/Install Two Point Co-op.cmd, Uninstall ...,
#          TwoPointCoop/installer/). Also installs with Unity Mod Manager's "Install Mod" (the zip has the mod folder as its
#          top level) or unzip into <game>\Mods\. No game files, no test flags, no 0Harmony.dll (UMM ships Harmony 2.x itself).
#
#   tools/package.sh mac <BepInEx_macos_universal_5.4.23.5.zip> [dir] [<BepInEx-Museum-macos-x64.zip> <museum dir>]
#       dir holds TwoPointCoop.dll plus mac/UnityModManager.dll and mac/TwoPointCoopLoader.dll (default bin/;
#       tools/build-mod.sh, then tools/build-mac-loader.sh)
#       -> dist/TwoPointCoop-<v>-Mac.zip          double-click installer; BepInEx included, checked by SHA-256.
#       With the last two it also holds Museum: the loader from tools/build-mac-bepinex.sh (CI artifact mac-museum-loader)
#       and the dir that "package.sh museum" takes. The installer sets up whichever of the two games is on the Mac.
#
#   tools/package.sh museum <dir>     dir holds TpmCoop.dll and TpmCoopPreloadFix.dll (dotnet build -c Release output)
#       -> dist/TwoPointMuseumCoop-<v>-Windows.zip
#          BepInEx/plugins/TpmCoop/TpmCoop.dll, BepInEx/patchers/TpmCoopPreloadFix.dll, coop.cfg.example, README-coop.txt,
#          and the double-click installer (Install Two Point Co-op.cmd, Uninstall ..., installer/).
#          Or unzip by hand into the game folder (next to TPM.exe), over a working BepInEx 6 IL2CPP install.
#
#   tools/package.sh campus <dir>     dir holds TpcCoop.dll (dotnet build campus/src/TpcCoop.csproj -c Release output)
#       -> dist/TwoPointCampusCoop-<v>-Windows.zip   (preview: joining is refused until the game's names are confirmed)
#          BepInEx/plugins/TpcCoop/TpcCoop.dll, coop.cfg.example, README-coop.txt
#
# The version comes from tools/version.sh (run tools/version.sh --check first). Each zip gets a line in dist/SHA256SUMS.txt.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
WHAT="${1:?usage: package.sh hospital [dir] | mac <BepInEx zip> ... | museum <dir> | campus <dir>}"
DIST="${DIST:-$ROOT/dist}"
STAGE="$(mktemp -d)"; trap 'rm -rf "$STAGE"' EXIT
need() { [ -f "$1" ] || { echo "package.sh: missing $1" >&2; exit 1; }; }
stamp() { sed -e "s/@VERSION@/$VER/g" -e "s/@DATE@/$(date -u +%Y-%m-%d)/g" "$1" > "$2"; }

# The double-click installer and what it runs. cmd.exe needs Windows line endings, whatever the checkout has.
windows_installer() {   # <folder of the .cmd files> <the game's install script>
  local f; mkdir -p "$1/installer"
  for f in Install Uninstall; do tr -d '\r' < "$ROOT/packaging/windows/$f Two Point Co-op.cmd" | sed 's/$/\r/' > "$1/$f Two Point Co-op.cmd"; done
  for f in setup.ps1 install-common.ps1 "$2"; do cp "$ROOT/tools/windows/$f" "$1/installer/"; done
  echo "$VER" > "$1/installer/version.txt"
}

case "$WHAT" in
  hospital)
    SRC="${2:-$ROOT/bin}"; VER="$("$ROOT/tools/version.sh" hospital)"
    need "$SRC/TwoPointCoop.dll"
    M="$STAGE/TwoPointCoop"; mkdir -p "$M"
    cp "$SRC/TwoPointCoop.dll" "$M/"
    cp "$ROOT/Info.json" "$M/Info.json"     # always the repo's, so the zip and the DLL's version agree with version.sh
    cp "$ROOT/packaging/hospital/coop.cfg" "$M/coop.cfg"
    stamp "$ROOT/packaging/hospital/README-PLAYERS.txt" "$M/README-PLAYERS.txt"
    # Inside TwoPointCoop/, not next to it: Unity Mod Manager's "Install Mod" fails to update from a zip with files at its top level.
    windows_installer "$M" install-player.ps1
    # Safety net: nothing that belongs to tests, the game or Unity Mod Manager may ship, and the cfg stays player-facing.
    bad="$(find "$STAGE" -type f \( -iname '*.flag' -o -iname '0Harmony*.dll' -o -iname 'UnityModManager*' -o -iname 'Assembly-CSharp*' -o -iname '*.log' -o -iname 'winhttp*' \))"
    [ -z "$bad" ] || { echo "package.sh: refusing to package forbidden files: $bad" >&2; exit 1; }
    if grep -Eiq '^[[:space:]]*(autotest|role|own_cursor|probe)[[:space:]]*=' "$M/coop.cfg"; then
      echo "package.sh: coop.cfg template has a test/developer key (autotest, role, own_cursor, probe)" >&2; exit 1; fi
    ZIP="TwoPointCoop-$VER-Windows.zip" ;;
  mac)
    BEP="${2:?usage: package.sh mac <BepInEx_macos_universal zip> [dir] [<BepInEx-Museum-macos-x64 zip> <museum dir>]}"; SRC="${3:-$ROOT/bin}"; VER="$("$ROOT/tools/version.sh" hospital)"
    need "$BEP"; need "$SRC/TwoPointCoop.dll"; need "$SRC/mac/UnityModManager.dll"; need "$SRC/mac/TwoPointCoopLoader.dll"
    # BepInEx 5.4.23.5 as downloaded on 2026-12-26 from the project's SourceForge mirror. BEPINEX_SHA256 is for tests and upgrades.
    want="${BEPINEX_SHA256:-01c2ae782eb016dfd6c345a18dbd2dcafffb3d9d318449d6486689f426b4a323}"
    [ "$(sha256sum "$BEP" | cut -d' ' -f1)" = "$want" ] || { echo "package.sh: $BEP is not the expected BepInEx zip" >&2; exit 1; }
    TOP="$STAGE/TwoPointCoop-$VER-Mac"; H="$TOP/payload/hospital"; mkdir -p "$H/plugin" "$H/loader"
    unzip -q "$BEP" 'BepInEx/core/*' libdoorstop.dylib -d "$H/loader"
    cp "$SRC/TwoPointCoop.dll" "$SRC/mac/UnityModManager.dll" "$SRC/mac/TwoPointCoopLoader.dll" "$ROOT/Info.json" "$H/plugin/"
    sed -e "s/TPH\.exe (the game folder, NOT the Mods folder)/TPH.app (the game folder)/" "$ROOT/packaging/hospital/coop.cfg" > "$H/coop.cfg"
    echo "$VER" > "$H/version"
    MUSEUM_LINE="Two Point Museum is not included in this download."
    if [ -n "${4:-}" ]; then      # Museum too: the loader zip from tools/build-mac-bepinex.sh, and the same two DLLs as on Windows
      LOADER="$4"; MSRC="${5:?package.sh mac: the Museum loader zip needs <museum dir>}"; MVER="$("$ROOT/tools/version.sh" museum)"
      need "$LOADER"; need "$MSRC/TpmCoop.dll"; need "$MSRC/TpmCoopPreloadFix.dll"
      M="$TOP/payload/museum"; mkdir -p "$M/plugin" "$M/patchers" "$M/loader"
      unzip -q "$LOADER" -d "$M/loader"
      need "$M/loader/dotnet/libcoreclr.dylib"; need "$M/loader/BepInEx/core/BepInEx.Unity.IL2CPP.dll"
      cp "$MSRC/TpmCoop.dll" "$M/plugin/"; cp "$MSRC/TpmCoopPreloadFix.dll" "$M/patchers/"
      sed -e "s/^# To use it, rename it to coop.cfg and keep it next to TPM\.exe (the game folder)\./# It lives next to TPM.app (the game folder)./" "$ROOT/packaging/museum/coop.cfg.example" > "$M/coop.cfg"
      # Unity's log hook needs ClassInjector, which does not work on this game (see museum/hello/Patcher).
      printf '[Logging]\nUnityLogListening = false\n' > "$M/BepInEx.cfg"
      echo "$MVER" > "$M/version"
      MUSEUM_LINE="Two Point Museum is included, with mod version $MVER."
    fi
    cp "$ROOT/packaging/mac/start-coop.sh" "$ROOT/packaging/mac/launcher.sh" "$TOP/payload/"
    cp "$ROOT/packaging/mac/"*.command "$TOP/"
    stamp "$ROOT/packaging/mac/README.txt" "$STAGE/readme"
    sed "s/@MUSEUM@/$MUSEUM_LINE/" "$STAGE/readme" > "$TOP/README.txt"; rm "$STAGE/readme"
    chmod +x "$TOP"/*.command "$TOP/payload"/*.sh
    # A CR (Windows line ending) after "#!/bin/bash" stops the script on the Mac with "bad interpreter". .gitattributes keeps
    # them LF in a checkout; this catches a copy that was converted anyway.
    crlf="$(grep -l "$(printf '\r')" "$TOP"/*.command "$TOP/payload"/*.sh 2>/dev/null || true)"
    if [ -n "$crlf" ]; then
      echo "package.sh: these Mac scripts have Windows (CRLF) line endings and would not run on a Mac:" >&2
      echo "$crlf" | sed 's/^/  /' >&2
      echo "  Convert them to LF (git add --renormalize . after checking out .gitattributes, or dos2unix), then pack again." >&2
      exit 1
    fi
    ZIP="TwoPointCoop-$VER-Mac.zip" ;;
  museum)
    SRC="${2:?usage: package.sh museum <dir with TpmCoop.dll and TpmCoopPreloadFix.dll>}"; VER="$("$ROOT/tools/version.sh" museum)"
    need "$SRC/TpmCoop.dll"; need "$SRC/TpmCoopPreloadFix.dll"
    mkdir -p "$STAGE/BepInEx/plugins/TpmCoop" "$STAGE/BepInEx/patchers"
    cp "$SRC/TpmCoop.dll" "$STAGE/BepInEx/plugins/TpmCoop/"
    cp "$SRC/TpmCoopPreloadFix.dll" "$STAGE/BepInEx/patchers/"
    cp "$ROOT/packaging/museum/coop.cfg.example" "$STAGE/"
    stamp "$ROOT/packaging/museum/README.txt" "$STAGE/README-coop.txt"
    windows_installer "$STAGE" install-bepinex-player.ps1
    ZIP="TwoPointMuseumCoop-$VER-Windows.zip" ;;
  campus)
    SRC="${2:?usage: package.sh campus <dir with TpcCoop.dll>}"; VER="$("$ROOT/tools/version.sh" campus)"
    need "$SRC/TpcCoop.dll"
    mkdir -p "$STAGE/BepInEx/plugins/TpcCoop"
    cp "$SRC/TpcCoop.dll" "$STAGE/BepInEx/plugins/TpcCoop/"
    cp "$ROOT/packaging/campus/coop.cfg.example" "$STAGE/"
    stamp "$ROOT/packaging/campus/README.txt" "$STAGE/README-coop.txt"
    if grep -Eiq '^[[:space:]]*(autotest|role|probe)[[:space:]]*=' "$STAGE/coop.cfg.example"; then
      echo "package.sh: campus coop.cfg.example has a test/developer key (autotest, role, probe)" >&2; exit 1; fi
    ZIP="TwoPointCampusCoop-$VER-Windows.zip" ;;
  *) echo "package.sh: hospital, mac, museum or campus" >&2; exit 2 ;;
esac

mkdir -p "$DIST"; rm -f "$DIST/$ZIP"
# Fixed timestamps and sorted entries: the same inputs give the same zip.
find "$STAGE" -exec touch -d '2020-01-01 00:00:00' {} +
# zip programs on Windows may drop the executable bit that the Mac installer needs, so use Python there.
case "$(uname -s)" in MINGW*|MSYS*|CYGWIN*) usezip=0 ;; *) usezip=1 ;; esac
if [ $usezip = 1 ] && command -v zip >/dev/null 2>&1; then
  (cd "$STAGE" && find . -type f | sed 's|^\./||' | LC_ALL=C sort | zip -q -X -@ "$DIST/$ZIP")
else
  python3 - "$STAGE" "$DIST/$ZIP" <<'PY'
import os, sys, zipfile
src, out = sys.argv[1], sys.argv[2]
files = sorted(os.path.relpath(os.path.join(d, f), src).replace(os.sep, "/") for d, _, fs in os.walk(src) for f in fs)
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for f in files:
        i = zipfile.ZipInfo(f, (2020, 1, 1, 0, 0, 0)); i.compress_type = zipfile.ZIP_DEFLATED; i.create_system = 3
        # The Mac installer needs the executable bit, which Windows does not keep on disk.
        i.external_attr = (0o100755 if f.endswith((".command", ".sh")) else 0o100644) << 16
        with open(os.path.join(src, f), "rb") as r: z.writestr(i, r.read())
PY
fi
SUMS="$DIST/SHA256SUMS.txt"; touch "$SUMS"
grep -v "  $ZIP\$" "$SUMS" > "$SUMS.tmp" || true; mv "$SUMS.tmp" "$SUMS"
(cd "$DIST" && sha256sum "$ZIP" >> SHA256SUMS.txt)
echo "$DIST/$ZIP"
(cd "$DIST" && sha256sum "$ZIP" | sed 's/^/SHA-256: /')
