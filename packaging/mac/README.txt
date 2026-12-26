Two Point Co-op @VERSION@ for Two Point Hospital on a Mac (built @DATE@)
=====================================================================

EXPERIMENTAL: nobody has run this on a real Mac yet. Your saves are not touched, and the uninstaller removes everything.
Two Point Museum is not included: its mod loader does not work on Macs yet.

You need: Two Point Hospital on Steam (game version 1.30.0), the same DLC as the host, and the same mod version
(@VERSION@) as everyone else. Windows and Mac players can try joining each other.

Install
  1. Unzip the download and open "Install Two Point Co-op.command".
  2. macOS blocks it the first time, because it does not come from a registered Apple developer. Open System Settings >
     Privacy & Security, scroll down, press Open Anyway next to its name, and confirm.
  3. When it says it is installed, open "Two Point Hospital Co-op" from the Applications folder in your home folder.
  If Steam starts the game without the mod, a message tells you what to paste into Steam, once.

Play
  Click Co-op on the main menu, or press F8 (Fn+F8 on most Mac keyboards).
  Host: load a hospital, press "Host this game" and tell your friends your address. If macOS asks whether the game may
  accept incoming connections, press Allow.
  Join: type the host's address and press Join.

Remove: open "Uninstall Two Point Co-op.command".

Reporting a bug: send these from the game folder (in Steam: right-click the game > Manage > Browse local files):
  BepInEx/LogOutput.log, BepInEx/coop-launch.log, BepInEx/plugins/TwoPointCoop/probe.log
and ~/Library/Logs/Two Point Studios/Two Point Hospital/Player.log

Contains BepInEx 5.4.23.5 (LGPL-2.1, source: https://github.com/BepInEx/BepInEx), unchanged. No game files.
