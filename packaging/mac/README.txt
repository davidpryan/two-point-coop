Two Point Co-op @VERSION@ for Mac (built @DATE@)
=====================================================================

EXPERIMENTAL: nobody has run this on a real Mac yet. Your saves are not touched, and the uninstaller removes the mod
(your settings file coop.cfg and any reports stay).
@MUSEUM@

You need: Two Point Hospital (game version 1.30.0) or Two Point Museum on Steam, the same game version, DLC and mod
version as everyone else in the game. Windows and Mac players can try joining each other.

Install
  1. Unzip the download and open "Install Two Point Co-op.command".
  2. macOS blocks it the first time, because it does not come from a registered Apple developer. Open System Settings >
     Privacy & Security, scroll down, press Open Anyway next to its name, and confirm.
  3. When it says it is installed, open "Two Point Hospital Co-op" or "Two Point Museum Co-op" from the
     Applications folder in your home folder. Museum's first start takes several minutes and needs the internet.
  If Steam starts the game without the mod, a message tells you what to paste into Steam, once.

Play
  Click Co-op on the main menu, or press F8 (Fn+F8 on most Mac keyboards).
  Host: load your hospital or museum, press "Host this game" ("Host this museum") and tell your friends your address. If macOS asks
  whether the game may accept incoming connections, press Allow.
  Join: type the host's address and press Join. Steam invites do not work in Museum on a Mac; use
  the address.

Remove: open "Uninstall Two Point Co-op.command".

Reporting a bug: send these from the game folder (in Steam: right-click the game > Manage > Browse local files):
  BepInEx/LogOutput.log, BepInEx/coop-launch.log, BepInEx/plugins/TwoPointCoop/probe.log (Hospital)
and ~/Library/Logs/Two Point Studios/<game>/Player.log

Contains BepInEx (LGPL-2.1, source: https://github.com/BepInEx/BepInEx): 5.4.23.5 unchanged for Hospital, and for Museum
6.0.0-be.793 with the changes in https://github.com/davidpryan/two-point-coop/tree/main/mac. No game files.
