#!/bin/bash
# Removes what "Install Two Point Co-op.command" added, for both games. Keeps your saves, coop.cfg, CoopReports and any other mods.
set -u
say() { echo "$1"; osascript -e 'on run argv' -e 'display dialog (item 1 of argv) with title "Two Point Co-op" buttons {"OK"} default button 1' -e 'end run' -- "$1" >/dev/null 2>&1 || true; }
removed="" problem=""
for NAME in "Two Point Hospital" "Two Point Museum"; do
  APPDIR="$HOME/Applications/$NAME Co-op.app"
  GAME="$(cat "$APPDIR/Contents/Resources/gamedir" 2>/dev/null)"
  [ -n "$GAME" ] && [ -d "$GAME" ] || continue
  if pgrep -f "$GAME/.*[.]app/Contents/MacOS/" >/dev/null 2>&1; then problem="$problem$NAME is running. Quit it and run this again. "; continue; fi
  rm -rf "$GAME/BepInEx/plugins/TwoPointCoop" "$GAME/BepInEx/plugins/TpmCoop"
  rm -f "$GAME/BepInEx/patchers/TpmCoopPreloadFix.dll" "$GAME/start-coop.sh" "$GAME/BepInEx/coop-launch.log"
  if [ -f "$GAME/BepInEx/installed-by-two-point-coop" ]; then
    rmdir "$GAME/BepInEx/plugins" "$GAME/BepInEx/patchers" 2>/dev/null
    # Other mods still need the loader.
    if [ ! -d "$GAME/BepInEx/plugins" ] && [ ! -d "$GAME/BepInEx/patchers" ]; then rm -rf "$GAME/BepInEx" "$GAME/libdoorstop.dylib" "$GAME/dotnet"; fi
  fi
  rm -rf "$APPDIR"
  removed="$removed$NAME Co-op was removed. "
done
[ -n "$removed$problem" ] || { say "Two Point Co-op does not seem to be installed."; exit 1; }
[ -z "$removed" ] || removed="${removed}If you pasted a line into Steam's Launch Options for the game, clear it there. "
say "$removed$problem"
[ -z "$problem" ]
