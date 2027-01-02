# Session: the game-free co-op layer

`src/Core/Coop` (namespace `TwoPointCoop.Core.Coop`) turns the Core pieces (transport, `Hostask`, `Snapdelta`, `JoinCheck`, `Digestbuckets`) into a running co-op session that drives an `IGameBridge` (see `Contract.cs`). It has no game or Unity references and is tested with `FakeHospital` (`tests/FakeHospital.cs`) over a simulated network and over loopback TCP (`tests/CoopSessionTest.cs`).

Files: `CoopSession.cs` (shared, ordered stream, API), `.Host.cs`, `.Client.cs`, `SessionOptions.cs`, `Wire.cs` (topic names, encoders, `CleanDlc`).

## Using it (what the mod calls)

```csharp
var s = new CoopSession(bridge, transport, Role.Host /* or Client */, new SessionOptions { Name = "...", ModVersion = "...", Os = "windows", Log = Console.WriteLine });
// every frame, on the main thread:
s.Update();
// host-only random/AI outcomes:
long seq = s.Decide("patient.spawn", subject, occurrence /* -1 = count per (domain, subject) */, payloadBytes);
s.Submit(action); s.RequestPause(true); s.RequestSpeed(2);   // same as raising IGameBridge.LocalAction
s.Dispose();   // says goodbye; the transport is the caller's to dispose
```

The host's transport is already listening, the client's already connecting (`Transport.Listen/Connect`, or the P2P transports); the session waits for the `Connected` event. To leave and come back, make a new session on a new transport; a client with the same `PlayerKey` (else the same name) gets the same player index back.

Properties and events: `Role`, `State` (`Idle/Connecting/Handshake/Loading/Active/Closed`), `LocalIndex`, `Epoch`, `Seq`, `Players`, `ActivePlayers`, `LoadingCount`, `Resyncs`, `ReplayFailures`; `ActionRefused(action, why)`, `PlayerJoined/PlayerLeft(index, name)`, `LoadProgress(done, total)` (client), `SendProgress(index, sent, total)` (host), `Joined`, `Rejected(text)`, `Closed(text)`. `Host.Resync(index)` forces a fresh snapshot.

## Messages

Everything except the save stream and entity frames is a `MsgType.Game` message: topic in `Text`, string values in `Values` (`Wire`).

| Message | Direction | Content |
|---|---|---|
| `Hello` | C to H | protocol, name, game version, mod version, cleaned DLC list, player key, `JoinFacts` (os, run id, `z=1` when it can inflate a deflated save), level id |
| `Welcome` / `Reject` | H to C | player index / reason text (refusals use `JoinCheck.JoinerLine`), then optional `Retry`: set when the refusal is only for now (host not in its level, changing level, could not save); the client then raises `Closed`, not `Rejected`, so a runner tries again |
| `join.info` | H to C | stream number `seq` the snapshot is at, `ep` (epoch), `lv`, `you`, `size`, `join` (1 join, 0 resync), `ld` (load number of this peer) |
| `Welcome` / `Reject` | H to C | player index / reason text (refusals use `JoinCheck.JoinerLine`) |
| `join.info` | H to C | stream number `seq` the snapshot is at, `ep` (epoch), `lv`, `you`, `size` (bytes that travel), `z` (1: the save is deflated), `raw` (its length once unpacked), `join` (1 join, 0 resync), `ld` (load number of this peer) |
| `SaveBegin`, `SaveChunk` x n (64 KB, bulk lane), `SaveEnd` | H to C | the bridge's `SaveSnapshot()` bytes |
| `ready` | C to H | the client loaded and is in step; `ld` = the load number from `join.info`, a Ready for an older save is ignored |
| `act.req` | C to H | `Hostask` fields (`key`, `req`, `ep`) + `p`, `rid`, `kind`, `a.<arg>`, `blob` |
| `act.ans` | H to requester | `Hostask.MakeAnswer`: `ok` or `why` |
| `act.done` | H to all | the confirmed action (as `act.req`, with the host's annotations) + `seq` |
| `dec` | H to all | `seq`, `dom`, `sub`, `occ`, `pl` (base64) |
| `hs` | H to C | `HostState` (`ep`, `lv`, `bal`, `y/m/d`, `sp`, `pa`, `rep`, `x.<extra>`), 4 Hz, and at once (at most every 50 ms) when pause, speed, the frozen flag, level or epoch change or the game side calls `NotifyHostStateChanged`; a changed balance waits for the next 4 Hz one. `n` numbers each one (a client ignores one older than the last it applied); `sq` is the stream number it already includes (a client that has not applied that far holds it, newest wins, until it has, so a confirmed action is never counted on top of a state that already has it) |
| `Snapshot` / `SnapDelta` | H to C | `ReadEntities()` via `SnapdeltaHost`, 2 Hz; client answers `snapack` (or `snapkey`) |
| `lc` | H to C | lifecycle notice: `k` = `away` (`t` = why: the host left its level), `back` (same level, resume), `busy` / `idle` (the host is saving); while away the host sends no `hs`, entity frames, digests or stream, and refuses requests |
| `chat` | C to H, H to all | text chat: C sends `t`; H relays `f` (player index, -1 = notice to one player), `n`, `t` to every active client |
| `meta` | H to C | the host's metagame progress (`b` = base64 `CareerState`, `v` version), at 0.5 Hz on change and right after a client is in step |
| `join.info` `lvl=1` | H to C | the snapshot is of a new host level (not a repair resync) |
| `dig` / `dig.res` | H to C / C to H | host digest + `seq`; client's `st` = `ok`, `diff` (with `d.<key>`) or `skip` |
| `cur` / `players` | C to H / H to all | cursors and the player list with names and cursors: 10 Hz while a cursor moves or a player joins, leaves or loads, otherwise once a second (heartbeat, ping echo). Optional per player: `hd` held object, `do` activity, `er` the room being edited (from the host's edit locks where the game has them) |
| `Resync`, `Bye` | either | client asks for a fresh snapshot; goodbye |

## Flows

**Join (and late join).** Client connects and sends `Hello`. The host checks protocol, that it is in a level, `JoinCheck.MustChange` (game release, mod version, DLC; the DLC lists are cleaned: blanks dropped, duplicates removed), and a free slot (4 players total; a fifth gets "the game is full"; a known key keeps its index, a stale connection of the same key is replaced; without a player key the key is the name, and a Hello whose `run` (in the join facts: `SessionOptions.RunId`, random per game process) differs from the live namesake's is another player, keyed `name#run`, shown as "name N"). It sends `Welcome`, pauses the game (a `SetPause` action through `Apply`, remembered in order to undo it), calls `SaveSnapshot()` once, sends `join.info` (the stream number the snapshot is at), then the chunks, paced by the bulk backlog. The client calls `LoadSnapshot`, then sends `Ready`. Ordered messages that arrive meanwhile (numbers above the snapshot's) are held and applied in order after the load; older ones are dropped. On `Ready` the host sends `hs` and a keyframe, and resumes the game when no client is still loading. A player who sets the pause meanwhile takes it over (a client's SetPause, or the host's own pause/resume seen in its state, S63-1), and the join then leaves it as they set it. A client that is not loaded within `LoadTimeoutSeconds` is dropped.

**Action.** Client: `LocalAction` -> `act.req` (one `Hostask` key per request; no answer in `ActionSeconds` -> asked once more with the same request id). Host: duplicate (player, request id) -> the remembered answer, nothing applied twice; otherwise `Apply(action, replay:false)`. Success: next stream number, `act.done` to everyone including the requester, who replays it with `Apply(replay:true)` (the requester's own copy changed nothing before). Refusal: `act.ans` with the reason to the requester only, nobody else is told. Host's own action: `Apply`, then `act.done`. A `act.done` of mine also ends my pending request, so a late answer is harmless.

**Ordered stream.** Confirmed actions and decisions share one host number `seq`. A client applies strictly in order, holds what arrives early or while not loaded or not `InLevel`, ignores repeats, and asks for a resync if a gap lasts `GapSeconds`.

**Host state.** `ReadHostState()` is sent to Active clients every 250 ms and at once (at most every 50 ms) when it changes; `Epoch` is the session's. Clients `ApplyHostState` when in step. Pause and speed are ordinary actions (`SetPause`: `Args["paused"]` = "1"/"0"; `SetSpeed`: `Args["speed"]`); the host's `Apply` decides.

**Decisions.** `Decide(domain, subject, occurrence, payload)` on the host (the host's game has already done it) -> `dec` with the next stream number -> clients `ApplyDecision` in host order.

**Entities.** Every 500 ms the host reads `ReadEntities()`, makes a numbered frame, and sends each Active client a delta against its acknowledged frame (or a keyframe: first, every 30 s, after a missed ack, when asked). The client rebuilds the whole list and calls `ApplyEntities`. Skipped when the link has more than 128 KB waiting. Protocol 2 wire: ids, counts and property names/values are varints or one-byte words (`src/Core/Net/Entitywire.cs`), a text is written once per message, a moving entity's position in a delta is a step of 2 cm units from the base frame's (1 byte or 2 bytes an axis; a stopped entity's position is whole and exact).

**Desync.** Every `DigestSeconds` (1 s) the host sends `Digest()` with its stream number. A client compares only when it has applied exactly that number and holds nothing; else `skip`. The host logs every difference (`Digestbuckets.Summary`) and after `DesyncLimit` (3) consecutive `diff`s from one client sends it a fresh snapshot with a bumped epoch (not more often than `MinResyncSeconds`). The client's pending requests are dropped (`ActionRefused`: "the game was reloaded").

**Cursors.** Clients send `LocalCursor()` at 10 Hz; the host sends everyone the player list at 10 Hz (and on any join, leave or load); each side calls `ShowCursors` with the other players (not itself).

## What the game bridge must guarantee

1. All calls on the Unity main thread. `Update()` and the bridge's `LocalAction` raise happen on it too.
2. `Apply(replay:false)` on the host validates, performs the change through the game's own code, and returns false with a reason when it cannot. It may **write into `action.Args` / `Blob`** what it decided (assigned NetIds, prices): the annotated action is what is broadcast, and `Apply(replay:true)` on a client must use those values and never roll its own. A replay of a confirmed action must succeed; a failure is counted in `ReplayFailures` and logged.
3. `Apply(replay:true)` must not raise `LocalAction`, and must not touch host-owned numbers in a way `ApplyHostState` fights (balance is mirrored: either replay the cost or not, the next `hs` wins).
4. `SaveSnapshot()` returns bytes that `LoadSnapshot` on another copy turns into the same world (scratch slot, never the player's saves). `LoadSnapshot` calls `done(true)` on the main thread when the level is up and `InLevel` is true again, or `done(false)`.
5. `Digest()` holds only values that depend on the ordered stream (counts and id lists of rooms, items, staff, patients; prices), never on host-mirrored fields (balance, day, speed) or positions, because those lag on purpose. Keys are `bucket.name`.
6. `ReadEntities()` is cheap enough for 2 Hz and has stable NetIds; `ApplyEntities` receives the host's full list each time and must tolerate entities it does not have yet (decisions create them) and ones that are gone.
7. `ApplyDecision` creates host-decided things with the host's NetId from the payload, in call order.
8. `InstalledDlc` may contain blanks and duplicates; the session cleans it. `LevelId` is "" outside a level (`InLevel` false).
9. `ReadHostState()` is read often (every frame while someone is connected, for change detection): keep it light.

## Guarantees (proved in `tests/CoopHardenTest.cs`, `tools/test.sh CoopHarden`)

The real transports (TCP, Steam `k_EP2PSendReliable`) are reliable and ordered per connection, with a priority lane and a bulk lane that are ordered together once on the wire. Loss shows up as stalls and a bandwidth cap as queueing. On top of that the session guarantees, with up to four players:

- **One order.** Every confirmed action and decision has one host stream number; clients apply them strictly in order, once. This also holds when the network repeats or reorders steady-state messages (the sim does this beyond what TCP would).
- **Idempotent requests.** (player, request id) is applied at most once; a retry (`ActionSeconds`) gets the remembered answer. Ids are per player and per connection: a rejoined player starts a new id space with a new host-side memory.
- **Conflicts are serialised by the host.** Two players building on one tile: one wins, the others get the game's refusal. Several players spending one balance: the host refuses what the balance cannot pay, so it never goes negative.
- **Closing tells the truth.** When the link drops, the host says goodbye, or the load fails, a client's session closes once (`Closed`) and every pending request is reported through `ActionRefused` as "may or may not have been applied" (the host might have applied it; the next snapshot or stream shows). A host that leaves sends `Bye`; clients close with "the host left".
- **Rejoin.** The same `PlayerKey` (else name) gets the same index back, with the current game. A stranger takes a slot kept for a player who left only when no other slot is free, and then the one whose player has been gone longest. Never more than `MaxPlayers`.
- **One save at a time per peer.** `Resync(index)` and a client's `Resync` message on a peer that is still being sent its save are refused until the save has left the send queue (otherwise chunks of two saves mix). `Ready` carries the load number, so a `Ready` for an earlier save cannot mark a newer load as done.
- **Backpressure.** The save is paced by the bulk backlog. Host state, player list, digests and entity frames are not sent to a peer with more than 128 KB of priority traffic waiting (the next one replaces them). A peer with more than `MaxBacklogBytes` (default 8 MB) of priority traffic waiting is dropped (it can rejoin).
- **Desync converges.** `DesyncLimit` consecutive digest mismatches trigger a fresh snapshot; several clients can be resynced at once and end on one epoch. The fuzz (`COOP_FUZZ_SEEDS=n`, default 12 seeds, run 150+ for a soak) mixes random actions from 2 to 4 players, link drops and rejoins, forced and corrupting resyncs, changing latency/loss/bandwidth, short action timeouts and repeated/reordered messages, then checks that after quiescence every client that is in step has the host's digest and host-owned numbers.

- **Four players, new action kinds** (`tests/CoopFourTest.cs`, `tools/test.sh CoopFour`, `COOP_FOUR_SEEDS=300` for a soak, `COOP_FOUR_ONLY=<seed>` for one verbose seed): host + 3 clients over `FakeHospital` with room settings, open/close, item maintenance, staff jobs, renames, patient orders and send-home, applicant hires (host decisions `applicant` / `applicant.remove`) and the edit-lock table (`EditLocks`, host-side guard as the bridge's `EditGuard`, locks released on `PlayerLeft` as `CoopRunner` does). Covered: all four join and a fifth is refused; the same object attacked by all four players in one tick on three network profiles (one winner per object, no request answered twice, no replay failure); an edit lock contended by three clients and the host (one holder, the refusal names it, only the holder can act on or accept the edit); a lock holder whose link dies (lock freed, others can take it, the same key rejoins in its slot); a late join and a loading client during a level change (refused while the host is away, everyone on the new level afterwards); a resync of one client while the others act (only that client reloads); a new level clears the lock table; and a randomized mix (12 seeds by default) with link drops (half of them of lock holders), forced resyncs, away/new-level changes, chaos and the same-tick fights, checking convergence, that no lock outlives its player and that every request ends exactly once.
- **A resync is refused while the host's level is away** (found by that fuzz, seeds 92 and 110 of 150): `Resync(index)` or a client's resync message during `HostLevelChanging` saved a snapshot with nothing valid in it and stamped the client with the current level generation, so when the new level came up that client counted as up to date and stayed on the old one (the digest desync check then needed three mismatches to repair it). `StartLoad` now refuses everything but the level-change load while `_levelAway`; `HostLevelReady` reloads every active client and a loading one gets the new level when it reports ready.

## Not covered (open)

- Per-peer epochs: a resync bumps the epoch for everyone; other clients adopt it from `hs`.
- Silence detection: a peer that stops talking without the transport saying so is not timed out (the transports do this); only a link with a growing backlog is dropped.
- A request that ends with "may or may not have been applied" or "the game was reloaded" can have been applied by the host; the player should look before asking again.
- Repeated or reordered messages are tolerated for steady-state traffic only, not for the join handshake and save stream (TCP and Steam never do that).
- Level change while connected: done, see docs/LIFECYCLE.md (`HostLevelChanging` / `HostLevelReady`, topics `lc` and `meta`).

## Performance (budget and measurements)

Target hospital: about 300 patients, 80 staff, 1500 items, 4 players (host + 3 clients), clients on a home connection (10 Mbit/s up on the host, 40-80 ms) over TCP/VPN or Steam P2P. `mono bin/test.exe PerfBench` (also part of `tools/test.sh`, shorter) generates that hospital without the game (`tests/PerfBench.cs`: walking characters, stats that drift a point now and then, route changes, arrivals and departures, the same props as `GameBridge.ReadEntities`), runs the entity pipeline and a whole 4-player `CoopSession` over the simulated network with a metering transport, and streams 5, 10 and 15 MB saves. Numbers are on the build machine (Mono 6.8); the game's Mono will be slower, the shape is what counts.

**Budget** (what the checks hold the code to): steady traffic at most 10 KB/s per client (host uplink 3 clients: 30 KB/s), entity frames at most 8 KB/s per client at game speed 1 (12 at speed 3), host state at most 8 messages a second, session CPU under 1.5 ms per `Update`, one entity tick (read, copy, delta for 3 clients) under 25 ms, a 15 MB save to 3 joiners at once on a 10 Mbit/s upload under 20 s (the load limit is 120 s and scales with measured loads).

| | before (protocol 1) | after (protocol 2) |
|---|---|---|
| Entity frames, speed 1, per client | 10.7 KB/s (delta 3.9 KB, keyframe 35 KB every 10 s) | 2.6 KB/s (delta 1.2 KB, keyframe 12 KB every 30 s) |
| Entity frames, speed 3 | 12.3 KB/s | 3.6 KB/s |
| Whole session, steady state, per client | 19.5 KB/s: SnapDelta 7.3, hs 6.6 (15 msg/s), Snapshot 3.6, players 2.3 (9.4 msg/s), dig 0.15 | 4.6 KB/s: SnapDelta 2.3, hs 1.6 (3.8 msg/s), Snapshot 0.4, players 0.23 (0.9 msg/s), dig 0.15 |
| A client sends | 512 B/s (cursor 10 Hz) | 120 B/s (idle cursor 1 Hz) |
| Host CPU | 0.13 ms per `Update`; entity tick 1.3 ms for 3 clients | 0.11 ms; entity tick 1.5 ms (it also reads, copies and verifies each client's frame) |
| Client decode and merge of a frame | 0.20 ms | 0.22 ms |
| Join snapshot, 5 / 10 / 15 MB JSON save, bytes on the wire | 5 / 10 / 15 MB | 1.5 / 3.0 / 4.5 MB (30%; deflate, `Squeeze`) |
| 15 MB to 3 joiners at once on 10 Mbit/s (1.2 MB/s shared) | 38 s | 11 s |
| 15 MB to 1 joiner | 12.7 s | 3.9 s |
| Pack on the host / unpack on the client | none | 0.3 s / 0.06 s for 15 MB (once per join, main thread, game already paused by the join) |

What changed and why:

- **Entity frames** were already deltas (mask, changed fields, 2 cm threshold, keyframe fallback). The bytes were in the encoding: 4-byte ids, 13 bytes of position and string keys and values. Now ids are varint differences, kinds and the well-known property names are one-byte words, whole-number values (the bridge's quantised stats) are one or two bytes, a text value ("Patient_Male_01") is written once per message, and a moving entity's position is 3 or 6 bytes of 2 cm steps from the base frame the host knows the client has. The host keeps each client's frame exactly as that client rebuilds it (it runs the same decode and merge), so the steps never add up (`PackTest`: 200 steps of 1.4 cm). A stopped entity is still exact. Keyframes are a safety net (12 KB at this size), every 30 s instead of 10.
- **Host state** went out on every change of any value: a busy hospital changes the balance all the time (15 messages a second a client, 430 B each). Now 4 Hz, plus at once for pause, speed, frozen, level and epoch. It is read once and encoded once for all clients, and the change check runs every 50 ms instead of every frame.
- **Cursors and player list**: 10 Hz only while something moves; idle, once a second.
- **Join snapshot**: the level save is JSON text and deflates to about 30% in the synthetic save (the real save was not available to measure: a save that does not shrink below 90% goes whole; `join.info z=0`). The client checks the unpacked length against `raw` and asks again if it does not match. The host packs only for a joiner whose Hello join facts say `z=1` (`Squeeze.Works()`: a one-time pack/unpack probe; Mono's `DeflateStream` calls the native MonoPosixHelper, which a Unity player may lack), and a peer whose deflated save came back broken once gets whole saves from then on.
- **Backpressure** fits: priority traffic is skipped for a client with more than 128 KB waiting and a client with more than 8 MB waiting is dropped; the save is paced by the bulk lane. At 4.6 KB/s a client needs about 40 kbit/s, so the 128 KB skip level is reached only on a link that has stalled (or at under 1 KB/s: `TightBandwidth` in `CoopHarden` now runs at 512 B/s).
- **Digest** (sweep 11): the item hash keeps each item's line and the last hash, so an unchanged hospital of 2000 items costs 0.2 ms per digest instead of 1.7 ms (`PerfBench` `DigestHashing`; docs/GAPS-REVIEW.md sweep 11).
- **Packets** (Dec 12): with NoDelay on, every socket write is a packet. The send thread used to write each 4-byte length and its message separately (two packets, one with 4 bytes of data). `Transport.Pack` now packs queued priority messages (up to `CoalesceBytes`, 16 KB) or one bulk slice with their length words into one write; the bytes on the wire are identical (`WirePackTest`). The receive thread reads through a 64 KB `BufferedStream`, so a burst is one read instead of two per message.
- **Game side** (`Entities.cs`): `ReadEntities` sizes its list from the last frame. The sim mirrors (`Sim/*.cs`) do their heavy loops at 0.1-1 Hz (item condition every 10 s, stats every 15 s, mirrored totals once a second) and need no change; per frame they only compare a few numbers.

Not done, and why: relevance filtering (full rate on screen, slower far away; the host already knows each player's cursor) would save about another 1 KB/s per client and adds a state the client must tolerate (entities that lag by seconds); at 4.6 KB/s total there is nothing to buy. A different codec for `hs` (only changed keys) would save 1 KB/s the same way. Both are small changes on top of `SnapdeltaHost.For` / `SendHostStateToAll` if a link ever needs them. Compressing on a background thread would remove the 0.3 s host pause at a join; it is not worth it while the join pauses the game anyway.
