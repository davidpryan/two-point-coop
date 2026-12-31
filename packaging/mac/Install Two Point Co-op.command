#!/bin/bash
# Installs the co-op mod for Two Point Hospital and Two Point Museum on a Mac, whichever you have. Double-click it.
# Adds files to the game folder and creates "<game> Co-op" in your Applications folder (the one in your home folder).
# Saves are not touched. "Uninstall Two Point Co-op.command" takes it all out again.
# Works with the bash 3.2 that macOS ships.
set -u
HERE="$(cd "$(dirname "$0")" && pwd -P)"
PAY="$HERE/payload"
STEAM="$HOME/Library/Application Support/Steam"


say() { echo; echo "$1"; osascript -e 'on run argv' -e 'display dialog (item 1 of argv) with title "Two Point Co-op" buttons {"OK"} default button 1' -e 'end run' -- "$1" >/dev/null 2>&1 || true; }
ask() { osascript -e 'on run argv' -e 'display dialog (item 1 of argv) with title "Two Point Co-op" buttons {"Cancel", "Continue"} default button 2' -e 'end run' -- "$1" >/dev/null 2>&1; }
fail() { say "Not installed. $1"; exit 1; }
# Each game is installed in a subshell, so a problem with one (skip) does not stop the other.
skip() { echo "$NAME: $1" | tee -a "$NOTES"; exit 1; }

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
# find_app <game folder> <file that marks this game's app>
find_app() {
  for a in "$1"/*.app; do
    [ -f "$a/Contents/$2" ] && { echo "$a"; return 0; }
  done
  return 1
}
# Is a program from this folder running? A fixed-string match: game paths may hold ( ) + [ which a regex would misread.
# The path goes in through the environment so that this check's own command line does not match it.
running_in() { ps -axo command= 2>/dev/null | COOP_IN="$1" awk 'index($0, ENVIRON["COOP_IN"]) && index($0, ".app/Contents/MacOS/") { f = 1 } END { exit !f }'; }
put() { mkdir -p "$(dirname "$2")" && cp -R "$1" "$2" || skip "Could not write to $GAME. Check that the disk is not full or read-only."; }

# Sets NAME, ID, MARK and MOD for hospital or museum.
about() {
  case "$1" in
    hospital) NAME="Two Point Hospital" ID=535930 MARK=Resources/Data/Managed/Assembly-CSharp.dll MOD=TwoPointCoop CORE=BepInEx.dll ;;
    museum)   NAME="Two Point Museum" ID=2185060 MARK=Frameworks/GameAssembly.dylib MOD=TpmCoop CORE=BepInEx.Unity.IL2CPP.dll ;;
  esac
}

install_game() {   # install_game <hospital|museum> <game folder>
  about "$1"; GAME="$2"; P="$PAY/$1"; VER="$(cat "$P/version")"
  APPDIR="$HOME/Applications/$NAME Co-op.app"
  echo; echo "$NAME: $GAME"
  APP="$(find_app "$GAME" "$MARK")" || skip "This folder does not hold the Mac version of the game: $GAME"
  running_in "$APP/Contents/MacOS/" && skip "The game is running. Quit it and run the installer again."
  exe="$APP/Contents/MacOS/$(defaults read "$APP/Contents/Info" CFBundleExecutable)"

  # The mod loaders run in the game's Intel build.
  if [ "$1" = museum ]; then
    for f in "$exe" "$APP/Contents/$MARK"; do
      file -b "$f" | grep -q x86_64 || skip "This copy of the game has no Intel build, which the mod loader needs. Please report this."
    done
  fi
  if [ "$(sysctl -n hw.optional.arm64 2>/dev/null || true)" = 1 ] && ! arch -x86_64 /usr/bin/true 2>/dev/null; then
    echo "This Mac needs Apple's Rosetta to run the game with mods. Installing it now; Apple asks you to accept its licence."
    softwareupdate --install-rosetta || skip "Rosetta could not be installed. Open Terminal, run softwareupdate --install-rosetta, then run this again."
  fi

  # Can macOS load a mod into this copy of the game? A "hardened" app ignores mod loaders unless its signature allows them.
  if codesign -dv "$exe" 2>&1 | grep -q 'flags=.*runtime'; then
    ent="$(codesign -d --entitlements - "$exe" 2>/dev/null)"
    # Museum's loader also writes hooks into the game's code.
    if ! { echo "$ent" | grep -q allow-dyld-environment-variables && echo "$ent" | grep -q disable-library-validation &&
           { [ "$1" = hospital ] || echo "$ent" | grep -Eq 'allow-unsigned-executable-memory|disable-executable-page-protection'; }; }; then
      ask "macOS blocks mods in this copy of $NAME. The installer can re-sign the game on this Mac to allow them. Your saves are not affected, and Steam's \"Verify integrity of game files\" puts the original back.

Continue?" || skip "The game was left as it was."
      codesign --force --deep --sign - "$APP" || skip "The game could not be re-signed. In Steam, verify the game's files, then try again."
    fi
  fi

  # ---- copy ----
  if [ -d "$GAME/BepInEx/core" ] && [ ! -f "$GAME/BepInEx/installed-by-two-point-coop" ]; then
    # Someone else's BepInEx: keep it when it is the kind this mod needs; otherwise (e.g. BepInEx 6 where 5 is needed)
    # stop without deleting anything, as replacing it would break their other mods.
    [ -f "$GAME/BepInEx/core/$CORE" ] || skip "Another version of BepInEx (the mod loader) is already in $GAME/BepInEx and was left as it is. It is not the one this mod needs ($CORE is missing). Move the BepInEx folder somewhere else (other mods there need it), then run the installer again."
    echo "BepInEx (the mod loader) is already there; keeping it."
    [ -f "$GAME/libdoorstop.dylib" ] || put "$P/loader/libdoorstop.dylib" "$GAME/libdoorstop.dylib"
  else
    rm -rf "$GAME/BepInEx/core"
    put "$P/loader/BepInEx/core" "$GAME/BepInEx/core"
    put "$P/loader/libdoorstop.dylib" "$GAME/libdoorstop.dylib"
    : > "$GAME/BepInEx/installed-by-two-point-coop"
    if [ -d "$P/loader/dotnet" ]; then rm -rf "$GAME/dotnet"; put "$P/loader/dotnet" "$GAME/dotnet"; fi
  fi
  for f in "$P/plugin/"*; do put "$f" "$GAME/BepInEx/plugins/$MOD/$(basename "$f")"; done
  if [ -d "$P/patchers" ]; then for f in "$P/patchers/"*; do put "$f" "$GAME/BepInEx/patchers/$(basename "$f")"; done; fi
  # Settings are only written when there are none: never over a player's own.
  [ -f "$GAME/coop.cfg" ] || put "$P/coop.cfg" "$GAME/coop.cfg"
  [ ! -f "$P/BepInEx.cfg" ] || [ -f "$GAME/BepInEx/config/BepInEx.cfg" ] || put "$P/BepInEx.cfg" "$GAME/BepInEx/config/BepInEx.cfg"
  put "$PAY/start-coop.sh" "$GAME/start-coop.sh"
  chmod +x "$GAME/start-coop.sh"

  # ---- the app to open ----
  rm -rf "$APPDIR"
  put "$PAY/launcher.sh" "$APPDIR/Contents/MacOS/launcher"
  chmod +x "$APPDIR/Contents/MacOS/launcher"
  mkdir -p "$APPDIR/Contents/Resources"
  printf '%s' "$GAME" > "$APPDIR/Contents/Resources/gamedir"
  printf '%s' "$1" > "$APPDIR/Contents/Resources/game"
  cat > "$APPDIR/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleExecutable</key><string>launcher</string>
<key>CFBundleIdentifier</key><string>com.davidpryan.twopointcoop.launcher.$1</string>
<key>CFBundleName</key><string>$NAME Co-op</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>$VER</string>
</dict></plist>
PLIST
  # The files just installed came from a download you chose to open; clear the download mark on them (and only them).
  for f in "$GAME/BepInEx/core" "$GAME/BepInEx/plugins/$MOD" "$GAME/BepInEx/patchers" "$GAME/dotnet" "$GAME/libdoorstop.dylib" "$GAME/start-coop.sh" "$APPDIR"; do
    [ ! -e "$f" ] || xattr -dr com.apple.quarantine "$f" 2>/dev/null || true
  done
  echo "$NAME Co-op (mod version $VER)" >> "$DONE"
}

[ "$(uname -s)" = Darwin ] || { echo "This installer is for macOS." >&2; exit 1; }
[ -f "$PAY/start-coop.sh" ] || fail "Files are missing. Unzip the whole download first, then open the installer from the unzipped folder."
W="$(mktemp -d)"; DONE="$W/done" NOTES="$W/notes"; : > "$DONE"; : > "$NOTES"
echo "Two Point Co-op for Mac"

found=0
for g in hospital museum; do
  about $g; dir="$(steam_game "$ID")"
  [ -n "$dir" ] || continue
  if [ -d "$PAY/$g" ]; then found=1; ( install_game $g "$dir" )
  else echo "$NAME is on this Mac too, but this download does not include its mod, so nothing was installed for it." >> "$NOTES"; fi
done
if [ $found = 0 ]; then
  echo "No game that this download is for was found in your Steam libraries."
  dir="$(osascript -e 'POSIX path of (choose folder with prompt "Choose the game folder of Two Point Hospital or Two Point Museum (in Steam: right-click the game > Manage > Browse local files)")' 2>/dev/null)" || true
  dir="${dir%/}"
  [ -n "$dir" ] || fail "The game was not found. Install it from Steam first."
  for g in hospital museum; do
    about $g
    if [ -d "$PAY/$g" ] && find_app "$dir" "$MARK" >/dev/null; then found=1; ( install_game $g "$dir" ); fi
  done
  [ $found = 1 ] || fail "This folder does not hold the Mac version of a game that this download is for: $dir"
fi

notes="$(cat "$NOTES")"
[ -s "$DONE" ] || fail "$notes"
say "Installed:
$(cat "$DONE")

To play, open it from the Applications folder in your home folder. In the game, click Co-op on the main menu or press F8 (Fn+F8 on most Mac keyboards).

Everyone in the game needs the same mod version.${notes:+

$notes}"
open "$HOME/Applications" >/dev/null 2>&1 || true
! grep -q ': ' "$NOTES"      # a game that could not be installed makes the installer fail, after the message
