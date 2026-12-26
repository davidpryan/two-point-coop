#!/bin/bash
# macOS only: does the Museum mod loader start inside a Mac game app and load a plugin?
#   tests/mac/museum-loader-test.sh <out dir of tools/build-mac-bepinex.sh>
# Uses a small Intel program laid out like a Unity IL2CPP game (tests/mac/fake-il2cpp). It proves the path from the start
# script through Doorstop, .NET, BepInEx's preloader and its native hook to a loaded plugin. It does not prove anything about
# the real game: generating the interop files from its GameAssembly and the Museum mod's own hooks need the game itself.
# Works in a new temporary folder and leaves it there.
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"; B="$(cd "$1" && pwd)"
T="$(cd "$(mktemp -d)" && pwd -P)"
fails=0
ok() { if eval "$2"; then echo "ok   $1"; else echo "FAIL $1"; fails=$((fails+1)); fi; }

game() {   # game <folder> <loader zip>
  G="$T/$1/Two Point Museum"; C="$G/TPM.app/Contents"
  mkdir -p "$C/MacOS" "$C/Frameworks" "$C/Resources/Data/il2cpp_data/Metadata"
  clang -arch x86_64 -dynamiclib -install_name @rpath/GameAssembly.dylib -o "$C/Frameworks/GameAssembly.dylib" "$HERE/fake-il2cpp/GameAssembly.c" || exit 1
  clang -arch x86_64 -dynamiclib -install_name @rpath/UnityPlayer.dylib -o "$C/Frameworks/UnityPlayer.dylib" "$HERE/fake-il2cpp/UnityPlayer.c" || exit 1
  echo 'int PlayerMain(void); int main(void) { return PlayerMain(); }' > "$T/main.c"
  clang -arch x86_64 -Wl,-rpath,@executable_path/../Frameworks -o "$C/MacOS/TPM" "$T/main.c" "$C/Frameworks/UnityPlayer.dylib" || exit 1
  # Unity's version, where BepInEx reads it: offset 0x30 of globalgamemanagers.
  { head -c 48 /dev/zero; printf '6000.0.63f1\0'; head -c 64 /dev/zero; } > "$C/Resources/Data/globalgamemanagers"
  printf '<?xml version="1.0" encoding="UTF-8"?>\n<plist version="1.0"><dict><key>CFBundleExecutable</key><string>TPM</string><key>CFBundleIdentifier</key><string>test.tpm</string></dict></plist>\n' > "$C/Info.plist"
  unzip -q "$B/$2" -d "$G"
  cp "$HERE/../../packaging/mac/start-coop.sh" "$G/"
  # Stand-ins for the files BepInEx would generate from the real game.
  mkdir -p "$G/BepInEx/interop" "$G/BepInEx/config"; cp "$B/refs/"*.dll "$G/BepInEx/interop/"
  # Unity's log hook is off: it needs the game's real classes (and the Museum mod's preload fix skips it anyway).
  printf '[IL2CPP]\nUpdateInteropAssemblies = false\n[Logging]\nUnityLogListening = false\n[Logging.Disk]\nLogLevels = All\nInstantFlushing = true\n' > "$G/BepInEx/config/BepInEx.cfg"
  cp "$B/refs/probe/LoaderProbe.dll" "$G/BepInEx/plugins/"
  "$G/start-coop.sh" > "$T/$1.log" 2>&1; echo "exit $?" >> "$T/$1.log"
  echo "--- $1"; cat "$T/$1.log"; cat "$G/BepInEx/LogOutput.log" "$C/MacOS/"preloader_*.log 2>/dev/null
  echo "---"
}

# The hook library by itself: 64 functions, as a mod hooks many.
echo "--- hook library"
for i in $(seq 0 63); do echo "__attribute__((noinline)) int f$i(int x) { volatile int a[40]; a[x & 31] = x; return a[x & 31] * 3; }"; done > "$T/f.c"
clang -arch x86_64 -dynamiclib -o "$T/f.dylib" "$T/f.c" && clang -arch x86_64 -o "$T/dobby-test" "$HERE/dobby/dobby-test.c" || exit 1
unzip -q -j "$B/BepInEx-Museum-macos-x64.zip" BepInEx/core/libdobby.dylib -d "$T"
i=0; while [ $i -lt 10 ]; do i=$((i+1)); "$T/dobby-test" "$T/libdobby.dylib" "$T/f.dylib" || echo "exit $?"; done > "$T/dobby.log" 2>&1
sort "$T/dobby.log" | uniq -c | head -20
ok "hooks and unhooks 64 functions, 10 times" "[ \$(grep -c 'dobby: 0 bad' '$T/dobby.log') = 10 ]"

game fixed BepInEx-Museum-macos-x64.zip
ok "BepInEx started" "[ -s '$G/BepInEx/LogOutput.log' ]"
ok "Unity version found inside the app" "grep -q 'Running under Unity 6000.0.63' '$G/BepInEx/LogOutput.log'"
ok "native hook on il2cpp_runtime_invoke" "grep -q 'Runtime invoke patched' '$G/BepInEx/LogOutput.log'"
ok "the hook takes effect, and comes off again" "grep -q 'Runtime invoke unpatched' '$G/BepInEx/LogOutput.log'"
ok "plugin loaded with the right folders" "grep -qx 'root=$G' '$G/BepInEx/probe.txt' && grep -qx 'data=$C/Resources/Data' '$G/BepInEx/probe.txt'"
ok "the game's own calls still run, during and after the hook" "grep -q 'invoke 2 Internal_ActiveSceneChanged' '$T/fixed.log' && grep -q 'game done Update' '$T/fixed.log' && grep -qx 'exit 0' '$T/fixed.log'"
# A hook can also fail now and then: start many times.
n=${STARTS:-25} bad=0 i=0
while [ $i -lt "$n" ]; do
  i=$((i+1)); "$G/start-coop.sh" > "$T/again.log" 2>&1; code=$?
  if [ $code != 0 ] || ! grep -q 'game done Update' "$T/again.log" || ! grep -q 'Runtime invoke unpatched' "$G/BepInEx/LogOutput.log"; then
    bad=$((bad+1)); echo "start $i: exit $code"; [ $bad -gt 2 ] || { tail -4 "$T/again.log"; tail -4 "$G/BepInEx/LogOutput.log"; }
  fi
done
ok "starts $n times in a row ($bad failed)" "[ $bad = 0 ]"
if [ $bad != 0 ]; then
  sleep 5      # macOS writes its crash reports a moment later
  for r in $(ls -t "$HOME/Library/Logs/DiagnosticReports/"TPM*.ips 2>/dev/null | head -2); do echo "--- $r"; python3 "$HERE/crash-report.py" "$r"; done
fi
if [ -f "$B/BepInEx-Museum-macos-x64-unpatched.zip" ]; then
  game unpatched BepInEx-Museum-macos-x64-unpatched.zip
  ok "without the fix no plugin loads (so this test sees the bug)" "[ ! -e '$G/BepInEx/probe.txt' ]"
fi
if [ $fails = 0 ]; then echo "museum loader: all passed"; else echo "museum loader: $fails FAILED"; exit 1; fi
