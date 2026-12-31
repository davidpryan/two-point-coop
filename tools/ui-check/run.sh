#!/bin/bash
# Usage: tools/ui-check/run.sh [<seeds> [<frames> [<first seed>]]] [-v]
# Runs the real co-op window of the Hospital mod (src/Mod/CoopUi.cs, Overlay, LifecycleUi, UiInput, Settings) on a stand-in for Unity's
# interface, over simulated sessions, and clicks, types and resizes at random. No game, no DLLs. It fails when Layout and the event after
# it draw different controls (the "Getting control N's position" exception), when a Begin has no End, on any exception, on a button or row
# that is cut off, when the window does not fit or keeps changing size, and when the game's keys stay held. -v lists every button pressed.
# What it cannot show: the look, the game's own skin, and the patches that keep clicks from the game.
set -euo pipefail
cd "$(dirname "$0")/../.."
mkdir -p bin
mcs -nowarn:0162,0168,0219,0414,0649,0169,0067 -d:NOSTEAM -main:UiFuzz -out:bin/ui-check.exe tools/ui-check/*.cs \
  src/Mod/CoopUi.cs src/Mod/Overlay.cs src/Mod/Settings.cs src/Mod/UiInput.cs src/Mod/Bridge/Lifecycle/LifecycleUi.cs \
  src/Core/*.cs src/Core/Net/*.cs src/Core/Coop/*.cs tests/CoopSimNet.cs tests/FakeHospital.cs tests/TestSupport.cs
mono bin/ui-check.exe "$@"
