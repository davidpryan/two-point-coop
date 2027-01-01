# Hospital PC test speed

## Round 1 (Jan 1, from the logs on `claude/pc-logs-0.14.70`)

Source: `runs/*/autotest-{A,B}.log` (Dec 11 batch 0.14.38 plus runs 271, 275 and 282). Step time = STEP line to PASS/FAIL line.
The sum of step times per scenario (host) was: suite 241-279 s, marathon 446-493 s, random 188-234 s, gaps 183 s, events 163-166 s,
systems 114 s, client-actions 104 s, pairs 94-96 s, soak 90 s. The full batch is ~38 min, so ~40% of it is per-boot cost
(game start, splash screens, level load, client join, exit, owner check, collect) that no scenario step shows.

Where step time goes (host): `new-sandbox` 35-37 s in every run (27 s of it before `GameMode.LoadAsync` starts: Unity boot, the
SEGA video, two splash screens, main scene load); client `wait-session` 29-33 s (waits for the host's level, then joins);
marathon `wait-days 15` x26 at speed 3 (~15 s each, game-time bound); random-actions barriers (the client's 25 actions, 8-33 s
each, request round trips); many 1-3 s `wait-seconds` before barriers (~30-60 s per scenario, each guarding a broadcast).

### Top 15 slowest steps (before)

| # | s | run / step | cause | change |
|---|---|---|---|---|
| 1 | 103 | gaps B `barrier g-tdrop` | waits on host train-staff (60) + train-drop timeout (30) + 13 s waits | none (gaps course path under repair; wait=150 now) |
| 2 | 60 | gaps A `train-staff trainees=2 wait=60` | waits the whole `wait` for a second trainee | none (proves tdrop setup) |
| 3 | 41 | systems A `wait-days 1` | two 20 s "clock stuck" stalls on super-pausing notices | already fixed (dialogs answered after 2.5 s; run 282 has none) |
| 4 | 40 | events B `patient-order queue wait=60` | no queued patient yet | none (S24-T3, wait tuned) |
| 5 | 37 | every run `[host] new-sandbox` | boot + intro + level load | **intro skipped in autotests** (below) |
| 6 | 37 | events A `barrier lettered` | waits on the client's queue step (#4) | none |
| 7 | 35 | marathon A `wait-days 15` (2 blocks) | 20 s "clock stuck" on a notice | already fixed (as #3) |
| 8 | 33 | random B `random-actions n=25` | host applies slowly while it runs its own actions | none (the race is the test) |
| 9 | 31 | every client `wait-session` | host still loading, then join | shorter by the host's intro skip |
| 10 | 30 | suite/client-actions `wait-until balance > 2000000 timeout=30` | hits its timeout (FAIL, critical=0) | none: fix pending (GAPS-REVIEW "refunded 1 purchased item(s)"), passes early once fixed |
| 11 | 30 | gaps A `train-drop wait=60` | timed out at 30 s | none (same as #1) |
| 12 | 26 | random A `barrier r3` | host waits for the client's random actions | none |
| 13 | 21 | systems B `barrier vaccinated` | host's wait-days (#3) | already fixed |
| 14 | 20 | systems B `vaccinate` | blocked by the open epidemic notice | already fixed (as #3) |
| 15 | 17 | events A `barrier answered3` | client `challenge-answer expect=either` default 20 s | already fixed (S24-T3, `wait=3`) |

### Changes

| change | where | saving (estimate) |
|---|---|---|
| Autotests skip the SEGA video and the two splash screens as a key press does: a postfix on `TH20.SplashScreen.Update` sets `_skipPressed` while `TestBot.Running` (test copies only, the `coop-test.flag` patches). The game's own skip path; the intro draws nothing the tests use. | `src/Mod/Testing/SecondInstance.cs` | ~10-14 s per boot on the host's critical path (video ~5 s, two splashes with fades, three 1 s gaps): **~2.5-3 min per batch** (14 boots). Check on the next PC run: time from `STEP 2` to `sandbox: started GameMode.LoadAsync` (was 27 s). |
| The runner polls for AUTOTEST DONE every 1 s instead of 5 s. | `tools/windows/run-autotest.ps1` | ~2.5 s per scenario: **~0.6 min per batch** |

Total: **~3-3.5 min per batch** (~9%). No step, assertion or scenario line was removed or shortened.

### Looked at, not changed

- The 1-3 s `wait-seconds` before barriers: each lets a host action's broadcast land before `expect-same-digest`, which could
  otherwise match an unchanged state; too little to gain for the risk.
- Marathon / soak at speed 3: game-time bound; 8x+ is untried on the PC (CONTEXT "Game speed"). A speed-4 trial run of
  coop-soak would tell whether marathon could halve (~3.5 min).
- `wait-seconds 20` in coop-events (gp2): done in Round 3 (`wait-until requeueable`); Round 4 makes the queue (`queue-at`).
- gaps `wait-seconds 10/15` after kill-patient / break-item: they wait for game-time effects (death, explosion) that a digest poll would miss.
- Per-boot level load (~10 s after LoadAsync) and client join (~31 s): only fewer boots help; coop-suite already merges seven scenarios on one boot.

## Round 2 (Jan 1): the client join

### Timeline before (run 282 coop-marathon, 0.14.70; the other 0.14.70 runs differ by under 1 s)

Player logs have no timestamps on mod lines, so this comes from `autotest-{A,B}.log` and the line order in `Player-{A,B}.log`.

| time | copy | event |
|---|---|---|
| 14:56:36.2 | A | mod loaded (AUTOTEST START); STEP 2 new-sandbox at 39.2 |
| 14:56:46.4 | B | mod loaded: the runner starts B ~10 s after A; STEP 5 wait-session at 49.4 |
| ~14:57:04 | B | at the main menu; `client: connecting to 127.0.0.1:7787` (the TCP connect stays pending on loopback until the host listens; no retry line in any run) |
| 14:57:03.9 | A | `GameMode.LoadAsync` (24.7 s of boot + intro; Round 1's intro skip cuts ~10-14 s of this) |
| 14:57:07.3 | A | LaunchHospital level 915 |
| 14:57:13.6 | A | `Hosting on port` / `host: listening`: 6.2 s after LaunchHospital, of which up to 2 s was CoopRunner's 2 s poll of "in a level" |
| 14:57:14.1 | A | connection, hello, save taken (157 ms, 179 KB, 141 KB deflated), `B joined` (0.5-1.0 s after listening in all runs) |
| 14:57:14.1 → 18.4 | B | join info → wait for menu → press Sandbox → sandbox map up → load host level → apply (NetIds, sandbox settings) → Active: **4.3 s** (4-6 s across runs; bad-link runs 5.5-6 s) |
| 14:57:18.5 | A | wait-session PASS (3.8 s); barrier `joined` 0.1 s |

So of the client's 29-33 s `wait-session`, ~24 s is the host's boot and level load (host-side, Round 1), ~1 s (up to 2 s) is the
host's listen poll, ~0.5 s the connect/hello/save, and ~4.3 s the client's two loads (sandbox map, then the host's level). There
are no fixed delays in JoinFlow itself (every step is polled per frame); the save is one 141 KB message, instant on loopback.

### Changes

| change | where | saving (estimate) |
|---|---|---|
| The host's "in a level" gate (and the client's "not loading" gate) is checked every frame; only a real `Begin` waits 2 s before the next try. The host listens in the frame its level is up. | `src/Mod/Net/CoopRunner.cs` Tick | avg ~1 s, up to 2 s per join on both copies' critical path (also real hosts) |
| Test runs: when the scenario's host runs `new-sandbox` and the client's first step is `wait-session`, the client presses Sandbox at its main menu while the host is still loading (`TestBot.PrewarmSandbox`, `JoinFlow.PrewarmSandbox`, one-shot). The join's Decide then finds the map up (and takes that fresh metagame, as WaitMode does) and loads the host's level at once; a Decide during the menu fade waits (never presses twice; falls back after 20 s). | `src/Mod/Bot/TestBot.cs`, `Steps.cs`, `src/Mod/Bridge/JoinFlow.cs` | the sandbox map load, est. 1.5-2.5 s of the 4.3 s (the host's own LoadAsync→LaunchHospital is 3.4 s) |
| Client logs `[coop] join timeline: connect>info X s, info>mode, mode>map, map>load, load>loaded, loaded>active, total` when it becomes Active (with prewarm: `info>map>load>...`). | `src/Mod/Bridge/JoinTimeline.cs`, marks in JoinFlow/Snapshot/CoopRunner | measurement; `connect>info` is mostly waiting for the host |

Expected: **~3-4 s per boot** off the client join (~1 min per 14-boot batch). Check on the next PC run: `git grep "join timeline"`
in Player-B.log, and `Hosting on port` → `Joined the host's game` (was 4.8-6.5 s) in the autotest logs. Watch for
`early OnSandboxPressed failed` or `waiting for the sandbox mode started early` lingering.

### Looked at, not changed

- Save transfer chunking/pacing: one 141 KB deflated message; nothing to gain on loopback, backpressure untouched.
- The 10 s launch stagger of B in the runner is off the critical path (B still idles ~10 s at the menu waiting for the host).
- No second save/load: the host takes one save per join; the client's sandbox map load is the game's requirement for `App.LoadLevel` (now prewarmed in tests).

## Round 3 (Jan 1): polls instead of fixed waits

### Changes

- coop-events gp2: `[host] wait-seconds 20` after the second GP's office became `wait-until requeueable >= 1 timeout=30
  skip-after=20 critical=0` on both copies. New bot digest keys (`Digest.cs`, counted by `OrderOps.CountQueued`): `queued`
  (patients not leaving who queue for a room, not a reception) and `requeueable` (those with another room of the same type, i.e.
  what `patient-order requeue` picks from). New `wait-until` option `skip-after=N`: past N s a digest condition that still does
  not hold is a SKIP, not a FAIL (the old wait never failed; the requeue step skips without a patient too). Saves up to ~20 s per
  events run; never slower. Not yet run on the PC.

### Looked at, not changed

- coop-gaps `wait-seconds 10` before `train-drop` (it polls itself, `wait=60`), 10 after `kill-patient`, 15 after `break-item`:
  game-time effects (death, fire, explosion) a digest poll would miss or pass too early.
- coop-systems `[B] wait-seconds 10` after `keep-solo`: it proves the solo game keeps running (`expect paused = 0` after a
  while); an instant poll would not.

## Round 4 (Jan 1): a queue on demand for the requeue

- coop-events gp2: `wait-until requeueable` skipped after 20 s on both copies in every PC run (run 297: no patient queued at any
  room), so `patient-order requeue` never ran and the wait was the slowest step. Now, after the second GP's office: `[host] speed 1`
  (moved up from section 7), `barrier gp2-built`, then on every copy `queue-at GPOffice n=3` (new step, `OrderOps.QueueAt`: three
  idle patients by NetId sent to the first GP's office with `Patient.GotoRoom` and put in its queue at once), then
  `wait-until requeueable >= 1 timeout=20 skip-after=10`, which should hold as soon as the client has the second office. Expected
  to save ~20 s and to exercise the client's requeue through the host. Not yet run on the PC.

