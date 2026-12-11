# Autotest: scripted runs with no human at the PC

A Remote Control session on the PC can run the game, play a scripted scenario from code (no mouse, no keyboard, no window control) and collect the logs. The mod's test bot (`src/Mod/Bot`, namespace `TwoPointCoop.Mod.Bot`) reads a text scenario and calls the game's own code directly. Test copies only (`F:\tph-coop-test\A`, `B`), never the real install.

Status: `coop-four` (host + 3 clients, `edit-room`, `expect=either`) is also written against the decompile and never run in the game. `coop-features` and `coop-soak` and every step in "Action steps for the newer co-op actions" are written against the decompile and compiled, never run in the game. The single-copy and two-copy host-acts scenarios (`smoke-solo`, `coop-two`) have run in the game. The client-request steps, `coop-client-actions`, `coop-three` and the three-copy barrier are written against the decompile and compiled, **never run in the game**. Tags: [IL] = read in the decompile, [guess] = inferred. The first PC run will need fixes; the log says exactly which step failed and why.


Before a PC run, `python3 tools/scenario-lint.py` (also run by `tools/test.sh` and CI) checks every scenario: unknown steps, options no step reads (typos such as `timout=`), bad `[filter]`s, non-numeric timeouts, and barriers with a filter or without a name.

## Run it

From the repo on the PC (Windows PowerShell 5.1), with Steam running and signed in, the real game closed, test copies made (see TESTING.md) and `check-owner-untouched.ps1 -Record` done once:

```powershell
cd <repo>\tools\windows
.\run-autotest.ps1 -Scenario smoke-solo -Deploy                       # one copy (A), role=solo
.\run-autotest.ps1 -Scenario coop-two -Names A,B -Deploy -TimeoutMinutes 30   # A=host, B=client
.\run-autotest.ps1 -Scenario coop-client-actions -Names A,B -Deploy -TimeoutMinutes 30 -Port 7787   # the CLIENT does the actions
.\run-autotest.ps1 -Scenario coop-three -Names A,B,C -Deploy -TimeoutMinutes 45 -Port 7787          # A=host, B and C=clients
.\run-autotest.ps1 -Scenario coop-features -Names A,B -Deploy -TimeoutMinutes 60 -Port 7787      # the CLIENT does ~60 new actions, digest compare after each
.\run-autotest.ps1 -Scenario coop-soak -Names A,B -Deploy -TimeoutMinutes 40 -Port 7787          # 30 game days at speed 3, digest every 3 days, no-resync check
.\run-autotest.ps1 -Scenario coop-ux -Names A,B -Port 7787 -TimeoutMinutes 30                   # "Report a desync" bundle on both copies, host and client manual Resync (steps report-desync, expect-report, manual-resync); written against the decompile, never run in the game
.\run-autotest.ps1 -Scenario coop-lifecycle -Names A,B -Port 7787 -TimeoutMinutes 40                 # session lifecycle: client leave and rejoin, host quicksave then quickload (client follows), client saves untouched, killed link, ClientLoadGuard refusals; steps leave-session, join-host, kill-link, wait-clients, wait-reload, quickload, saves-mark, expect-saves-unchanged; written against the decompile, never run in the game
.\run-autotest.ps1 -Scenario coop-joinedge -Names A,B -Port 7787 -TimeoutMinutes 30                  # join/resync edge cases of gap sweep 5: room held in blueprint edit, staff member on the cursor, new hire on the cursor, each across a client rejoin (and a resync); steps edit-room (mode=blueprint), edit-room-accept, pick-up-staff, drop-staff, hire-hold, hire-place; plus a client resync while it moves an item, then the host moves that item (pick-up-item, move-item, sweep 9b); written against the decompile, never run in the game
.\run-autotest.ps1 -Scenario smoke-solo -DryRun                       # prints what it would do
```

Unattended input: by default the copies ignore keyboard and gamepad while the bot runs (`noinput=1` in `coop-test.flag`; `-AllowInput` turns it off). In the 0.11.1 marathon stray pause presses and a pause menu froze the host's clock for good. `wait-days` also closes any menu that pauses time (pause menu, star award, inbox...) after 20 s stuck and logs its name.

Simulated network: add `-Net bad-link` (or `good-wifi`, or numbers `"latency_ms jitter_ms loss_percent [upload_KBps]"`) to put delay, jitter, loss and a capped upload between each copy's session and its real transport. It writes `netsim=` into each test copy's `coop-test.flag` (ignored outside test copies) and the log says `[NetSim] simulated network on: ...`. Example: `.\run-autotest.ps1 -Scenario coop-features -Names A,B -Deploy -Port 7787 -TimeoutMinutes 75 -Net bad-link`.

Four copies: `.\run-autotest.ps1 -Scenario coop-four -Names A,B,C,D -Deploy -Port 7787 -TimeoutMinutes 60 -GapSeconds 40` (host A, clients B, C, D; low-memory profile and a per-copy memory report come with 3 or more copies, see TESTING.md "Fitting 3-4 copies in memory").

`-Names` takes any number of copies (target 4: host + 3 clients). The first name is the host, every other one a client; each copy's `coop.cfg` gets its own `role` and `name`, so a scenario line can address one copy (`[client:B]`). Copies C and D are made once with `make-test-copies.ps1 -Names C,D` and `install-umm.ps1 -Copy C` (see TESTING.md). Starts are `-GapSeconds` apart (10; the client's join retries cover a host still loading), a free port is checked first, and a warning shows when free memory is below about 3.5 GB per copy.

Fail fast: once a copy exits without `AUTOTEST DONE` or finishes with `fail>0`, the other copies are stopped `-FailFastSeconds` later (20; 0 = off) unless they finish first. Before, they sat at a barrier or `wait-session` until its timeout (up to 15 min). The summary says `stopped early`.

`run-autotest.ps1`: writes `coop.cfg` (`role`, `ip`, `port`, `name`, `autotest=<scenario>`) into each copy, optionally copies `bin\TwoPointCoop.dll` + `Info.json` into `Mods\TwoPointCoop\` (`-Deploy`; build first with `tools/build-mod.sh`), starts the copies windowed (pids in `pids.json`), waits for `AUTOTEST DONE` in `Mods\TwoPointCoop\autotest.log` of every copy or the timeout, runs `stop-two.ps1` (kills only its pids), `check-owner-untouched.ps1 -Compare`, then `collect-results.ps1` into `F:\tph-coop-test\results\<timestamp>\<copy>\` (autotest.log, probe.log, Player.log, coop.cfg, `summary.txt`). Exit code 0 only if every copy reports `fail=0` and the owner files are unchanged.

By hand: put `autotest=smoke-solo` in `<copy>\coop.cfg`, start the copy, read `<copy>\Mods\TwoPointCoop\autotest.log`.

## Log format

`autotest.log` is rewritten at every start. Lines: `[time] STEP n (line L): <text>`, then `PASS|FAIL|SKIP n <text> :: <message>`, `DIGEST key=value ...`, `DEFS ...` (from `dump-defs`), and finally `AUTOTEST DONE pass=N fail=N skip=N`. Everything is also mirrored into `probe.log` with an `AUTOTEST` prefix, next to the probe lines.

## Scenario files

`tests/scenarios/<name>.txt`, embedded in the DLL by `tools/build-mod.sh` as resource `scenario.<name>.txt`. An override file wins: `Mods\TwoPointCoop\scenarios\<name>.txt` or `<game folder>\autotest\<name>.txt` (edit on the PC without rebuilding).

One step per line. `#` starts a comment. Optional `[host]`, `[client]` or `[solo]` first token runs the line only for that role (others log SKIP). `[client:B]` (or just `[B]`) runs it only on the copy whose `coop.cfg` name is B (case-insensitive), so with several clients each can act in turn. Words are space separated, `"quoted text"` allowed. `key=value` words are options; `timeout=<real seconds>` works on every step. A failed `new-sandbox`, `load-level` or `wait-until` aborts the scenario (the rest is SKIP); add `critical=1` to make any step do that, `critical=0` to keep going after a failed one. Other failures keep going.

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
| `patient-order treat\|queue` | treat: sends the first synced patient that is not leaving for treatment now; queue: moves the first patient not at the front of a room queue to the front | `GameBridge.RequestPatientOrder` (same gate as `InspectorDataPatient.SendForTreatment` / the queue buttons, src/Mod/Bridge/PatientOrders.cs) [IL] | low-medium |
| `hire <Doctor\|Nurse\|Assistant\|Janitor> [room=<RoomType>]` | hires the first applicant in the real pool (waits for one). `Assistant` is the receptionist | `JobApplicantManager.GetJobApplicantPool`, `RemoveApplicant`, `CharacterManager.SpawnStaff`, `CharacterEvents.OnStaffDrop`/`OnStaffHired` (as `Level.SpawnStaffMember`) [IL] | medium-low |
| `speed <idx>` | un-pauses and sets the time scale index (game clamps to its max) | `GameTime.TimeScaleIndex` [IL] | high |
| `pause on\|off` | player pause | `GameTime.IsPausedByUser` [IL] | high |
| `quicksave` | synchronous save into the copy's own save folder | `App.QuickSaveInstantly()` [IL] | medium (SKIP if the mode disallows saving) |
| `expect <key> <op> <value>` | checks a digest value. On a co-op copy it first waits (default 120 s) while the copy is not in a level or its session is not Active (joining, resync load), instead of failing with "not in a level". Keys: `balance day rooms items hospital-items staff patients speed paused`. Ops `= != >= <= > <` | `FinanceManager`, `TimelineManager`, `WorldState.AllRooms`, `CharacterManager` [IL] | high |
| `digest` | logs all keys on one `DIGEST` line (diff host and client logs with it) | | high |
| `dump-defs` | logs sandbox level ids, room types, item names and asset ids, plot sizes. Run once to learn the real ids | `Metagame.RoomDatabase`, `RoomItemDatabase` [IL] | medium |
| `quit` | writes DONE then `Application.Quit()` | | high |
| `wait-session [clients=N]` | host: passes once at least N (default 1) clients are Active (loaded the save, in step); client: passes once it is Active and in the host's level. Fails at once when `CoopRunner.FatalError` is set (port in use, refused by the host, reconnects exhausted). A timeout (default 600 s) names the phase that stalled (`CoopRunner.Phase`: listening / handshake / clients loading; connecting, receiving the save, `join: <step>` of the client's join flow) | `CoopRunner.Session`, `CoopRunner.Phase` | IL |
| `leave-session` (client) | the co-op window's Leave: `CoopController.Leave`, the runner quits to the main menu without saving. Passes at the main menu. The role is Solo afterwards: address the copy by name (`[B]`) | `Settings.Ctl.Leave()` | IL |
| `join-host` | the Join button with `ip`/`port` from coop.cfg; follow with `wait-session` | `CoopController.TryJoin` | IL |
| `kill-link` (client) | closes the transport with no goodbye; the host sees a lost link, the client's runner reconnects | `CoopRunner.KillLink` | IL |
| `wait-clients N` (host) | exactly N clients Active (0 = the dropped one is gone) | `CoopSession.ActivePlayers` | IL |
| `wait-reload` (client) | the host loaded a level: this copy leaves Active or its level object, then is Active in a level again | `CoopSession.State`, `App.Level` | IL |
| `quickload` | `App.QuickLoad` (the key). Host: passes when the level object is replaced. Client: `ClientLoadGuard` must refuse it, `App.Load` and `GameMode.RestartLevel` (3 refusals, level unchanged) | `GameBridge.LoadRefusals` | IL |
| `saves-mark`, `expect-saves-unchanged` | remember / compare the files under `SaveSystem.SaveLocation` (name, size, time) | | IL |
| `expect-peer N` | at least N players, host included | | IL |
| `expect-same-digest keys=a,b` | Client only (host: SKIP). Sends the host a request over the session's scenario channel (`CoopSession.SendScenario`); the host answers (addressed to the asking client only; the host's scenario messages are otherwise broadcast) with its stream number and the bot digest values for those keys, read in the same frame. Keys that follow the ordered stream (`rooms`, `items`, `hospital-items`, `staff`) are compared only once the client has applied exactly that number, so the compare is deterministic and takes one round trip when the copies are in step. Host-mirrored keys (`balance`, `day`, `speed`, `paused`, `gamehours`) are compared as they arrive; the step asks again every 0.25 s until all match or it times out (default 30 s; the failure names the keys still different). `patients` is not comparable | | IL |
| `barrier <name> [timeout=s]` | Every copy must reach the barrier. Clients announce themselves to the host (repeated every second); the host passes once **every active client** is there, then sends a release to all of them, and a client passes only on that release, so with 3+ copies nobody runs ahead of the others. A timeout names the missing player(s). Use it before a check that needs the others to be done and before `quit`, so the host never quits while a client still checks. Default 300 s; SKIP on solo | | IL |
| `include <name> [section=body] [as=tag]` | splices another embedded scenario's steps in at load (`Scenario.Expand`), so several share one boot and join: only its lines between `section body` and the next `section` line (the whole file if none). Its barriers become `<tag>/<name>` (a repeat gets `#2`), its steps log as `<tag>: ...`. No role filter; nesting up to 4 | |
| `section <name>` | marker for `include` only; dropped at load | |

Timing: every PASS/FAIL line ends `[N s]` (step duration), and before `AUTOTEST DONE` the bot writes `TIMING load= first-step= level= session= join= end= steps=` (seconds since process start; `join` = `join-host` step to an active session) and `TIMING slowest ...` (five longest steps). `coop-suite` = the `coop-features`, `coop-contest`, `coop-client-actions`, `coop-two`, `coop-joinedge`, `coop-ux` and `coop-lifecycle` bodies in that order on one boot and one join (lifecycle last: it quickloads and kills the link). coop-three needs a third copy and stays separate.
| `edit-room <RoomType> start\|cancel [mode=objects\|blueprint] [n=0] [expect=refused\|either]` | opens / closes the room editor like the UI (`BuildingLogic.TransitionToEditRoomObjectsState` / `...BlueprintState`, `TransitionToNullState(false)`). The edit lock is raised by the bridge's `EditTick` a frame later, so the step polls: on a client for the host's verdict on the `EditLock` request (`Requests.Verdict`; a refusal closes the editor again), on the host for the editor staying open with its own lock (or the start guard closing it when a client holds the room). `expect=refused` passes on a refusal; `expect=either` passes on both (a race) | `BuildingLogic` [IL] | low-medium |
| `open-hospital` | raises `HospitalEvents.OnHospitalOpened` like the OpenHospital console command (CharacterManager clears its patient-spawn stop flag and spawns at once). Use it on the host before waiting for patients | `Level.HospitalEvents.OnHospitalOpened` [IL] | medium |

At start the bot sets `Application.runInBackground`, turns off tutorial messages, the yearly review and bankruptcy game over, and speeds up loading fades (`DebugVars` [IL]), so the game does not wait on popups or lose focus.

## Action steps for the newer co-op actions (`src/Mod/Bot/ActionOps.cs`)

All go through `Steps.Requested`: host and solo run the op natively (the bridge raises the action with `done=1`), a client sends a request and waits for the host's verdict (`Requests.Await`), failing with the host's reason when refused. `<type>` words are `RoomDefinition.Type` / staff type names (`Doctor`, `Nurse`, `Assistant`, `Janitor`); `n=<k>` picks the k-th match (default 0). All [IL]-only, never run in the game.

| Step | Chokepoint used (same as a human) |
|---|---|
| `room-setting <RoomType> high\|extra\|diag\|treat\|era.pre\|era.med\|era.pres [0\|1\|count]` | `Room.SetHighPriorityJobs`, `RoomExtraStaffJobsComponent.AddJob/RemoveJob`, setters of `RoomUseTypeComponent.Diagnosis/Treatment`, `RoomUseEraComponent.Era*` (all Harmony-patched, RoomSetting). No value = toggle (extra: +1, wraps to 0) |
| `room-open <RoomType> open\|close` | private `InspectorDataRoom.OpenRoom/CloseRoom` invoked on an uninitialised instance with `_room` set (the inspector path, `InspectorOpenClose`) |
| `item-maint <item\|any> repair\|cancelRepair\|upgrade\|cancelUpgrade` | `SmallGate.Item` (the gate `SelectMenuRoomItem.RepairButton/UpgradeButton` use) then the `BuildEvents.OnRoomItem*` event natively when not blocked |
| `staff-jobs <StaffType>` | toggles the first suitable job in `Staff.JobExclusions` between `JobsGate.Snap()` and `JobsGate.Diff()` (what `StaffJobToggle.OnToggled` etc. do) |
| `work-life <StaffType> <rank> <0..1>` | `WorkLifeBalanceManager.SetWorkLifeBalance` then `Bridge_WorkLife.Flush(true)` (skips the slider's 0.3 s coalescing) |
| `reject-applicant <StaffType>` | client: raises `RejectApplicant` itself (the prefix only accepts a stack through `RibbonMenuHireState`); host: `JobApplicantPool.RemoveApplicant` |
| `staff-break <StaffType>` | private `InspectorDataStaff.ToggleBreakMode` on an uninitialised instance with `_staff` set |
| `staff-outfit <StaffType>` | `CharacterVisual.SetCustomisationOption` inside `OutfitGate.Row` (what `StaffCustomisationMenu.SelectRow` does); first unlocked other option |
| `rename staff\|room <type> <name...>`, `rename patient <name...>` | `Character.SetUserSpecifiedName`, `Room.SetUserSpecifiedName` |
| `promote [StaffType]` | `CharacterEvents.OnStaffPromote` (what the promotion notice raises) for the first staff member with `IsReadyForPromotion`; FAILs when nobody is ready |
| `train-staff [course=<part of name>]` | gate `TrainStaff` with the args `TrainingMenu.OnStart`'s intercept builds, then `RoomLogicTrainingRoom.StartTraining` natively when not blocked; picks the first (trainer, trainee, course) that fits |
| `assign-staff <StaffType> <RoomType>` | gate `AssignStaffJob` with the room centre as `pos` (what `CursorStaffHeld.DropComplete`'s intercept sends); host also stands the staff there and raises `OnStaffDrop` |
| `research select\|shelve` | `ResearchManager.AssignProject` / `RemoveResearchProject` on the first free / assigned research item |
| `marketing start\|cancel` | `MarketingCampaignComponent.StartCampaign` (first affordable general campaign, minimum duration) / `EndCampaign(true)` |
| `loan take\|repay` | `LoanManager.TakeOutLoan` (minimum amount) / `RepayLoan` |
| `policy <Name> [value]` | the `HospitalPolicy` property setters (no value = toggle bool, +1 int, +0.1 float) |
| `cosmetic <RoomType> floor\|wall` | `RoomFloorPlanVisual.FloorVisualOverride/WallVisualOverride` setters inside `CosmeticGate.Scope` |
| `accept-objective` | the first `NotificationOptionalObjective`'s delegate with choice 0 (SKIP when none is on offer) |
| `edit-room-accept` | host: `BuildingLogic.TryAcceptRoomChanges` (the editor's accept), waits for the editor to close. Pair with `edit-room <Type> start mode=blueprint` |
| `pick-up-staff [StaffType] [n=0]` | host: `CharacterEvents.OnStaffPickup(staff, null)` (the inspector's pick-up button): staff on the cursor with `StaffPickedUpState` |
| `drop-staff [room=<Type>]` | host: the click-drop sequence of `CursorStaffHeld.CursorUpdate` (`RequestExit`, `OnRequestStaffDrop`, pop the cursor mode); passes when the pickup state is gone |
| `hire-hold [StaffType]` | host: `CharacterEvents.OnStaffHireEvent(applicant)` (hire button): new hire held on the cursor, not hired |
| `fill-applicants [StaffType] [n]` | host: waits until the pool holds n applicants (default 1), pulling the game's next-applicant timer in each tick (the clock must run); a speed-up before a client's hire or reject step |
| `hire-place [room=<Type>]` | host: as `drop-staff` plus `OnStaffHired` with the fee, for the held new hire |
| `pick-up-item <Item> [n=0]` | either role: `BuildEvents.StartItemEdit(item, item.OwningRoom)` (the move tool's click) on the n-th placed item of that kind outside blueprint rooms; passes when it is on the cursor. On a client this asks the host to hold the item |
| `move-item <Item> [n=0] [expect=refused]` | either role (a client's place becomes a `MoveItem` request); expect=refused passes on a refused pickup: picks the item up the same way (a refused pickup is retried every 2 s until the timeout), puts it down 1-3 tiles away through `CursorRoomItem.ValidatePlacement`/`PlaceItem` (raises `MoveItem`), then `CancelItem` as `CursorUpdate` does after a place |
| `expect-no-resync [allow=N]` | this copy saw no co-op notice (out of sync / resyncing / new hospital), `CoopSession.Resyncs` and `ReplayFailures` are within N (default 0). Run it on both copies |

`expect-same-digest` now also takes the bridge's digest keys (`world.rooms`, `world.items`, `world.hospital-items`, `world.roomsettings`, `people.staff`, `people.staffjobs`, `people.patients`; strings or hashes, compared exactly, only once the client applied the host's stream number). Bot digest keys `racoons` (per raid: raccoons now/bins left), `aliens` (NetId:days to the next flash) and `hygiene` (NetId:low-hygiene effect) are text keys for the host rolls of `Sim/SimHostRolls.cs`. `applicants` lists every pool's applicant keys in order (`Doctor:h1.3,h1.5 Nurse:...`). `names` (NetId:user-given name of characters, then `|r` and rooms), `training` (staff NetId:rank/qualifications, `~` while still training), `marketing` (item NetId:campaign/months) and `policy` (the HospitalPolicy values) cover player-set state no session digest key checks (`Bot/DigestPlayer.cs`). Bot digest keys `outcomes`, `cured`, `died` read the level's cumulative totals (`LevelStatsDatabase.GetCumulativeLevelStats`: `NumberOfTreatmentCures`, `NumberOfPatientDeaths`, `NumberOfPatientsSentHome`, `NumberOfPatientRageQuits`); they are saved with the level, so they survive a join or resync (event counters restarted at 0), and the host mirrors them every 15 s (`mstats` cum). Host outcomes are decisions, so they are equal at a paused moment; `outcomes` is the key to compare in the soak.

## Actions on a client (requests)

The action steps `build-room`, `place-item`, `hire`, `sell-item`, `fire-staff`, `speed`, `pause` go through the same chokepoints a human uses (checked against `src/Mod/Bridge/Intercepts.cs`), so on a **client** they become requests to the host instead of changing the local game:

| Step | Client path | Chokepoint |
|---|---|---|
| `build-room` | builds the blueprint locally, then `TryAcceptRoomChanges` -> `TransitionToNullState(true)`; the client's accept is turned into a `BuildRoom` request (blob = blueprint) and a local cancel | `Bridge_TransitionToNullState` (already on the path) |
| `place-item` | validates locally as before, rolls the local item back, sends `PlaceItem` | `GameBridge.RequestPlaceItem` (same arguments as `Bridge_PlaceItem`; `src/Mod/Bridge/BotApi.cs`). On the host `NotifyItemPlaced` as before |
| `hire` | first applicant of the client's own pool, `CharacterEvents.OnStaffHireEvent(applicant)` (the hire button's event) | `Bridge_HireStart` -> `HireStaff` request. (The host keeps its native spawn path; staff arrive at the entrance on a client) |
| `sell-item` | `BuildEvents.OnCursorDeleteObject` (the cursor's delete event). **This also fixes the host**: the old direct `OnRoomItemSold`/`OnRoomItemDestroy` calls bypassed the bridge, so clients never saw a host bot's sell | `Bridge_CursorDeleteObject` |
| `fire-staff` | `GameBridge.RequestFire` (not `OnStaffFired`: that multicast has ~15 subscribers that must not run on a client) | `FireStaff` request, as `FireUi` |
| `patient-order` | `GameBridge.RequestPatientOrder` | `PatientOrder` request (`order=treat`, or optimistic `order=queue`) |
| `speed`, `pause` | the setters on `GameTime` | `Bridge_SpeedIndexSetter`, `Bridge_PausedByUserSetter` (already on the path); no request when already in that state |

On a client the step does not pass when the request is sent: it waits for the host's verdict (`CoopSession.ActionAccepted` / `ActionRefused`, tracked by `Bot/Requests.cs`) and, for `build-room` and `hire`, for the host's replay to show up here (`rooms`/`staff` rise). It FAILs with the host's reason when refused, and when no request reached the bridge at all. The log line says e.g. `PASS ... build-room (...): 1 request(s) applied by the host after 0.8 s`.

`expect=either` (on `Requests`-based steps and `edit-room`) is for a race several players can win or lose, e.g. three clients selling the same bench: a refusal and a success both pass, and the digest compare after the barrier proves all copies agree on the winner.

Deliberate refusals: put `expect=refused` on the step line; a refusal is then the pass and a success is the fail. `build-room <type> overlap <w> <h>` builds on top of the first built room; `force=1` (on `build-room`, also implied by `overlap`) skips the local validity and affordability checks and sends the blueprint anyway, so the host's own checks (site, overlap, `CanAfford`) are what refuses. Overspend recipe: `[host] set-money 100`, barrier, `[client] wait-until balance <= 100`, then `[client] build-room GPOffice auto 5 5 force=1 expect=refused`.

## Verified vs [IL]-only

Verified: the project builds with 0 errors and the scenario parser and embedded resources work (tested outside the game). Everything that touches the game is [IL]-only: nothing has run in the game yet. Expect first-run fixes in `new-sandbox` (menu state timing), `build-room` (door position search, blueprint tile order) and `hire` (staff placement). Steps that cannot work report `FAIL ... :: <reason>` with the game flags involved, not a silent pass.

## Scenarios

- `smoke-solo`: sandbox, GP office, reception desk and benches in the corridor, hire a doctor and a receptionist, three game days at speed 2, quicksave, pause check, digest expects, quit.
- `coop-two`: host builds a GP office, reception and staff and opens the hospital; the client waits for the session and in-level, then `expect`s and `expect-same-digest`s against the host. Barriers (`joined`, `built`, `days`, `done`) keep the two copies in lock step and stop the host quitting before the client's checks end. Patients are awaited on the host and expected on the client (non-critical).

- `coop-client-actions`: host starts the sandbox and joins nothing else; the CLIENT builds a GP office, places the reception and a bench, hires a doctor and a receptionist, sets speed 2, pauses and unpauses, sells the bench. After each action: `barrier` then `expect-same-digest`. Then two refusals (a room on top of the existing one; a room the host cannot afford) with `expect=refused`, each followed by a digest compare to show nothing changed and nothing desynced. Run on the PC: `-Scenario coop-client-actions -Names A,B -Port 7787`.
- `coop-three`: host A and clients B and C (`-Names A,B,C`). B builds a room, reception and hires; C places a bench, hires, changes speed and pauses; B unpauses and sells C's bench, then B asks for a refused overlapping room. Every step is followed by a barrier sized to all clients and a digest compare on both clients. Run on the PC: `-Scenario coop-three -Names A,B,C -Port 7787`.

- `coop-contest`: host A and client B act on the same thing at the same moment (no barrier between the two steps): both sell the same bench, both set one room setting to different values, speed and pause pulled both ways, the host's pickup of a bench the client is moving (refused, `move-item expect=refused`) and then its move once the client put it down, each player's room edit refusing the other, both fire the same doctor, both build a ward on the same spot. Races pass on either verdict (`expect=either`); the digest compare after each proves both copies agree. Two copies, so it fits the usual A/B slot: `-Scenario coop-contest -Names A,B -Deploy -Port 7787 -TimeoutMinutes 30`. Never run in the game.
- `coop-four`: host A and clients B, C, D (`-Names A,B,C,D`). Host builds two GP offices, a pharmacy, reception, benches and staff; each client then does something different (B builds a room, C places a bench, D hires), three concurrent actions with no barrier between them (room setting, close a room, take a loan), three clients selling the same bench (`expect=either`), speed/pause fought over by three clients, then the contested edit: B holds the GP office editor while the host's own edit start, C's edit start and D's room setting are refused; B lets go, C takes it, D refused; then all three race for the lock (`expect=either`, exactly one wins; the host log shows `BRIDGE edit-lock`); finally D takes the lock, quits while holding it, and C must be able to take the room afterwards (the host frees a leaver's locks). Every barrier is sized to all active clients; the ones after D quits are sized to the remaining two. Run: `-Scenario coop-four -Names A,B,C,D -Deploy -Port 7787 -TimeoutMinutes 60 -GapSeconds 40`. Never run in the game; the game-free twin is `tests/CoopFourTest.cs` (`tools/test.sh CoopFour`).
- `coop-features`: A host, B client. Host builds GPOffice, Pharmacy, Training, Research, StaffRoom, Marketing, Ward (use type, extra staff), XRay (machines to repair), reception, hires 3 doctors, 2 nurses, a receptionist, a janitor, opens the hospital. Then the client does about 55 actions, one at a time (all the steps in the table above plus a few more), each `critical=0`, each followed by `barrier` and `expect-same-digest keys=world.roomsettings,people.staffjobs,people.patients,world.items,world.hospital-items,balance,staff,rooms`; a block of host-side actions, 2 game days, final compare and `expect-no-resync`. Steps that need a layout the sandbox may not give (room does not fit, nobody ready for promotion, no objective offered, no trainer/trainee pair) report FAIL/SKIP with the reason and do not stop the run. Expected runtime: about 25-35 minutes (the setup hires wait for applicants, each barrier+compare is a second or two). Run: `-Scenario coop-features -Names A,B -Port 7787 -TimeoutMinutes 60`.
- `coop-soak`: A host, B client, three GPOffice/Pharmacy/StaffRoom rooms, reception, benches, 5-6 staff, hospital open, then 30 game days at speed 3 in 10 blocks of 3 days; after each block a barrier and `expect-same-digest keys=people.patients,people.staffjobs,world.roomsettings,world.items,world.hospital-items,rooms,staff,day`. At the end the host pauses and the copies compare the same keys plus `balance,speed,paused,outcomes`, then `expect-no-resync` runs on both. Expected runtime: about 10-20 minutes (30 game days is 2-4 real minutes at speed 3 when the game keeps up; the rest is setup and loading). Run: `-Scenario coop-soak -Names A,B -Port 7787 -TimeoutMinutes 40`.

Patients: a first run saw none in 4 game days and `fire-staff` showed `staff 2 -> 2`. Per the decompile `CharacterManager.SpawnNewPatients` returns while `_stopPatientSpawning` is set (set by `OnHospitalClosed`, cleared by `OnHospitalOpened`; sandbox is not `NeverSpawnPatients`; max 250 patients). Whether the sandbox level script opens the hospital in unattended runs could not be read from code (it is asset data), hence `open-hospital`. A fired member (`Staff.Fire`) stays in `StaffMembers` until it has walked out, hence `wait-until staff <= 1` after `fire-staff`. Both are untested in the game.

## Adding a step

Add the verb in `Steps.Run` (and `DefaultTimeout` if it waits), put the game call in `Ops.cs`, document it above. A step returns `Pending` to be polled again next frame, or `Pass`, `Fail(reason)`, `Skip(reason)`. Keep C# 6 (the build uses mcs `-langversion:6`).

`quit` ends the co-op session first (`CoopRunner.LeaveForQuit`, no reconnect), then calls `TH20.QuitGame.Quit()`. A bare `Application.Quit()` is vetoed by `App.WantsToQuit` (shows the save-before-quit box) unless `QuitGame.applicationQuitCalled` is set or the opening screen is visible.
