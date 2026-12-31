# Playing Two Point Museum in co-op (experimental)

Two to four players run one museum together. One player hosts: their game is the real one. Other players' actions (placing exhibits, building, hiring, expeditions) go to the host as requests.

**Status: experimental.** The Museum mod is built and loads in the game, but nobody has yet played a full co-op session with it. Expect problems, back up your saves (the game's folder under `%USERPROFILE%\AppData\LocalLow`), and please send logs. Problems: [TROUBLESHOOTING.md](TROUBLESHOOTING.md).

## What every player needs

- **Their own copy of Two Point Museum on Steam, the same game version as the host.** The mod was built against game build 12.1.249096. A game update can break it until the mod is updated.
- **Every DLC pack the host has.** Joining checks this and tells you which pack is missing. Packs only you have are fine, but the host refuses items from them.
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

**F8** opens the co-op window (or the Co-op button on the main menu). The first time, it shows in a few lines how co-op works; **Help** in the window brings that back. Hotkeys also work without the window:

| Key | Does |
|---|---|
| F8 | open or close the co-op window |
| Ctrl+F8 | host on your saved port |
| Shift+F8 | join your saved address |
| Ctrl+Shift+F8 | leave, or stop hosting |
| Enter or T | write in the chat (Enter sends, Esc cancels) |
| Tab (hold) | everyone in the game, their ping and what they may do |
| G | ping: mark the spot under your pointer for everyone |
| H | look at the latest ping |

If the game itself uses T, G or H, the mod picks another key or leaves it out; the window shows which keys are in use. **Settings** in the window chooses your own.

### Host

1. Load a museum.
2. Open the window and press **Steam friends**, then **Host via Steam**; or check the port (**7787** by default) and press **Host this museum**.
3. If you want, set a **Password** first: friends must type the same one to join.
4. Give your friends your address: the window lists it with a **Copy** button (see "Connecting over the internet"). Players can join while you play; the game pauses while someone loads, and everyone sees who it is and how far they are.

### Join

1. From the main menu, the career map or your own museum, press **Join**: in the list of **Games on your network**, in **Joined before**, next to a host under **Steam friends**, or after typing or pasting the host's address. Type the host's password first if there is one.
2. If you were in your own museum, it is saved first, as a normal quicksave.
3. A bar shows the download, then the host's museum loads. From then until you are back at the main menu, **nothing is saved on your computer**: not the host's museum, and nothing earned in it.
4. **Leave** returns you to the main menu.

### While playing

- What other players do arrives as requests; the host's game accepts or refuses them.
- On a slow connection, a small marker such as "Bench: waiting for the host" shows where you placed or changed something until the host has answered. If the host refuses, the marker says so for a moment. Requests that have no spot show as one line at the bottom of the screen.
- A room someone else has open for editing shows their name, such as "Alice is editing". It is only a hint: try not to edit the same room at the same time. **Other pointers** in the window hides these names and the other players' pointers.
- **Visitors and staff can walk differently on each screen.** Each copy runs its own visitor AI; money, ratings, buildings and exhibits come from the host and stay the same.
- Built but not yet proven in a real session: queues, rides, item customisation and upgrades, perks, staff breaks and promotions, drawing staff zones. If one of them looks different on your screen, press the resync button. Outfits are not synced yet.
- **See each other:** every player has a colour. Their name follows their pointer, with what they are placing or doing; a name at the edge of the screen shows the direction of someone further away. **Go to** in the window moves your view to them.
- **Who did what** (top right) lists what everyone does, and **chat** is at the bottom left. The window has a switch for each, and for the other players' pointers. Your choice is remembered.
- **Quick messages:** while the chat line is open, and in the window, there are buttons such as "Ready" and "One moment". "Look at my ping" also pings the last spot you pointed at.
- **Host: what others may do.** Next to each player are switches for **Build**, **Staff**, **Money** and **Speed**. Money also covers prices, research, the workshop, sponsors and expeditions. Answering inbox messages is always allowed.
- **Host: Remove** takes a player out of the game (press twice). They cannot come back until you press **Allow back** or stop hosting.
- **Resync:** if your museum looks different from the host's, press **Resync with the host**. The host can do it for one player or for everyone. It reloads the host's museum on that computer.
- A lost connection retries by itself (5 times by default); each reconnect reloads the host's museum. It stops when the host ends the game, removes or refuses you, or when the museum cannot be loaded on your copy, and says why.

## Connecting over the internet

**Steam friends (easiest, experimental):** the host presses **Host via Steam** in the co-op window. Friends then see **Join <host name>** in their own co-op window, or use **Join Game** on the host in the Steam friends list, or type the lobby code the host's window shows. The host can also press **Invite <friend>**: the friend gets a notice in the game and a **Join <host> (invited you)** button. Traffic goes through Steam, so nobody opens ports. This is complete in code and simulated tests but not yet tried between two real Steam accounts; if it does not connect, use TCP.

**TCP (port 7787):** a VPN such as Tailscale or ZeroTier, the host's LAN address in the same house, or forwarding TCP 7787 on the host's router. Details: [hosting guide](HOSTING.md).

## Settings

Everything a player needs is in the co-op window. You do not have to edit a file. Press **Settings** in the window:

| Setting | What it does |
|---|---|
| Window key, Ping key, Look key | Click the key, then press the new one (Esc stops). A key that co-op or the game already uses is refused and the window says why. **Off** switches the ping or look key off. |
| Show me in "Games on your network" | Lets players on your network find your game, and you theirs. |
| Open the port automatically | Asks your router to let friends in over the internet while you host. |
| Most players | How many can play in a game you host, you included (2 to 4). |
| Wait for a slow loader | How long a joining player may take to load after the download (5 minutes by default). |
| Reconnect by itself | How often your game tries again after losing the host (5 times by default). |

Keys and reconnects change at once. The others count from the next time you host (the network list: host or join). The window says so under each one.

The window keeps all this in `coop.cfg` next to `TPM.exe`. You can still edit that file while the game is closed (also to turn the window off): every setting is explained in it, and your own comments stay. If you installed by hand, the window makes the file by itself. All players must use the same port.

## Reporting a bug

While you are still connected, press **Report a desync** in the co-op window: every player's copy then saves its log and state in a folder under `CoopReports` in the game folder. Zip those folders and send them.

Otherwise send `BepInEx\LogOutput.log` from every player, right after the problem (it is replaced at each game start), plus what you were doing, who was host, and the mod and game versions (`version.txt` in the game folder).
