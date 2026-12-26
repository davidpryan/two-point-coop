#!/bin/bash
# Starts Two Point Hospital or Two Point Museum with the co-op mod. Lives in the game folder, next to the game's .app.
#   from the co-op app:            start-coop.sh
#   from Steam's Launch Options:   "/full/path/start-coop.sh" %command%
# Works with the bash 3.2 that macOS ships.
set -e
GAME="$(cd "$(dirname "$0")" && pwd -P)"
cd "$GAME"

exe=""
case "${1:-}" in
  */Contents/MacOS/*) exe="$1"; shift ;;      # Steam's %command%
esac
if [ -z "$exe" ]; then
  for app in "$GAME"/*.app; do
    [ -f "$app/Contents/Resources/Data/Managed/Assembly-CSharp.dll" ] || [ -f "$app/Contents/Frameworks/GameAssembly.dylib" ] || continue
    exe="$app/Contents/MacOS/$(defaults read "$app/Contents/Info" CFBundleExecutable)"
    break
  done
fi
[ -n "$exe" ] && [ -x "$exe" ] || { echo "The game was not found in $GAME" >&2; exit 1; }

export DOORSTOP_ENABLED=1
if [ -f "$GAME/dotnet/libcoreclr.dylib" ]; then      # Museum: BepInEx 6 with its own .NET
  appid=2185060
  export DOORSTOP_TARGET_ASSEMBLY="$GAME/BepInEx/core/BepInEx.Unity.IL2CPP.dll"
  export DOORSTOP_CLR_RUNTIME_CORECLR_PATH="$GAME/dotnet/libcoreclr.dylib" DOORSTOP_CLR_CORLIB_DIR="$GAME/dotnet"
else                                                 # Hospital: BepInEx 5
  appid=535930
  export DOORSTOP_TARGET_ASSEMBLY="$GAME/BepInEx/core/BepInEx.Preloader.dll"
fi
# Says which game this is, as Steam itself does when it starts it. The game still needs Steam running and signed in.
export SteamAppId=$appid SteamGameId=$appid
lib="$GAME/libdoorstop.dylib"      # a full path: the relative name fails on some Macs

if [ "$(sysctl -n hw.optional.arm64 2>/dev/null || true)" = 1 ]; then
  # Run the Intel build: Hospital has no other, and the mod loaders are only used that way. arch is a system program, and macOS drops DYLD_ variables for those, so pass it with -e.
  exec arch -x86_64 -e DYLD_INSERT_LIBRARIES="$lib" "$exe" "$@"
fi
export DYLD_INSERT_LIBRARIES="$lib"
exec "$exe" "$@"
