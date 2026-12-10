# Playing Two Point Museum in co-op (experimental)

Two to four players run one museum together. One player hosts: their game is the real one. Other players' actions (placing exhibits, building, hiring, expeditions) go to the host as requests.

**Status: experimental.** The Museum mod is built and loads in the game, but nobody has yet played a full co-op session with it. Expect problems, back up your saves (the game's folder under `%USERPROFILE%\AppData\LocalLow`), and please send logs. Problems: [TROUBLESHOOTING.md](TROUBLESHOOTING.md).

## What every player needs

- **Their own copy of Two Point Museum on Steam, the same game version as the host.** The mod was built against game build 12.1.249096. A game update can break it until the mod is updated.
- **The same DLC as the host.** The Museum mod does not check this yet; different DLC can make copies go out of step.
- **BepInEx 6.0.0-be.793, IL2CPP, Windows x64.** Other BepInEx builds are untested. BepInEx 5 does not work with this game.
- **The same co-op mod version as the host**: `TwoPointMuseumCoop-<version>-Windows.zip`.
- **A career save** (any slot) on each joining player's copy: the host's museum is loaded inside your career. Start a career and play the first minutes once if you have never played.

## Install

### 1. BepInEx (once)

1. Download **BepInEx Unity (IL2CPP) for Windows (x64)**, build **#793**, from the [BepInEx bleeding-edge builds page](https://builds.bepinex.dev/projects/bepinex_be).
2. Open the game folder (in Steam: right-click the game > Manage > Browse local files; it holds `TPM.exe`) and unzip BepInEx into it, so that `BepInEx\`, `winhttp.dll` and `doorstop_config.ini` sit next to `TPM.exe`.
3. Do **not** start the game yet; install the co-op zip first (BepInEx stops on this game without the fix the zip carries).

### 2. The co-op mod

1. Unzip `TwoPointMuseumCoop-<version>-Windows.zip` into the same game folder. Check you now have:
   - `BepInEx\plugins\TpmCoop\TpmCoop.dll`
   - `BepInEx\patchers\TpmCoopPreloadFix.dll`
2. Start the game. **The first start takes several minutes** with a black screen or console window while BepInEx generates its files. Later starts are quick.
3. At the main menu a **Co-op (F8)** button appears. `BepInEx\LogOutput.log` has a line `[coop] TpmCoop <version> loading`.

To update, unzip the new zip over the old one. To uninstall the co-op mod, delete those two DLLs; to remove BepInEx too, delete `BepInEx\`, `winhttp.dll`, `doorstop_config.ini` and `dotnet\`.

## Play

**F8** opens the co-op window (or the Co-op button on the main menu). Hotkeys also work without the window:

| Key | Does |
|---|---|
| F8 | open or close the co-op window |
| Ctrl+F8 | host on your saved port |
| Shift+F8 | join your saved address |
| Ctrl+Shift+F8 | leave, or stop hosting |

### Host

1. Load a museum.
2. Open the window, check the port (**7787** by default) and press **Host**.
3. Give your friends your address (see "Connecting over the internet"). Players can join while you play; the game pauses while someone loads.

### Join

1. From the main menu, the career map or your own museum, type the host's address and press **Join**.
2. If you were in your own museum, it is saved first, as a normal quicksave.
3. The host's museum loads. From then until you are back at the main menu, **nothing is saved on your computer**: not the host's museum, and nothing earned in it.
4. **Leave** returns you to the main menu.

### While playing

- What other players do arrives as requests; the host's game accepts or refuses them.
- **Visitors and staff can walk differently on each screen.** Each copy runs its own visitor AI; money, ratings, buildings and exhibits come from the host and stay the same.
- Not synced yet: queues, rides, item customisation and upgrades, perks, staff breaks and promotions, drawing staff zones. Leave those to the host.
- A lost connection retries by itself (5 times by default); each reconnect reloads the host's museum.

## Connecting over the internet

Same as Hospital, but with **TCP port 7787**: a VPN such as Tailscale or ZeroTier (easiest), the host's LAN address in the same house, or forwarding TCP 7787 on the host's router. Museum has no Steam lobby option yet. Details: [Hospital guide](HOSPITAL.md#connecting-over-the-internet).

## Settings file (optional)

`coop.cfg` next to `TPM.exe`. The zip puts `coop.cfg.example` there with every setting explained (port, player limit, hotkey, reconnects, turning the window off). Rename it to `coop.cfg` to use it. All players must use the same port.

## Reporting a bug

Send `BepInEx\LogOutput.log` from every player, right after the problem (it is replaced at each game start), plus what you were doing, who was host, and the mod and game versions (`version.txt` in the game folder).
