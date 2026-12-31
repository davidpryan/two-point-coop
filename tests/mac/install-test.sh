#!/bin/bash
# Tests the Mac installer, starter, launcher and uninstaller against a pretend Steam library with a pretend game.
#   tests/mac/install-test.sh <TwoPointCoop-X-Mac.zip>
# On macOS (CI) the pretend game is a small Intel program and the system tools are real, so it also proves that the mod
# loader's library is loaded into the game. Elsewhere the macOS tools are stubbed. The real game is never needed.
set -u
ZIP="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
T="$(cd "$(mktemp -d)" && pwd -P)"; trap 'rm -rf "$T"' EXIT
export HOME="$T/home" COOP_WATCH_SECONDS=4 COOP_STEAM_SETTLE=0 COOP_RESTART_WAIT=0 CALLS="$T/calls"
fails=0
ok() { if eval "$2"; then echo "ok   $1"; else echo "FAIL $1"; fails=$((fails+1)); fi; }
stub() { printf '#!/bin/bash\n%s\n' "$2" > "$T/bin/$1"; chmod +x "$T/bin/$1"; }
mkdir -p "$T/bin" "$HOME"; : > "$CALLS"
MAC=0; [ "$(uname -s)" = Darwin ] && MAC=1
real_pgrep="$(command -v pgrep)"

# Never show dialogs, open windows or need Steam. The rest is only stubbed off macOS.
stub osascript 'echo "osascript $*" >> "$CALLS"; case "$*" in *Cancel*) exit "${ASK_EXIT:-0}";; esac'
stub open 'echo "open $*" >> "$CALLS"'
stub pbcopy 'cat > "$CALLS.clip"'
stub pgrep "[ \"\$2\" = steam_osx ] && exit 0; exec $real_pgrep \"\$@\""
if [ $MAC = 0 ]; then
  stub uname 'echo Darwin'
  stub defaults 'echo TPH'
  stub sysctl 'echo "${FAKE_ARM:-0}"'
  stub arch 'while [ $# -gt 0 ]; do case "$1" in -x86_64) shift;; -e) export "$2"; shift 2;; *) break;; esac; done; exec "$@"'
  stub file 'echo "Mach-O ${FAKE_ARCH:-x86_64}"'
  stub codesign 'echo "codesign $*" >> "$CALLS"; case "$1" in -dv) echo "flags=${FAKE_FLAGS:-0x0(none)}" >&2;; esac'
  stub xattr 'echo "xattr $*" >> "$CALLS"'
fi
export PATH="$T/bin:$PATH"

# A second Steam library with a space in its path, as on an external disk, and ( ) [ ] + that a regex would misread.
LIB="$T/Disk Two (old) [1]+/SteamLibrary"; GAME="$LIB/steamapps/common/Two Point Hospital"; APP="$GAME/TPH.app"
mkdir -p "$HOME/Library/Application Support/Steam/steamapps" "$APP/Contents/MacOS" "$APP/Contents/Resources/Data/Managed"
printf '"libraryfolders"\n{\n\t"0"\n\t{\n\t\t"path"\t\t"%s"\n\t}\n}\n' "$LIB" > "$HOME/Library/Application Support/Steam/steamapps/libraryfolders.vdf"
printf '"AppState"\n{\n\t"appid"\t\t"535930"\n\t"installdir"\t\t"Two Point Hospital"\n}\n' > "$LIB/steamapps/appmanifest_535930.acf"
echo game > "$APP/Contents/Resources/Data/Managed/Assembly-CSharp.dll"
printf '<?xml version="1.0" encoding="UTF-8"?>\n<plist version="1.0"><dict><key>CFBundleExecutable</key><string>TPH</string><key>CFBundleIdentifier</key><string>test.tph</string></dict></plist>\n' > "$APP/Contents/Info.plist"
EXE="$APP/Contents/MacOS/TPH"
if [ $MAC = 1 ]; then
  cat > "$T/tph.c" <<'C'
#include <mach-o/dyld.h>
#include <stdio.h>
#include <stdlib.h>
#include <unistd.h>
int main(int c, char **v) {
  FILE *f = fopen(getenv("GAME_OUT"), "w"); char *s;
  for (uint32_t i = 0; i < _dyld_image_count(); i++) fprintf(f, "image %s\n", _dyld_get_image_name(i));
#ifdef __x86_64__
  fprintf(f, "cpu x86_64\n");
#endif
  char d[4096]; getcwd(d, sizeof d); fprintf(f, "cwd %s\n", d);
  fprintf(f, "target %s\n", (s = getenv("DOORSTOP_TARGET_ASSEMBLY")) ? s : "");
  fprintf(f, "appid %s\n", (s = getenv("SteamAppId")) ? s : "");
  for (int i = 1; i < c; i++) fprintf(f, "arg %s\n", v[i]);
  fclose(f);
  if ((s = getenv("FAKE_STATUS"))) { f = fopen(s, "w"); fprintf(f, "ok\n"); fclose(f); }
  sleep((s = getenv("FAKE_RUN")) ? atoi(s) : 0); return 0;
}
C
  clang -arch x86_64 -o "$EXE" "$T/tph.c" || exit 1
else
  cat > "$EXE" <<'G'
#!/bin/bash
{ echo "image $DYLD_INSERT_LIBRARIES"; echo "cpu x86_64"; echo "cwd $PWD"; echo "target $DOORSTOP_TARGET_ASSEMBLY"; echo "appid $SteamAppId"; for a in "$@"; do echo "arg $a"; done; } > "$GAME_OUT"
[ -n "${FAKE_STATUS:-}" ] && echo ok > "$FAKE_STATUS"
sleep "${FAKE_RUN:-0}"
G
  chmod +x "$EXE"
fi
export GAME_OUT="$T/out"
MOD="$GAME/BepInEx/plugins/TwoPointCoop"; LAPP="$HOME/Applications/Two Point Hospital Co-op.app"

mkdir "$T/dl"; unzip -q "$ZIP" -d "$T/dl"; DL="$(echo "$T/dl"/*-Mac)"
[ $MAC = 1 ] && xattr -w com.apple.quarantine '0083;0;Safari;' "$DL/payload/bepinex/libdoorstop.dylib"
install() { "$DL/Install Two Point Co-op.command" > "$T/log" 2>&1 < /dev/null; }

echo "== install"
install; ok "installer succeeds" "[ $? = 0 ]" ; [ $fails = 0 ] || cat "$T/log"
ok "mod files" "[ -f '$MOD/TwoPointCoop.dll' ] && [ -f '$MOD/TwoPointCoopLoader.dll' ] && [ -f '$MOD/UnityModManager.dll' ] && [ -f '$MOD/Info.json' ]"
ok "BepInEx" "[ -f '$GAME/BepInEx/core/BepInEx.Preloader.dll' ] && [ -f '$GAME/libdoorstop.dylib' ]"
ok "launcher app" "[ -x '$LAPP/Contents/MacOS/launcher' ] && [ \"\$(cat '$LAPP/Contents/Resources/gamedir')\" = '$GAME' ]"
[ $MAC = 1 ] && ok "launcher Info.plist is valid" "plutil -lint '$LAPP/Contents/Info.plist' >/dev/null"
[ $MAC = 1 ] && ok "download mark cleared" "! xattr '$GAME/libdoorstop.dylib' | grep -q quarantine"
ok "game untouched, no re-signing" "[ \"\$(cat '$APP/Contents/Resources/Data/Managed/Assembly-CSharp.dll')\" = game ] && ! grep -q -- '--force' '$CALLS'"

echo "== again, keeps settings"
echo "name=Ann" > "$GAME/coop.cfg"; install
ok "second install keeps coop.cfg" "[ $? = 0 ] && grep -q name=Ann '$GAME/coop.cfg'"
ok "no nested folders" "[ ! -e '$GAME/BepInEx/core/core' ]"

echo "== start"
(cd / && "$GAME/start-coop.sh"); ok "starts" "[ $? = 0 ]"; cat "$GAME_OUT" 2>/dev/null | grep -v 'image /usr\|image /System'
ok "mod loader library is in the game" "grep -q 'image .*libdoorstop.dylib' '$GAME_OUT'"
ok "runs as an Intel program" "grep -q 'cpu x86_64' '$GAME_OUT'"
ok "working folder, target and app id" "grep -qxF 'cwd $GAME' '$GAME_OUT' && grep -qxF 'target $GAME/BepInEx/core/BepInEx.Preloader.dll' '$GAME_OUT' && grep -qx 'appid 535930' '$GAME_OUT'"
"$GAME/start-coop.sh" "$EXE" -one "two three"; ok "Steam's %command% and its arguments" "grep -qx 'arg two three' '$GAME_OUT' && ! grep -q 'arg .*MacOS' '$GAME_OUT'"
if [ $MAC = 0 ]; then FAKE_ARM=1 "$GAME/start-coop.sh"; ok "Apple silicon path" "grep -q 'image .*libdoorstop.dylib' '$GAME_OUT'"; fi

echo "== launcher"
L="$LAPP/Contents/MacOS/launcher"
: > "$CALLS"; FAKE_RUN=7 FAKE_STATUS="$MOD/mac-status.txt" "$L"; ok "quiet when the mod loads" "! grep -q osascript '$CALLS'"; sleep 4
: > "$CALLS"; FAKE_RUN=7 "$L"; ok "says so when the mod did not load" "grep -q 'did not load' '$CALLS' && grep -q gameproperties '$CALLS'"
ok "Launch Options text copied" "[ \"\$(cat '$CALLS.clip')\" = '\"$GAME/start-coop.sh\" %command%' ]"; sleep 4
: > "$CALLS"; FAKE_RUN=0 "$L"; ok "says so when the game closes at once" "grep -q 'closed right after' '$CALLS'"
: > "$CALLS"; FAKE_RUN=7 FAKE_STATUS="$GAME/BepInEx/LogOutput.log" "$L"; ok "BepInEx ran but the mod did not report: no Launch Options advice" "grep -q 'did not report' '$CALLS' && ! grep -q gameproperties '$CALLS'"; sleep 4
FAKE_RUN=6 "$EXE" & sleep 1; : > "$CALLS"; "$L"; ok "refuses while the game runs" "grep -q 'already running' '$CALLS'"
install; ok "installer refuses while the game runs" "[ $? = 1 ]"; wait

echo "== hardened game"
if [ $MAC = 1 ]; then codesign --force --sign - --options runtime "$APP" 2>/dev/null; else export FAKE_FLAGS='0x10000(runtime)'; fi
: > "$CALLS"; ASK_EXIT=1 install; ok "asks, and leaves the game alone on Cancel" "[ $? = 1 ] && grep -q 'blocks mods' '$CALLS'"
install; ok "re-signs after Continue" "[ $? = 0 ]"
if [ $MAC = 1 ]; then ok "no longer hardened" "! codesign -dv '$APP' 2>&1 | grep -q 'flags=.*runtime'"; "$GAME/start-coop.sh"; ok "library loads after re-signing" "grep -q 'image .*libdoorstop.dylib' '$GAME_OUT'"
else ok "codesign called" "grep -qF -- '--force --deep --sign - $APP' '$CALLS'"; export FAKE_FLAGS=; fi

echo "== Museum"
MG="$LIB/steamapps/common/Two Point Museum"; MA="$MG/TPM.app"; MAPP="$HOME/Applications/Two Point Museum Co-op.app"; MEXE="$MA/Contents/MacOS/TPM"
mkdir -p "$MA/Contents/MacOS" "$MA/Contents/Frameworks"; printf '\t"installdir"\t\t"Two Point Museum"\n' > "$LIB/steamapps/appmanifest_2185060.acf"
cp "$EXE" "$MEXE"; sed 's/TPH/TPM/; s/test.tph/test.tpm/' "$APP/Contents/Info.plist" > "$MA/Contents/Info.plist"
if [ $MAC = 1 ]; then
  codesign --force --sign - "$MEXE" 2>/dev/null
  echo 'int x;' > "$T/x.c"; clang -arch arm64 -dynamiclib -o "$MA/Contents/Frameworks/GameAssembly.dylib" "$T/x.c"
else echo game > "$MA/Contents/Frameworks/GameAssembly.dylib"; stub defaults 'case "$2" in *TPM*) echo TPM;; *) echo TPH;; esac'; export FAKE_ARCH=arm64; fi
install; ok "refuses a copy without an Intel build, still does Hospital" "[ $? = 1 ] && grep -q 'no Intel build' '$T/log' && grep -q 'Hospital Co-op (mod' '$T/log' && [ ! -e '$MG/BepInEx' ]"
if [ $MAC = 1 ]; then clang -arch x86_64 -dynamiclib -o "$MA/Contents/Frameworks/GameAssembly.dylib" "$T/x.c"; else unset FAKE_ARCH; fi
install; ok "installs both games" "[ $? = 0 ] && grep -q 'Hospital Co-op (mod' '$T/log' && grep -q 'Museum Co-op (mod' '$T/log'"
ok "Museum files" "[ -f '$MG/BepInEx/plugins/TpmCoop/TpmCoop.dll' ] && [ -f '$MG/BepInEx/patchers/TpmCoopPreloadFix.dll' ] && [ -f '$MG/dotnet/libcoreclr.dylib' ] && [ -f '$MG/libdoorstop.dylib' ] && grep -q 'UnityLogListening = false' '$MG/BepInEx/config/BepInEx.cfg' && grep -q 'TPM.app' '$MG/coop.cfg'"
install; ok "again, no nested folders" "[ $? = 0 ] && [ ! -e '$MG/dotnet/dotnet' ] && [ ! -e '$MG/BepInEx/core/core' ]"
"$MG/start-coop.sh"; ok "starts Museum with its own loader and app id" "grep -qxF 'target $MG/BepInEx/core/BepInEx.Unity.IL2CPP.dll' '$GAME_OUT' && grep -qx 'appid 2185060' '$GAME_OUT' && grep -q 'image .*libdoorstop.dylib' '$GAME_OUT'"
ML="$MAPP/Contents/MacOS/launcher"
: > "$CALLS"; FAKE_RUN=7 FAKE_STATUS="$MG/BepInEx/LogOutput.log" "$ML"; ok "first start: warns that it is slow" "grep -q 'several minutes' '$CALLS' && ! grep -q 'did not load' '$CALLS'"; sleep 4
mkdir -p "$MG/BepInEx/interop"; echo x > "$MG/BepInEx/interop/a.dll"
: > "$CALLS"; FAKE_RUN=7 FAKE_STATUS="$MG/BepInEx/LogOutput.log" "$ML"; ok "later starts are quiet" "! grep -q osascript '$CALLS'"; sleep 4
: > "$CALLS"; FAKE_RUN=7 "$ML"; ok "says so when Museum's loader did not start" "grep -q 'did not load' '$CALLS' && grep -q 'gameproperties/2185060' '$CALLS'"; sleep 4

echo "== a download without Museum"
mv "$DL/payload/museum" "$T/museum-payload"
install; ok "says that Museum is not included" "[ $? = 0 ] && grep -q 'does not include its mod' '$T/log'"

echo "== uninstall"
"$DL/Uninstall Two Point Co-op.command" >/dev/null; ok "everything but settings is gone" "[ ! -e '$GAME/BepInEx' ] && [ ! -e '$GAME/libdoorstop.dylib' ] && [ ! -e '$GAME/start-coop.sh' ] && [ ! -e '$LAPP' ] && [ -f '$GAME/coop.cfg' ] && [ -f '$EXE' ]"
ok "Museum too" "[ ! -e '$MG/BepInEx' ] && [ ! -e '$MG/dotnet' ] && [ ! -e '$MG/libdoorstop.dylib' ] && [ ! -e '$MAPP' ] && [ -f '$MG/coop.cfg' ] && [ -f '$MEXE' ]"
mv "$LIB/steamapps/appmanifest_2185060.acf" "$T/"
mkdir -p "$GAME/BepInEx/core" "$GAME/BepInEx/plugins/Other"; echo theirs > "$GAME/BepInEx/core/BepInEx.dll"; echo theirs > "$GAME/libdoorstop.dylib"
install; ok "keeps a BepInEx that was there" "[ $? = 0 ] && grep -q theirs '$GAME/BepInEx/core/BepInEx.dll'"
"$DL/Uninstall Two Point Co-op.command" >/dev/null; ok "and leaves it on uninstall" "[ -d '$GAME/BepInEx/plugins/Other' ] && [ -f '$GAME/BepInEx/core/BepInEx.dll' ] && [ ! -e '$MOD' ]"

rm -rf "$GAME/BepInEx"; mkdir -p "$GAME/BepInEx/core" "$GAME/BepInEx/plugins/Other"; echo theirs > "$GAME/BepInEx/core/BepInEx.Core.dll"
install; ok "stops at a BepInEx 6 that was there, deletes nothing" "[ $? = 1 ] && grep -q 'Another version of BepInEx' '$T/log' && [ -f '$GAME/BepInEx/core/BepInEx.Core.dll' ] && [ ! -e '$GAME/BepInEx/core/BepInEx.dll' ] && [ ! -e '$GAME/BepInEx/installed-by-two-point-coop' ] && [ ! -e '$MOD' ]"

echo; [ $fails = 0 ] && echo "mac installer: all passed" || echo "mac installer: $fails FAILED"
[ $fails = 0 ]
