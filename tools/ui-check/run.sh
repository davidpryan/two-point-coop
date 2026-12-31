#!/bin/bash
# Usage: tools/ui-check/run.sh [hospital|museum] [<seeds> [<frames> [<first seed>]]] [-v]      (both games without a name)
# Runs the real co-op windows (Hospital: src/Mod/CoopUi.cs, Overlay, LifecycleUi, UiInput, Settings; Museum: museum/src/Ui CoopUi, Skin,
# UiInput, Hotkeys, Overlay and CoopCfg.cs) on a stand-in for Unity's interface, over simulated sessions, and clicks, types and resizes at
# random. No game, no DLLs. It fails when Layout and the event after it draw different controls (the "Getting control N's position"
# exception), when a Begin has no End, on any exception, on buttons, rows or texts that are cut off or lie on each other, when the window
# does not fit or keeps changing size, and when the game's keys stay held. -v lists every button pressed.
# With a game's name and -pictures <folder> (full path): the parts of the window as SVG files instead, to look at.
# What it cannot show: the game's own skin, and the patches that keep clicks from the game.
set -euo pipefail
cd "$(dirname "$0")/../.."
GAMES="hospital museum"
case "${1:-}" in hospital|museum) GAMES=$1; shift;; esac
O=bin/ui-check; mkdir -p "$O"
CORE="src/Core/*.cs src/Core/Net/*.cs src/Core/Coop/*.cs tests/CoopSimNet.cs tests/FakeHospital.cs tests/TestSupport.cs tools/ui-check/Imgui.cs tools/ui-check/Common.cs"
build() { local g=$1; shift; mcs -nowarn:0162,0168,0219,0414,0649,0169,0067 -d:NOSTEAM -main:UiFuzz -out:"$O/$g.exe" tools/ui-check/"$g"/*.cs $CORE "$@"; }
one() {
  if [ "$1" = hospital ]; then build hospital src/Mod/CoopUi.cs src/Mod/Overlay.cs src/Mod/Settings.cs src/Mod/UiInput.cs src/Mod/Bridge/Lifecycle/LifecycleUi.cs
  else
    # one assembly here, where the game has several: no extern aliases. Its text boxes are its own, so the stand-in is told where they are.
    rm -rf "$O/museum"; mkdir -p "$O/museum"
    for f in museum/src/Ui/{CoopUi,Skin,UiInput,Hotkeys,Overlay}.cs; do
      sed 's/^extern alias unitycore;//; s/unitycore::/global::/g; s/bool on = _focus == entry;/& UnityEngine.Ui.Box(UiFuzz.BoxName(entry), r);/' "$f" > "$O/museum/$(basename "$f")"
    done
    build museum "$O"/museum/*.cs museum/src/CoopCfg.cs museum/src/OpTable.cs
  fi
  mono "$O/$1.exe" "${@:2}"
}
# both at once
PIDS=(); RC=0
for g in $GAMES; do one "$g" "$@" > "$O/$g.log" 2>&1 & PIDS+=($!); done
for p in "${PIDS[@]}"; do wait "$p" || RC=1; done
for g in $GAMES; do cat "$O/$g.log"; done
exit $RC
