Two Point Co-op @VERSION@ for Two Point Hospital (built @DATE@)
==============================================================

Two to four players run one hospital together. Everyone needs their own copy of the game
(Steam, game version 1.30.0, same DLC as the host), Unity Mod Manager, and this exact mod version.

Install (easiest, Windows)
  Run tools\windows\install-player.ps1 from the project page (it installs Unity Mod Manager and this mod into your
  game folder; add -DryRun first to see what it would do). Or by hand:
  1. Install Unity Mod Manager for Two Point Hospital (once). Its Doorstop method is what works; the full steps and
     the Two Point Hospital settings are in PLAYING.md (link below).
  2. Unzip this file so you have <game folder>\Mods\TwoPointCoop\TwoPointCoop.dll and Info.json
     (or use Unity Mod Manager's Mods tab: Install Mod, pick this zip).
  3. Start the game. Press Ctrl+F10 for the Unity Mod Manager window: the mod shows a green light.
  The zip contains no game files and no copy of Harmony: Unity Mod Manager brings its own.

Play
  F8 (or "Co-op" on the main menu) opens the co-op window.
  Host: load a hospital, press "Host this game" (TCP port 7777). Tell your friends your address.
  Join: type the host's address and press "Join". Your own saves are never touched.

Settings (optional)
  coop.cfg in this folder is a documented template. To use it, copy it next to TPH.exe.

Guide, firewall, VPN and troubleshooting:
  https://github.com/davidpryan/two-point-coop/blob/main/docs/PLAYING.md
  https://github.com/davidpryan/two-point-coop/blob/main/docs/players/TROUBLESHOOTING.md

Reporting a bug: send Mods\TwoPointCoop\probe.log from every player, plus Player.log
  (%USERPROFILE%\AppData\LocalLow\Two Point Studios\Two Point Hospital\Player.log), who was host, and what you were doing.
