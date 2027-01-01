# Museum co-op: start here (context summary)

Read this first instead of re-reading the code. Keep it short and current: update it in the same PR as any change that
makes a line here wrong. Details live in the linked docs; open those only for the part you need.

## What it is
BepInEx 6 IL2CPP plugin (`museum/src`, `TpmCoop.dll`) for Two Point Museum build 12.1.249096 (Unity 6, Denuvo). Shares the
game-free session code `src/Core` with the Hospital mod (compiled in as source). Host-authoritative: the host's player actions
run natively and are sent as done; a client's actions are intercepted by Harmony prefixes and sent as requests; the host
replays/approves. Join = host streams its level save, client loads it (`Join/`).

## Where things are
| Area | Files | Notes |
|---|---|---|
| Boot, patching | `Plugin.cs`, `Patches.cs` | Only the `GameApp.Update` pump is patched in Load; everything else after 90 frames (early patching crashed in `SaveSystem..cctor`). Each patch class applied alone and logged first. |
| Session | `Runner.cs`, `CoopCfg.cs` | Per-frame `Runner.Tick` from the pump. coop.cfg next to TPM.exe; port 7787. TCP or Steam friends (`Runner.Steam`, a `SteamCoopLink` over the game's steam_api64; see `docs/STEAM.md`). |
| Bridge | `MuseumBridge.cs` | Gate/Apply, digest (stream-ordered only: `ticket n.*`; never host-mirrored values), entity sync hooks. |
| Actions | `Actions/*.cs` | One file per area; ops by name via `ActionRegistry` (`ActionKind.GameSpecific`, `Args["op"]`). |
| Ids | `Ids/GameIds.cs` | Host stamps `NextLevelID`; client-only ids from 2^40. |
| Join/saves | `Join/` | `JoinFlow` (client needs a career save), `Snapshot`, `SaveGuard` (saves blocked while in the host's museum). |
| Guests | `Sync/` | Host spawns; clients replay group spawns under the host's seed. |
| UI | `Ui/` | No ClassInjector: draws from an existing game OnGUI; F8 hotkeys. |
| Test bot | `Testing/` | `autotest=` scenarios, `PatchGuard`, `PatchTrace`, `Unattended` (sandbox/career by code, mute). |
| PC scripts | `museum/scripts` | `run-autotest.ps1` etc. See `AUTOTEST.md`. |
| Cloud tools | `museum/tools` | `cloud-setup.sh` (interop from game files), `patchcheck.sh`, `xrefdump`, `annot`. |
| Mac loader | `tools/build-mac-bepinex.sh`, `mac/bepinex`, `mac/dobby` | be.793 repaired for macOS, built and tested in CI; status in `docs/CONTEXT.md` (Mac). |

## Rules that bit us (do not relearn)
- **Folded native code:** IL2CPP merges identical method bodies; a hook on one runs for all. Run `museum/tools/patchcheck.sh`
  before any PR that adds a patch (exit 1 = shared target not in `patchcheck/allow.txt`). StaffZone.SetDisplayName = 136 setters crashed live test 2.
- No transpilers, no ClassInjector, no custom MonoBehaviours, no delegate conversion. Prefer non-generic outer methods.
- Don't touch types in `Plugin.Load` (static ctors run natively and can crash). Late patching only.
- Interop in the cloud is not unstripped: some UnityEngine setters are missing (use reflection).
- Never commit game files, interop DLLs or game-derived dumps (signatures, xref, annot output).
- Never write to the real install `D:\SteamLibrary\...\Two Point Museum` or the real save folder; test copies only
  (`D:\tpm-coop-test\A|B`, own LocalLow folders `TPM-Coop-Test-A_`/`B_` since make-test-copies).

## Testing
- Cloud: `dotnet build museum/src/TpmCoop.csproj -c Release -p:GameDir=$HOME/tpm-build/GameDir` (after `cloud-setup.sh`),
- Co-op window: after a change in `museum/src/Ui` run `tools/ui-check/run.sh museum` (random clicks without the game; docs/CONTEXT.md).
  `museum/tools/patchcheck.sh`, repo `tools/test.sh` (Core). CI: "Core tests (mono)" + "Core as the Museum plugin builds it".
- PC (Hospital and Museum take turns; never both): `museum\scripts\run-autotest.ps1 -Scenario smoke-solo -Names A -Deploy -Trace`,
  then `-Scenario coop-two -Names A,B -Deploy`. No screen control, muted, low settings. Crash hunting: `-Trace`, `-Skip`, `-Only`.
- Scenarios: `museum/tests/scenarios/*.txt`; step table in `AUTOTEST.md`. One boot per run: `coop-suite` and `coop-systems` include the others; `tools/pick-scenarios.sh --game museum` (map `museum/tools/scenario-map.txt`) orders affected first, soak last; `museum\scripts\run-scenarios.ps1 -Changed` runs the list and stops at the first failure (not yet run on the PC); long waits run at speed 3.

## Status (update after each PC run)
- Runs on the PC: `museum-all` reaches AUTOTEST DONE on both copies without a crash (run AM2, then run AT: 19 min, A 322/4,
  B 467/6, 3 resyncs; pass/fail). Latest rounds and open failures: `docs/CONTEXT.md` (Museum lines) and the end of `AUTOTEST.md`.
- Early load and host crashes are fixed; what they taught: hooks on methods with Il2CppSystem.Nullable params are refused at run
  time (PatchGuard) and flagged NULLABLE by patchcheck; tiny stubs (16 bytes) can't be hooked. Bisect a new load crash with -Skip halves.
- The GameTime.Init hook never fired live; `MuseumBridge.Time` now falls back to the level's LevelAnalyticsManager._gameTime.
- Hooks with small structs by value are suspect: `patchcheck.sh` lists them as STRUCTARG. Gap sweeps: `GAPS.md`.
- Untested paths ranked by run-break risk (Creative-only maps, applicant pool, expeditions, long-play progress, ...): `GAPS.md` U1-U8.
- Joins (rounds 9-11): host survives; SaveRepairedLevel only queues an async save (a Task that needs the main thread), so
  the host snapshot is two-step: first request starts the save and answers "retry", the next takes the finished scratch
  file. The game writes it as `coopsnap-host-<pid>` (batch 36b: per process; the client's copy is `coop-scratch/coopsnap-<pid>`) in its own slot folder (a file outside its save root never got written,
  round 12); the host deletes it after reading.
  Since batch 32b the save also reports the stream position it was captured at (`ISnapshotSeq`), and Core replays the
  ordered entries numbered after it to the joiner, so actions made while the save was written are not lost.
- Dec 31 cloud sweeps 30-38 (PRs 350-378, build-only until the next Museum PC turn): calendar follows the host's date,
  year-end awards host-authoritative (`awards.*`), one refusal toast + 400 ms repeat guard (`ClientRequests`), edit-mode
  locks and tile costs for client room edits, join pause grace 20 s, round BG fixes (room-plan copy spot, sponsor
  replacement, sell pin), quick waits in museum-all (`include ... quick=1`). Drift checks per system: `COVERAGE.md`
  "Drift detection". Still to confirm live: `GAPS.md` "Needs the PC" P1-P16.
- Sweeps 39-41 (PRs 384-386 and the 41a PR): leaving staff not counted, host geometry checks (warn lines "[coop] geometry
  warning"), coaster track colour synced (`track kind=tint`, `draw tint`, digest `track.tint`; its hook is STRUCTARG).
- Repo practice: small PRs, merge when every CI check is green, assign davidpryan.

## Docs
`README.md` (findings, design, live test notes), `AUTOTEST.md` (harness), `GAPS.md` (code sweep), `tools/README-cloud-build.md`.
