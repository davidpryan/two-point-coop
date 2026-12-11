Two Point Campus co-op @VERSION@ (built @DATE@) - PREVIEW, NOT PLAYABLE YET
=========================================================================

This build is for testing the mod's setup only. It has not run in a real campus yet,
and joining is refused until the game's save and load names are confirmed. When it
works, two to four players run one campus together; everyone needs their own copy of
the game, BepInEx 6 IL2CPP (bleeding edge build 793), and this exact mod version.

Install
  1. Install BepInEx 6.0.0-be.793 IL2CPP x64 into the game folder (next to TPC.exe)
     and start the game once so BepInEx finishes its first run. Quit.
  2. Unzip this zip into the game folder. You should then have
       BepInEx\plugins\TpcCoop\TpcCoop.dll
  3. Start the game. BepInEx\campus-recon.txt lists which game names the mod found:
     send it with any report.

Play (once joining is enabled)
  F8 (or "Co-op (F8)" on the main menu) opens the co-op window.
  Host: load a campus, press Host (TCP port 7797).
  Join: type the host's address and press Join.
  While you are in someone else's campus, nothing is saved on your side.

Log file: <game folder>\BepInEx\LogOutput.log (send it with any bug report).
