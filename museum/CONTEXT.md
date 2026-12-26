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
  `museum/tools/patchcheck.sh`, repo `tools/test.sh` (Core). CI: "Core tests (mono)" + "Core as the Museum plugin builds it".
- PC (Hospital and Museum take turns; never both): `museum\scripts\run-autotest.ps1 -Scenario smoke-solo -Names A -Deploy -Trace`,
  then `-Scenario coop-two -Names A,B -Deploy`. No screen control, muted, low settings. Crash hunting: `-Trace`, `-Skip`, `-Only`.
- Scenarios: `museum/tests/scenarios/*.txt`; step table in `AUTOTEST.md`. One boot per run: `coop-suite` and `coop-systems` include the others; `tools/pick-scenarios.sh --game museum` (map `museum/tools/scenario-map.txt`) orders affected first, soak last; `museum\scripts\run-scenarios.ps1 -Changed` runs the list and stops at the first failure (not yet run on the PC); long waits run at speed 3.

## Status (update after each PC run)
- Runs on PC: loader, two copies, late patching, co-op window, hands-free bot through the sandbox menu. A museum loads and
  runs with only part of the hooks (bisect run 4). The load crash (native, exit -36863) is in one of 17 patch classes:
  Staff_TrainB, Staff_TrainCancel, Staff_ZoneDestroyedScope, Staff_ZoneHireScope, Sys_AddObjective, Sys_Adopt*, Sys_EventStart/Stop,
  Sys_Inspection, Sys_LevelLoad, Sys_PermanentInspection, Sys_TickPump, Sys_TourBreak, Sys_TourDown (list in `AUTOTEST.md`).
  Next: halve those 17 (keep the base 6 on), then smoke-solo with the culprit fixed, then coop-two. Run notes: `AUTOTEST.md`.
- Crash 1 = Sys_AddObjective (ref Nullable param), confirmed. Hooks on methods with Il2CppSystem.Nullable params are refused
  at run time (PatchGuard) and flagged NULLABLE by patchcheck. If a load still crashes: bisect with -Skip halves.
- Crash 2 = Eco_CampaignRoomScope (16-byte stub). Crash 3: the host dies about a minute after it starts hosting (no client
  needed?): reproduce with `run-autotest -Names A -AsHost -Scenario host-idle -Trace`.
- Round 5: solo and host-idle pass with all hooks; coop-two host dies at its first QuickSave when the client copy starts.
  Next: host-idle (focus loss + quicksave), then coop-two -NoSteam.
- The GameTime.Init hook never fired live; `MuseumBridge.Time` now falls back to the level's LevelAnalyticsManager._gameTime.
- Hooks with small structs by value are suspect: `patchcheck.sh` lists them as STRUCTARG. Gap sweeps: `GAPS.md`.
- Untested paths ranked by run-break risk (Creative-only maps, applicant pool, expeditions, long-play progress, ...): `GAPS.md` U1-U8.
- Joins (rounds 9-11): host survives; SaveRepairedLevel only queues an async save (a Task that needs the main thread), so
  the host snapshot is two-step: first request starts the save and answers "retry", the next takes the finished scratch
  file. The game writes it as `coopsnap-host` in its own slot folder (a file outside its save root never got written,
  round 12); the host deletes it after reading. Next: coop-two to confirm the client loads it.
- Repo practice: small PRs, auto-merge when both CI checks pass, assign davidpryan.

## Docs
`README.md` (findings, design, live test notes), `AUTOTEST.md` (harness), `GAPS.md` (code sweep), `tools/README-cloud-build.md`.
