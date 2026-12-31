# Context summary (read this first)

A short map of the project for people and agents. Read this instead of re-reading the big docs or source files; open a specific file only when the task needs its details. Keep this file under about 150 lines and update it when a fact here changes.

## How to work efficiently

- Start from this file and the doc it points to for your area. Search (`grep -rn`) for the symbol you need and read only that range (`sed -n 'A,Bp'`), not whole files.
- Don't re-read a file you already read in this session unless it changed. Write down what you learned in your notes or a doc, and reuse that.
- Long runs and reviews: keep a running summary (findings, decisions, open items) in a doc such as `docs/GAPS-REVIEW.md` or the PR body, and build on it next time rather than starting over.
- Subagents: give them a narrow brief that names the files and the facts they need from here. Use a cheaper model (sonnet) for routine fixes, sweeps and scenario edits. Ask for a short result, not file dumps.
- Test runs: read the summary lines (`PASS`/`FAIL`, `BRIDGE digest`, resync counts) with grep; never paste whole logs.
- Re-run only what failed while fixing; run the full suite once before a release.

## Layout

| Path | What |
|---|---|
| `src/Core/` | Game-free logic: net, decisions, digests, contract (`Coop/Contract.cs` ActionKind, append-only, sent by name), lifecycle/clock (`Coop/Lifecycle.cs`), item rules (`ItemCond.cs`). Also built into the Museum plugin (.NET). |
| `src/Shared/` | Game-free co-op layer shared by the IL2CPP games (Campus now, Museum next): `GameRunner` (session lifecycle, TCP/Steam, reconnects), `CoopCfgBase` (coop.cfg), `CoopWindowModel` (F8 window rows/clicks/hotkeys), `CoopLog`, `GameWords`. A game adds a bridge link (`IGameLink`), a port (`IGamePort`) and an IMGUI drawer. Tested by `campus/tools/test.sh`; built in CI by `tools/ci/CoreNet6.csproj`. |
| `src/Mod/` | Hospital mod (UMM + Harmony, Mono). `Bridge/` game hooks and apply code, `Bridge/Sim/` sim gates and digests, `Bridge/Edit/` actions, `Bot/` scripted test bot, `Testing/` autotest + LowMemory/mute, `CoopUi.cs` window. |
| `tests/` | Game-free test suites (`tools/test.sh`). `tests/scenarios/*.txt` bot scenarios, embedded in the DLL. |
| `hooks/` | Hook inventory per game version (`hooks-1.30.0.txt`). |
| `tools/` | build, test, version, package, hook inventory; `tools/windows/*.ps1` PC scripts. |
| `museum/`, `campus/` | Other games (Museum is its own thread; see `museum/README.md`). |

## Design in one paragraph

Host-authoritative. Every copy runs the full game; the host is the truth. Client actions become requests (ActionKind) that the host applies (`Actions.cs`) and broadcasts. Sim outcomes (patients, illnesses, events, spawns) are host decisions on one ordered channel (SimGate; keys like `ispawn`, `pspawn`, `horde`, `pest`). HostState mirrors balance, date, speed, pause, kudosh. Copies compare digests; 3 mismatches trigger a resync (save stream). A manual Resync button exists. ClockSync holds, advances or jumps a client's calendar to the host's. Clients can't load, restart or launch maps (ClientLoadGuard). More: `docs/BRIDGE.md`, `docs/SESSION.md`, `docs/LIFECYCLE.md`, `docs/CORE.md`.

## Gotchas learned the hard way

- Mono inlines methods under ~20 bytes of IL: don't hook tiny methods.
- Save loads set HasBeenPurchased on every item. Item digests use the definition-based rule (`ItemRules.CountsInDigest`: not clutter, cost > 0, not SpawnItem-spawned).
- `GameDate` `==` can throw on null: use `ReferenceEquals`. Cumulative stats have no StartGameDate.
- Components like MaintenanceLevel are added lazily: check for null before treating a request as stale.
- Abstract definitions (e.g. MarketingCampaignDefinition) need a concrete lookup.

## Commands

- Build: `tools/build-mod.sh <TPH_Data/Managed>` (in the cloud: `/mnt/user-data/uploads/TPH/TPH_Data/Managed`, copy at `/mnt/project-files/.ref/tph-1.30.0-managed/`).
- Test: `tools/test.sh` (game-free suites + reflect-check). Internet tier (stalls, dead links, shared upload, far-away/mobile/slow-upload profiles, UPnP) and big-save joins (`BigJoin`, `COOP_BIGJOIN_MB`): `docs/INTERNET.md`. Host security (password, limits, fuzzing): `docs/SECURITY.md`.
- Hooks: `tools/hook-inventory/run.sh <Managed> bin/TwoPointCoop.dll`, then rename the `game` line to `1.30.0` into `hooks/hooks-1.30.0.txt`.
- After a game update: `tools/fingerprint/run.sh check|suggest|make <Managed>` (fingerprints in `hooks/fingerprints-1.30.0.txt`), see `docs/RELEASING.md`.
- Version: `tools/version.sh set hospital X.Y.Z` plus a `## Hospital X.Y.Z (date)` CHANGELOG entry (CI runs `--check`).
- Package: `tools/package.sh hospital` (output `dist/`). Release steps: `docs/RELEASING.md`.
- CI: "Core tests (mono)" and "Core as the Museum plugin builds it (.NET)". Merge when both pass.
- Museum scenarios: `python3 museum/scripts/scenario_lint.py` before any PC run (CI job "Museum scenario lint"; verbs, act names, includes, per-role barrier order).

## Gap sweeps (Hospital)

- Decompile in the cloud: `apt-get install dotnet-sdk-8.0`, `dotnet tool install -g ilspycmd --version 8.2.0.7535`, then `DOTNET_ROLL_FORWARD=Major ilspycmd -p -o /tmp/tphsrc /mnt/project-files/.ref/tph-1.30.0-managed/Assembly-CSharp.dll -r /mnt/project-files/.ref/tph-1.30.0-managed`. Harmony for the mod build: copy `/mnt/project-files/.ref/local/` to `local/`. Never commit game code.
- Status table of every gap (R1-R8, N1-N9, review fixes): `docs/GAPS-REVIEW.md`. Decisions added by the sweep: `pspawn`, `horde`, `ttunnel`, `rpick` (tagged by reward key), `pest`, `tdrop`; frame prop `rdy`; `icond` carries upgrade levels; digest keys `world.itemhash/research/plots/loans`, `people.salaries` (items use `SimItems.Counted`, same as the counts).
- Watch in PC runs: false resyncs from the new digest keys, `AwardsHold` timeouts (log "awards"), `pspawn` retries, `ClientLoadGuard` refusals.
- Parallel fix workers: separate clones (`git clone` the local repo to `/home/claude/wt-x`); Agent worktree isolation is not available.

## PC testing (BIG-DIPPER)

- Real game at `F:\TPH`: never modify it or the owner's saves. Test copies `F:\tph-coop-test\A` and `B` only (4-player stays in the simulator).
- Scripts: `tools/windows/run-autotest.ps1` (mutes both copies unless `-Sound`), `launch-two.ps1`. Use `-Port 7787` (Kingmaker holds 7777). `-Net bad-link` simulates a poor internet link in real game runs. Stop only pids we started; run `check-owner-untouched -Compare` after.
- Probe builds go on the `probe-build` branch (`dist/` force-added) for the PC to pull.
- Hospital and Museum take turns on the PC for game tests; bug fixing continues in the cloud at all times.
- Scenarios: smoke-solo, coop-two/three/four, coop-client-actions, coop-features, coop-contest, coop-joinedge, coop-lifecycle, coop-ux, coop-systems, coop-events, coop-pairs, coop-random, coop-soak, coop-marathon (26 x 15 days), coop-gaps (Sweep 16 paths: yearly review on, bankruptcy, explosions, course/research completion, deaths, auto-promotion), coop-dlc (electricity panel everywhere; DLC paths skip without the DLC). Neither has run on the PC yet. **coop-suite** runs features, contest, client-actions, two, joinedge, ux and lifecycle bodies on one boot (~5-6 min); run it first. coop-three uses copy C too.
- Test speed: `-FailFastSeconds 20`, `GapSeconds 10`, `include`/`section body` in scenarios, `[N s]` per step plus a TIMING line, bot hires pull the applicant timer in, `[host] fill-applicants <Type> [n]` before a client's hire/reject. Per-boot cost left: level load ~37 s, client join ~31 s. Order: `tools/pick-scenarios.sh` (or `tools/windows/run-scenarios.ps1 -Changed`) maps the git diff (`tools/scenario-map.txt`) to scenarios, affected first, coop-marathon last; run-scenarios stops at the first failing scenario (`-ContinueOnFail` to override). Game speed: the UI stops at index 2 (`ReleaseMaxTimeScaleIndex`), the bot's `speed 3` (4x) is the top proven for long waits (soak, marathon, features/two/lifecycle waits); the setter allows up to 6 (64x) and clients mirror the index via HostState, but 8x+ is untried on the PC (sim steps per frame, digest/stream timing), so it is not used. Core simulator tests cover the lagged goodbye (wrapper dispose) and single refusal toast.
- Agents never handle passwords; never commit game code or DLLs.

## Status (update on each release)

- Hospital 0.12.4 passed the full PC batch (Dec 11): coop-marathon ran to day 402 with 0 fails, 0 desyncs, 0 resyncs; coop-features over `-Net bad-link` 0 fails. Since 0.10.9: item drift (0.11.1), mute (0.11.2), decompile-sweep gaps (0.12.0), desync report / update check / netsim (0.12.2), unattended input guard (0.12.3), staff-challenge answers and staff-job digest (0.12.4).
- 0.13.0: internet play (dead-link silence limit 30 s, load limit counts from the end of the save transfer, dual-stack IPv6, UPnP port forwarding with CGNAT advice). Player guide `docs/players/HOSTING.md`.
- 0.12.5–0.14.4 on the PC (Dec 11): coop-ux (desync report writes both CoopReports folders, manual resync ~3 s), second marathon to day 398 with 0 fails, coop-lifecycle all PASS (leave/rejoin, kill-link reconnect, host quickload with client following, client quickload refused). coop-joinedge: join during a blueprint edit or a held hire syncs clean (0.14.2/0.14.3 fixes); 0.14.4 run had 0 desyncs, one bot-digest FAIL fixed in 0.14.5 (bot rooms/items keys now count a room in blueprint edit). 0.14.6 (sweep 6: six more AllRooms walks use SyncedRooms) ran coop-joinedge with 0 fails, 0 desyncs. Sweep 7 (held hire / carried staff / moved item): no gaps.
- 0.14.8–0.14.20 (Dec 11 evening): PC loop found and fixed a needless RoomSetting resync (0.14.13), vomit/clutter NetId mismatch on join during edit (0.14.14), false staff desync while a fired doctor walks out (0.14.16), and a client-rejected applicant left in the client's pool (0.14.20; host emitters gated by `Active` are silent inside Apply, see GAPS-REVIEW S13-2). 0.14.20 coop-suite PASS 375 s, 0 unscripted desyncs.
- 0.14.21–0.14.32 (Dec 11-12): on the PC, every scenario passes on a normal link and over `-Net bad-link`, with 0 unscripted desyncs. That covers suite (~265 s), systems, events, pairs, random (300 actions), marathon (day 401, 8.5 min) and three-copy runs. Fixes in this range: a lost goodbye on a bad link (the runner disposed the inner transport, not the NetSim wrapper; 0.14.28), a client's rejected applicant that stayed (Apply-silent emitter, S13-2), in-flight item moves counted in digests (S13-3), "Keep playing solo" for a client after the host quits (0.14.29), a client banner when the host's popup freezes the game (0.14.30), host bot placements that now honour edit locks, three rounds of feed wording, and the host's test quit waiting for slow clients' last barrier (0.14.32).
- 0.14.39–0.14.55 (Dec 13-15): career levels (welcome popups closed on every copy, "lsmsg"; first client ObjectiveAccept), plus coop-random-long fixes for: late room numbering (host announces rooms it numbers, "roomid"), BuildRoom on a plot still being built on the client, fired staff put on courses or breaks (host clicks now refused too), items sold while a client moves them, and needless reloads for refusals of removed targets. A staff mismatch now logs both copies' rosters ("diff detail"). random-actions counts host refusals as "refused". 0.14.54: coop-random-long passed on both links with 0 resyncs; 0.14.55 sweep (suite normal and bad, features, events, plots, career-hostfirst) all passed.
- 0.14.56–0.14.61 (Dec 15): coop-races (client move or room change against a host sell or delete), with labels for lost races; a client resignation desync fixed (the resignation objective is now keyed by staff id); in-place moves are no longer refused with "Invalid start location(s)" (an item put back where it stood is accepted, angles compared modulo 360); expect-same-digest accepts a client holding its calendar one day ahead. PC: 0.14.60 coop-races (both links), random-long (bad link) and the sweep passed with 0 resyncs; 0.14.61 suite on the bad link passed (run 247).
- Museum (Dec 16, PRs 274-293): museum-all runs to AUTOTEST DONE on both copies for the first time (run AM2, ~38 min, A 312/14, B 446/27, no crash). Fixed on the way: rooms built from a plan (entity, visual, move by anchor), delete after a delayed close, and silent native deaths (-36863, no dump) from item/room ops on the wrong kind of target: every op that calls a game helper or SetComponentData now checks the component first (`UiActions.Has<T>`). Each applied op is traced to the flushed autotest log ("[coop] apply ..."). Short bisect scenario: `gaps-fuzz`. Open: hire stalls (n.staff cap?), n.staff/n.items drift and resync loops, sum.salary, ev.* digest keys the host lacks, ev.auction, n.loans. Details: museum/AUTOTEST.md rounds 19u-19ak.
- Museum test loop (Dec 31): `museum-all-hold` (suites then hold) + `rerun-failed.ps1` (queues only failed scenarios into held copies) + `queue-scenario.ps1 -Scenario museum-all -Section finale`; queue-scenario fixed (Get-Last was undefined) and stops on an exited copy; `run-autotest.ps1 -FreshScenarios`. All untested live. museum/AUTOTEST.md "Many batches on one launch".
- Museum (Dec 16, PRs 294-306): hire races, item repair (`items.list` after each load and on n.items drift), salaries in host state, deferred remote hire.place (fixed the run AQ host crash), refused/already-leaving fires. Run AT: 19 min, A 322/4, B 467/6, 3 resyncs. U2 applicant-pool scenario `applicants` (force applicants-remove/clear/refill, digest keys n.applicants, applicants). Rounds 19al-19ar.
- Sweep 17 (Dec 18): "slow.*" digest keys (Core `SlowKeys`): state each copy changes on its own clock (level objectives, finished courses) resyncs only after a 30 s lasting difference; muted for the session if a resync did not end it.
- Open: Steam path untested between two real accounts; update check not yet tried in game; a client's ChallengeSchedule retries Play daily (skipped, no RNG used; harmless).
- Player docs: `README.md` (overview), `docs/players/{HOSPITAL,MUSEUM,KNOWN-ISSUES,TROUBLESHOOTING}.md`; installers `tools/windows/install-player.ps1` (Hospital, UMM) and `install-bepinex-player.ps1` (Museum/Campus, BepInEx; shipped in the Museum zip).
- Steam friends co-op for all games: `docs/STEAM.md` (Museum/Campus use the callback-free flat-API backend; tested on a simulated Steam only).
- Mac (Dec 26): **never run on a real Mac.** Hospital has a Mac package (`mac/src` = BepInEx 5 plugin that starts the mod plus a small stand-in for UMM, so TwoPointCoop.dll is the same file on both systems; `packaging/mac` = installer, launcher app, uninstaller; `tests/mac/install-test.sh` runs on a macOS CI runner with a pretend game). Unchecked: the mod's patches under BepInEx's HarmonyX 2.9 (all prefixes run there even after one returns false), the Mac build being 1.30.0, and whether `SteamAppId` stops the Steam relaunch (fallback: Launch Options). Museum: BepInEx be.793 does not work on macOS as released, so `tools/build-mac-bepinex.sh` builds it with our fixes (`mac/bepinex`: finds the files inside the app, tells macOS from Linux; `mac/dobby`: hooks take effect under Rosetta, and the hook library no longer maps over memory in use, which crashed the game). CI builds it on macOS (artifact `mac-museum-loader`) and loads a plugin in a pretend IL2CPP game (`tests/mac/museum-loader-test.sh`). The installer sets up both games (`tools/package.sh mac`). Unchecked for Museum: a real Mac copy (interop generation, that it has an Intel build, the mod's hooks, the version text at join); no Steam invites on Mac, only addresses.
- Living docs: `docs/GAPS-REVIEW.md` (gap sweeps), `docs/FEATURES.md` (what syncs), `CHANGELOG.md`.
- Coverage: `docs/COVERAGE-MAP.md` (generated by `tools/coverage-map.py`, add `--logs` with PC logs to mark what the host really applied). coop-events, coop-pairs and coop-random pass on the PC (0.14.38, both links, 0 desyncs); every in-scenario action has been applied by the host in a PC log except KudoshUnlock (sandbox unlocks everything) and ObjectiveAccept (no offers in a young sandbox). The map also lists the host decision domains; the bot turns off the yearly review, bankruptcy and tutorials in every run (coop-gaps turns them back on): ranked list T1-T12 in `docs/GAPS-REVIEW.md` (Sweep 16); coop-gaps, coop-career, coop-events (raccoons) and coop-dlc now force every host decision domain. The DLC paths run only on copies that have the DLC. Logs: `pc-logs` branch, `runs/<scenario>/Player-A.log`.
