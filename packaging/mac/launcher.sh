#!/bin/bash
# The program inside "Two Point Hospital Co-op.app", which the installer creates. Starts Steam if needed, then the game with
# the mod, and explains what to do when the mod did not come up.
HERE="$(cd "$(dirname "$0")/.." && pwd -P)"
GAME="$(cat "$HERE/Resources/gamedir")"
MOD="$GAME/BepInEx/plugins/TwoPointCoop"
WATCH="${COOP_WATCH_SECONDS:-60}"

say() { osascript -e 'on run argv' -e 'display dialog (item 1 of argv) with title "Two Point Hospital Co-op" buttons {"OK"} default button 1' -e 'end run' -- "$1" >/dev/null 2>&1; }
running() { pgrep -f "$GAME/.*[.]app/Contents/MacOS/" >/dev/null 2>&1; }

steam_help() {
  printf '"%s/start-coop.sh" %%command%%' "$GAME" | pbcopy
  say "$1

To fix it, do this once:
1. In Steam, right-click Two Point Hospital and choose Properties.
2. Click in the Launch Options box and paste (Cmd+V). The text is already copied.
3. From then on, start the game with Steam's Play button."
  open "steam://gameproperties/535930"
}

[ -x "$GAME/start-coop.sh" ] || { say "The game or the co-op mod is no longer in $GAME. Run the installer again."; exit 1; }
if running; then say "Two Point Hospital is already running. Quit it first, then open this again."; exit 1; fi

if ! pgrep -x steam_osx >/dev/null 2>&1; then
  open -a Steam || { say "Steam was not found. Install Steam and sign in first."; exit 1; }
  i=0
  while [ $i -lt "$WATCH" ] && ! pgrep -x steam_osx >/dev/null 2>&1; do sleep 1; i=$((i+1)); done
  sleep "${COOP_STEAM_SETTLE:-15}"      # signing in takes a moment after the program appears
fi

rm -f "$MOD/mac-status.txt"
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
[ -f "$MOD/mac-status.txt" ] || steam_help "The game started, but the co-op mod did not load."
exit 0
