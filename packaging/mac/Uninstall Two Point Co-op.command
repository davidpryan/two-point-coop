#!/bin/bash
# Removes what "Install Two Point Co-op.command" added. Keeps your saves, coop.cfg, CoopReports and any other mods.
set -u
APPDIR="$HOME/Applications/Two Point Hospital Co-op.app"
say() { echo "$1"; osascript -e 'on run argv' -e 'display dialog (item 1 of argv) with title "Two Point Co-op" buttons {"OK"} default button 1' -e 'end run' -- "$1" >/dev/null 2>&1 || true; }
GAME="$(cat "$APPDIR/Contents/Resources/gamedir" 2>/dev/null)"
[ -n "$GAME" ] && [ -d "$GAME" ] || { say "Two Point Co-op does not seem to be installed."; exit 1; }
pgrep -f "$GAME/.*[.]app/Contents/MacOS/" >/dev/null 2>&1 && { say "Two Point Hospital is running. Quit it first."; exit 1; }
rm -rf "$GAME/BepInEx/plugins/TwoPointCoop"
rm -f "$GAME/start-coop.sh" "$GAME/BepInEx/coop-launch.log"
if [ -f "$GAME/BepInEx/installed-by-two-point-coop" ]; then
  rmdir "$GAME/BepInEx/plugins" 2>/dev/null
  if [ ! -d "$GAME/BepInEx/plugins" ]; then rm -rf "$GAME/BepInEx" "$GAME/libdoorstop.dylib"; fi   # other mods still need the loader
fi
rm -rf "$APPDIR"
say "Two Point Co-op was removed. If you pasted a line into Steam's Launch Options for the game, clear it there."
