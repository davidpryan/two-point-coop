# Two Point Co-op

A co-op multiplayer mod for **Two Point Hospital**: two players run one shared hospital online. Campus and Museum may follow once Hospital works.

Status: co-op works in the real game (see docs/MOD.md, docs/SESSION.md). Hosting and joining is done from an in-game window.

Two Point Museum feasibility recon lives in [museum/](museum/README.md). Two Point Campus (IL2CPP, like Museum) has a first look, plan and tested game-free scaffold in [campus/](campus/README.md).

## Approach

- Unity Mod Manager + Harmony, patching `TH20` classes in `TPH_Data/Managed/Assembly-CSharp.dll`.
- Host authority: every copy runs the full game; the host's game is the truth. Player actions go to the host as requests and change nothing locally until the host accepts them.
- Host-only randomness (patients, illnesses, applicants, events) sent on one ordered decisions channel.
- Money, time, reputation and goals are host state mirrored to the client.
- Join by streaming the host's save. Steam lobby + P2P (Spacewar 480 for testing), TCP for tests and LAN.
- Networking, decisions, hashing and test harness modules come from the Kingmaker co-op project.

See [docs/PLAN.md](docs/PLAN.md).

Each player must own the game. This repo never contains game files.

## How to play

**Start here: [docs/PLAYING.md](docs/PLAYING.md)** (requirements, install with `tools/windows/install-player.ps1`, host/join, network and firewall, what is synced, saves, troubleshooting, bug reports). `tools/package.sh hospital` builds the player zip `dist/TwoPointCoop-<version>-Windows.zip`.

Player guides: **[Hospital](docs/players/HOSPITAL.md)**, **[Museum (experimental)](docs/players/MUSEUM.md)**, **[Troubleshooting](docs/players/TROUBLESHOOTING.md)**. Changes: [CHANGELOG.md](CHANGELOG.md). Making a release: [docs/RELEASING.md](docs/RELEASING.md).

Everyone needs their own copy of the game with Unity Mod Manager and this mod installed (same mod version: the host refuses others).

1. **Open the co-op window**: press **F8** (change it with `hotkey=` in `coop.cfg`), or click **Co-op** at the top right of the main menu. Enter your name.
2. **Host** (one player): load a save or start a hospital, then press **Host this game** (TCP, port 7777 by default). You may also press Host at the main menu: hosting starts as soon as a level is running. The window shows the phase, who has joined, their ping and whether they are still loading.
3. **Join** (the others): at the main menu or in any game, type the host's address (`192.168.1.20`, or `100.64.0.5:7780` for another port) and press **Join**. The host's hospital is streamed to you and loaded; your own saves are never touched. When it works you see "Joined the host's game". **Leave** returns you to the main menu without saving the host's hospital.
4. Playing: every copy runs the game; the host decides. Requests the host refuses (not enough money, a room in the way...) pop up as a red notice at the top of your screen. Other players' cursors show as coloured markers with their names. Notices also tell you when someone joins, leaves, or the game is being resynced.
5. Together: the top right shows who did what ("B built GP Office"); press **Enter** or **T** to chat (Enter sends, Esc cancels); hold **Tab** for the players overlay (ping, state, what the host lets them do). A bar at the bottom says when your copy is loading, resyncing or out of sync. The host can switch **Build / Staff / Money / Speed** on or off per player in the co-op window; a refused request says why.

**Over the internet**: TCP needs a reachable address. Easiest is a VPN such as **Tailscale** or **ZeroTier**: everyone joins the same virtual network and the host gives out their VPN address (Tailscale: `100.x.y.z`). Port forwarding on the host's router (TCP 7777) works too.

**Steam (experimental)**: choose "Steam" in the window. The host presses **Host via Steam** and sends friends the lobby code (or uses **Invite friends**); friends type the code, or pick the host in the friends list, or accept the Steam invite. This path is complete in code and tests but has not been run between two real Steam accounts yet; use TCP if it does not connect.

Name, default host IP and port are saved to `coop.cfg` in the game folder when you host or join, and from the mod's settings panel in Unity Mod Manager. Scripted copies still use `role=host|client` in `coop.cfg` (starts at game start, used by the test bot).
