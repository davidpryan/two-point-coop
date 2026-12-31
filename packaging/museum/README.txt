Two Point Museum co-op @VERSION@ (built @DATE@) - EXPERIMENTAL
=============================================================

Two to four players run one museum together. Everyone needs their own copy of the
game, BepInEx 6 IL2CPP (bleeding edge build 793), and this exact mod version.
Not yet played end to end in a real museum: expect rough edges, and back up your saves.

Install, or update from an older version (Windows)
  1. Unzip the whole download first (right-click it, Extract All).
  2. Double-click "Install Two Point Co-op". It finds the game, says what it will do and asks once.
     If Windows warns about an unknown file, choose Run (or More info, then Run anyway).
     If BepInEx is missing, it opens the official download page and tells you what to click.
  3. Start the game from Steam. The first start takes several minutes (BepInEx generates its files).
  Your saves and your settings (coop.cfg) are kept.

Uninstall
  Double-click "Uninstall Two Point Co-op". It removes only what the installer added.

By hand
  1. Unzip BepInEx 6.0.0-be.793 IL2CPP x64 into the game folder (next to TPM.exe).
     Do NOT start the game yet: BepInEx stops on this game without the fix in this zip.
  2. Unzip this zip into the game folder. You should then have
       BepInEx\plugins\TpmCoop\TpmCoop.dll
       BepInEx\patchers\TpmCoopPreloadFix.dll   (required)

Play
  F8 (or "Co-op (F8)" on the main menu) opens the co-op window. Help there explains co-op in a few
  lines; Settings changes the keys, the player limit and more. No file to edit.
  Host: load a museum, press Host via Steam (friends join from Steam, no ports to open)
        or Host (TCP port 7787).
  Join: you need any career save on your copy. Press Join <friend> under Steam friends,
        accept the host's invite, or type the host's address and press Join.
  While you are in someone else's museum, nothing is saved on your side.

Full guide and troubleshooting:
  https://github.com/davidpryan/two-point-coop/blob/main/docs/players/MUSEUM.md
  https://github.com/davidpryan/two-point-coop/blob/main/docs/players/TROUBLESHOOTING.md

Log file: <game folder>\BepInEx\LogOutput.log (send it with any bug report).
