# Known issues

What does not work yet, or works differently than you might expect, per game. Updated with each release; the newest
changes are in [CHANGELOG.md](../../CHANGELOG.md). If you hit something not listed here, see
[TROUBLESHOOTING.md](TROUBLESHOOTING.md) and send your log.

## Every game

- **Steam friends co-op has not been tried between two real Steam accounts yet.** Lobbies, invites, Join Game and relayed
  traffic pass simulated tests only. If Steam does not connect, use TCP over a VPN (Tailscale or ZeroTier) and send both logs.
- **Every action is a request to the host.** Nothing changes on a client's screen until the host accepts it, so expect a
  delay of about your ping. A refused request shows a red notice with the reason.
- **Everyone must run the same game version, the same mod version and the same DLC.** The host refuses another mod
  version. Hospital checks DLC when you join, and refuses a build that needs a DLC another player lacks.
- **Your own saves are never touched while you are in someone else's game.** The one exception is Hospital's **Keep
  playing solo**: it writes a new sandbox save, or uses an empty career slot. Achievements you earn in a friend's hospital
  are kept. Stars and unlocks earned there are not kept after you leave.
- **Four players** are tested in simulation and with test copies, not in a long four-person session.
- Keep backups of your saves while the mod is experimental.

## Two Point Hospital (game 1.30.0)

- Only game version 1.30.0 is supported (Steam: Properties > Betas > None). Other versions refuse to start the mod.
- Workshop (user-created) items can't be placed or moved during a co-op game (you get a message); workshop room templates with such items are not synced yet.
- Not synced or only partly: sandbox settings changed mid-game (they take effect at the next
  load, which every player then shares), and a few rare DLC details. Full list: [FEATURES.md](../FEATURES.md).
- Copies resync now and then (a few seconds, with a notice): a few per long session are normal; many in a row are a bug.
- **DLC content is untested in co-op.** Our test copies have no DLC, so aliens (Close Encounters), time tunnels and era rooms,
  player ambulances, electricity and the robo-janitor have only been checked against the game code. Expect desyncs there and
  send your logs.

## Two Point Museum (experimental)

- Nobody has played a full co-op session in a real museum yet; the mod loads and the window works.
- Visitors and staff may walk differently on each screen (each copy runs its own visitor AI). Money, ratings, buildings
  and exhibits come from the host.
- Not synced yet: staff and entertainer outfits. Leave those to the host.
- Built but not yet proven in a real session: rides, temple enhancer type, queues, item customisation and upgrades, perks,
  staff breaks and promotions, drawing staff zones, and dropping one item on another (smelter, mulcher). Full list: [museum/GAPS.md](../../museum/GAPS.md).
- Career progress (adoption offers, kudosh unlocks, outfits, world map, sticker book) stays per player; in the host's
  museum the host's career counts.
- A joining player needs a career save on their own copy.
- The new co-op window (chat, permissions, pings, other players' pointers) has not been used in the real game yet. If a
  button or text box does not react, the F8 keys still host, join and leave; please send your log.
- A click on the co-op window should no longer reach the museum behind it, but this has not been tried in the real game yet. If it does, close the window (F8) before you build.
- First start with BepInEx takes several minutes.

## Two Point Campus (not released)

- Written and tested without the game only; it has not been run in Two Point Campus yet. Treat any build as a test build.
