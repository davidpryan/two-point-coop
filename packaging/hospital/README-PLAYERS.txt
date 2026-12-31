Two Point Co-op @VERSION@ for Two Point Hospital (built @DATE@)
==============================================================

Two to four players run one hospital together. Everyone needs their own copy of the game
(Steam, game version 1.30.0, same DLC as the host), Unity Mod Manager, and this exact mod version.

Install, or update from an older version (Windows)
  1. Unzip the whole download first (right-click it, Extract All).
  2. Double-click "Install Two Point Co-op". It finds the game, says what it will do and asks once.
     If Windows warns about an unknown file, choose Run (or More info, then Run anyway).
     If Unity Mod Manager is missing, it opens the official download page and tells you what to click.
  3. Start the game from Steam. There is a Co-op button on the main menu.
  Your saves and your settings (coop.cfg) are kept. This download contains no game files and no Unity Mod Manager.

Uninstall
  Double-click "Uninstall Two Point Co-op". It removes only what the installer added.

By hand
  With Unity Mod Manager already set up: its Mods tab, Install Mod, pick the zip. Or unzip so you have
  <game folder>\Mods\TwoPointCoop\TwoPointCoop.dll and Info.json. All the steps are in PLAYING.md (link below).

Play
  F8 (or "Co-op" on the main menu) opens the co-op window.
  Host: load a hospital, press "Host this game" (TCP port 7777). Tell your friends your address.
  Join: type the host's address and press "Join". Your own saves are never touched.
  One exception: "Keep playing solo" writes a new sandbox save, or uses an empty career slot.

Settings (optional)
  Press Settings in the co-op window: keys, automatic port opening, reconnects and more. No file to edit.
  The window keeps them in coop.cfg next to TPH.exe.

Guide, firewall, VPN and troubleshooting:
  https://github.com/davidpryan/two-point-coop/blob/main/docs/PLAYING.md
  https://github.com/davidpryan/two-point-coop/blob/main/docs/players/TROUBLESHOOTING.md

Reporting a bug: send Mods\TwoPointCoop\probe.log from every player, plus Player.log
  (%USERPROFILE%\AppData\LocalLow\Two Point Studios\Two Point Hospital\Player.log), who was host, and what you were doing.
