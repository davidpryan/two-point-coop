# Co-op troubleshooting

For both mods. Hospital uses **TCP port 7777**, Museum **TCP port 7787** (both can be changed with `port=` in `coop.cfg`; then everyone must change it). Guides: [Hospital](HOSPITAL.md), [Museum](MUSEUM.md).

Logs: Hospital `<game folder>\Mods\TwoPointCoop\probe.log`; Museum `<game folder>\BepInEx\LogOutput.log` (lines start with `[coop]`). Most problems are named there in plain words.

## Quick checklist

1. Same game version on every computer, no Steam beta branch (Steam: game Properties > Betas > None).
2. Same co-op mod version on every computer (Hospital: shown in the Unity Mod Manager window, Ctrl+F10).
3. Same DLC turned on.
4. The host is in a level and pressed Host.
5. The joining player can reach the host's port (VPN, LAN, or a forwarded port). See below.

## Cannot connect

### "Could not connect", or the join times out

The message itself says what is likely wrong for the address you used, and what to do next. "Nobody is hosting there now" means the computer answered but no game is open on that port; "there was no answer" means nothing came back at all (wrong address, firewall, router). The game keeps trying until you press **Leave**.

If that does not solve it, work through these in order:

1. **Is the host hosting?** The host's co-op window must show it is hosting and waiting for players. Hosting from the main menu starts only once a level is loaded.
2. **Right address?** On a LAN use the host's `192.168.x.x` address (`ipconfig`), not `127.0.0.1` (that is your own computer). Over Tailscale use the host's `100.x.y.z` address. With port forwarding use the host's public IP.
3. **Right port?** Hospital 7777, Museum 7787, unless you changed it. To give a port with the address: `100.64.0.5:7780`.
4. **Windows Firewall on the host.** The first time the host hosts, Windows asks whether to allow the game (`TPH.exe` or `TPM.exe`) on networks. Tick **Private** (and **Public** if your network is marked Public, which includes some VPNs), then Allow. If you clicked Cancel, the firewall now blocks it silently. Fix:
   - Start > "Allow an app through Windows Firewall" > Change settings > find Two Point Hospital / TPH (or TPM) > tick Private and Public > OK. Not in the list: "Allow another app..." and pick `TPH.exe` or `TPM.exe` in the game folder.
   - Or, in an administrator PowerShell on the host (use 7787 for Museum):
     ```powershell
     New-NetFirewallRule -DisplayName "Two Point Co-op" -Direction Inbound -Protocol TCP -LocalPort 7777 -Action Allow
     New-NetFirewallRule -DisplayName "Two Point Co-op" -Direction Inbound -Protocol UDP -LocalPort 7777 -Action Allow
     ```
     The second line is only for "Games on your network". Remove both later with `Remove-NetFirewallRule -DisplayName "Two Point Co-op"`.
   - Other antivirus suites (Norton, Bitdefender, Kaspersky...) have their own firewall; allow the game there too.
5. **Over the internet without a VPN:** look at the line under "Status" in the host's co-op window: it says whether the router opened the port by itself and which address to use. Otherwise the host's router must forward TCP 7777 (or 7787) to the host's computer, and the host's internet provider must give a public address. If the router's WAN address differs from what "what is my IP" shows, or starts with `100.64`–`100.127`, you are behind CGNAT and forwarding cannot work: use Tailscale or ZeroTier instead.
6. **Test the port** from the joining computer in PowerShell: `Test-NetConnection <host address> -Port 7777`. `TcpTestSucceeded : True` means the network is fine and the problem is in the game; `False` means firewall, address or forwarding.

### The host is not under "Games on your network"

- The host must have a hospital open and be hosting, on the same network or VPN, with the same port. Press **Refresh**.
- Windows Firewall on the host may allow only TCP: allow the game itself (step 4 above), or add UDP 7777.
- Guest wifi, some mesh routers and most VPNs do not pass such searches on. Over Tailscale or ZeroTier a host appears only after you have joined them once by address.
- The mod versions differ: the game is listed but **Join** is grey, and the line shows both versions.
- Joining by address works in all these cases.

### The host cannot host ("Port 7777 cannot be opened", or a listen error in the window or the log)

Usually something else already uses the port, often a second copy of the game or another co-op tool. Close it, or set another `port=` in `coop.cfg` on every computer.

### Steam join does not work (Hospital)

Steam lobbies are experimental and not yet tested between two real accounts. Both players must be logged in to Steam, be Steam friends, and run the same mod version. If it fails, use TCP over Tailscale instead and send both logs.

## Refused at join

The host's checks turn a player away with a message that lists everything to change. Common ones:

### Version mismatch: "the host runs co-op mod X, you run Y"

Everyone installs the same zip as the host (`TwoPointCoop-X-Windows.zip` or `TwoPointMuseumCoop-X-Windows.zip`), double-clicks its installer, restarts the game, and joins again. "Cannot talk to it ... protocol" means the versions are too far apart to even talk: same fix. Museum hosts can let another version in with `allow_other_version=1` in `coop.cfg`, but expect things to go out of step.

### "the game: the host has release X, player 2 Y"

The game versions differ. Steam updates games on its own; restart Steam, make sure no one is on a beta branch (Properties > Betas > None), and check the update finished. A player who blocked updates must allow them.

### "DLC ...: on for the host, off for you" (Hospital)

Install or enable the same DLC (Steam: the game's Properties > DLC), or both play without it.

### "wrong password" / "The host's game has a password"

Type the host's password in the **Password** box of the co-op window (or `password=` in `coop.cfg`) and join again. It
must match exactly (letters are case sensitive). "too many wrong passwords just now": wait a minute.

### "too many joins in the last minute"

The host lets at most 6 new players join a minute. Your game tries again by itself.

### "the game is full"

At most 4 players including the host (Museum: **Most players** under **Settings** on the host). Someone has to leave first.

### "The host is not in a hospital yet" / "The host is changing level"

The host must have a level loaded before anyone can join, and joins wait while the host changes level. Try again in a moment.

## Problems in game

### The installer

- **"This file was opened from inside the zip"**: right-click the downloaded zip, choose Extract All, and start the installer from the new folder.
- **"Another mod loader is already in this game folder"**: `winhttp.dll` or `doorstop_config.ini` there belongs to something else. The installer never replaces it. Remove the other loader the way it was installed, then try again.
- **"... was not found through Steam"**: in Steam, right-click the game > Manage > Browse local files, and drag the game's `.exe` from there into the installer's window.
- **"Could not write"**: close the game, check antivirus software, and try again. If the game is in a protected folder, right-click the installer and choose **Run as administrator**.
- **"Windows did not let this program finish"**: scripts are turned off on this computer (common on work and school computers). Use the by-hand steps for [Hospital](../PLAYING.md#by-hand) or [Museum](MUSEUM.md#by-hand).

### Hospital: the mod says "REFUSED: game ... is not a tested version"

The mod is tested on game version 1.30.0 and does not start on others, to protect your saves. If the game has updated, wait for a mod update. To try anyway, put `allow_untested=1` in `coop.cfg` next to `TPH.exe` on **every** computer (they still all need the same game version).

### Hospital: the mod does not show up in Unity Mod Manager

- Check the folder: `<game folder>\Mods\TwoPointCoop\Info.json` and `TwoPointCoop.dll`. A zip unpacked one level too deep (`Mods\TwoPointCoop\TwoPointCoop\...`) is not found.
- After a game update, or if antivirus software removed `winhttp.dll`, run **Install Two Point Co-op** again: it puts back what is missing.

### Museum: the game stops loading, or no Co-op button

- `BepInEx\patchers\TpmCoopPreloadFix.dll` must be there. Without it BepInEx stops with `Required target method GenericMethod::GetMethod not found` in `LogOutput.log`.
- Use BepInEx 6 **IL2CPP** build **793**. BepInEx 5, the Mono build, or other bleeding-edge builds are not tested.
- After a game update BepInEx regenerates its files at the next start (several minutes). If the log then shows patch errors, the game changed under the mod: wait for a mod update.
- No Co-op button but the log shows `[coop] TpmCoop ... loading`: press F8 or use the hotkeys (Ctrl+F8 host, Shift+F8 join); set `ui=0` in `coop.cfg` if the window misbehaves.

### Museum: "this copy has no career save" when joining

Start a career on your own copy once (any slot), go back to the main menu, then join.

### The game resyncs often

A resync reloads the host's game on a client to fix a difference; a few during a long session are normal. Many in a row point to a bug: keep playing if you can, then send everyone's logs.

Hospital: if it resyncs over and over on a PC set to Swedish, Norwegian, Finnish or a similar language, that is fixed. Update the mod (every player).

### Something looks different between players

Press "Report a desync" in the co-op window (any player). Every copy writes a folder under `CoopReports` in its game folder (named with the same time stamp). Zip the folders from each PC and send them with a short note on what looked wrong.

### Lag or slow joining

- Pings over about 150 ms make requests feel slow; a VPN with a direct connection (Tailscale shows "direct" rather than "relay") helps.
- The host's whole save is sent at join. Large hospitals or museums on slow uploads take a while (numbers in [HOSTING.md](HOSTING.md#what-your-internet-line-can-handle)); the wait limit counts only once the download has finished, so raise **Wait for a slow loader** (co-op window, **Settings**) on the host only if a slow computer is dropped while loading the save itself.
- A player whose link dies without notice (router reboot, sleep) is dropped after 30 s of silence and reconnects by itself.

### Visitors or staff walk differently on each screen (Museum)

Expected for now: each copy runs its own visitor and staff AI. Money, ratings, buildings and exhibits come from the host.

## Still stuck

Open an issue at [github.com/davidpryan/two-point-coop/issues](https://github.com/davidpryan/two-point-coop/issues) with every player's log, the mod and game versions, who was host, and how you connect (LAN, Tailscale, port forward, Steam).
