# Playing Two Point Hospital in co-op

Two to four players run one hospital together. One player hosts: the host's game is the real one, and everyone else's copy follows it. What the others do (build a room, hire someone, take a loan) is a request to the host, who accepts or refuses it.

Short guides also exist: [Hospital](players/HOSPITAL.md) and [Troubleshooting](players/TROUBLESHOOTING.md). This page is the one to read first. Changes per version: [CHANGELOG.md](../CHANGELOG.md).

## 1. What every player needs

- Their own copy of **Two Point Hospital on Steam, game version 1.30.0** (the mod refuses to start on other versions; Steam: Properties > Betas > None).
- **The same DLC as the host.** If your DLC set differs, the host turns you away and tells you which one.
- **The same co-op mod version as the host.** Any other version is refused at join; the message names the version to install.
- **Unity Mod Manager (UMM)**, 0.25 or newer (newest at the time of writing: 0.34.2; the installer helps you get it). UMM brings its own `0Harmony.dll` (Harmony 2.x); the mod zip does not contain one.
- Windows. The mod has only been run on Windows; there is an untested Mac package, see [players/HOSPITAL.md](players/HOSPITAL.md#on-a-mac-experimental).

## 2. Install

1. Download `TwoPointCoop-<version>-Windows.zip`, right-click it and choose **Extract All...**.
2. Open the new folder, then `TwoPointCoop`, and double-click **Install Two Point Co-op**. If Windows warns that it does not know the file, choose **Run** (or **More info**, then **Run anyway**).
3. It finds the game through Steam, says what it will do and asks once. If Unity Mod Manager is missing, it opens the official [download page](https://github.com/newman55/unity-mod-manager/releases): click `UnityModManagerInstaller.zip`, leave it in Downloads, and press Enter in the installer's window.
4. Start the game from Steam. Press **Ctrl+F10** for the UMM window: the mod shows a green light. If it says REFUSED, see Troubleshooting below.

To update, do the same with the new zip; your `coop.cfg` stays. To uninstall, double-click **Uninstall Two Point Co-op** (also in `Mods\TwoPointCoop` in the game folder). It removes only files the installer added and nobody changed since; saves, `coop.cfg` and, if you have other mods, UMM stay. The list it works from is `two-point-coop-installed.txt` in the game folder. After a game update, run the installer again if the mod stops loading.

It writes only inside the game folder, never through links, refuses to replace another mod loader's `winhttp.dll`, and does not touch your saves.

### With PowerShell

The same steps as a script, for people who want to give the paths themselves (`installer\install-player.ps1` in the zip, `tools\windows` in this repository):

```powershell
# look first: -DryRun lists every file it would write and changes nothing
.\install-player.ps1 -GameDir "C:\Program Files (x86)\Steam\steamapps\common\Two Point Hospital" `
    -ModZip .\TwoPointCoop-<version>-Windows.zip -UmmZip .\UnityModManagerInstaller.zip -DryRun
# then the same without -DryRun
```

Add `-Firewall` on the host to also open the port (section 4).

### By hand

UMM's own window (`UnityModManager.exe`) lists Two Point Hospital (checked in the 0.34.2 download; an earlier version of this page said it does not). Installing there with the **DoorstopProxy** method and then dropping the mod zip on its **Mods** tab should work, but is **not tested with this mod**: UMM's entry starts mods at `TH20.MainScript.Start`, while everything we have tested used the configuration below, which starts them earlier, before `TH20.Bootstrapper.Awake`. The double-click installer writes exactly this:

1. `<game>\TPH_Data\Managed\UnityModManager\`: `0Harmony.dll`, `UnityModManager.dll`, `UnityModManager.xml`, `dnlib.dll` (and the Harmony 1.2 files) from the UMM zip, and a `Config.xml` with
   - Name `Two Point Hospital`, `Folder` Two Point Hospital, `ModsDirectory` `Mods`, `ModInfo` `Info.json`, `GameExe` `TPH.exe`
   - `EntryPoint` `[UnityEngine.UIModule.dll]UnityEngine.Canvas.cctor:Before`
   - `StartingPoint` `[Assembly-CSharp.dll]TH20.Bootstrapper.Awake:Before`
   - `UIStartingPoint` `[Assembly-CSharp.dll]TH20.MainScript.Start:After`
   - `MinimalManagerVersion` `0.25.0`
2. `winhttp_x64.dll` from the UMM zip copied to `<game>\winhttp.dll`, and `<game>\doorstop_config.ini` with `[General]`, `enabled = true`, `target_assembly = <game>\TPH_Data\Managed\UnityModManager\UnityModManager.dll`.
3. The mod zip unzipped into `<game>\Mods\`, so that `Mods\TwoPointCoop\TwoPointCoop.dll` and `Mods\TwoPointCoop\Info.json` exist (one `TwoPointCoop` folder, not two nested).

Everything above was checked against Two Point Hospital 1.30.0 and UMM's Doorstop method, but the install steps have so far been used on test copies and pretend game folders, not by a stranger on a fresh PC. If something differs, send the logs (section 8).

## 3. Host and join

Press **F8** in game (or click **Co-op** top right on the main menu) to open the co-op window. Type your name first.

- **Host**: load a hospital (a save or a new one) and press **Host this game**. The window shows the phase, who has joined, their ping, and whether they are still loading. Pressing Host at the main menu works too: hosting starts when a hospital is loaded. Friends on your network see your game in their window; to the others, send an address with the **Copy** buttons ("Same network", "VPN address", "Internet").
- **Join**: at the main menu or in any game, press **Join** beside the host under **Games on your network** or **Joined before**, or give the host's address (`192.168.1.20`, or `100.64.0.5:7780` for another port; **Paste** takes the whole line the host sent) and press **Join**. The host's hospital is sent to you, with a bar for how much has arrived and the time left, and loaded. "Joined the host's game" means it worked. **Leave** returns you to the main menu.
- Default port: **TCP 7777**, the same for everyone (`port=` in `coop.cfg`).
- The window has more: **Tab** (hold) shows a players overlay, **Enter** or **T** opens chat, **G** drops a ping marker at your cursor (everyone sees it with your name for 5 seconds; the window has a Ping button too; `pingkey=` in `coop.cfg` changes the key, `pingkey=none` turns it off), another player's cursor label shows what they are holding in brackets (a staff member, an item, a room), the host sets per-player permissions (Build, Staff, Money, Speed).
- **See what the others are doing**: the player list and the Tab overlay show each player's activity ("editing the GP's Office", "in the staff menu", "away" after 2 minutes without input). A coloured arrow at the edge of the screen points to a player or ping that is out of view.
- **Go there**: **Go to** next to a player's name moves your camera to them. When someone pings, a line says so and **H** moves your camera there (`jumpkey=` in `coop.cfg`; if the game already uses H, the mod takes the next free key and the window shows it). Only your own view moves.
- **Less on screen**: the tick boxes in the window hide the who-did-what lines, the chat, or the other players' cursors and names. They are remembered.
- **Remove a player** (host): press **Remove** next to their name, then **Sure?**. They see that you removed them and cannot join again while you host, until you press **Allow back**. To keep a stranger out for good, set a password as well.

Optional settings: `coop.cfg` next to `TPH.exe` (the game folder; the mod reads it there, not from `Mods\`). The installer puts it there. The window also saves your name, last address, port, password and the last 5 hosts there.

## 4. Network: getting friends to the host

The joining players must reach the host's TCP port (7777 unless changed). Host's guide with line speeds and drop handling: [players/HOSTING.md](players/HOSTING.md).

0. **Automatic (UPnP)**: hosting over TCP asks the router to forward the port and shows the public address to give out, or says the line is behind CGNAT / a second router (`upnp=0` in `coop.cfg` turns it off; never during autotests).

1. **Same network (LAN)**: the host is listed under "Games on your network" (`lan=0` in `coop.cfg` turns that off). Not listed: use the "Same network" address from the host's window (usually `192.168.x.x`).
2. **Tailscale or ZeroTier (recommended over the internet)**: everyone installs it and joins the same network; friends join with the host's VPN address (Tailscale: `100.x.y.z`). No router changes, works behind CGNAT. Tailscale shows "direct" instead of "relay" when the connection is good; relays add lag.
3. **Router port forward**: forward TCP 7777 to the host's computer and give out the public IP ("what is my IP"). It fails behind CGNAT (the router's WAN address differs from the public one, or starts with `100.64` to `100.127`); use a VPN then.
4. **Steam lobby (experimental)**: choose "Steam" in the window; the host presses **Host via Steam** and sends the lobby code, or uses **Invite friends**. It is complete in code and tests but has not been run between two real Steam accounts; if it does not connect, use TCP.

**Windows Firewall (host only).** The first time you host, Windows asks to allow `TPH.exe`: tick Private (and Public if your network or VPN is marked Public) and Allow. If you pressed Cancel, fix it with either of:

- `Mods\TwoPointCoop\installer\install-player.ps1 -GameDir ... -Firewall` in an **administrator** PowerShell (it asks for confirmation first), or directly:
  `New-NetFirewallRule -DisplayName "Two Point Co-op (TCP 7777)" -Direction Inbound -Protocol TCP -LocalPort 7777 -Action Allow -Profile Private`
  Remove it later with `Remove-NetFirewallRule -DisplayName "Two Point Co-op (TCP 7777)"`.
  This opens only what joining needs. To be listed under "Games on your network" as well, add the same rule with `-Protocol UDP` (allowing the game itself covers both).
- Start > "Allow an app through Windows Firewall" > find Two Point Hospital / TPH.

Test from a joining computer: `Test-NetConnection <host address> -Port 7777`. `TcpTestSucceeded : True` means the network is fine.

## 5. What is synced, and what is not

The host's game decides; every copy runs the game and the host's results are replayed on the others.

**Synced (host-decided, shown on every copy)**

- Money, loans, time, speed and pause, reputation, level goals, stars and challenges, month and year statistics.
- Building: rooms (build, edit, sell, open and close, settings, who can use, extra staff, use type), items (place, move, sell, repair, upgrade), plots, room cosmetics, renames.
- Staff: hiring, firing, training and qualifications, job exclusions, work-life balance, breaks, outfits, promotion, resignations.
- Patients: arrivals, illnesses, routes, queues, cures, deaths and their orders; research and its results; policies; marketing; epidemics, emergencies, VIP and inspector visits, machine fires and explosions.
- The host's level changes and saves carry everyone along; other players' cursors and names, a who-did-what feed, chat and ping.
- Electricity allocation on the levels that have it.

**Known limitations**

- Everything you do is a request: nothing changes on your screen until the host accepts it, so expect a short delay (your ping). A refused request shows a red notice with the reason.
- Only one player edits a room at a time; the host's edit locks the room for others.
- Some changes you make (policy, cosmetics, queue moves, staff jobs) show immediately and are put back by the host if refused.
- **Fixing a desync yourself:** if rooms, money or staff look different from the host's, open the co-op window (F8) and press **Resync with the host** (host: **Resync all players**, or the **Resync** button beside one player). The game reloads the host's hospital for a few seconds; the chat shows who asked. It can be used once per 10 s and is greyed while loading.
- The game resyncs now and then: a copy that differs from the host's reloads the host's hospital (a few seconds, a notice says so). A few per long session are normal; many in a row are a bug, please report it.
- Local only, by design: your settings, room templates, graphics, the career metagame profile of your own copy.
- Not synced or only partly: user-created (workshop) content is not synced; sandbox settings changed mid-game; mono-beast shots and a few rare DLC details. The full audit, with status per feature, is [FEATURES.md](FEATURES.md).
- Four players are tested with simulated sessions and test copies, not yet in a long four-person play session. Treat it as experimental and keep your own backup saves.

## 6. Saves

- **The host's save is the game.** The host saves as normal; the hospital lives in the host's save file and autosaves.
- **Clients never save the host's hospital.** While you are in someone else's hospital, saving and autosave are blocked on your copy and nothing is written to your save slots.
- **Your own saves are untouched**, with one exception: **Keep playing solo** writes a new sandbox save, or uses an empty career slot.
- **Achievements are kept.** A joining player keeps the achievements earned in a friend's hospital. Stars and unlocks earned there are not kept after you leave. (The host's stars show on your map while you play.) Your profile may change when unlocks happen.
- When the host leaves or stops hosting, players see "the host left"; the host continues from their save. To continue a session later, the host loads their save and hosts again, and everyone joins again.

## 7. Troubleshooting

Short version; the full list is [players/TROUBLESHOOTING.md](players/TROUBLESHOOTING.md).

- **"Could not connect"**: the message says what is likely wrong and what to try. Usual causes: host not hosting yet (hospital must be loaded), wrong address (not `127.0.0.1`), wrong port, firewall (section 4), forward/CGNAT. Use `Test-NetConnection`.
- **Refused: "the host runs co-op mod X, you run Y"**: install the same zip as the host, restart the game. "protocol" mismatch is the same fix.
- **Refused: "the game: the host has release X, player 2 Y"**: different game versions or a beta branch. Everyone on 1.30.0, Betas > None.
- **Refused: "DLC ...: on for the host, off for you"**: enable or install the same DLC, or both play without it.
- **"the game is full"**: four players at most, host included. **"the host is not in a hospital yet" / "changing level"**: try again in a moment.
- **REFUSED: game is not a tested version** (in the UMM window): the mod only runs on 1.30.0. To try anyway, `allow_untested=1` in `coop.cfg` on every computer, at your own risk.
- **Mod not listed in UMM**: check `Mods\TwoPointCoop\Info.json` is exactly one folder deep; after a game update run the installer again.
- **Resync toasts** ("resyncing" bar, a few seconds of loading): normal now and then. If you see "out of sync" repeatedly, collect logs (below).
- **Lag**: pings over about 150 ms feel slow; use a direct VPN path. Large hospitals take a while to send at join; raise `load_timeout=` on the host if players are dropped while loading.

## 8. Reporting a bug

Open an issue at [github.com/davidpryan/two-point-coop/issues](https://github.com/davidpryan/two-point-coop/issues) (or send the files to whoever runs the game). Right after the problem, from **every** player (the host's matters most), send:

- `<game folder>\Mods\TwoPointCoop\probe.log` (the mod's log; other `*.log` files in that folder if present),
- `%USERPROFILE%\AppData\LocalLow\Two Point Studios\Two Point Hospital\Player.log` (the game's own log; it is overwritten at the next start, so copy it before you restart the game),
- `<game folder>\TPH_Data\Managed\UnityModManager\Log.txt` if the mod did not load at all,
- who was host, what you were doing, the mod version (UMM window, Ctrl+F10), how you connect (LAN, VPN, forwarded port, Steam), and the time of the problem.

Do not send your game files or saves unless asked.
