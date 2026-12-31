# Playing Two Point Museum in co-op (experimental)

Two to four players run one museum together. One player hosts: their game is the real one. Other players' actions (placing exhibits, building, hiring, expeditions) go to the host as requests.

**Status: experimental.** The Museum mod is built and loads in the game, but nobody has yet played a full co-op session with it. Expect problems, back up your saves (the game's folder under `%USERPROFILE%\AppData\LocalLow`), and please send logs. Problems: [TROUBLESHOOTING.md](TROUBLESHOOTING.md).

## What every player needs

- **Their own copy of Two Point Museum on Steam, the same game version as the host.** The mod was built against game build 12.1.249096. A game update can break it until the mod is updated.
- **The same DLC as the host.** The Museum mod does not check this yet; different DLC can make copies go out of step.
- **BepInEx 6.0.0-be.793, IL2CPP, Windows x64** (on a Mac, the Mac package brings its own). Other BepInEx builds are untested. BepInEx 5 does not work with this game.
- **The same co-op mod version as the host**: `TwoPointMuseumCoop-<version>-Windows.zip`.
- **A career save** (any slot) on each joining player's copy: the host's museum is loaded inside your career. Start a career and play the first minutes once if you have never played.

## Install

On a Mac, see [below](#on-a-mac-experimental) instead.

1. Download `TwoPointMuseumCoop-<version>-Windows.zip`. Right-click it and choose **Extract All...** (do not start anything from inside the zip).
2. In the new folder, double-click **Install Two Point Co-op**. If Windows warns that it does not know the file, choose **Run** (or **More info**, then **Run anyway**).
3. It finds the game through Steam, says what it will do, and asks once.
4. The first time, it needs BepInEx, the mod loader. If you do not have it yet, the [download page](https://builds.bepinex.dev/projects/bepinex_be) opens: find build **#793**, click **BepInEx Unity (IL2CPP) for Windows (x64)**, leave the zip in your Downloads folder, and press Enter in the installer's window.
5. Start the game from Steam. **The first start takes several minutes** with a black screen or console window. Later starts are quick. Then there is a **Co-op (F8)** button on the main menu.

The installer only adds files inside the game folder. It does not change the game's own files or your saves, and it stops if another mod loader is there.

**Update:** do the same with the new zip. Your settings (`coop.cfg`) stay. The installer tells you the old and the new version.

**Uninstall:** double-click **Uninstall Two Point Co-op** in the unzipped folder. It removes only what the installer added. Your saves and `coop.cfg` stay, and so does BepInEx if you have other mods.

### By hand

1. Unzip BepInEx (the build above) into the game folder (in Steam: right-click the game > Manage > Browse local files), so that `BepInEx\`, `winhttp.dll` and `doorstop_config.ini` sit next to `TPM.exe`. Do **not** start the game yet: BepInEx stops on this game without a fix that the co-op zip carries.
2. Unzip the co-op zip into the same folder. Check that you now have `BepInEx\plugins\TpmCoop\TpmCoop.dll` and `BepInEx\patchers\TpmCoopPreloadFix.dll`.
3. Start the game. `BepInEx\LogOutput.log` has a line `[coop] TpmCoop <version> loading`.

To remove it by hand, delete those two DLLs; to remove BepInEx too, delete `BepInEx\`, `winhttp.dll`, `doorstop_config.ini` and `dotnet\`.

### On a Mac (experimental)

Not yet run with the real game on a Mac. `TwoPointCoop-<version>-Mac.zip` has a double-click installer for Hospital and Museum; it brings its own BepInEx.

1. Unzip it and open **Install Two Point Co-op.command**. macOS blocks it the first time: open System Settings > Privacy & Security, press **Open Anyway**, and confirm.
2. Open **Two Point Museum Co-op** from the Applications folder in your home folder. The first start takes several minutes and needs the internet.
3. Join by address. Steam invites do not work in Museum on a Mac yet.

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
2. Open the window and press **Host via Steam** (friends join from Steam), or check the port (**7787** by default) and press **Host** for TCP.
3. Give your friends your address (see "Connecting over the internet"). Players can join while you play; the game pauses while someone loads.

### Join

1. From the main menu, the career map or your own museum, press **Join <host>** under Steam friends, or type the host's address and press **Join**.
2. If you were in your own museum, it is saved first, as a normal quicksave.
3. The host's museum loads. From then until you are back at the main menu, **nothing is saved on your computer**: not the host's museum, and nothing earned in it.
4. **Leave** returns you to the main menu.

### While playing

- What other players do arrives as requests; the host's game accepts or refuses them.
- **Visitors and staff can walk differently on each screen.** Each copy runs its own visitor AI; money, ratings, buildings and exhibits come from the host and stay the same.
- Not synced yet: queues, rides, item customisation and upgrades, perks, staff breaks and promotions, drawing staff zones. Leave those to the host.
- A lost connection retries by itself (5 times by default); each reconnect reloads the host's museum.

## Connecting over the internet

**Steam friends (easiest, experimental):** the host presses **Host via Steam** in the co-op window. Friends then see **Join <host name>** in their own co-op window, or use **Join Game** on the host in the Steam friends list, or type the lobby code the host's window shows. The host can also press **Invite <friend>**: the friend gets a notice in the game and a **Join <host> (invited you)** button. Traffic goes through Steam, so nobody opens ports. This is complete in code and simulated tests but not yet tried between two real Steam accounts; if it does not connect, use TCP.

**TCP (port 7787):** a VPN such as Tailscale or ZeroTier, the host's LAN address in the same house, or forwarding TCP 7787 on the host's router. Details: [hosting guide](HOSTING.md).

## Settings file (optional)

`coop.cfg` next to `TPM.exe`. The installer puts it there with every setting explained (port, player limit, hotkey, reconnects, turning the window off). If you installed by hand, rename `coop.cfg.example` to `coop.cfg`. All players must use the same port.

## Reporting a bug

Send `BepInEx\LogOutput.log` from every player, right after the problem (it is replaced at each game start), plus what you were doing, who was host, and the mod and game versions (`version.txt` in the game folder).
