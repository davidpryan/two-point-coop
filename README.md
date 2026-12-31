# Two Point Co-op

Co-op multiplayer mods for the **Two Point** games: two to four players run one shared hospital or museum, each on their
own copy of the game. One player hosts; everyone else's actions go to the host's game.

| Game | Status | Player guide | Download |
|---|---|---|---|
| Two Point Hospital | Works in the real game (experimental) | [HOSPITAL.md](docs/players/HOSPITAL.md) | `TwoPointCoop-<version>-Windows.zip` (Mac, untested: `-Mac.zip`) |
| Two Point Museum | Loads in the game; full co-op not yet played (experimental) | [MUSEUM.md](docs/players/MUSEUM.md) | `TwoPointMuseumCoop-<version>-Windows.zip` (Mac, untested: in `TwoPointCoop-<version>-Mac.zip`) |
| Two Point Campus | In development, not released | [campus/README.md](campus/README.md) | - |

**Before you play:** read the [known issues](docs/players/KNOWN-ISSUES.md). Problems: [troubleshooting](docs/players/TROUBLESHOOTING.md).
Changes: [CHANGELOG.md](CHANGELOG.md).

### Quick start

1. Everyone needs their own copy of the game on Steam, the same game version, the same DLC and the same mod version.
2. Install (Windows): unzip the download and double-click **Install Two Point Co-op**. It finds the game, asks once, and
   helps you get the mod loader (Unity Mod Manager for Hospital, BepInEx 6 for Museum). To update, do the same with the new zip.
3. In the game press **F8** (or **Co-op** on the main menu).
4. **Steam friends (no ports to open):** the host presses **Host via Steam**; friends press **Join <host>** in their
   co-op window, accept the host's invite, or use **Join Game** in the Steam friends list.
   **Or TCP:** the host presses **Host**, friends type the host's address (a VPN such as Tailscale is easiest).
5. Your own saves are never touched while you are in someone else's game. One exception: Hospital's **Keep playing solo**
   writes a new sandbox save, or uses an empty career slot.

This repo never contains game files. Each player must own the game.

Developers: start at [docs/CONTEXT.md](docs/CONTEXT.md).

## How it works

- Unity Mod Manager + Harmony, patching `TH20` classes in `TPH_Data/Managed/Assembly-CSharp.dll`.
- Host authority: every copy runs the full game; the host's game is the truth. Player actions go to the host as requests and change nothing locally until the host accepts them.
- Host-only randomness (patients, illnesses, applicants, events) sent on one ordered decisions channel.
- Money, time, reputation and goals are host state mirrored to the client.
- Join by streaming the host's save. Steam lobby + P2P (Spacewar 480 for testing), TCP for tests and LAN.
- Networking, decisions, hashing and test harness modules come from the Kingmaker co-op project.

See [docs/PLAN.md](docs/PLAN.md).

Each player must own the game. This repo never contains game files.

## How to play (Hospital, in detail)

**Start here: [docs/PLAYING.md](docs/PLAYING.md)** (requirements, double-click install, host/join, network and firewall, what is synced, saves, troubleshooting, bug reports). `tools/package.sh hospital` builds the player zip `dist/TwoPointCoop-<version>-Windows.zip`.

Player guides: **[Hospital](docs/players/HOSPITAL.md)**, **[Museum (experimental)](docs/players/MUSEUM.md)**, **[Troubleshooting](docs/players/TROUBLESHOOTING.md)**. Changes: [CHANGELOG.md](CHANGELOG.md). Making a release: [docs/RELEASING.md](docs/RELEASING.md).

Everyone needs their own copy of the game with Unity Mod Manager and this mod installed (same mod version: the host refuses others).

1. **Open the co-op window**: press **F8** (change it under **Settings** in the window), or click **Co-op** at the top right of the main menu. Enter your name.
2. **Host** (one player): load a save or start a hospital, then press **Host this game** (TCP, port 7777 by default). You may also press Host at the main menu: hosting starts as soon as a level is running. The window shows the phase, who has joined, their ping and whether they are still loading.
3. **Join** (the others): at the main menu or in any game, type the host's address (`192.168.1.20`, or `100.64.0.5:7780` for another port) and press **Join**. The host's hospital is streamed to you and loaded; your own saves are never touched (except by **Keep playing solo**, which writes a new sandbox save or uses an empty career slot). When it works you see "Joined the host's game". **Leave** returns you to the main menu without saving the host's hospital.
4. Playing: every copy runs the game; the host decides. Requests the host refuses (not enough money, a room in the way...) pop up as a red notice at the top of your screen. Other players' cursors show as coloured markers with their names. Notices also tell you when someone joins, leaves, or the game is being resynced.
5. Together: the top right shows who did what ("B built GP Office"); press **Enter** or **T** to chat (Enter sends, Esc cancels); hold **Tab** for the players overlay (ping, state, what the host lets them do). A bar at the bottom says when your copy is loading, resyncing or out of sync. The host can switch **Build / Staff / Money / Speed** on or off per player in the co-op window; a refused request says why.

**Over the internet**: TCP needs a reachable address. Easiest is a VPN such as **Tailscale** or **ZeroTier**: everyone joins the same virtual network and the host gives out their VPN address (Tailscale: `100.x.y.z`). Port forwarding on the host's router (TCP 7777) works too.

**Steam (experimental)**: choose "Steam" in the window. The host presses **Host via Steam** and sends friends the lobby code (or uses **Invite friends**); friends type the code, or pick the host in the friends list, or accept the Steam invite. This path is complete in code and tests but has not been run between two real Steam accounts yet; use TCP if it does not connect.

Name, default host IP and port are saved to `coop.cfg` in the game folder when you host or join, and from the mod's settings panel in Unity Mod Manager. Scripted copies still use `role=host|client` in `coop.cfg` (starts at game start, used by the test bot).
