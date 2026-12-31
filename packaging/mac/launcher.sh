#!/bin/bash
# The program inside "<game> Co-op.app", which the installer creates for each game. Starts Steam if needed, then the game with
# the mod, and explains what to do when the mod did not come up.
HERE="$(cd "$(dirname "$0")/.." && pwd -P)"
GAME="$(cat "$HERE/Resources/gamedir")"
if [ "$(cat "$HERE/Resources/game")" = museum ]; then
  NAME="Two Point Museum" APPID=2185060
  SIGN="$GAME/BepInEx/LogOutput.log"                          # written as soon as the mod loader is up
else
  NAME="Two Point Hospital" APPID=535930
  SIGN="$GAME/BepInEx/plugins/TwoPointCoop/mac-status.txt"    # written by the mod
fi
LOG="$GAME/BepInEx/LogOutput.log"                             # BepInEx's own log, rewritten at every start
# A first start under Rosetta (Apple silicon) translates the whole game first, which can take minutes.
if [ "$(uname -m 2>/dev/null)" = arm64 ]; then WATCH="${COOP_WATCH_SECONDS:-180}"; else WATCH="${COOP_WATCH_SECONDS:-60}"; fi

say() { osascript -e 'on run argv' -e 'display dialog (item 1 of argv) with title "Two Point Co-op" buttons {"OK"} default button 1' -e 'end run' -- "$1" >/dev/null 2>&1; }
# Is the game running? A fixed-string match (game paths may hold ( ) + [ which a regex would misread); the path goes in
# through the environment so that this check's own command line does not match it.
running() { ps -axo command= 2>/dev/null | COOP_IN="$GAME/" awk 'index($0, ENVIRON["COOP_IN"]) && index($0, ".app/Contents/MacOS/") { f = 1 } END { exit !f }'; }

steam_help() {
  printf '"%s/start-coop.sh" %%command%%' "$GAME" | pbcopy
  say "$1

To fix it, do this once:
1. In Steam, right-click $NAME and choose Properties.
2. Click in the Launch Options box and paste (Cmd+V). The text is already copied.
3. From then on, start the game with Steam's Play button."
  open "steam://gameproperties/$APPID"
}

[ -x "$GAME/start-coop.sh" ] || { say "The game or the co-op mod is no longer in $GAME. Run the installer again."; exit 1; }
if running; then say "$NAME is already running. Quit it first, then open this again."; exit 1; fi

if ! pgrep -x steam_osx >/dev/null 2>&1; then
  open -a Steam || { say "Steam was not found. Install Steam and sign in first."; exit 1; }
  i=0
  while [ $i -lt "$WATCH" ] && ! pgrep -x steam_osx >/dev/null 2>&1; do sleep 1; i=$((i+1)); done
  sleep "${COOP_STEAM_SETTLE:-15}"      # signing in takes a moment after the program appears
fi

# Museum's first start, before BepInEx has written its files (BepInEx/interop).
if [ "$APPID" = 2185060 ] && ! ls "$GAME/BepInEx/interop/"*.dll >/dev/null 2>&1; then
  say "The first start of $NAME with the mod takes several minutes and needs the internet. The game looks frozen or shows no window until then. Later starts are normal.

Press OK to start."
fi

rm -f "$SIGN" "$LOG"      # so that either one being there afterwards means it was written by this start
"$GAME/start-coop.sh" >"$GAME/BepInEx/coop-launch.log" 2>&1 &
pid=$!
i=0
while [ $i -lt "$WATCH" ]; do
  sleep 1; i=$((i+1))
  if ! kill -0 "$pid" 2>/dev/null; then
    sleep "${COOP_RESTART_WAIT:-8}"
    if running; then steam_help "Steam restarted the game without the co-op mod."
    elif [ $i -lt 30 ]; then say "The game closed right after starting. Check that Steam is open and signed in to the account that owns the game, then try again. Details: $GAME/BepInEx/coop-launch.log"
    fi
    exit 0
  fi
done
if [ ! -f "$SIGN" ]; then
  # BepInEx ran (so Steam kept the launch options), but the mod did not report: not a Steam problem.
  if [ "$SIGN" != "$LOG" ] && [ -f "$LOG" ]; then
    say "The game started and BepInEx (the mod loader) ran, but the co-op mod did not report that it loaded. If the Co-op button is not on the main menu, quit the game and run the installer again. If that does not help, please report this with the file $LOG."
  else
    steam_help "The game started, but the co-op mod did not load."
  fi
fi
exit 0
