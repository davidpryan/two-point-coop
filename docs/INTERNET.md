# Internet play: simulated network testing and what it found

Game-free tests of the session over realistic internet links, all on the in-memory `SimHub` and the simulated clock
(no ports, no sleeps): `tests/InternetTest.cs` (suite `Internet`, ~2 s) and `tests/UpnpTest.cs` (suite `Upnp`, fake
router on loopback). Players' guide: `docs/players/HOSTING.md`.

## The link model (`LagTransport`, `src/Core/Net/Transport.cs`)

Already there before: one-way latency, jitter, loss per Steam-sized packet modelled as TCP/Steam-reliable resends
(late, never lost or reordered), a per-connection upload cap with priority before bulk. `SimHub.End` adds duplication
and reordering beyond what the real transports do (`w.Chaos`). New for the internet tier:

| Piece | What it models |
|---|---|
| `Stall(seconds)`, `StallsPerMinute`/`StallSeconds` | Wifi roaming, a mobile hand-over, a congested router: nothing arrives, then everything in order. |
| `Dark` (LagTransport) / `SimHub.End.Dark` | A dead link nobody is told about: NAT forgot the mapping, router rebooted, laptop asleep. No Disconnected event. |
| `HoldSends(seconds)` | A sender frozen by a long frame (a big save on the game thread): what it sends meanwhile leaves afterwards. With `SimWorld.HostFrozenUntil` the host's frame does not run. |
| `SharedUpload` | The host's one upload line split between all players in turn, instead of each connection having it to itself. |
| Profiles `far-away`, `mobile`, `slow-upload` | 150 ms one way, 1% loss, 512 KB/s shared; 70+-50 ms, 2% loss, 96 KB/s, 2 stalls/min of ~1.5 s; 30 ms, 48 KB/s shared. |

The soak (`CoopSoak`) now rotates through all six profiles (`none`, `good-wifi`, `bad-link`, and the three above).

## What the tier runs

- Link model checks (stall, dark, shared split).
- Silent client link and silent host: noticed in `SilenceSeconds` (30 s) on both sides, as a lost link (the runner reconnects); the player rejoins in the same slot; copies agree.
- No false silence: host away from its level for 60 s, a player loading the save for 45 s, the host's game frozen 60 s by the save for a join, a game paused 60 s, a 10 s autosave.
- Host line stalls of 3, 12, 25 s (nobody dropped, requests end once, copies agree) and 40 s (players closed, reconnect, agree).
- Three joins at once over a 48 KB/s shared upload: 300 KB, 1.2 MB, 6 MB noise saves (6 MB takes 380 s, over the 300 s load limit).
- Dual-stack TCP: connect by `127.0.0.1`, `localhost` and `::1` (when the OS has IPv6).
- Two minutes of four-player play on each of `far-away`, `mobile`, `slow-upload` and `mixed` (host on good wifi; players far away, on mobile, on a slow line), 2 seeds each (`COOP_NET_SEEDS=N`): nobody dropped, every request ends once, copies agree, at most a couple of resyncs, request round trip p95 < 3.5 s (seen: 0.2-0.6 s).

## What broke, and the fixes (Hospital 0.13.0)

1. **Dead links were never noticed.** With no Disconnected event (half-open TCP over a NAT), neither side ever gave
   up: the client sat "connected" forever and the host kept the slot. TCP on Windows notices only after its
   retransmissions run out, Linux/Proton after up to ~15 minutes. Fix: `SessionOptions.SilenceSeconds` (30 s). The
   host drops an active player it has heard nothing from (clients send a heartbeat every second); a client closes as
   after a lost link (runner reconnects) when the host has sent nothing (host state goes out 4 times a second). Not
   counted while the host is away from its level or a player is loading. The host says "busy" before it saves for a
   join (as around autosaves), and a client waits out up to 300 s of silence after a "busy" (`BusySilenceSeconds`):
   without that, a big save freezing the host for over 30 s dropped every player already in the game.
2. **Big joins over slow uploads were dropped mid-download.** `LoadTimeoutSeconds` (300 s in the mod) counted from the
   start of the save transfer, so a 6 MB save to three players over a 48 KB/s line (375 s of transfer) dropped all
   three and they reconnected into the same loop. Fix: while save bytes still leave the link the limit follows the
   last progress; it counts the load itself from the end of the transfer. A transfer that makes no progress for the
   limit is still dropped.
3. **IPv6 could not reach the host.** The TCP listener was IPv4 only and the client connected by name with an IPv4
   socket. Fix: dual-stack listener (falls back to IPv4), the client resolves the name and tries IPv4 then IPv6 within
   the one connect limit; end points print IPv4-mapped addresses as plain IPv4.
4. **No help with NAT.** Fix: `UpnpMapper` (`src/Core/Net/Upnp.cs`) forwards the host's TCP port on the router while
   hosting (1 h lease renewed every 30 min; permanent if the router only takes that, removed on stop), reads the
   router's WAN address and tells the host what to give out, or that the line is behind CGNAT / a second router and
   to use Steam or a VPN. Hospital mod: on by default, `upnp=0` turns it off, never with `autotest=`. Museum can use
   the same class from its runner.

## Getting in: addresses, failures, progress

- `AddressParser` (Core/Coop) finds the address in what people paste (a whole sentence, quotes, "port 7777") and refuses
  the rest, two different addresses included. `RecentHosts` keeps the last 5 that worked (`recent=` in `coop.cfg`).
- `ConnectHelp` (Core/Net) turns a failed connect into what is likely wrong and what to do, by error and by kind of address
  (own computer, private, 100.64/10, link-local, public, IPv6). The system's own error goes to the log. Every "refused"
  text contains `ConnectHelp.NobodyHosting`: the runner counts those to stop retrying a host that closed its game.
- `LanDiscovery` (Core/Net): the "Games on your network" question and answer, both polled from the frame without a thread;
  limits in `docs/SECURITY.md`. A VPN carries no broadcasts, so nearby addresses joined before are asked directly.
- `JoinProgress` and `PhaseText` (Core/Coop): the download line and the status line. The host's percent for a loading player
  is `CoopSession.LoadPercentOf`, from its own send queue (nothing extra on the wire).
- Tests: suites `Connect` and `LanDiscovery`. Hospital's and Museum's windows both use these; every game
  gets `AddressParser` and `ConnectHelp` through `CoopController` and `Transport`.

Not changed: Steam P2P (`P2PTransport`) already relays through Valve when NAT traversal fails; the Steam-invites
thread owns that path and can run it through `NetProfile.Wrap`. Its wire framing (sequence numbers per peer, closing after the
queue drains, Sweep 34) is described in `docs/STEAM.md`.

## Running

    tools/test.sh                                   # everything, Internet and Upnp included
    mono bin/test.exe Internet Upnp                 # just these (after tools/test.sh --build)
    COOP_NET_SEEDS=10 mono bin/test.exe Internet    # more seeds of the play runs (~10 s)
    COOP_NET_ONLY=mobile mono bin/test.exe Internet # one profile, verbose
    COOP_SOAK_SEEDS=60 mono bin/test.exe CoopSoak   # soak over all six profiles (~7 s)

## Large late-game saves (`tests/BigJoinTest.cs`, suite `BigJoin`)

Mid-game joins into saves of JSON-like text (`PerfBench.FakeSave`, packs to ~30%) while the players already in keep
building and hiring. Host on a ~10 Mbit/s line shared by everyone. Default run: 40 MB (~7 s);
`COOP_BIGJOIN_MB=15,60,150,250` for the full range (250 MB is the game's own save limit; ~50 s).

| Save | 1 joiner | 2 joiners at once | Pack (host game held) / unpack, build machine |
|---|---|---|---|
| 15 MB | 4 s | 8 s | 0.3 s / 0.06 s |
| 60 MB | 16 s | 30 s | 1.3 s / 0.2 s |
| 150 MB | 38 s | 75 s | |
| 250 MB | 63 s | 126 s | 5.3 s / 0.9 s |

Every case: joiners get in, players already in stay and their requests come back within 0.3 s (p95) during the
download, copies agree. Also: the joiner's link dropping at 90% (the next attempt starts over and gets in), and a 15 MB
save over a 48 KB/s host line (97 s, over the old load limit's reach).

Found and fixed:
1. **Two joiners in the same frame packed the same save twice** (each pack of a 250 MB save holds the host's game ~5 s
   here, longer on the game's Mono). The packed form is now made once per snapshot and shared.
2. **The host kept the last join snapshot (raw and packed: 325 MB for a 250 MB save) in memory until the next join.**
   The cache now lives only for the frame it was taken in (`HoldsSnapshot` is false after a join).
3. **The host's "busy" notice covered the save but not the pack** (see the silence limit above): it now lasts until
   the save is packed.
