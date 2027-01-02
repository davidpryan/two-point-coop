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


## Round 5 (Jan 1): batch review from the 0.14.67-0.14.81 PC logs

The `claude/pc-logs-0.14.8x` branches hold single runs, not a whole batch, so this uses the newest run of each scenario
(runs 259-322; systems/random/soak from the 0.14.36-38 logs, whose boot was ~16 s longer). Wall = first to last line of
`autotest-A.log` (mod load to DONE); process start, exit grace, owner check and collect are not in it.

### Per-scenario wall time (host, newest run)

| scenario (run) | wall s | step sum s |
|---|---|---|
| coop-marathon (320, 0.14.80) | 439 | 425 |
| coop-random-long (297) | 296 | 275 |
| coop-gaps (297) | 290 | 280 (220 s of it the train-staff/train-drop wait, fixed since in Sweep 42, not yet rerun) |
| coop-suite (292) | 242 | 214 |
| coop-events (322, 0.14.81) | 138 | 127 |
| coop-career (259) | 129 | 122 |
| coop-systems (0.14.37) | 119 | 110 |
| coop-random (0.14.36) | 193 | 180 |
| coop-dlc (253) | 96 | 89 |
| coop-soak (0.14.32) | 94 | 85 |
| coop-races (229) | 72 | 65 |
| coop-plots (219) | 65 | 58 |
| coop-pairs (306) | 57 | 46 |
| smoke-solo (265a) | 55 | 49 |

### Top 15 steps (newest runs)

| s | run / step | note |
|---|---|---|
| 223 | gaps B `barrier g-tdrop` | waits on the host's two steps below |
| 150 | gaps A `train-staff trainees=2 wait=150` | one pupil possible; Sweep 42 picks the course with most pupils |
| 60 | gaps A `train-drop wait=60` (FAIL) | course not full (same cause) |
| 37 | random-long B `random-actions n=50 seed=111` | the race is the test |
| 35 / 33 | career B `barrier drift` / A `wait-resync` | slow-key drift (8 s) by design |
| 32 | career A `load-level 906` | career boot |
| 27 / 25 / 24 | random-long `random-actions` (B 107, B 101, A 111) | |
| 20 | every host `new-sandbox` | boot + level (was 37 s before Round 1) |
| 18 / 18 | random-long A `barrier r7`, `barrier r1` | waits on the client's actions |
| 15 x26 | marathon A `wait-days 15` | game-time bound at speed 3 (390 s per run) |
| 12 | events A `barrier lettered` | |
| 10 / 10 | events `queue-at` (FAIL: office closed) / `wait-until requeueable` | run 322 |

By verb (host, newest runs): wait-days 499 s (390 marathon), new-sandbox 376 s, wait-seconds 268 s over 94 steps, barriers
190 s, random-actions 178 s.

### Changes

| change | where | saving (estimate) |
|---|---|---|
| The host's `wait-seconds 2/3` between `barrier done` and its `quit` is gone from 19 scenarios (coop-suite included). The host's quit (`Sync.QuitReady`, 0.14.32) already waits until every active client has confirmed the release of the last barrier (resends "go" every 1 s, up to 20 s), which is what the fixed wait guarded; the client's last check runs before that barrier. No check or barrier removed. | `tests/scenarios/coop-*.txt` | 2-3 s per two-copy scenario: **~0.6 min per batch** |

### Found, not changed (needs a PC trial)

- **The Round 2 sandbox prewarm never fires on the PC** (runs 312, 320, 322): Player-B shows `waiting for the main menu` right
  after the join info and the timeline reads `info>mode 0.33 s, mode>map 1.57 s`. B starts `GapSeconds` 10 s after A and is still
  in its splash when the host listens (host level ~21 s after mod load, B's menu ~11 s after its own), so the client is on the
  critical path by ~2.8 s per boot (client `wait-session` PASS 2.8 s after the host's new-sandbox PASS). A `-GapSeconds 4` trial
  should let the prewarm run and save ~2-3 s per boot (~0.5 min per batch). Not changed blind: B's TCP connect would then be
  pending longer before the host listens; if Windows refuses it, the join backoff (RetrySeconds doubling) could cost more than it saves.
  **Update (S48-1):** the prewarm did fire in run311 (0.14.79 bad link: the join info came ~1 s later); on a normal link the join info
  arrives as B's splash fades, so there is never a window. Client logs now say `sandbox prewarm armed` and then either
  `starting sandbox mode while the host loads` or `sandbox prewarm not used (... N s after start)`, which shows on the next batch
  whether a shorter gap opens the window. The 4 s-gap logs were not pushed, so that trial is unexplained.
- Marathon: 26 x `wait-days 15` at speed 3 is 390 s of the 439 s; speed 4 (8x) is still untried on the PC (CONTEXT "Game speed").
  A speed-4 coop-soak trial first; if clean, the marathon's waits could halve (~3 min per batch).
- The `[host] wait-seconds 3` after a client action (coop-career kudosh/plots, coop-events) guards a real race: the client's
  request must reach the host before the client's `expect-same-digest`, or both copies match unchanged. A poll would need a
  per-step expected value; left.
- Runner: `Start-Sleep` are 1 s polls; owner check hashes three install files and the saves (seconds); exit grace is up to 30 s
  but the runner logs (not on the logs branches) would have to show it is used before shortening it.

### Round 5 results (0.14.83, Jan 1 PC turn)

- `-GapSeconds 4` (via run-autotest.ps1; run-scenarios.ps1 has no such option): batch 32.8 min vs 33.1. Every join was fine, but the saving is small (~6 s per launch). No sandbox prewarm line appeared in any log.
- Speed 4 (timeScale 8, accepted by the game): marathon 446 → 255 s, soak 74 → 58 s, both clean (0 resyncs, worst client frame 266 ms of bot time). Adopted in both scenarios: about 3 min saved per batch.

## Round 6 (Jan 2): from the 0.14.88 logs (run 358, coop-suite bad link, 403 s of steps)

By verb on the host: barriers 187 s (130), wait-session 62 s (7: joins and rejoins, ~12 s each on the bad link), wait-seconds 61 s (21), new-sandbox 21 s, wait-days 16 s. Client: expect-same-digest 62 s over 100 steps (0.6 s each).

### Changes

| change | where | saving (estimate) |
|---|---|---|
| `[B] wait-seconds 5` → 1 before each `join-host` in coop-joinedge (3x). The host had dropped the leaver before B's leave-session passed in every rejoin on both links (S53-B1). | `tests/scenarios/coop-joinedge.txt` | 12 s per coop-suite run (normal and bad link), ~0.4 min per batch |

### Found, not changed (needs a PC trial)

- coop-joinedge (4): `[B] wait-seconds 6` after the client's manual-resync before `barrier resynced2` (the host's `move-item` retries every 2 s for 45 s, which is the real check). Likely removable (~6 s), but it may also let the client settle after the reload before the host's move; try 1 s on the PC.
- coop-joinedge: 14 `[host] wait-seconds 3` between a host action and the next barrier (~40 s per suite run). The following `expect-same-digest` polls (timeout 90), so they are not needed for the digest; they do give a desync time to show before `expect-no-resync`. Trial: 1 s each.
- Bot frames: run 358 logs 53 frames over 100 ms, worst 4082 ms, all "bot" time with actions BuildRoom/PlaceItem (the `build-room ... auto` / `place-item auto` spot search runs in one frame). Spreading the search over frames would cut hitches, not wall time much; look at it if a run shows a dead-link or digest timeout near one.
- coop-ux `[host] wait-seconds 5` after the client's manual resync (line 52) and coop-contest's `[host] wait-seconds 5` (line 90): a poll on the client's resync count/request would replace them (~5 s each).

## Round 7 (Jan 2): from the 0.14.92 logs and the newest run of every other scenario

There is no `claude/pc-logs-0.14.93` branch; the newest, `claude/pc-logs-0.14.92`, holds two runs (368: coop-suite and
coop-random-long, normal link). The other rows use the newest run of each scenario on any `claude/pc-logs-0.14.*` branch. Wall = host
`TIMING end=` (mod load to DONE). Process start, exit grace, owner check and collect are not in the pushed logs (the runner's own
output is not pushed), so the cost outside the game log is unknown.

### Per-scenario wall time (host)

| scenario (run, version) | wall s | host step sum s | host wait-seconds s | note |
|---|---|---|---|---|
| coop-marathon (320, 0.14.80) | 440 | 425 | 6 | speed 4 since then: 255 s (Round 5 results) |
| coop-random-long (368, 0.14.92) | 317 | 296 | 12 | random-actions and the barriers that wait for them |
| coop-gaps (297, 0.14.76) | 291 | 280 | 40 | 210 s of it the train wait, fixed in Sweep 42, not rerun |
| coop-suite (368, 0.14.92) | 262 | 231 | 61 | bad link (358, 0.14.88): 408 s |
| coop-events (357, 0.14.87) | 131 | 119 | 53 | |
| coop-career (259, 0.14.67) | 130 | 122 | 42 | load-level 32 s, drift 35 s by design |
| coop-dlc (253, 0.14.64) | 97 | 89 | 16 | old boot (level 37 s) |
| coop-races (229, 0.14.57) | 72 | 65 | | old boot |
| coop-plots (219, 0.14.55) | 66 | 58 | 7 | old boot |
| coop-pairs (306, 0.14.77) | 58 | 46 | 17 | |
| smoke-solo (265a, 0.14.68) | 56 | 49 | 0 | old boot |
| coop-systems, coop-random, coop-soak | 119 / 193 / 58 | | | no run since 0.14.37 (soak: Round 5 results) |

### Boot and join per run (host log)

Since the splash skip (0.14.70+): mod load 0.9 s after the log starts, first step 3.9 s, level 21-23 s (`new-sandbox` 20-21 s),
session 26-28 s. The client starts `GapSeconds` 10 s later, has its level 17 s after its own start and its `wait-session` passes 1-2 s
after the host's `new-sandbox`: the join is not on the critical path by more than ~1 s. So every launch costs ~27 s of the host log
before the first scenario step, plus the outside-log cost (start, quit, exit grace, owner check, collect). Older runs (before the splash
skip) show 36-46 s. Career boots (`load-level`) 37 s.

### Top 20 slowest steps

| s | run / copy / step | kind |
|---|---|---|
| 223 | gaps B `barrier g-tdrop` | waits on the host's train steps (fixed, Sweep 42) |
| 150 | gaps A `train-staff trainees=2 wait=150` | full wait (one pupil; fixed, Sweep 42) |
| 60 | gaps A `train-drop wait=60` FAIL | same cause |
| 39 / 26 / 23 / 20 | random-long B `random-actions` seeds 111/107/101/109 | the test itself |
| 38 / 38 / 35 | smoke-solo, plots, dlc `new-sandbox` | boot (old, before the splash skip) |
| 35 / 33 | career B `barrier drift` / A `wait-resync` | slow-key drift, by design |
| 33 | dlc B `barrier dlc-alien` | waits on the host's alien-flash (FAIL, 30 s, no DLC) |
| 32 | career A `load-level 906` | boot |
| 32 / 30 / 29 | plots, dlc, career B `wait-session` | client boot (old) |
| 31 | random-long A `random-actions seed=111` | the test itself |
| 21 x4 | suite, random-long, suite-badlink, events A `new-sandbox` | boot (current) |
| 21 / 21 | random-long A `barrier r10`, `barrier r9` | waits on the client's random actions |

By verb (host, these 12 runs): wait-days 452 s (53; the marathon's 26 x 15 days, now at speed 4), barriers 414 s (231), wait-seconds
315 s (115), new-sandbox 254 s (10), random-actions 143 s, wait-session 121 s (20).

### Waste, by kind

- **Fixed waits (wait-seconds, 315 s per these runs).** Three kinds:
  1. `[host] wait-seconds N` right after a *client request step* and before a barrier (13 places, 24 s). A client request step
     (`Steps.Requested`) passes only once the host's verdict ("applied"/"refused") is back (`Requests.Await`), i.e. after the host applied
     it; the following `expect-same-digest` asks the host for fresh values (`digreq`) and polls, so the wait guarded nothing. Round 5's
     "the client's request must reach the host before the client's expect-same-digest" is already covered by the verdict wait. **Removed.**
  2. After a *host* action whose effect the game finishes later (start-challenge before the client answers, resign, racoon-raid,
     kill-patient 10 s, break-item 15 s to the explosion, train-staff 10 s, tunnel-switch 8 s, pest spawn, close-level-message 5 s before
     the objectives compare). An early digest could match before the host changed. Kept; a `wait-until <key>` poll per case would
     replace them (trial list).
  3. coop-joinedge's 14 `[host] wait-seconds 3` (Round 6 trial list), coop-ux/contest 5 s (Round 6).
- **Steps that use their whole timeout on success:** none left in the current logs. Full-timeout steps were failures (coop-ux
  `expect-ui look` 20 s, events `promote Doctor wait=20`) or the gaps train wait fixed in Sweep 42.
- **Game-time waits:** the marathon's wait-days at speed 4 (~195 s of its 255 s); pairs/events/features `wait-days` at speed 3.
  Speed 5 (16x) is untried (trial list).
- **Repeated boots:** 14-17 launches per batch (the default order has 17 with career-prep, three and four), ~27 s each in the host log plus the outside-log cost.
  The five plain A,B sandbox scenarios (races, pairs, events, plots, systems) already have `section body` and can share one boot.
- **Serial work:** the client's 10 s start gap is already hidden by the host's level load (Round 5 trial: `-GapSeconds 4` saved only
  ~6 s per launch). Exit grace, owner check and collect run once per launch; their cost is not in the pushed logs.

### Changes

| change | where | saving (estimate) |
|---|---|---|
| The host's wait after a client request step, before the barrier, is gone in 13 places: career `kudosh-unlock` and `buy-plot` (3 s each), contest `move-item` and `move-item same-spot` (3 s each, coop-suite), events `patient-order queue` (2), `kudosh-unlock` (1), `patient-order requeue` (3), `promote` (1), pairs p2/p4/p6/p7/p10 (1 s each). Each step it follows is a `Requested` client step (waits for the host's verdict); the barrier and digest compare after it are unchanged. Kept where the host acted last or the effect finishes later in the game (pairs p1/p3/p5/p8/p9, systems `send-home` whose outcomes count when the patient leaves, career `plot-challenge` and `close-level-message`, events challenge answers and pests). | `tests/scenarios/coop-{career,contest,events,pairs}.txt` | ~24 s per batch (+6 s per coop-suite bad-link run) |
| New `coop-suite2`: the bodies of races, pairs, events, plots and systems on one boot (systems last: it ends with the host quitting). **Opt-in** with `run-scenarios.ps1 -Merged`; the default batch is unchanged. | `tests/scenarios/coop-suite2.txt`, `tools/windows/run-scenarios.ps1` | 4 launches: ~4 x (27 s boot/join + end + outside-log cost) = **~2.5-3.5 min per batch** once adopted |

### Needs a PC trial

- **`-Merged` (coop-suite2)**: one batch with `-Merged -ContinueOnFail` and the five single scenarios after it. Watch for failures only in
  the merged run (state from an earlier body: pairs deletes Toilets/StaffRoom/GPOffice before events; plots sells/rebuys plots before
  systems; balance 5M for all; the hospital is open and older when events starts, which its queue step wants). If it passes twice, make
  it the default (replace the five in `$defaultOrder`, keep the singles for `-Changed` picks).
- **More merges**: coop-dlc and coop-random could join coop-suite2 (A,B sandbox, `section body` present); coop-gaps turns the yearly
  review and bankruptcy on (keep it alone); career/marathon/soak/random-long are long or need their own save.
- **Speed 5 (16x)** for the marathon's `wait-days 15` (26 x ~7.5 s at speed 4): one marathon run at speed 5; adopt if 0 resyncs and the
  worst client frame stays below the dead-link limits.
- **Polls instead of deferred-effect waits**: gaps `kill-patient` + 10 s → `wait-until` on the host's dead count; `break-item` + 15 s →
  a wreck count; `train-staff` + 10 s → pupils seated; events `start-challenge` + 3 s → the client's notice count (`Sync.Notices` or a
  challenge key) before `challenge-answer`; `resign` + 5 s → the host's leaving count. Each needs the key checked in the game first.
- Round 6 list still open (joinedge 14 x 3 s, joinedge `[B] wait-seconds 6`, ux/contest 5 s).
- **Runner cost outside the game log**: push the run-scenarios console output (or add a per-launch "start / DONE / exited / collected"
  timestamp line to the results folder) so exit grace, owner check and collect can be measured; until then they are not tuned.

### Round 7 results (0.14.94, Jan 2 PC turn)

- `-Merged`: 26.7 min, 11/11 pass (coop-suite2 3:52 vs 6:23 for systems+events+pairs+plots+races alone). Default batch the same turn: 29.4 min, 15/15. Saving ~2.7 min. First of the two passes needed to adopt.
- The 13 removed host waits: no visible change (29.1 → 29.4 min, noise).
- Speed 5: the game clamps it to 4 (`TimeScaleIndex=4 (requested 5, clamped by the game) timeScale=8`), marathon 248 s vs 254 s. Nothing to gain; speed 4 is the maximum.
## Round 8 (Jan 2): wait-days and barriers

Inputs: Round 7's table, `claude/pc-logs-0.14.92` (runs 368 suite and random-long are current scenarios; the other runs there are older
builds), and the 0.14.94 PC turn (merged batch 26.7 min, default 29.4 min; the game clamps speed 5 to 4, so Round 7's "speed 5" item is void).

### A) wait-days: no time-jump step (not worth it, and not equivalent)

Round 7's "wait-days 452 s" is 390 s of **coop-marathon** (26 x `wait-days 15`, 15 s each plus two 35 s clock stalls of the old 20 s
dialogue threshold, fixed since), which is not in the default or merged batch. A game day is `SecondsPerDay` = 4 game s, so at speed 3/4
(timeScale 4) every `wait-days N` takes N real s. Per batch:

| scenario | wait-days steps (days) | wall s | waits for |
|---|---|---|---|
| smoke-solo | 1 (3) | ~3 | patient flow, solo sim running |
| coop-suite | features 1+2, two 2, lifecycle 1+1 (7) | ~14 | patients arriving before compares; lifecycle: time passing across a reconnect |
| coop-systems | 2, 1, 1 (4) | ~5 | patients; epidemic running (host answers the notice inside the wait); earthquake damage |
| coop-events | 2 + 8 x 1 + 2 (12) | ~12 | queues filling; each challenge running a day; letters appearing |
| coop-pairs, random, random-long, gaps | 2, 1, 1, 1 | ~5 | patients before the first compare |
| coop-dlc, career | 1+1, 2 | ~4 | patients; career: the client's open message answered before the host's wait would default it |
| coop-soak | 10 x 3 (30) | ~30 | the soak itself: sim over time, compared every 3 days |
| **batch** | ~65 game days | **~75 s** | |

Every wait needs the *world* to run (patients arriving and queuing, challenges progressing, soak drift), not a calendar event. The game has
no debug day-skip (no SkipDay/Advance in the decompile); `TimelineManager.Update(seconds)` moves only the calendar and fires
`OnTimelineUpdated` (daily/monthly logic; the client already uses it to catch up, `GameBridge.AdvanceClock`, so a host jump would
propagate). But patients, staff and challenges run on `Level.Update` deltas, so a calendar jump would fire salaries/month ends without the
world time the tests wait for, and would skip exactly what the soak checks. At ~1 s per game day the best case saving is a few seconds per
step. **No change.** (Monthly/yearly paths are covered by the marathon and coop-gaps, which run real days.)

### B) barriers

From run 368 (both copies' `barrier` and neighbouring step times):

- **coop-random-long settle compare chased the host.** After `barrier rN-settle` the client runs its `expect-same-digest` while the host
  goes straight into its next `random-actions` round, so the client's digest chases a moving host (14.5 s and 20.0 s in rounds 9 and 10,
  1-6 s in others) and its own round starts that much later; the host's `barrier rN` then waits for it (17-21 s in r1, r7, r9, r10). Per
  round: before = host round + host barrier wait; after = ~1 s compare + max(host round, client round). Summed over the 12 rounds of
  run 368: **~43 s saved**, and the compare is against a still host (less flaky on a bad link). coop-random gets the same barrier (its
  compares were 0.3-0.7 s, so ~0 s either way; consistency). coop-career's single random block is unchanged.
- **coop-joinedge post-action waits.** `[host] wait-seconds 3` before `barrier accepted/dropped/placed`, then `expect-no-resync`,
  then the digest. Now no wait, and the client compares first (the host's digest is fresh per ask, so a match means the client applied the
  accept/drop/place; a replay failure counts in `replayFailures` at apply time and a resync would have happened by then), then
  `expect-no-resync`. ~2.5 s net each (the compare itself takes ~0.3-1 s).
- **coop-joinedge hold waits 3 → 1 s** after `edit-room start`, `pick-up-staff`, `hire-hold`: the client leaves right after and rejoins
  from a fresh save, so the hold need not reach it first (the test is the snapshot and replay across the rejoin). 2 s each.
  Kept: the 3 s after the rejoin and before the host's accept/drop/place (join settling; Round 6 trial list), the resynced section's
  3 s waits (no barrier between the host's hold and the client's resync: the waits order them), and the 3 s after the client's
  `pick-up-item` (the hold must reach the host before the client resyncs: that is the race under test).
- Looked at and kept: client request steps that take 4-6 s while the host idles at the barrier (client-actions `place-item Reception`
  placement search, `refuse1/2`, lifecycle quickload/sandbox-apply refusals): the host has nothing independent to do there; the
  features `setup` barrier (the client waits for the host's build); systems `vaccinated` (the host's epidemic wait, now 2.5 s dialogue
  handling). No barrier found that guards nothing: each either orders a leave/rejoin or resync, or precedes a client compare of the
  host's last action.

### Changes

| change | where | saving (estimate) |
|---|---|---|
| `barrier rN-checked` after each settle compare | `tests/scenarios/coop-random-long.txt` (12), `coop-random.txt` (6) | ~43 s per random-long run, ~0 for coop-random (**PC: ~0 s; corrected in the Sweep 59 follow-up below**) |
| no host wait before `accepted/dropped/placed`; client compares, then checks resyncs | `tests/scenarios/coop-joinedge.txt` | ~7 s (coop-suite) |
| hold waits 3 → 1 s (3 places) | `tests/scenarios/coop-joinedge.txt` | ~6 s (coop-suite) |
| **total** | | **~55 s per batch** (more on bad link) |

### Needs a PC trial

- coop-random-long: `rN-checked` barriers take ~1 s each and the settle compares stay under ~2 s; `TIMING end` drops by ~40 s from
  run 368's 317 s; random failures unchanged.
- coop-suite (joinedge part): `accepted/dropped/placed` compares pass and `expect-no-resync` stays 0 on both links; `edited1/held/held3`
  rejoins still sync the held room/staff/hire (0 resyncs, no duplicate hire).
- Round 7 list still open (`-Merged` as default, polls instead of deferred-effect waits, joinedge 3 s after rejoin, runner cost outside
  the log).
- Second `-Merged` trial (Jan 2): 26.3 min, 11/11; coop-suite2 alone on bad-link 4.95 min, 0 resyncs. **Adopted**: the whole batch now uses coop-suite2 by default; `-Separate` gives the old five boots, and `-Scenarios`/`-Changed` picks of a member still run that scenario alone (add `-Merged` to force suite2).

### Round 8 follow-up (Sweep 59): the barrier estimate was wrong

PC result: random-long `TIMING end` 269.9 s on 0.14.95 (with `rN-checked`) against 269.6 s on 0.14.94, so **no saving**. No 0.14.95
random-long logs were uploaded (`claude/pc-logs-0.14.95` has only run 376 coop-gaps), so this rechecks the model on run 368. Per round:
host round H, client compare C, client round K. Before: max(H, C+K). After: ~1 + max(H, K).

| round | H | K | C | saving |
|---|---|---|---|---|
| r1-r4, r10, r12 | 6.7-11.1 | 7.8-22.9 | 0-1.7 | -1.0 to +0.7 each |
| r5, r6, r7, r11 | 8.5-31.4 | 11.3-39.1 | 2.4-5.9 | +1.4 to +4.9 |
| r8 | 6.3 | 6.2 | 14.5 (included a resync) | +13.4 |
| r9 | 14.2 | 20.2 | 20.0 (chased the host) | +19.0 |

The sum is ~42 s, but 32 s of it is r8+r9. The estimate took one unlucky run as typical. In a run whose compares are short (0.14.94 was
already 47 s faster than run 368 without the barrier), the barrier costs about 1 s a round and saves about as much, which matches the
PC result. Client round times (6-39 s) vary far more than the saving. **Corrected estimate: ~0 s on average, up to ~30 s when compares
chase.** The barrier stays because it compares against a host that is not moving (steadier on bad link).

Real cut (no coverage lost): each round's cleanup took ~2 s in series: `edit-room GPOffice cancel` held 1.0 s, then `[host] wait-seconds 1`
before `rN-settle`. Now `edit-room ... cancel settle=0.2` (new option; default stays 1 s for the other scenarios) and no wait. The
settle compare polls until it matches (timeout 90 s, `paused` key included), so the wait added nothing. Estimate: ~1.8 s x 12 = **~20 s
per random-long run**, ~10 s for coop-random. Needs a PC trial: `TIMING end` below the 0.14.95 run with the same random pass/fail counts.
