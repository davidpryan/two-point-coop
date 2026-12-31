# Core: the game-free networking and sync library

`src/Core` (namespace `TwoPointCoop.Core`, C# 6 / .NET 4.x) is ported from the Kingmaker co-op mod and has no game or Unity references. It builds to `bin/TwoPointCoop.Core.dll` and is tested with Mono, no game needed. The one exception is `Net/SteamTransport.cs`, which names Steamworks.NET types and sits behind `#if !NOSTEAM`. The game already initializes Steamworks and pumps its callbacks (AppID 535930); the Core never calls `SteamAPI.Init`, `Shutdown` or `RunCallbacks`. The Kingmaker version's extra `RunCallbacks` pump was removed.

## Modules

| File | What it does |
|---|---|
| `Net/Transport.cs` | `ITransport`; the TCP transport (framing, reliable ordered, priority and bulk lanes); `LagTransport` (latency, jitter, loss as resends, upload cap, packet size) and `NetProfile` ("good-wifi", "bad-link") for simulated networks |
| `Net/P2PTransport.cs` | Steam lobby + P2P transport over an `IP2PBackend` (tests use a fake; no Steam types here) |
| `Net/SteamTransport.cs` | The real backend on Steamworks.NET. `#if !NOSTEAM`. Compiled against `com.rlabrecque.steamworks.net.dll` |
| `Net/Protocol.cs` | Wire messages: Hello/Welcome/Reject/Bye (protocol, mod and game version, DLC list, player key, rejoin, join facts), Lobby, Pause, Snapshot/SnapDelta, SaveBegin/Chunk/End, Resync, Digest, Flags, and `Game` (topic + string key/values, which carries host requests and decisions). `EntityState` is the generic snapshot object (NetId, kind, position, moving flag, string props) |
| `Joincheck.cs` | Compares host and joiner (game release, mod version, DLC, both-copies switches, OS) and lists every change player 2 must make in one go |
| `Hostask.cs` | Tracked requests to the host: one per key, request id, epoch, deadline, held notices; answers are idempotent and a refusal changes nothing |
| `Decisions.cs` | The host-only-randomness channel: the host decides, numbers each result by `seq`, and the joined copy uses them in order, keyed by epoch/domain/subject/occurrence. Handles late, duplicate, gap, held and expired results, epoch changes on load, and save tables |
| `Snapdelta.cs` | Numbered keyframes plus delta snapshots against a per-peer acknowledged baseline (`SnapdeltaHost`, `SnapdeltaClient`). Deltas are keyed by NetId, so entity order does not matter. The host keeps each peer's frame as the peer rebuilds it |
| `NetIds.cs` | New. `NetIds<T>`: host-assigned int NetIds per epoch, bound on the client to local objects, because the game's `Entity.ID` is per-session. A new epoch forgets all bindings and stale-epoch lookups are refused. `Prune` drops destroyed objects |
| `SimAuthority.cs` | New. Client bookkeeping for host-authoritative sim outcomes (docs/BRIDGE.md "Sim outcomes"): `TreatmentBook` (host vs local treatment outcome in either order -> set pending / kill / survive / relabel), `DepartureBook` (parked departures, release on lost despawn or timeout, bounded tombstones), `StatMirror` (quantise, tolerance, floor), `ResearchHold` (client points under the total), `ObjectiveKey`, `SimCounters`. Tests: `tests/SimAuthorityTest.cs` |
| `Digestbuckets.cs` | Groups digest differences into named buckets by key prefix |
| `StateHash.cs` | Save-JSON normalizer and hasher (drops, rounds, reorders, resolves `$id`/`$ref`), per-item sums, differences with paths, chunked transfer. `StateHashRules.Default()` is empty for Two Point Hospital: add rules from observed differences between in-step copies |
| `Loadlimit.cs` | Scales the "player lost while loading" wait by the slowest load seen, with a floor and ceiling |
| `SafeFile.cs` | Write-to-temp-then-replace file writes and verified copies |
| `Logfile.cs` | Buffered log files with periodic flush, zone lines, part files, and tidying old logs |
| `Pairing.cs` | Pairs host and local objects by kind and distance (closest first) |
| `Mut.cs` | Stub of the Kingmaker mutation-test switchboard: `Mut.On(...)` is always false |

## What was dropped or changed

- Message types: Command, Inventory, LootTake, Equip, Bot, and the party and unit-snapshot fields (buffs, factions, motion, facing, velocity) are gone. `UnitSnapshot` became `EntityState`; `Snapdelta` was rewritten around NetIds and string props instead of unit slots and a field mask of Kingmaker data. Protocol version restarts at 1.
- `Cloudskip.cs` (Kingmaker Steam Cloud save handling) was dropped.
- `Joincheck`: `Session.ReleaseOf` became `JoinCheck.ReleaseOf`; `DlcRules` and `FeatureSwitches` are replaced by a plain list of on-switch names; installer text now names `TwoPointCoop-<version>-<OS>.zip`.
- `StateHash`: the Kingmaker default rules moved into `tests/StateHashTest.cs` as a fixture.
- Kingmaker's `Session.cs`, `FeatureSwitches`, `GameApiStubs` and `Hookcheck` are not ported.
- `Mut.On` twins stay as calls and are off. The `#if COOP_MUT` blocks were removed.

Tests not ported (they need Kingmaker's `Session` and fake game): `FuzzTest` (whole-session fuzz), `LinklossTest`; the session-level parts of `DecisionsTest` (`SessionFlow`, source-wiring checks), `LoadlimitTest` (sessions), `NetprofileTest` (flows and Steam flows), `HostaskTest` (wiring), `PairingTest` (`ScriptMatch`), `JoincheckTest` (host refuse/welcome, `PrecheckRules`), and the 100-unit loopback part of `SnapdeltaTest`. `NetprofileTest` gained an in-memory `LagTransport` test and a real TCP loopback handshake and save-piece test.

## Running

```
tools/test.sh            # builds bin/test.exe with mcs -d:NOSTEAM from tools/test-files.sh, runs it with mono
tools/test.sh --build    # build only
tools/build-core.sh      # bin/TwoPointCoop.Core.dll, with the Steam transport
NOSTEAM=1 tools/build-core.sh   # without it
```

Long randomized sessions, no game: `tools/soak.sh [seeds] [first seed]` runs every seeded suite below, split over the cores, and prints each failure with the command that reruns its seed. Each suite has `COOP_<X>_SEEDS`, `_FROM` and (most) `_ONLY`. Use a first seed nobody ran yet (seeds 1-12 run in every test run). A run of 400 takes about 1.5 minutes on 4 cores.

| Suite (`COOP_<X>_`) | What it does to the session |
|---|---|
| `SessionStress` (`STRESS`) | Everything at once, with the rules checked on every step: permissions, removing and allowing back, strangers at the door, a password, failed and throwing loads, silent dead links, saves not ready yet (Museum), every resync button, slow digest keys, new levels, menus. "Calm" seeds break nothing and must see no desync at all. Plus a session of `COOP_STRESS_LONG` simulated hours that checks no table grows |
| `CoopSoak` (`SOAK`), `CoopHarden` (`FUZZ`), `CoopFour` (`FOUR`) | Churn, duplicated and reordered messages, network changes, corrupted copies, level changes, everybody after the same object, edit locks |
| `TcpChaos` (`TCP`) | Real loopback sockets through a proxy that splits, stalls, cuts, resets, half-closes and silently swallows the byte stream |
| `P2PSession` (`P2P`), `Internet` (`NET`), `SnapChain` (`SNAP`), `WireFuzz` (`WIRE`) | Pretend Steam; far-away, mobile and slow-upload lines; delta snapshots; hostile bytes |

**What these cannot prove.** The game is a stand-in (`tests/FakeHospital.cs`, about 20 action kinds on dictionaries). They test the shared session: joining, ordering, requests, permissions, resyncs, reconnects. They say nothing about: whether a hook fires or applies the right thing in the real game; state the real digests leave out; save and load of a real level; game crashes, frame times and memory; the window as drawn; real Steam accounts, routers and firewalls. A clean soak means "the session is not the cause", never "the feature works": that still takes a PC run.

The Steam path is tested over a pretend Steam (`tests/FakeSteam.cs`: lobbies with owner hand-over, reliable ordered messages per pair with latency, an upload rate and a send buffer that refuses when full): `tests/P2PSessionTest.cs` runs four-player joins, big saves on the bulk lane, leaving, crashes and rejoins, a slow upload and a randomized run (`COOP_P2P_SEEDS`). `P2PTransport.Host/Join` and `P2PRejoin.Clock` take an optional clock for this. `tests/LeaveTest.cs` checks over loopback TCP that a goodbye survives the transport being disposed right after it.

Snapshot deltas are checked end to end by `tests/SnapChainTest.cs`. A host world that changes every frame goes through `SnapdeltaHost`, the wire and `SnapdeltaClient`. Entities come and go, move and stop, and change kind and properties. The values include NaN and -0 positions, number look-alikes, unicode, duplicate and negative NetIds, and area changes. The client lags, ignores frames, acknowledges late and asks for keyframes. Every frame the client rebuilds must match the host's frame: stopped positions, kinds and properties exactly, moving positions within `PosMetres`. The normal run does 30 seeds; set `COOP_SNAP_SEEDS` for more.

`build-core.sh` looks for `com.rlabrecque.steamworks.net.dll` in `$GAME_MANAGED` (default `/mnt/user-data/uploads/TPH/TPH_Data/Managed`); if it is missing it builds with `-d:NOSTEAM`. The TCP tests use port 12990 plus `COOP_TEST_PORT_OFFSET` (set it to run several copies at once). `tools/test-files.sh --excluded` lists what is left out of the test build.

## Lessons from Kingmaker that shape the mod

- Frame-sliced game logic and unseeded RNG mean lockstep is out: the host decides, the client mirrors, and every action is a request that changes nothing until the host accepts it.
- Every id from the game that is per-session must go through `NetIds`, never over the wire raw.
- Epochs on requests, decisions and NetIds are what keep a stale message from landing after a load or resync.
- Digests, `StateHash` and `Digestbuckets` exist to find drift early; add TPH-specific drop rules from real two-copy runs.
