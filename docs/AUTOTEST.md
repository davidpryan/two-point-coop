# Autotest: scripted runs with no human at the PC

A Remote Control session on the PC can run the game, play a scripted scenario from code (no mouse, no keyboard, no window control) and collect the logs. The mod's test bot (`src/Mod/Bot`, namespace `TwoPointCoop.Mod.Bot`) reads a text scenario and calls the game's own code directly. Test copies only (`F:\tph-coop-test\A`, `B`), never the real install.

Status: written against the 1.30.0 decompile and compiled; **never run in the game**. Tags: [IL] = read in the decompile, [guess] = inferred. The first PC run will need fixes; the log says exactly which step failed and why.

## Run it

From the repo on the PC (Windows PowerShell 5.1), with Steam running and signed in, the real game closed, test copies made (see TESTING.md) and `check-owner-untouched.ps1 -Record` done once:

```powershell
cd <repo>\tools\windows
.\run-autotest.ps1 -Scenario smoke-solo -Deploy                       # one copy (A), role=solo
.\run-autotest.ps1 -Scenario coop-two -Names A,B -Deploy -TimeoutMinutes 30   # A=host, B=client
.\run-autotest.ps1 -Scenario smoke-solo -DryRun                       # prints what it would do
```

`run-autotest.ps1`: writes `coop.cfg` (`role`, `ip`, `port`, `name`, `autotest=<scenario>`) into each copy, optionally copies `bin\TwoPointCoop.dll` + `Info.json` into `Mods\TwoPointCoop\` (`-Deploy`; build first with `tools/build-mod.sh`), starts the copies windowed (pids in `pids.json`), waits for `AUTOTEST DONE` in `Mods\TwoPointCoop\autotest.log` of every copy or the timeout, runs `stop-two.ps1` (kills only its pids), `check-owner-untouched.ps1 -Compare`, then `collect-results.ps1` into `F:\tph-coop-test\results\<timestamp>\<copy>\` (autotest.log, probe.log, Player.log, coop.cfg, `summary.txt`). Exit code 0 only if every copy reports `fail=0` and the owner files are unchanged.

By hand: put `autotest=smoke-solo` in `<copy>\coop.cfg`, start the copy, read `<copy>\Mods\TwoPointCoop\autotest.log`.

## Log format

`autotest.log` is rewritten at every start. Lines: `[time] STEP n (line L): <text>`, then `PASS|FAIL|SKIP n <text> :: <message>`, `DIGEST key=value ...`, `DEFS ...` (from `dump-defs`), and finally `AUTOTEST DONE pass=N fail=N skip=N`. Everything is also mirrored into `probe.log` with an `AUTOTEST` prefix, next to the probe lines.

## Scenario files

`tests/scenarios/<name>.txt`, embedded in the DLL by `tools/build-mod.sh` as resource `scenario.<name>.txt`. An override file wins: `Mods\TwoPointCoop\scenarios\<name>.txt` or `<game folder>\autotest\<name>.txt` (edit on the PC without rebuilding).

One step per line. `#` starts a comment. Optional `[host]`, `[client]` or `[solo]` first token runs the line only for that role (others log SKIP). Words are space separated, `"quoted text"` allowed. `key=value` words are options; `timeout=<real seconds>` works on every step. A failed `new-sandbox`, `load-level` or `wait-until` aborts the scenario (the rest is SKIP); add `critical=1` to make any step do that, `critical=0` to keep going after a failed one. Other failures keep going.

## Step reference

| Step | Does | Game API | Confidence |
|---|---|---|---|
| `log <text>` | writes text (`%role` is replaced) | none | high |
| `wait-seconds N` | real time wait | `Time.realtimeSinceStartup` | high |
| `wait-days N` | game time: N*24 game hours after the step starts (a day is only 4 game seconds, 2 real s at speed 2; digest key `gamehours`) | `TimelineManager.TotalGameDaysPassed` [IL] | medium (needs the game to run at a speed above pause; foreground not required, `runInBackground` is set) |
| `wait-until <cond> [op value]` | polls. Conditions `in-level`, `main-menu`, `sandbox-ready`, `session` (SKIP), or a digest key with operator, e.g. `wait-until balance >= 5000` | see Ops.cs | medium |
| `new-sandbox [level=<index or LevelConfig id>] [balance=N] [rooms=0\|1] [items=0\|1] [plots=0\|1]` | main menu to a fresh sandbox hospital. Defaults: balance 1000000, all rooms and items unlocked, all plots bought | `App.SetGameMode<GameModeSandbox>()`, `GameMode.LoadAsync(true, 0)` (what `OpeningScreen.StartSandbox` does), then once `MetagameMap.StateMachine.TopState is SandboxStatePlayer`: `new SandboxSettings(App.SandboxSettingsConfig)`, `SandboxSaveManager.SaveSandboxSettings`, `SandboxStatePlayer.LaunchHospital(settings, false, false, true)` (what `SandboxMenu.OnStartGame` does) [IL] | medium-low: never run; the sandbox must be unlocked for the menu button but this path does not need it |
| `load-level <levelId>` | career: main menu to a hospital | `SetGameMode<GameModeCareer>`, `LoadAsync(true,0)`, `Metagame.LevelList.GetLevelConfigByID`, `App.LoadLevel(cfg, null, true, false)` [IL] | low |
| `set-money N` | sets the balance (sandbox only, else SKIP) | `FinanceManager.Balance` setter [IL] | high |
| `build-room <type> <x> <z> <w> <h>` or `build-room <type> auto <w> <h>` | builds a room. `<type>` is a `RoomDefinition.Type` name (`GPOffice`, `Pharmacy`, ...); x,z are grid coordinates; `auto` scans bought plots for the first valid spot | `BuildingLogic.TransitionToNewRoomState(def)`, blueprint `Anchor`/`Tiles`/`SetHospitalMap`, `RoomItem` + `BlueprintFloorPlan.AddItem` for each `RequiredItems` entry (door first, brute-force position until `IsValid`), `TryAcceptRoomChanges()` which reaches `ApplyRoomChanges` [IL] | low-medium: door placement by trial is a guess; failures list which flag was false |
| `place-item <item> <x> <z> <rot>` or `place-item <item> auto [rot]` | places an item in the room or corridor at that grid tile. `<item>` is a name (underscore = space, exact or partial), `DebugTag`, or asset id; `auto` picks a free corridor tile in the hospital (for the reception desk) | mirrors `CursorRoomItem.PlaceItem`: `new RoomItem`, `FloorPlan.AddItem`, `RoomFloorPlanVisual.CreateRoomItems`, `AddToWorld`, `BuildEvents.OnRoomItemPurchased` [IL] | low-medium |
| `sell-item <item>` | sells the first placed item of that definition | `BuildEvents.OnRoomItemSold` then `OnRoomItemDestroy` (as `BuildingLogic`) [IL] | low-medium |
| `fire-staff [type]` | fires the first staff member | `CharacterEvents.OnStaffFired` (handler calls `Staff.Fire`) [IL] | low-medium |
| `hire <Doctor\|Nurse\|Assistant\|Janitor> [room=<RoomType>]` | hires the first applicant in the real pool (waits for one). `Assistant` is the receptionist | `JobApplicantManager.GetJobApplicantPool`, `RemoveApplicant`, `CharacterManager.SpawnStaff`, `CharacterEvents.OnStaffDrop`/`OnStaffHired` (as `Level.SpawnStaffMember`) [IL] | medium-low |
| `speed <idx>` | un-pauses and sets the time scale index (game clamps to its max) | `GameTime.TimeScaleIndex` [IL] | high |
| `pause on\|off` | player pause | `GameTime.IsPausedByUser` [IL] | high |
| `quicksave` | synchronous save into the copy's own save folder | `App.QuickSaveInstantly()` [IL] | medium (SKIP if the mode disallows saving) |
| `expect <key> <op> <value>` | checks a digest value. On a co-op copy it first waits (default 120 s) while the copy is not in a level or its session is not Active (joining, resync load), instead of failing with "not in a level". Keys: `balance day rooms items hospital-items staff patients speed paused`. Ops `= != >= <= > <` | `FinanceManager`, `TimelineManager`, `WorldState.AllRooms`, `CharacterManager` [IL] | high |
| `digest` | logs all keys on one `DIGEST` line (diff host and client logs with it) | | high |
| `dump-defs` | logs sandbox level ids, room types, item names and asset ids, plot sizes. Run once to learn the real ids | `Metagame.RoomDatabase`, `RoomItemDatabase` [IL] | medium |
| `quit` | writes DONE then `Application.Quit()` | | high |
| `wait-session` | host: passes once at least one client is Active (loaded the save, in step); client: passes once it is Active and in the host's level. Fails at once when `CoopRunner.FatalError` is set (port in use, refused by the host, reconnects exhausted). A timeout (default 600 s) names the phase that stalled (`CoopRunner.Phase`: listening / handshake / clients loading; connecting, receiving the save, `join: <step>` of the client's join flow) | `CoopRunner.Session`, `CoopRunner.Phase` | IL |
| `expect-peer N` | at least N players, host included | | IL |
| `expect-same-digest keys=a,b` | Client only (host: SKIP). Sends the host a request over the session's scenario channel (`CoopSession.SendScenario`); the host answers with its stream number and the bot digest values for those keys, read in the same frame. Keys that follow the ordered stream (`rooms`, `items`, `hospital-items`, `staff`) are compared only once the client has applied exactly that number, so the compare is deterministic and takes one round trip when the copies are in step. Host-mirrored keys (`balance`, `day`, `speed`, `paused`, `gamehours`) are compared as they arrive; the step asks again every 0.25 s until all match or it times out (default 30 s; the failure names the keys still different). `patients` is not comparable | | IL |
| `barrier <name> [timeout=s]` | Both copies must reach the barrier (message over the session, repeated every second, answered when the peer arrives later). The host waits for every active client. Use it before a check that needs the peer to be done and before `quit`, so the host never quits while the client still checks. Default 300 s; SKIP on solo | | IL |
| `open-hospital` | raises `HospitalEvents.OnHospitalOpened` like the OpenHospital console command (CharacterManager clears its patient-spawn stop flag and spawns at once). Use it on the host before waiting for patients | `Level.HospitalEvents.OnHospitalOpened` [IL] | medium |

At start the bot sets `Application.runInBackground`, turns off tutorial messages, the yearly review and bankruptcy game over, and speeds up loading fades (`DebugVars` [IL]), so the game does not wait on popups or lose focus.

## Verified vs [IL]-only

Verified: the project builds with 0 errors and the scenario parser and embedded resources work (tested outside the game). Everything that touches the game is [IL]-only: nothing has run in the game yet. Expect first-run fixes in `new-sandbox` (menu state timing), `build-room` (door position search, blueprint tile order) and `hire` (staff placement). Steps that cannot work report `FAIL ... :: <reason>` with the game flags involved, not a silent pass.

## Scenarios

- `smoke-solo`: sandbox, GP office, reception desk and benches in the corridor, hire a doctor and a receptionist, three game days at speed 2, quicksave, pause check, digest expects, quit.
- `coop-two`: host builds a GP office, reception and staff and opens the hospital; the client waits for the session and in-level, then `expect`s and `expect-same-digest`s against the host. Barriers (`joined`, `built`, `days`, `done`) keep the two copies in lock step and stop the host quitting before the client's checks end. Patients are awaited on the host and expected on the client (non-critical).

Patients: a first run saw none in 4 game days and `fire-staff` showed `staff 2 -> 2`. Per the decompile `CharacterManager.SpawnNewPatients` returns while `_stopPatientSpawning` is set (set by `OnHospitalClosed`, cleared by `OnHospitalOpened`; sandbox is not `NeverSpawnPatients`; max 250 patients). Whether the sandbox level script opens the hospital in unattended runs could not be read from code (it is asset data), hence `open-hospital`. A fired member (`Staff.Fire`) stays in `StaffMembers` until it has walked out, hence `wait-until staff <= 1` after `fire-staff`. Both are untested in the game.

## Adding a step

Add the verb in `Steps.Run` (and `DefaultTimeout` if it waits), put the game call in `Ops.cs`, document it above. A step returns `Pending` to be polled again next frame, or `Pass`, `Fail(reason)`, `Skip(reason)`. Keep C# 6 (the build uses mcs `-langversion:6`).

`quit` ends the co-op session first (`CoopRunner.LeaveForQuit`, no reconnect), then calls `TH20.QuitGame.Quit()`. A bare `Application.Quit()` is vetoed by `App.WantsToQuit` (shows the save-before-quit box) unless `QuitGame.applicationQuitCalled` is set or the opening screen is visible.
