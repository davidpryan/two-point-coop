#!/bin/bash
# Installs the co-op mod for Two Point Hospital on a Mac. Double-click it.
# Adds files to the game folder and creates "Two Point Hospital Co-op" in your Applications folder (the one in your home folder).
# Saves are not touched. "Uninstall Two Point Co-op.command" takes it all out again.
# Works with the bash 3.2 that macOS ships.
set -u
HERE="$(cd "$(dirname "$0")" && pwd -P)"
PAY="$HERE/payload"
APPID=535930 MUSEUM=2185060
STEAM="$HOME/Library/Application Support/Steam"
APPDIR="$HOME/Applications/Two Point Hospital Co-op.app"

say() { echo; echo "$1"; osascript -e 'on run argv' -e 'display dialog (item 1 of argv) with title "Two Point Co-op" buttons {"OK"} default button 1' -e 'end run' -- "$1" >/dev/null 2>&1 || true; }
ask() { osascript -e 'on run argv' -e 'display dialog (item 1 of argv) with title "Two Point Co-op" buttons {"Cancel", "Continue"} default button 2' -e 'end run' -- "$1" >/dev/null 2>&1; }
fail() { say "Not installed. $1"; exit 1; }

# The folder of a Steam game by its id, from every Steam library. Prints nothing when it is not installed.
steam_game() {
  { echo "$STEAM"; sed -n 's/^[[:space:]]*"path"[[:space:]]*"\(.*\)"[[:space:]]*$/\1/p' "$STEAM/steamapps/libraryfolders.vdf" 2>/dev/null; } |
  while IFS= read -r root; do
    m="$root/steamapps/appmanifest_$1.acf"
    [ -f "$m" ] || continue
    d="$(sed -n 's/^[[:space:]]*"installdir"[[:space:]]*"\(.*\)"[[:space:]]*$/\1/p' "$m" | head -1)"
    [ -n "$d" ] && [ -d "$root/steamapps/common/$d" ] && { echo "$root/steamapps/common/$d"; break; }
  done
}
find_app() {
  for a in "$1"/*.app; do
    [ -f "$a/Contents/Resources/Data/Managed/Assembly-CSharp.dll" ] && { echo "$a"; return 0; }
  done
  return 1
}

[ "$(uname -s)" = Darwin ] || { echo "This installer is for macOS." >&2; exit 1; }
[ -f "$PAY/TwoPointCoop/TwoPointCoop.dll" ] || fail "Files are missing. Unzip the whole download first, then open the installer from the unzipped folder."
VER="$(sed -n 's/^ *"Version": *"\([^"]*\)".*/\1/p' "$PAY/TwoPointCoop/Info.json" | head -1)"
echo "Two Point Co-op $VER for Mac"

# ---- the game ----
GAME="$(steam_game $APPID)"
if [ -z "$GAME" ]; then
  echo "Two Point Hospital was not found in your Steam libraries."
  GAME="$(osascript -e 'POSIX path of (choose folder with prompt "Choose the Two Point Hospital folder (in Steam: right-click the game > Manage > Browse local files)")' 2>/dev/null)" || true
  GAME="${GAME%/}"
fi
[ -n "$GAME" ] || fail "Two Point Hospital was not found. Install it from Steam first."
APP="$(find_app "$GAME")" || fail "This folder does not hold the Mac version of Two Point Hospital: $GAME"
echo "Game: $GAME"
pgrep -f "$APP/Contents/MacOS/" >/dev/null 2>&1 && fail "Two Point Hospital is running. Quit it and run the installer again."

# ---- Rosetta (the game is an Intel program) ----
if [ "$(sysctl -n hw.optional.arm64 2>/dev/null || true)" = 1 ] && ! arch -x86_64 /usr/bin/true 2>/dev/null; then
  echo "This Mac needs Apple's Rosetta to run the game. Installing it now; Apple asks you to accept its licence."
  softwareupdate --install-rosetta || fail "Rosetta could not be installed. Start the game once from Steam, accept the Rosetta prompt, then run this again."
fi

# ---- can macOS load a mod into this copy of the game? ----
# A "hardened" app ignores mod loaders unless its signature allows them.
exe="$APP/Contents/MacOS/$(defaults read "$APP/Contents/Info" CFBundleExecutable)"
if codesign -dv "$exe" 2>&1 | grep -q 'flags=.*runtime'; then
  ent="$(codesign -d --entitlements - "$exe" 2>/dev/null)"
  if ! { echo "$ent" | grep -q allow-dyld-environment-variables && echo "$ent" | grep -q disable-library-validation; }; then
    ask "macOS blocks mods in this copy of the game. The installer can re-sign the game on this Mac to allow them. Your saves are not affected, and Steam's \"Verify integrity of game files\" puts the original back.

Continue?" || fail "The game was left as it was."
    codesign --force --deep --sign - "$APP" || fail "The game could not be re-signed. In Steam, verify the game's files, then try again."
  fi
fi

# ---- copy ----
put() { mkdir -p "$(dirname "$2")" && cp -R "$1" "$2" || fail "Could not write to $GAME. Check that the disk is not full or read-only."; }
if [ -f "$GAME/BepInEx/core/BepInEx.dll" ] && [ ! -f "$GAME/BepInEx/installed-by-two-point-coop" ]; then
  echo "BepInEx (the mod loader) is already there; keeping it."
  [ -f "$GAME/libdoorstop.dylib" ] || put "$PAY/bepinex/libdoorstop.dylib" "$GAME/libdoorstop.dylib"
else
  rm -rf "$GAME/BepInEx/core"
  put "$PAY/bepinex/BepInEx/core" "$GAME/BepInEx/core"
  put "$PAY/bepinex/libdoorstop.dylib" "$GAME/libdoorstop.dylib"
  : > "$GAME/BepInEx/installed-by-two-point-coop"
fi
for f in "$PAY/TwoPointCoop/"*; do put "$f" "$GAME/BepInEx/plugins/TwoPointCoop/$(basename "$f")"; done
put "$PAY/start-coop.sh" "$GAME/start-coop.sh"
chmod +x "$GAME/start-coop.sh"
[ -f "$GAME/coop.cfg" ] || put "$PAY/coop.cfg" "$GAME/coop.cfg"      # never overwrite a player's settings

# ---- the app to open ----
rm -rf "$APPDIR"
put "$PAY/launcher.sh" "$APPDIR/Contents/MacOS/launcher"
chmod +x "$APPDIR/Contents/MacOS/launcher"
mkdir -p "$APPDIR/Contents/Resources"
printf '%s' "$GAME" > "$APPDIR/Contents/Resources/gamedir"
cat > "$APPDIR/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleExecutable</key><string>launcher</string>
<key>CFBundleIdentifier</key><string>com.davidpryan.twopointcoop.launcher</string>
<key>CFBundleName</key><string>Two Point Hospital Co-op</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>$VER</string>
</dict></plist>
PLIST
# The files just installed came from a download you chose to open; clear the download mark on them (and only them).
for f in "$GAME/BepInEx/core" "$GAME/BepInEx/plugins/TwoPointCoop" "$GAME/libdoorstop.dylib" "$GAME/start-coop.sh" "$APPDIR"; do
  xattr -dr com.apple.quarantine "$f" 2>/dev/null || true
done

note=""
[ -n "$(steam_game $MUSEUM)" ] && note="

Two Point Museum is on this Mac too, but its co-op mod does not work on Macs yet, so nothing was installed for it."
say "Two Point Co-op $VER is installed.

To play, open \"Two Point Hospital Co-op\" from the Applications folder in your home folder. In the game, click Co-op on the main menu or press F8 (Fn+F8 on most Mac keyboards).

Everyone in the game needs mod version $VER.$note"
open -R "$APPDIR" >/dev/null 2>&1 || true
