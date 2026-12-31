# Playing Two Point Hospital in co-op

Two to four players run one hospital together. One player hosts: their game is the real one, and everyone else's copy follows it. Requests from the other players (build a room, hire someone, take a loan) go to the host, who accepts or refuses them.

Mod version: see [CHANGELOG.md](../../CHANGELOG.md). Problems: [TROUBLESHOOTING.md](TROUBLESHOOTING.md).

## What every player needs

- **Their own copy of Two Point Hospital on Steam, game version 1.30.0.** The mod refuses to start on other versions (see [Troubleshooting](TROUBLESHOOTING.md#the-mod-says-refused-game-is-not-a-tested-version)).
- **The same DLC as the host.** If the host has a DLC turned on and you do not (or the other way round), the host turns you away and says which one.
- **Unity Mod Manager** (once per computer; the installer helps you get it).
- **The same co-op mod version as the host**: `TwoPointCoop-<version>-Windows.zip`. Any other version is refused at join.
- Windows, or a Mac with the experimental Mac package ([below](#on-a-mac-experimental)). The mod has only been run on Windows so far.

## Install

1. Download `TwoPointCoop-<version>-Windows.zip`. Right-click it and choose **Extract All...** (do not start anything from inside the zip).
2. In the new folder, open `TwoPointCoop` and double-click **Install Two Point Co-op**. If Windows warns that it does not know the file, choose **Run** (or **More info**, then **Run anyway**).
3. It finds the game through Steam, says what it will do, and asks once.
4. The first time, it needs Unity Mod Manager, the mod loader. If you do not have it yet, the [download page](https://github.com/newman55/unity-mod-manager/releases) opens: click `UnityModManagerInstaller.zip`, leave it in your Downloads folder, and press Enter in the installer's window. (The same program is on [Nexus Mods](https://www.nexusmods.com/site/mods/21), with a free login.)
5. Start the game from Steam. There is a **Co-op** button on the main menu.

The installer only adds files inside the game folder. It does not change the game's own files or your saves, and it stops if another mod loader is there.

**Update:** do the same with the new zip. Your settings (`coop.cfg`) stay. The installer tells you the old and the new version.

**Uninstall:** double-click **Uninstall Two Point Co-op** (in the unzipped folder, or in `Mods\TwoPointCoop` in the game folder). It removes only what the installer added. Your saves and `coop.cfg` stay, and so does Unity Mod Manager if you have other mods.

**After a game update** the mod may stop loading. Run the installer again.

### By hand, or with Unity Mod Manager's own window

Unity Mod Manager's own window (`UnityModManager.exe`) also lists Two Point Hospital, so you can install the loader there with its **DoorstopProxy** method and press **Install**, then drag the co-op zip onto its **Mods** tab. That way is not tested with this mod: it starts mods a little later than our installer sets it up, and all our testing used our installer's setup. If the mod does not load, press Uninstall there and use the double-click installer. The setup it writes is in [PLAYING.md](../PLAYING.md#by-hand).

### On a Mac (experimental)

Not yet run on a real Mac. Unity Mod Manager is not needed; `TwoPointCoop-<version>-Mac.zip` brings its own mod loader (BepInEx 5).

1. Unzip it and open **Install Two Point Co-op.command**. macOS blocks it the first time: open System Settings > Privacy & Security, press **Open Anyway**, and confirm.
2. Open **Two Point Hospital Co-op** from the Applications folder in your home folder. If Steam starts the game without the mod, a message gives you one line to paste into the game's Launch Options.
3. In the game, click **Co-op** on the main menu or press F8 (Fn+F8 on most Mac keyboards).

**Uninstall Two Point Co-op.command** removes it. Everyone still needs the same mod version. Macs with macOS 28 or later may not run the game at all, because it is an Intel program and Apple is ending most Rosetta support.

## Play

Press **F8** in game (or click **Co-op** at the top right of the main menu) to open the co-op window. The first time, it shows in a few lines how co-op works; **Help** in the window brings that back. Type your name first.

### Host

1. Load a save or start a hospital.
2. Press **Host this game**. The window shows who has joined, their ping, and whether they are still loading.
3. Friends on your network find your game by themselves. For the others, press **Copy** next to the right address in the window and send it to them (see "Connecting over the internet" below). The default port is **7777** (TCP).
4. While someone joins, the status line says how far they are ("Bob is getting your hospital (43%)").

You can also press Host at the main menu; hosting starts as soon as a hospital is loaded. The game pauses while someone is loading in and carries on when they are ready. Everyone sees who is loading and how far they are. Saving works as normal and only happens on your computer.

### Join

1. At the main menu or in any game, open the window and pick the host under **Games on your network** or **Joined before** (your last 5 hosts), and press **Join** there.
   Or give the address: copy what the host sent you and press **Paste**. A whole line such as "Players can join at 203.0.113.7:7777" is fine. You can also type it, such as `192.168.1.20`, or `100.64.0.5:7780` for another port. Then press **Join**.
2. The host's hospital is sent to you: a bar shows how much has arrived, the speed and the time left. Then it loads. "Joined the host's game" means it worked.
3. **Leave** takes you back to the main menu.

Your own saves are never touched. The hospital lives in the host's save. The one exception is **Keep playing solo** (offered when a session ends for good): it writes a new sandbox save, or uses an empty career slot.

Achievements you earn in a friend's hospital are yours to keep. Stars and unlocks earned there are not kept after you leave. A failed join never touches your saves.

### While playing

- Everything you do is a request to the host. If the host refuses (not enough money, a room in the way...), a red notice explains why and nothing changes.
- On a slow connection, a small marker such as "Bench: waiting for the host" shows where you placed or changed something until the host has answered. If the host refuses, the marker says so for a moment. Requests that have no spot show as one line at the bottom of the screen.
- The host decides when staff take breaks and how treatments turn out.
- If a room edit removes something you bought, you get the money back.
- On a slow connection, your calendar may briefly wait for the host's.
- Only one player edits a room at a time. A room someone else is editing shows their name, such as "Alice is editing".
- Other players' cursors show as coloured markers with their names. If a player is out of view, an arrow at the edge of the screen points to them.
- The player list in the F8 window (or hold **Tab**) shows what each player is doing, such as "editing the GP's Office" or "away". **Go to** moves your camera to a player.
- Press **G** to ping the spot under your cursor. When someone else pings, press **H** to look there. (If the game already uses H, the window shows the key to press instead. Your own keys: **Settings** in the window.)
- Press **Enter** or **T** to chat. While the chat line is open, and in the window, there are buttons for quick messages such as "Ready" and "One moment". "Look at my ping" also pings the last spot you pointed at.
- You can hide the other players' cursors (and the names on rooms they are editing), the chat, or the "who did what" lines with the tick boxes in the F8 window.
- The host can remove a player: press **Remove** next to their name, then **Sure?**. They cannot join again until the host presses **Allow back** or stops hosting.
- Notices tell you when someone joins, leaves, or when the game resyncs (it reloads the host's hospital to fix a difference; that is normal and takes a few seconds).
- If the host stops hosting, a banner says so and offers **Return to the main menu**. If the connection drops or the host's game crashes, the mod tries to reconnect by itself (5 times by default) before showing the banner.
- If the connection drops while you are still loading, you end up in the host's hospital, paused, with **Keep playing solo**. If you choose **Leave** instead, you go back to the main menu without saving.
- When the host changes level, everyone follows; the game pauses with a banner until the host is back.
- Time speed and pause are the host's: other players' speed buttons send a request. You can pick any normal speed, or the host's current speed if that is faster.

## Connecting over the internet

The joining players must be able to reach the host's port 7777 (TCP). The host's full guide, with what each line can handle: [HOSTING.md](HOSTING.md). Pick one:

- **Automatic.** When you host over TCP, the mod asks your router to open the port (UPnP) and the co-op window shows the address to give out ("Players can join at 203.0.113.7:7777"), or why that cannot work on your line and what to use instead.
- **Tailscale or ZeroTier (easiest, recommended).** Everyone installs it, joins the same network (Tailscale: the host shares their machine or invites the others to the tailnet), and joins using the host's VPN address (Tailscale shows a `100.x.y.z` address). No router changes. Windows Firewall may still ask on the host (see Troubleshooting).
- **Same house (LAN).** Use the host's local address (`ipconfig` in a command prompt, the "IPv4 Address" line, usually `192.168.x.x`).
- **Port forwarding.** On the host's router, forward TCP 7777 to the host's computer, then give out the host's public IP (search "what is my IP"). Some internet providers (CGNAT, many mobile connections) make this impossible; use a VPN then.
- **Steam (experimental).** Choose "Steam (experimental)" in the window. The host presses **Host via Steam** and either sends the lobby code or presses **Invite friends**. Friends type the code, pick the host in the friends list, or accept the Steam invite. This has not yet been tested between two real Steam accounts; if it does not connect, use one of the options above.

## Settings

Everything a player needs is in the co-op window. You do not have to edit a file. Press **Settings** in the window:

| Setting | What it does |
|---|---|
| Window key, Ping key, Look key | Click the key, then press the new one (Esc stops). A key that co-op or the game already uses is refused and the window says why. **Off** switches the ping or look key off. |
| Show me in "Games on your network" | Lets players on your network find your game, and you theirs. |
| Open the port automatically | Asks your router to let friends in over the internet while you host. |
| Wait for a slow loader | How long a joining player may take to load after the download (5 minutes by default). |
| Reconnect by itself | How often your game tries again after losing the host (5 times by default). |

Keys and reconnects change at once. The others count from the next time you host (the network list: host or join). The window says so under each one.

The window keeps all this, with your name, last address, port, password and the last 5 hosts you joined, in `coop.cfg` in the game folder (next to `TPH.exe`). You can still edit that file while the game is closed: every setting is explained in it, and your own comments stay. If you installed by hand, the window makes the file by itself. Every player must use the same port. Fuller guide: [../PLAYING.md](../PLAYING.md).

## Reporting a bug

Send:

- `Mods\TwoPointCoop\probe.log` from **every** player (the host's matters most), taken right after the problem,
- what you were doing, and who was host,
- the mod version (in the Unity Mod Manager window) and game version.
