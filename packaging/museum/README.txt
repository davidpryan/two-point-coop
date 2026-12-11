Two Point Museum co-op @VERSION@ (built @DATE@) - EXPERIMENTAL
=============================================================

Two to four players run one museum together. Everyone needs their own copy of the
game, BepInEx 6 IL2CPP (bleeding edge build 793), and this exact mod version.
Not yet played end to end in a real museum: expect rough edges, and back up your saves.

Install
  Easiest: tools\install-bepinex-player.ps1 -GameDir "<game folder>" -BepInExZip <BepInEx zip> -DryRun
  (then again without -DryRun). Or by hand:
  1. Install BepInEx 6.0.0-be.793 IL2CPP x64 into the game folder (next to TPM.exe).
     Do NOT start the game yet: BepInEx stops on this game without the fix in this zip.
  2. Unzip this zip into the game folder. You should then have
       BepInEx\plugins\TpmCoop\TpmCoop.dll
       BepInEx\patchers\TpmCoopPreloadFix.dll   (required: BepInEx stops loading on this game without it)
  3. Start the game. The first start takes several minutes (BepInEx generates its files).

Play
  F8 (or "Co-op (F8)" on the main menu) opens the co-op window.
  Host: load a museum, press Host via Steam (friends join from Steam, no ports to open)
        or Host (TCP port 7787).
  Join: you need any career save on your copy. Press Join <friend> under Steam friends,
        accept the host's invite, or type the host's address and press Join.
  While you are in someone else's museum, nothing is saved on your side.

Full guide and troubleshooting:
  https://github.com/davidpryan/two-point-coop/blob/main/docs/players/MUSEUM.md
  https://github.com/davidpryan/two-point-coop/blob/main/docs/players/TROUBLESHOOTING.md

Log file: <game folder>\BepInEx\LogOutput.log (send it with any bug report).
