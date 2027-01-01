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
- `wait-seconds 20` in coop-events (gp2): no digest key counts queued patients; a `queued` count key + `wait-until` would save up to ~20 s per events run.
- gaps `wait-seconds 10/15` after kill-patient / break-item: they wait for game-time effects (death, explosion) that a digest poll would miss.
- Per-boot level load (~10 s after LoadAsync) and client join (~31 s): only fewer boots help; coop-suite already merges seven scenarios on one boot.
