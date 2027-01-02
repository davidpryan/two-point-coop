# Museum autotest: scripted co-op runs with no screen control

For a Claude session running on the PC (Remote Control) or a person in PowerShell. Windows PowerShell 5.1 is enough. The
game is played by the in-game test bot (`museum/src`, reads `autotest=<scenario>` from `coop.cfg`); these scripts only
prepare the copies, start them, wait, stop them and collect the logs. No mouse, keyboard or screenshots.

Scripts: `museum\scripts\` in the repo clone `D:\tpm-coop-test\repo`.

| Script | Does |
|---|---|
| `make-test-copies.ps1 [-Names A,B] [-DryRun]` | One-time isolation of the existing copies: patches the product name in `TPM_Data\globalgamemanagers` so each copy has its own save folder, ensures `steam_appid.txt` and the `boot.config` change |
| `set-low-prefs.ps1 [-Names A,B] [-Template <file>] [-DryRun]` | Copies the low-settings `localpreferences.json` into each copy's own save folder (run-autotest does this every run) |
| `run-autotest.ps1 -Scenario <name> [-Names A,B] [-Deploy] [-DryRun] ...` | The whole run: checks, baseline, coop.cfg, deploy, start, wait, stop, compare, collect |
| `stop-copies.ps1` | Stops only the processes listed in `D:\tpm-coop-test\pids.json` (pid + image path + start time must match) |
| `check-copies.ps1` | Read only: does each copy still match the installed game build (Steam build id, key binaries, every file's hard link)? `-Refresh` re-links stale files (owner's go-ahead), then run `make-test-copies.ps1` |
| `baseline.ps1 -Out <file>` | Read-only snapshot of the real install, real save folder and real PlayerPrefs registry key |
| `tpm-common.ps1` | Shared helpers (dot-sourced) |

## Safety rules (enforced by the scripts)

- Never write in the real install `D:\SteamLibrary\steamapps\common\Two Point Museum` or the real save folder
  `%USERPROFILE%\AppData\LocalLow\Two Point Studios\Two Point Museum`. Writes go only under `D:\tpm-coop-test` or a copy's own
  `LocalLow\Two Point Studios\TPM-Coop-Test-<name>_` folder; anything else is refused (exit code 2).
- The copies may be hard links to the real install. Before a file in a copy is written, its old name is deleted (or it is
  replaced by a private copy), so the real file is never written through. Folder links (junctions) on the way are refused.
- Only processes this run started are stopped (from `pids.json`, checked by pid, image path and start time). Kingmaker,
  Two Point Hospital (`TPH*.exe`) and the real game are never touched. If Hospital is running, the run stops and says so;
  ask the user, or pass `-Force` if they agree to run alongside it.
- The run refuses to start while the real game or an unknown copy is running, while `pids.json` exists, when the port is in
  use, or when a copy is not patched (its game would read the real save folder).

## One-time setup

```powershell
cd D:\tpm-coop-test\repo\museum\scripts
.\make-test-copies.ps1 -DryRun     # read it: it must find 1 or 2 occurrences of "Two Point Museum" per copy
.\make-test-copies.ps1             # patches A and B; the original stays as TPM_Data\globalgamemanagers.orig
```

After this copy A uses `LocalLow\Two Point Studios\TPM-Coop-Test-A_\` and copy B `...\TPM-Coop-Test-B_\` (saves,
`localpreferences.json`, `Player.log`) and their own PlayerPrefs registry keys. These folders start empty: the first start
of a copy is like a first start of the game (no saves, default settings, possibly first-run screens or prompts the bot must
get past). Running `make-test-copies.ps1` again is safe (it reports "already patched").

If it refuses with a count other than 1 or 2, do not force it: report the offsets it printed.

Low-settings template: `D:\tpm-coop-test\prefs-low\localpreferences.json` (already on the PC). The file is MessagePack
despite its name; to make it again: `python -I make-low-prefs.py . <a localpreferences.json the game wrote> <template path>`
(`mp.py` reads and writes it byte for byte). Pass `-Template` for another file or `-NoLowPrefs` to skip.

## Build

```powershell
cd D:\tpm-coop-test\repo
git pull
dotnet build museum\src\TpmCoop.csproj -c Release -p:GameDir=D:\tpm-coop-test\A
dotnet build museum\hello\Patcher -c Release -p:GameDir=D:\tpm-coop-test\A
```

If `dotnet` is not on PATH, use `D:\tpm-coop-test\tools\dotnet\dotnet.exe`. `-Deploy` takes the newest `TpmCoop.dll` under
`museum\src\bin\Release` and `TpmCoopPreloadFix.dll` under `museum\hello\Patcher\bin\Release` (or `-PluginDll` /
`-PatcherDll`) and copies them into each copy's `BepInEx\plugins\` and `BepInEx\patchers\`. It prints the build time of each
DLL: check that it is the build you just made.

## Run

Steam must be running and signed in; the real game closed.

```powershell
cd D:\tpm-coop-test\repo\museum\scripts
.\run-autotest.ps1 -Scenario <name> -Names A,B -Deploy -DryRun     # checks and plan only, changes nothing
```

A real run takes longer than a shell tool call may last (two starts 40 s apart, loading, the scenario, up to
`-TimeoutMinutes` 30). Start it detached with its output in a file, then poll:

```powershell
Start-Process pwsh -WindowStyle Hidden -ArgumentList '-NoProfile -ExecutionPolicy Bypass -Command "& D:\tpm-coop-test\repo\museum\scripts\run-autotest.ps1 -Scenario <name> -Names A,B -Deploy *> D:\tpm-coop-test\last-run.txt; exit $LASTEXITCODE"'
# Use pwsh 7: the same line under Windows PowerShell 5.1 died silently after "Recording the baseline" (live run 3).
# A pwsh background job (Start-Job) also works.
```

(one string on purpose: Windows PowerShell 5.1 does not quote array arguments that contain spaces; or use the shell
tool's own background mode). The detached run keeps going if the session ends. Poll every minute or two with
`Get-Content D:\tpm-coop-test\last-run.txt -Tail 15`; every 30 s the script prints the last `STEP`/`PASS`/`FAIL` line per copy.
The same text is in `D:\tpm-coop-test\results\<timestamp>\run.txt`. The run is over when the file ends with
`Results in ...`, or when an `ERROR:` line appears (refused before starting).

Options: `-Port 7787` (Hospital and Kingmaker test copies use 7777), `-TimeoutMinutes 30`, `-GapSeconds 40` (between starts),
`-ExitGraceSeconds 30` (time to quit by themselves after DONE), `-FreshScenarios` (delete scenario override files first), `-Force` (start with less than 4 GB free RAM per copy or with
Two Point Hospital running), `-NoLowPrefs`, `-Width/-Height` (960x540). One name (`-Names A`) runs that copy with `role=solo`.
Up to 4 names: the first is the host, the rest clients.

`coop.cfg` is rewritten every run (`role`, `ip` for clients, `port`, `name`, `autotest`); other keys you put there by hand are
dropped. The old `BepInEx\coop-autotest.log` is deleted before the start so a stale `AUTOTEST DONE` cannot count.

The copies are started with `-screen-width 960 -screen-height 540 -screen-fullscreen 0 -screen-quality Fastest`,
`SteamAppId=2185060` and the copy folder as working directory. They appear as small windows on the desktop; do not click them.

### Many batches on one launch: museum-hold + queue-scenario.ps1

To test edited scenarios without starting the game again, launch once with `museum-hold` (boot, join, then `hold`) and
queue scenarios into the open copies from a second window:

    .\run-autotest.ps1 -Scenario museum-hold -Names A,B -Deploy -Trace -TimeoutMinutes 240
    .\queue-scenario.ps1 -Scenario items          # copies every tests\scenarios\*.txt as overrides, queues "include items"
    .\queue-scenario.ps1 -Scenario fuzz           # waits for QUEUE DONE in both copies, prints the batch's FAIL lines
    .\queue-scenario.ps1 -Quit                    # both copies log AUTOTEST DONE and exit; run-autotest.ps1 then checks baselines

Only scenarios with a `section body` can be queued (others would boot and join again; `-Whole` overrides). Scenario
text edits need no rebuild or relaunch because override files win; a new TpmCoop.dll still needs a relaunch. A batch
that ends the session (`session-life`, `level.nuke`) leaves later batches without a session, so queue those last.

Faster fix-retest loop (no relaunch between a full run and the reruns of what failed):

    .\run-autotest.ps1 -Scenario museum-all-hold -Names A,B -Deploy -Trace -TimeoutMinutes 240   # every suite, then hold
    .\rerun-failed.ps1 -List                     # the scenarios whose FAIL lines name them, nothing queued
    .\rerun-failed.ps1                           # queues just those, one batch each, session-ending ones last
    #   (edit scenario text, run rerun-failed.ps1 again: a scenario whose latest batch passed no longer counts)
    .\queue-scenario.ps1 -Scenario museum-all -Section finale    # level.nuke + session-life (ends the session)
    .\queue-scenario.ps1 -Quit

`museum-all-hold` runs the same suites as `museum-all` (it includes its `section suites`; steps log as
`museum-all: <scenario>: ...`) and holds instead of running the ending; `museum-all` run by itself is unchanged (section
lines are markers only). After a plain `museum-all` run, launch `museum-hold` and use `rerun-failed.ps1 -From last` (the
newest results folder) or `-From <results folder>`. `rerun-failed.ps1` maps each FAIL to the innermost include tag and the
step's line (`STEP n (line L)`) to a section; boot, join, quit and the suites-wide `expect-no-resync` are listed as not
queueable. `-Quit` queues quit after the batches.

`queue-scenario.ps1` (fixed: it called `Get-Last`, which only `run-autotest.ps1` defined; now in tpm-common.ps1) stops
waiting for a copy that exits (pids.json) instead of running into `-TimeoutMinutes`, polls every 2 s and prints how long the
batch took; `QUEUE DONE` lines end `took=Ns`; the bot looks for queued files every 0.5 s (was 2 s).

Queued scenario text stays in `BepInEx\scenarios` and wins over the DLL's scenarios in later launches too: `run-autotest.ps1`
now prints a NOTE naming override files that differ from the repo, and `-FreshScenarios` (new, off by default) deletes them
before the start.

If the run was interrupted (the shell was killed), run `.\stop-copies.ps1`. It stops only what `pids.json` lists and
removes `pids.json` once they are gone.

### Lint before a PC run

`python3 museum/scripts/scenario_lint.py [name ...]` (stdlib only, seconds; CI runs it on every push) checks every
scenario against the bot's own source: unknown verbs, `act` names with no `ActionRegistry.On`/`OnOp` handler, `force`/`exped`/
`draw`/`room-plan` subcommands, `expect`/`wait-until` forms, `$placeholders` that `Steps.Resolve` does not know, `fuzz actions=`,
option keys no step reads, includes (missing file, missing section, role filter, nesting past 4), steps after a role's `quit`,
and the barrier sequence per role after include expansion (host A against each client), which catches the barrier one copy
waits at forever. Exit 1 on errors; `--strict` fails on warnings too. Known false positives go in its `ALLOW` table.

## Results

`D:\tpm-coop-test\results\<yyyyMMdd-HHmmss>\`:

- `summary.txt`: per copy the `AUTOTEST DONE pass=N fail=N skip=N` line and every `FAIL`/`ABORT` line, the baseline verdict,
  and `RESULT: PASS|FAIL|TIMEOUT`.
- `<copy>\coop-autotest.log`, `<copy>\LogOutput.log` (BepInEx), `<copy>\coop.cfg`, `<copy>\Player.log` (and
  `Player-prev.log`) from the copy's own LocalLow folder.
- `baseline-before.txt`, `baseline-after.txt`: snapshots of the real install, save folder and registry key. Any difference is
  listed in `summary.txt`.
- `run.txt`: everything the script printed.

Exit code: 0 = every copy logged `AUTOTEST DONE` with `fail=0` and the baseline is unchanged; 1 = a failure, a copy that did
not finish (timeout, crash: `EXITED WITHOUT AUTOTEST DONE`), or a baseline change; 2 = refused before anything started.

Report back: the `summary.txt` text, and for each FAIL the surrounding lines of that copy's `coop-autotest.log` and any
exception in `LogOutput.log`. If the baseline changed: stop and tell the user before doing anything else.

## Things to know / not yet verified

- The patch of `globalgamemanagers` follows the Hospital method and the expected layout (`<int32 16>"Two Point Museum"`);
  it has not been run on this game yet. If the copies still write to the real save folder after it, the baseline check
  will catch it (save folder file list and hashes).
- `localpreferences.json` is assumed to sit directly in the product folder. If the game keeps it elsewhere, pass
  `-FileName` to `set-low-prefs.ps1` (plain name only) or adjust the script.
- A DONE line without `fail=N` counts as a failure.
- Unity may also keep window size and quality in the copy's PlayerPrefs; the command-line options override them at start.
- The free-memory check uses physical free RAM (4 GB per copy); it is a guess at what two copies need.

## The in-game bot (museum/src/Testing)

`coop.cfg autotest=<scenario>` starts it; it is polled from the `GameApp.Update` pump once the late patches are in, and
drives the game by calling the methods the buttons call (no mouse, keyboard or window control). Log:
`BepInEx\coop-autotest.log`, same format as the Hospital bot (`STEP n (line L): ...`, `PASS|FAIL|SKIP n ... :: message`,
`DIGEST ...`, last line `AUTOTEST DONE pass=N fail=N skip=N`). Scenarios: `museum/tests/scenarios/<name>.txt`, embedded in
the DLL; an override file `BepInEx\scenarios\<name>.txt` or `<copy>\autotest\<name>.txt` wins (edit on the PC, no rebuild).
Line syntax as in `docs/AUTOTEST.md` (`[host]`, `[client]`, `[client:B]` filters, `key=value` options, `timeout=` on every
step, `critical=0|1`).

An autotest client does not join at boot: its scenario runs `ensure-career` (a fresh copy has no career save to join inside)
and then `join`. With `autotest=` set the game is muted (`mute=1`, AudioListener volume 0, re-applied every 2 s; `-Sound`
turns that off) on top of the muted low-settings file.

| Step | Does | Game API [IL names, build 12.1.249096] |
|---|---|---|
| `log <text>` | writes text (`%role`, `%name`) | |
| `wait-seconds N [quick=M]` | real time; `quick=M` (Batch 38a): M s instead on a line spliced in by `include ... quick=1` (museum-all's suites), N when the scenario runs alone, in another suite or queued | |
| `new-sandbox [map=0] [mode=0]` | main menu to a new sandbox museum (0 = Memento Mile, 0 = Creative) | `FrontendV2UI.OpenSandboxMenu`, `SandboxMenu.OpenSetupMenu`, `SandboxSetupMenu.OnMapSelected/OnModeSelected/StartNewGame` (the PC's click path: Sandbox, Continue, Start, Memento Mile, Creative, Confirm) |
| `ensure-career [slot=0]` | passes if this copy has a career save, else starts a new career in that slot and waits for the career map | `SaveSystem.MostRecentMetagameSaveSlotIndex`, `GameModeFrontend.OnStartNewGameInSaveSlot` [guess: a first career may show an intro first] |
| `join [ip=] [port=]` | client: starts joining (coop.cfg ip/port by default) | `CoopController.TryJoin` |
| `wait-until in-level\|main-menu\|session` or `wait-until <digest key> <op> <value>` | polls | |
| `quicksave` | LevelManager.QuickSave() (needs a museum) | |
| `focus off\|on` | GameApp.OnApplicationFocus(false/true), as when another window takes focus | |
| `wait-session [clients=N]` | host: N clients active; client: active and in the host's museum | `Runner.Session` |
| `expect-peer N` | at least N players | |
| `speed N\|max` | presses + / - until `TimeScaleIndex` is N, or with `max` until it cannot go higher (the release game stops at index 2) (unpauses first); on a client each press is a request (1.5 s apart); the host's own presses are 0.3 s apart (Batch 38a) | `GameTime.IncreaseTimeScale/DecreaseTimeScale/TogglePause` |
| `ticket N` | sets the ticket price until `TicketPrice` is N; on a client each call is a request | `TicketPriceManager.SetTicketPrice` |
| `pause on\|off` | presses pause until it matches | `GameTime.TogglePause` |
| `digest` | logs every digest key | `MuseumBridge.Digest` (ticket, n.rooms, n.items, n.staff, n.exped, n.loans, n.research) plus balance, speed, paused read by the bot |
| `expect <key> <op> <value>` | checks a digest value (a co-op client waits while joining) | |
| `expect-same-digest keys=a,b [balance-tolerance=N]` | client asks the host for its values over the session and compares (`n.*` keys at the same stream position) | `CoopSession.SendScenario` |
| `barrier <name>` | every copy waits for the others | `CoopSession.SendScenario` |
| `expect-no-resync [allow=N]` | no desync notices, resyncs or failed replays since the previous check (the first: since the session started) | |
| `quit` | writes DONE, leaves the session, quits | `TPS.Core.Utils.Misc.QuitGame.Quit` |
| `hire [pool=N]` | opens the first applicant's CV (any pool, or pool N) and presses Hire, then waits until `n.staff` goes up; on a client it is a request | `HireMenuCVUI.OpenMenu` + `OnHire` |
| `sell-item [item=$sellable]` | sells the placed, sellable item with the lowest entity id (the same item on every copy), or the given (pinned) one, and waits until it is gone; on a client it is a request; a given item already gone passes | `BuildLogic.SellItem` |
| `mark <key>` | remembers a digest number for `expect-change` | |
| `expect-change <key> <delta> [settle=5]` | waits until the key is exactly mark+delta and stays there `settle` s; fails at once if it goes past (something applied twice) | |
| `act <ActionKind\|op> key=value ...` | submits one synced action like a player's request (client: request; host: applied and broadcast). `$staff`, `$staff2`, `$item`, `$room` = lowest host ids; `$newest` = highest-id placed item; `$plot` = lowest-id unbought plot; `$newroom` = highest-id room; `$area` = lowest-id floor area; `$newroomarea` = the floor area of `$newroom`; `$upgradable` = lowest-id placed item with a further upgrade (not being upgraded); `$dice` = lowest-id exhibit with dice; `if-any=1` makes a step whose placeholder has nothing in this museum skip instead of fail; `$def:Type[:n]` = the n-th loaded `TPS.Game.<Type>` definition by id; `$itemdef`, `$itemarea`, `$itemlp+N` = the first placed item's definition, area and local position moved N along x. Bot digest adds `sum.salary`, `newest.id`, `newest.pos`, `newest.rot`, `plots.building`, `plots.owned`, `rooms.open`, `n.upgrading` (placed items being upgraded), `n.training` (staff with a qualification in training), `ev.tempexhibit`, `ev.auction`, `ev.visits`, `ev.sponsors`, `ev.adoptads`, `n.campaigns`, `dice` (dice exhibits' numbers) | `CoopSession.Submit` |
| `leave` | leaves (client) or stops hosting (host) | `CoopController.Leave` |
| `wait-clients N` | host: exactly N clients active | |
| `wait-until no-session` | the session is gone (client: Closed) | |
| `window open\|close`, `expect-ui` | the F8 window; fails on draw errors or when it cannot draw | `CoopUi` |
| `expect-ui parts\|look\|players\|editing\|waiting`, `ui-ping` | parts: walks through window, help, settings, a key choice and chat; each must draw, fit and hold the game's keys only while typing (Core `UiCheck`). `ui-ping` then, on the other copy, `look`: the look key brings the camera to that ping. players: names and spots of the others. editing / waiting: such a sign was on screen | `CoopUi`, `Overlay` |
| `status` | logs `STATUS phase= mode= stopped= lastError= fatal= session= status=` | |
| `expect-toast <text>` | a notice with that text was shown (every notice is logged as `TOAST kind: text`) | |
| `force vip\|inspection\|sponsor\|sponsor-initial\|bankrupt-offer\|tempexhibit\|tempexhibit-end [1\|0]\|adoption\|adopt-pool\|auction\|raid\|raid-end\|event [n]\|event-stop [n]` | host: runs that generator now (its HostOnly hook emits it to clients) | `VisitorManager.CreateVIP/CreateInspection`, `SponsorshipManager.GenerateRandomOffer`, `TemporaryExhibitManager.GenerateOffer`, `AnimalAdoptionManager.GenerateAdoption`, `AuctionsManager.StartAuction`, `CrimeManager.StartRandomRaid` |
| `force staff-xp [$staff]\|research\|award [n]\|repossess\|steal\|unsteal\|visitor [n]\|permanent-inspection [months=12]\|items-list` | host: long-play progress and luck, forced (Testing/GapSteps.cs ForceGap). steal/unsteal toggle the lowest-id exhibit's stolen state with no criminal (digest key `stolen`); visitor starts the n-th `VisitorDefinition` (`ev.visits`); items-list sends the host's placed-item list at once | `Qualifications.Increase`, `ResearchManager.Contribute`, `ExhibitAwardsManager.TryGiveAwardToExhibit`, `BankruptcyManager.ReposessExhibit`, `CrimeManager.ToggleSteal`, `VisitorManager.Start/TryCreateParkPermanentInspection`, `ItemRepair` |
| `force year-end [year=n]\|awards-close [via=message choice=n]\|calendar-skew <days>\|hire-hold\|hire-hold-end` | batch 32a, long-play paths in seconds. year-end (host): the year-end awards now (`awards.year`, digest key `awards` = 5 placing bits/given). awards-close (client): GiveRewards as the ceremony close reaches, so `awards.claim` → `awards.reward`. calendar-skew (host: days > 0 ahead, client catches up; client: > 0 ahead and held, < 0 behind within the day only; capped at a month): check `cal.month`. hire-hold (host): a test reservation plus every live one re-sent as `hire.hold`, as after a join; hire-hold-end frees it (`hire.cancel`): check `n.staff` | `EndOfYearAwards.OnYearEnd/GiveRewards/OnMessageChoice`, `Timeline._elapsedDayTime`, `HirePlace.ResendHolds/CancelOwn` |
| `fuzz [seconds=120] [every=1.5] [seed=1] [actions=a,b]` | random valid actions from this copy every `every` s without waiting (Testing/Fuzz.cs); TRACE `fuzz n action args` per action | |
| `room-plan copy\|move [src=$room] [dx=12] [dz=0]` | copy: BuildRoom request for a copy of the source room moved dx/dz; move: room.move request for the source room. Waits for n.rooms / the new position. copy (Batch 35a) moves to the free spot nearest dx/dz under the source's parent (the host's 27a overlap check, own source included) and without src= prefers real rooms to plots/buildings; fails if none | `RoomPlan` (Building.cs) |
| `include <name> [section=body] [as=tag] [quick=1]` | splices another scenario's steps in at load, so several scenarios share one boot and one join: only its lines between `section body` and the next `section` line (the whole file if it has none). Its barriers become `<tag>/<name>` (tag = the name, a repeat gets `#2`), its steps log as `<tag>: ...`. `quick=1` marks the spliced lines (nested ones too) for `wait-seconds ... quick=M`. No role filter on the include line; nesting up to 4 | `Bot.Expand` |
| `hold [for=SECONDS]` | keeps the copy open and runs queued scenario text: every 0.5 s it takes the oldest `BepInEx\scenarios\queue\*.txt`, deletes it and splices its steps (include works) in after itself, followed by another `hold`. Logs `HOLD waiting`, `QUEUE START <file>` and `QUEUE DONE <file> pass= fail= skip= took=Ns`. A file holding just `quit` ends the run (AUTOTEST DONE, then exit). A critical failure inside a batch logs `QUEUE STOPPED` and skips only the rest of that batch. `for=` ends the hold after that long with nothing queued. The queue folder is emptied at startup | `Bot.Hold` |
| `section <name>` | a marker for `include` only; dropped at load | |

Timing: every PASS/FAIL line ends `[N s]` (how long that step took), and before `AUTOTEST DONE` the bot writes
`TIMING load= patches= first-step= level= session= join= end= steps=` (seconds since the process started; `join` = from the
`join` step to an active session) and `TIMING slowest ...` (the five longest steps). `coop-suite` = `coop-two` and
`client-actions` and `staff-actions` (hiring from both sides) and `conflicts` (competing commands: both copies pause, set speed, hire the same applicant, train and cancel training of the same staff member, train vs fire, set the ticket price, upgrade and cancel the upgrade of the same item, sell the same item, copy a room to the same spot, and delete a room while the other places an item in it, at the same moment, then must agree with nothing applied twice) on one boot and one join.

Scenarios now: `smoke-solo` (one copy: sandbox, speed, pause, quit) and `coop-two` (A hosts a sandbox, B makes a career and
joins; speed and pause from both sides; digest compares; no-resync check).
Ready for once the join works (run with `-Scenario <name> -Names A,B`):
- `join-only`: the join alone. The host waits for the client, the digests must agree, and 30 s with no resync. Run this first.
- `client-actions`: ticket price, speed and pause from both sides; the client compares each change with the host. A client change is
  a request; a host change reaches the client through the host state.
- `soak`: about 15 minutes of the museum running at speed 3 with periodic digest checks, a host quicksave while the client
  is connected, and a host focus loss and return. It ends with a no-resync check.

Faster failing runs (rounds 11-12 each spent 5-25 minutes with one copy waiting for a peer that had already given up):
- Harness `-StartupCheckSeconds` (default 100): each copy must write its Player.log within that long, or the run stops at
  once without starting the next copy and without relaunching ("STARTUP BLOCKED" in the summary). This happens when the game's
  licence check shows "The server is not reachable" before Unity starts (live 2026-12-11 and 2026-12-13). Never answer or work
  around that dialog.
- Bot: a client sends `bye` when its scenario ends, and from then on the host's barriers and `wait-session` fail at once
  and its `wait-seconds` are skipped. A client's `wait-seconds` are skipped once co-op has stopped (`Runner.FatalError`).
- Once joins work, skip `join-only`: `client-actions` and `soak` each start with the same join.

Batch 30a (2026-12-31, cloud, not run live): `conflicts` gained training (train/train, cancel/cancel, train vs fire; the
host hires one more first so the staff count is unchanged for later includes), upgrade (upgrade/upgrade, cancel/cancel on
`$item`) and the room delete now races a client `PlaceItem` into that room. `defs-sweep`'s TrainStaff and `act-sweep`'s
traincancel may now be refused (already has the qualification / not in training): refusals only, no step expects them applied.

Scenario expectation changes for batches 26a-29c and Core O-1 (2026-12-31, cloud, not run live):
- `conflicts`: after the competing-build block the host deletes the new room (`act DeleteRoom room=$newroom`,
  `expect-change n.rooms -1`), so later includes find the dx=12 spot free (27a refuses overlapping rooms).
- `museum-all`: `rooms` now runs before `gaps-progress`, whose `room-plan grow` may widen the first room into rooms' dx=12 spot.
- `gaps-progress`: the two `staff.lv` compares wait 45 s (was 30): a level lost from `staff.level` is caught up by the AttrSync
  round robin (~12 s cycle plus the 10 s rebuild for new staff), not at once (26c).
- Checked with no change: refusals in gaps-sweep/act-sweep (concurrent upgrade 26a(4), client storage sell with no shared id
  29c(5), traincancel), fire races in staff-ops/pairs/gaps-three (27a(6) drops the second fire, counts unchanged), sells
  (27a(1)/29b(4)), forced generators on the host (27b only skips them on clients), decisions after their action (O-1: no step
  needs a decision before its action), gaps-edges quickload and session-life (26b epochs), 29a bounds (every scenario argument
  is in range) and Fuzz.cs picks (refusals only; no training, storage or out-of-range values).

## Live runs

- Run 3 (2026-12-11, smoke-solo, copy A): the bot clicked through the sandbox menu by code (OpenSandboxMenu ... StartNewGame)
  with no screen control. The game then died natively while the sandbox loaded (exit -36863, no managed exception), right
  after the first call of `Join_GetSaveForLevel` (`SaveSystem.GetSaveForLevel(LevelID, bool)`), in all 3 runs including two
  bisects. Fix tried: the three LevelID-by-value save-lookup hooks are now applied only when a client joins
  (`[OnDemandPatch("join")]`). PatchGuard wrongly refused 7 classes that share a target method (fixed). Player.log went to the
  real LocalLow folder until `app.info` was patched (make-test-copies now does it).

- Round 2 (2026-12-11, smoke-solo, copy A): with PR 92 the join hooks were not applied and still the load died the same way.
  Bisect (5 runs, `-Only`, base = UiHost_Awake, UiHost_OnGUI, UiHost_Update, Block_SaveSandbox, Track_GameTimeInit,
  Track_GameTimeDestroy): base alone loads; base + Res_Start..Staff_TrainA loads (the museum ran); base + these 17 crash:
  Staff_TrainB, Staff_TrainCancel, Staff_ZoneDestroyedScope, Staff_ZoneHireScope, Sys_AddObjective, Sys_Adopt, Sys_AdoptAdvert,
  Sys_AdoptGenerate, Sys_AdoptPool, Sys_EventStart, Sys_EventStop, Sys_Inspection, Sys_LevelLoad, Sys_PermanentInspection,
  Sys_TickPump, Sys_TourBreak, Sys_TourDown. No hit line after Block_SaveSandbox in the crashing runs.
  Also found: `GameTime.Init` was never hit even with the museum running (InLevel stayed false; fixed with a fallback lookup),
  and run-autotest printed PASS for `fail=1` (Read-SharedLines' array was wrapped again with @(); fixed).

- Bisect round 2 (2026-12-11): `-Only` base6 + Sys_AddObjective crashes (-36863); base6 + each half of the other 16 loads,
  and smoke-solo passed 12/12 for the first time (GameTime fallback worked). With Sys_AddObjective skipped a second crash shows
  (access violation 0xC0000005, last hits Raid_End then Inv_NoCursor; not the Inv_* hooks). Common factor: Il2CppSystem.Nullable
  parameters. PatchGuard now refuses every hook whose target takes one (Sys_AddObjective, Raid_Start, ItemX_Tint,
  GuestEconomy_Modify5/7/Earned; patchcheck lists them as NULLABLE) until they hook a caller instead.

- Round 4 (2026-12-11): crash 2 = Eco_CampaignRoomScope (MarketingCampaignManager.OnRoomDestroyed, a 16-byte tail-call stub;
  -Skip of it alone passes, with it alone added back crashes). coop-two with it skipped: the host loads the museum, logs
  "host: listening", then dies natively (0xC0000005) within about a minute; the client is refused. No host-only hook in the
  trace, because every hook had logged its first call before hosting began: `-Trace` now re-arms when a session starts and logs
  the first `emit <domain>` too. Reproduce with one copy: `-Names A -AsHost -Scenario host-idle -Trace`.

- Round 5 (2026-12-11): smoke-solo passes with all 315 hooks; host-idle survives 2 min of hosting. coop-two: the host dies
  (0xC0000005) right after `hit Block_QuickSave -> LevelManager.QuickSave`, when the client copy starts (host Player.log ends
  with `OnValidAuthTicketResponse` from Steam). Splits added: host-idle now does `focus off/on` and `quicksave` while hosting;
  `run-autotest -NoSteam` writes `steam=0` (the mod never calls Steam).

- Round 6 (2026-12-11): host-idle passes 18/18 with focus loss and a quicksave while hosting. coop-two (-NoSteam too, and with
  B started 120 s later) always kills the host right after copy B starts, before any connection; A's Player.log ends with the
  game's own `[SteamworksPlatform] OnValidAuthTicketResponse - False`. Suspect: a second game on the same Steam account.
  Split: `-Names A,B -AllSolo -Scenario host-idle` (no co-op at all). Use -Deploy whenever B runs (B kept an old DLL once).
  Fix tried: with autotest set the bot unregisters the game's Steam ValidateAuthTicketResponse callback (Hospital never
  validates tickets, and its two copies run fine): look for `LOG auth check:` in coop-autotest.log.

- Round 7 (2026-12-11): with the auth callback unregistered the host still dies; two solo copies run side by side fine
  (`-AllSolo`). The client's first connect reached the host, then the host died before logging "connection opened".
  LogOutput.log can lose its last lines on a native crash, so with -Trace the hits, `step` notes (now also snapshot and
  bridge steps) and the session's log lines go to coop-autotest.log too (`TRACE` lines, written at once).

- Round 8 (2026-12-11): the TRACE lines show the host takes the connection, accepts B's hello, reads its host state, starts
  the join snapshot and dies inside `SaveSystem.SaveRepairedLevel(ref LevelSaveData, ref SaveFileHeader)` (twice, same line),
  with no first-call hit from its hook. Like Sys_AddObjective (ref Nullable), a ref IL2CPP struct that holds references is
  wrapped by Il2CppInterop as a class, and the hook trampoline faults. Block_SaveRepairedLevel is gone; PatchGuard refuses every
  target with such a ref parameter, and patchcheck lists them as REFSTRUCT (16 game-event handlers, owners: please move them).

- Round 9 (2026-12-11): with PR 127 the host survives the join and writes the snapshot (SaveRepairedLevel returned
  `Undefined`, file present at once); client B then dies (-36863) while loading it, in every bisect run, also with 139 hook
  classes skipped (dying right after Join_LoadSaveData). Suspect: a cut-off save (the host read the file before the writer
  finished). The host now waits up to 3 s for an idle save system, a closed file and a steady size, and logs the size; the
  client logs the size it received.
- Round 10 (2026-12-11): the host's snapshot file was 0 bytes. SaveRepairedLevel only queues a save; the game's Update
  writes it 3 to 6 s later, after the redirect was dropped, so it went to the slot file (1003.sav). The host now pumps
  `ProcessSaveQueue` every 40 ms (up to 8 s) while the redirect is held, until the scratch file is closed, non-empty and
  steady. Both sides refuse a save under 4 KB (the host answers "retry", the client won't load it).
- Round 11 (2026-12-11): pumping didn't help: 197 pumps in 8 s, scratch still 0 bytes, and the slot file was rewritten
  right after each wait ended. The save runs as a Task (`SaveProcess`) whose continuations need the main thread, so
  blocking it stalls the write. No crash: the guard refused the empty save and B gave up after 5 retries. Now the host
  saves in two steps: the first request starts the save and answers "retry" while the redirect stays set; a per-frame
  check releases it once the scratch file is complete; the client's next try takes that file (if under 45 s old).
  Logs: `snapshot: save started`, `snapshot hold N s: ... redirect hits N` (TRACE), `snapshot: save finished after`.
  Open: on a level change Core drops clients when the snapshot isn't ready, and they reconnect. A Core "snapshot
  pending" path would avoid that.
- Round 12 (2026-12-11): the two-step snapshot started, but nothing was written in 45 s (scratch 0 bytes, save system
  idle, redirect asked 1-3x). Our own PlatformFileInfo for a folder outside the game's save root never gets written; in
  rounds 10-11 the game's retry went to the real slot file once the redirect was gone. Now the redirect renames instead:
  while a snapshot save runs, GetLevelFileInfo / GetFileInfoFromSaveName get the name `coopsnap-host`, so the game
  writes its own kind of file in its own slot folder under that name (never over the level's file). The host reads it
  and deletes `coopsnap-host*` there. The hold also pumps ProcessSaveQueue every 0.25 s and logs queue and error-ticket
  counts. Look for `snapshot: writing to <path>`.
- Cloud review of the join path against the game's native code (xrefdump call graph + llvm-objdump, 2026-12-11):
  - `SaveSystem.SaveRepairedLevel` calls `GetLevelFileInfo` itself, then runs the generic `SaveProcess` Task with
    `Task.RunSynchronously`. `Undefined` means that task had not finished; the rest runs on later frames.
  - `ProcessSaveQueue` only runs queued metagame saves (`ExecuteMetagameSave`), so pumping it never helped a level save,
    and could push a metagame save through our rename. The pump is removed.
  - `GetFileInfoFromSaveName`'s only caller is `GetLevelFileInfo`, so only that one is renamed now.
  - Other `GetLevelFileInfo` caller: `ExecuteSaveImplementation`, the normal save. A normal save during the hold writes
    its level file under our name, and that copy is then deleted, so it is lost; the player's level file is never
    overwritten.
  - Client: `LevelManager.LoadSaveData` = `GetSaveForLevel(levelID)` then `LoadLevel(header file, stats, ref result,
    null)`, and `LoadLevel` = `LoadLevelImplementation(file, ref stats, false)` + logging. Our `Join_LoadSaveData`
    replacement makes the same call with the same `false` and no callback; `LoadPerformanceStats` is 7 longs
    (blittable). Nothing else found on the client path.
  - Next PC run: if the host still logs `gave up waiting`, grep the host's `Player.log` for TPS `Log.Error` save lines
    (`SaveRepairedLevel` logs its failures there).

## Finding a crash without screen control

- `-FailFastSeconds N` (default 20): once one copy crashes, aborts or ends with `fail>0`, the others are stopped N s later instead of waiting at a barrier or `wait-session` until their step timeouts (up to 10 min). The summary says "stopped early". `0` turns it off.
- `-Trace` (coop.cfg `trace_hits=1`): the first call of every hooked method is logged (`[coop] hit <PatchClass> -> Type.Method`).
  When the process dies with no exception, the last `hit` lines in `LogOutput.log` name the hooks that were running.
- `-Skip A,B` (`skip_patches=`) leaves patch classes out; `-Only A,B` (`only_patches=`) applies only those (the frame pump
  always). Halve the list per run to find a crashing hook. The `TPMCOOP_SKIP` environment variable adds to `skip_patches`.
- Shared native code: IL2CPP folds identical method bodies into one function, and a hook on one of them runs for all of them
  (live test 2: `StaffZone.SetDisplayName` was the same code as 136 trivial setters). `museum/tools/patchcheck.sh` (cloud)
  checks every patch target against the game's method addresses; the plugin also refuses, at run time, a patch class whose
  target has the same native code as one already patched (`[coop] patch X refused: ... (folded methods)`).

## Licence block on test copies (2026-12-11 to 13)

Since 2026-12-11 midday, test copies A and B stop at the game's Denuvo dialog "The server is not reachable" before Unity starts.
They had run fine that morning. The owner's normal install reaches the menu on 2026-12-13. Never answer, bypass or alter the
copy protection. Possible causes, each with a check that needs no change to it:
1. The mod loader's `winhttp.dll` proxy (BepInEx doorstop) gets in the way of the licence check's online request. Runs used to
   pass on a cached licence, and the first online renewal then failed. Check: one launch of copy A with `winhttp.dll` renamed
   aside (vanilla copy, no mod). If that reaches the menu, switch the copies' proxy to `version.dll`, which doorstop supports,
   and tell players (the player installer also uses `winhttp.dll`).
2. The copies are an older game build than the updated install. The copies are hard links, and a Steam update writes new
   files and renames them over the install's names, so the copies keep the old binaries (and their private, patched
   globalgamemanagers comes from the old build). Check (read only, starts nothing): `check-copies.ps1`. It prints the Steam
   build id and update time, the key binaries of the install and each copy side by side, and every file that is no longer
   the same file. If it says STALE: `check-copies.ps1 -Refresh` then `make-test-copies.ps1` (owner's go-ahead; writes only in
   the copies), then one launch.
3. Activation is tied to the install folder and limited per day, and many launches on 2026-12-11 used it up. Check: a single
   launch after a quiet day. Keep launches minimal anyway: `museum-all` (one launch), and the harness startup check (PR 206)
   stops at the first blocked copy.

### Round 13 (2026-12-14): past the licence dialog, first live join, crash on client hire

- `check-copies.ps1`: both copies match the installed build (Steam build 26582093, 2026-11-27). They are plain copies now
  (9318 files with the same size and date, 0 hard links), not hard links. No refresh needed, so a stale build was not the cause
  of the Dec 11-13 licence block; the dialog did not appear today. Calling it with `powershell -File` reads `-Names A,B` as one
  name: leave `-Names` out (default A,B) or call it from inside PowerShell.
- museum-all: the copies started, B joined and stayed in sync (both expect-no-resync clean, B matched the host on pause, speed,
  ticket price, room/item/staff counts) for about 90 s, then both crashed (c0000005 in coreclr) at staff-actions step 58,
  `[client] hire`.
- Cause (cloud, decompiled interop): Il2CppInterop's generic wrapper `GameEvents.Raise<TEvent>(ref TEvent)` passes the address
  of the boxed object pointer (boxed event structs) or the struct's bytes reinterpreted as an object (blittable event structs)
  instead of the address of the struct data. Every `GameEvents.Instance.Raise/RaiseImmediate(ref e)` in the plugin (26 call
  sites; the first one hit live was ApplyHire -> RaiseHire on the host) was broken. Fix: `GameEv.Raise/RaiseImmediate`
  (museum/src/Actions/GameEv.cs) invokes the same inflated IL2CPP method with the right argument. Non-generic wrappers such
  as `CharacterLogic.OnStaffHire(ref Hire)` unbox correctly and are unchanged.
- `speed 3` failed 3 times (the game stops at index 2): scenarios now use `speed max`.
- Still to look at: B's "Destroy hasn't been called on CharacterAppearance" burst 8 s before the crash; the newest-item digest
  differing (A id 1606, B id 2663, same count); the Tiles_Flood patch refused at startup (307 applied, 1 failed).

### Round 14 (2026-12-14): hire never completes; client crash on a second hire of the same applicant

- museum-all with PR 219: B's hire no longer crashed, but n.staff stayed 0 on both copies for 120 s; then A hired the SAME
  applicant and B crashed (coreclr 0x1d1fdd) within a second. "speed max" passed. The licence dialog did not appear.
- Cause [xref]: a hire is two steps. CharacterLogic.OnStaffHire creates the StaffInstance, spawns it hidden and pushes a
  CursorModePlaceCharacter on the local cursor; the staff member only joins StaffManager when dropped (PlaceInWorld raises
  Staff/HireCompleted). Every copy that applied the hire got it stuck on its own cursor, the bot never dropped it, and the
  applicant stayed in the pool, so it could be hired again while held.
- Fix (HirePlace.cs): only the hiring player's copy runs the hire (the host checks and reserves the applicant for that player);
  the drop goes out as op `hire.place` (applicant, x/y/z, zone) and every other copy runs the hire under the host's ids and
  drops it there at once through the same cursor mode (SetPosition + PlaceInWorld). Reserved applicants cannot be hired by
  anyone else (toast). The bot's `hire` step now drops the new staff member at its spawn point. The host logs every client
  request it applies or refuses ("host applied request ...").

### Round 15 (2026-12-14 17:03): client froze, rejoined, and quit during the reload

- museum-all (PR 225): no hire step reached. B froze about 2 min 45 s in coop-two's wait (cause unknown; last lines were guest sync
  and three applicant.resync requests), A dropped it after 30 s of silence, B rejoined, and while unloading its museum for the
  reload B's game logged "ManagedEntityDirectory._lookupLevel isn't empty. 27 remain, including Guest_1099511630643" and quit
  0.3 s later (0xFFFF7001, no crash dump). No FAIL lines before that; A's first join and B's rejoin were each refused once with
  "The host could not save the game" and then retried.
- The 27 are client-range ids: guests the client made whose spawn GuestSpawn refused, so the unload never destroys them. Fix:
  `Ids_LevelExitClean` (VerifyOnLevelExit prefix) drops client-range guests from both directory lookups first (patchcheck ok).
  The freeze itself is not explained yet.
- Freeze leads: the last lines before it were three applicant.resync requests in a row (the pool fingerprint never matched after a
  full resync) plus 49 "Destroy hasn't been called on CharacterAppearance" errors in one frame (applicant appearances dropped by
  the resync). Changes: a client stops asking after 2 resyncs that did not fix the mismatch and logs both fingerprints and pool
  sizes; applicant.full logs a pool-count difference; a `STALL main thread did not tick for N s` line (over 5 s) goes to
  LogOutput and coop-autotest.log, so the next freeze shows its length and what ran just before (level loads also show up).

### Round 16 (2026-12-14 19:48): hires placed but never added; client quit again on an in-place reload

- museum-all (PR 235). The hire step reached PlaceInWorld on both sides but `n.staff` stayed 0 everywhere: the client's hire.place
  carried 0,0,0 (sent before the character had a position), and the host's later hires waited for "the staff member on the
  cursor". The game only adds staff in StaffManager.OnCharacterArrived, which follows CursorModePlaceCharacter.RequestExit, not a
  direct PlaceInWorld. applicant.resync ran 26 times (the in-a-row cap reset on brief matches). DescribeLook threw on a null
  TintColors. After an n.items difference (814 vs 812) B resynced, the level-exit cleanup dropped 71 guests, and B quit with
  0xFFFF7001 anyway, so the leftover guests were not the cause.
- Changes: placement drops via RequestExit (clearing the drop warning once) at a guest's spot, and the drop that a remote
  hire.place makes is not echoed back; the applicant resync cap is rolling (3 asks per 10 min); TintColors guarded; a resync or
  rejoin while the host's museum is already loaded now leaves to the main menu and comes back through the career map instead of
  QuickLoadRoutine in place.

### Round 17 (2026-12-14 21:28): hires work; the client still quits leaving the level for the main menu

- museum-all (PR 237, results 20261214-212845). Every hire step passed (client, host and both at once; n.staff reached 5), and
  hire.place carries real coordinates. FAIL 111 (one n.staff notice, cleared) and FAIL 123 (TakeLoan "already taken", as in
  round 16).
- At 21:34 host and client hired at the same moment: B's replay of the host's HireStaff #24/#25 failed ("that applicant is no
  longer available"; the applicant pools had drifted), B asked for a resync, A resynced it after 3 n.staff mismatches. B took
  the new path ("leaving it for the main menu first"), GameTime.Destroy ran, the level-exit cleanup dropped 44 client guests,
  the game logged that 2 host-range guests remained (Guest_1615), "scene changed from Level_City_Optimised to Main", and B
  quit (-36863 = 0xFFFF7001, no dump). So it is any level exit on the client, not the in-place reload.
- VerifyOnLevelExit only logs (checked in GameAssembly: three Verify* calls and Logger.LogMessageNoLevelCheck), so the leftover
  guests are a symptom. -36863 is the same native death as the load crashes of rounds 2 and 9, which were hook trampolines.
- New: `to-menu` step (GameApp.SwitchGameModeToFrontEnd) and a client `resync` step. `level-exit` (one copy, solo: museum ->
  main menu -> museum -> main menu) tells whether a plain level exit survives with all hooks; if it dies, bisect with -Only/-Skip
  on it (a few minutes a run). `level-exit-coop` does a join and two client resyncs.
- Open: when the pools have drifted, the client's replay of a host hire fails and forces a resync; it should not.

### Round 18 (2026-12-14 22:11): a plain level exit survives on one copy

- level-exit on copy A alone (solo, all hooks, -Trace): 18/18 passed, museum -> main menu -> museum -> main menu, exit code 0,
  no dump. The exit hit GameToast_Release, Track_GameTimeDestroy and Ids_LevelExitClean and nothing else. So the quit of rounds
  15 to 17 is co-op (client) specific: next is level-exit-coop.
- The first try failed with "scenario 'level-exit' not found": -Deploy copied a DLL built before the pull. run-autotest now stops
  when the DLL is older than any museum source or scenario file (-Force overrides), and `-Build` builds before deploying.
- Cause found in the cloud (xref): the three on-demand "join" hooks on SaveSystem.GetSaveForLevel(LevelID, ..) and
  GetSaveHeaderForLevelID(LevelID) take a LevelID by value, the same targets whose first call killed run 3 (-36863). They were
  applied at the join, the join never called them (Join_LoadSaveData answers first), and the first callers afterwards are
  GameApp.PromptSaveProgress, LevelManager.GetLatestSaveConfig (QuickLoadRoutine) and FrontendV2UI.RefreshCareerAndSandboxPanels
  (main menu, right after "scene changed to Main"): exactly where the client died in rounds 15-17, and why solo never did.
  Removed; the join needs only DoesLevelSaveFileExist (int) and LoadSaveData.
- Still applied and the same shape (STRUCTARG in patchcheck, 11 hooks): Wallpaper_Fill, Hs2_ThemeClaim, Sys_VisitorStart,
  Sys_TourPerm, Sim_AwardsProcess, Lvl_Up, Twitch_TriggeredSingle, Ui_SpiritGate, Ui_HabitatGate, Ui_TerrariumGate,
  Ui_VisitorRequest. Check -Trace for a `hit` line from any of them followed by a clean run; if one ever precedes a -36863,
  refuse STRUCTARG in PatchGuard as for Nullable.

### Round 19 (2026-12-14 23:01): the client still dies leaving the museum, without the LevelID hooks

- level-exit-coop at PR 242 (results 20261214-230101): join OK; the first `resync` step passed in 5 s without a reload (the
  host did not resync: the step only waits for "in the level, no join running"; to fix); the second did reload, B logged
  "leaving it for the main menu first", GameToast_Release, GameTime.Destroy, VerifyOnLevelExit ("dropped 3 leftover client
  guests"), "scene changed from Level_City_Optimised to Main", and died (-36863, no dump, no Application:quitting). So removing
  the LevelID hooks was not enough (or not the cause). Hs2_ThemeClaim (a by-value struct hook) was hit on A twice with no
  harm, so STRUCTARG hooks are not always fatal.
- Next, to split it: `-Cfg` (extra coop.cfg lines) and `level-exit-leave` (the client leaves the session, then the museum).
  Runs: level-exit-coop -Cfg guest_sync=0 (no puppets or fallback guests), level-exit-leave, and level-exit-leave with
  guest_sync=0 if needed.

### Round 19b (2026-12-14 23:08-23:28): guest sync is the trigger

- R1 level-exit-coop -Cfg guest_sync=0 (20261214-230858): B survived leaving the level, but the career reload from the main menu
  never finished ("the career did not load in 180 s", scene LevelSelect was up) and the reconnect never fired for 7 min
  (Runner waits while GameApp.IsLoading: probably stuck). Diagnostics added: JoinFlow logs the career wait state every 20 s,
  Runner logs "waiting for the game to finish loading before connecting".
- R2 level-exit-leave (20261214-232230): B left the session, then the level, and died (-36863) after "level exit: dropped 2
  leftover client guests". R3 the same with guest_sync=0 (20261214-232551): PASS, normal shutdown.
- So the client's guest handling (puppets with actions off, fallback guests, refused local spawns with client-range ids) leaves
  the level in a state its teardown cannot survive. Fix: `GuestSync.PurgeForLevelExit` on GameApp.SwitchGameModeToFrontEnd
  (prefix) and GameTime.Destroy (catch-all): puppets get their actions back, every client-range guest in the directory is
  destroyed with CharacterManager.DestroyCharacter. Logs "guests: leaving the level (...)". Confirm with level-exit-leave and
  level-exit-coop.

### Round 19c (2026-12-15 00:20): the purge ran, the client still died

- level-exit-leave (20261215-002010) and level-exit-coop (20261215-002606) at PR 245: the purge logged "5/9 puppets unfrozen,
  7/13 client guests destroyed, 0 failed", then the very same 7/13 were still in the id directory at VerifyOnLevelExit and B
  died. DestroyCharacter is deferred and the switch to the main menu followed at once. Breadcrumbs: two "Destroy hasn't been
  called on TPS.Game.CharacterAppearance" right before "scene changed to Main".
- Also seen: B stalled 125.8 s right after a join (STALL line; the host dropped it after 30 s and it rejoined), and Tiles_Flood
  refuses itself every start (ref struct target; known).
- Change: the SwitchGameModeToFrontEnd prefix now holds the switch (skips it) while client guests remain, and a tick re-issues
  it once the directory has none or after 5 s, logging how many were left. If B still dies, try -Cfg guest_fallback=0 and
  -Cfg guest_ai=1 to tell fallback guests from frozen puppets.

### Round 19d (2026-12-15 00:57-01:07): the hold never ran on the leave path

- level-exit-leave at PR 247 (20261215-005751), with guest_fallback=0 (-010102) and guest_ai=1 (-010400): B died every time;
  no purge or hold line at all. The client's leave is JoinFlow.LeaveHostGame -> GameApp.Debug_QuitToMenuDontSave, which goes
  straight to App.SetNextGameMode, not through SwitchGameModeToFrontEnd. 1, 1 and 6 client guests were left at
  VerifyOnLevelExit. Neither variant changed the outcome (so fallback guests alone and frozen puppets alone are not it).
- Change: the purge-and-hold moved to App.SetNextGameMode (callers: SwitchGameModeToFrontEnd, Debug_QuitToMenuDontSave and
  the frontend's own starts), re-issued with the same GameModeConfig. patchcheck ok. If B dies with 0 client guests left, the
  guests are innocent and the next suspect is the rest of guest sync (TryCreateGroup / SpawnGuest prefixes).

### Round 19e (2026-12-15 01:36-01:45): the hold works, the guests never leave

- level-exit-leave (20261215-013603) and level-exit-coop (-013924) at PR 248: the purge ran on both paths (8 and 12 client
  guests "destroyed", 5 and 7 of them not in CharacterManager), the switch was held 5 s, and every one of them was still in
  the id directory; B died as before. So DestroyCharacter does nothing for these guests (never spawned: GuestSpawn refused
  them). Whether they are the cause is still open.
- New coop.cfg switches to split it: `guest_refuse=0` (client-range guests spawn normally and are removed as strays after
  1.5 s, so they live a normal life) and `guest_block=0` (the client also generates its own guests; strays go). Runs:
  level-exit-leave -Cfg guest_refuse=0, then -Cfg guest_block=0.

### Round 19f (2026-12-15 01:54-02:00): neither switch helps; no local spawns were refused at all

- level-exit-leave with guest_refuse=0 (20261215-015420) and guest_block=0 (-015734): B died both times. No "local guest ...
  not spawned" line in either run, so the client-range guests are not refused local spawns. 2 and 9 left after the hold
  (1 and 7 not in CharacterManager).
- Lead: replays whose id pin failed ("ids: host counter N is taken here; not pinned") create guests with client-range ids;
  a replayed group with a scheduled arrival never spawns on a client (the arrival timer is blocked). Diagnostics added:
  `Ids_ClientGuestOrigin` (AddReference postfix) logs the first 15 client-range guests with the managed stack and the
  replay/factory flags, and the purge lists each victim (listed, spawned, destroying, group).

### Round 19g (2026-12-15 02:05): what the leftover guests are

- level-exit-leave (20261215-020503), purge listing: 7 client-range guests. 3 spawned, in CharacterManager, no group: our
  fallbacks. 4 not spawned, not in CharacterManager, in client-range groups 630648 and 630653: replayed guest groups whose id
  pin was refused ("ids: host counter 1619/1621 is taken here; not pinned"), i.e. duplicates of groups the client already had
  (the join save), created again with client ids and never spawned (arrivals are blocked on a client). None was marked
  destroying after DestroyCharacter, and all were still registered after 5 s: DestroyCharacter only queues.
- Fixes: a replayed guest group whose pin is refused is skipped (it already exists here); after the hold, whatever client
  guests and client groups are still registered are destroyed directly (GuestInstance/GuestGroup.Destroy) before the switch,
  logging how many remain.

### Round 19h (2026-12-15 02:13-02:23): the level-exit death is fixed; the career reload after it hangs

- level-exit-leave (20261215-021259): PASS 16/16 on B, normal shutdown. The duplicate replayed groups were skipped ("host id
  1617/1619 already exists here"), the two fallbacks were destroyed directly after the hold, 0 left, no "level exit:
  dropped" line. level-exit-coop (-021712): B survived the resync's exit too, but the career reload from the main menu then
  hung: "mode GameModeCareer, map True, app loading True" for 180 s. App.IsLoading is set and cleared only by
  App.TransitionToNextGameMode / LoadlessTransitionToNextGameMode (coroutines), so the career's mode transition never ended
  (the first career load at the join, right after boot, always ends).
- Change: an in-level resync/rejoin is in place again (QuickLoadRoutine), now after destroying the client's guests directly
  (`PurgeForLevelExit(why, direct: true)`); `reload=menu` in coop.cfg keeps the main-menu route for comparison. The `resync`
  test step now needs a reload to have started (the first one used to "pass" without any).

### Round 19i (2026-12-15 02:39-02:57): the host never answered a client's resync request
- Run I1 (level-exit-coop, PR 254): FAIL 10, `[client] resync ... waiting for the host's save (no reload started yet)`.
  B asked for a resync twice; the host log has no resync line at all.
- Cause (Core): `MsgType.Resync` called `StartLoad(p, false)` once. Museum's snapshot is two-step (the first
  `SaveSnapshot` only starts the save and returns null), so StartLoad returned false and nothing retried. Level changes
  already retried through SaveWaitTick; resyncs did not. This is also why the first resync "passed" earlier with no reload.
- Fix: the host remembers the request (`Peer.ResyncAsked`) and `ResyncRetryTick` retries every second until the save is
  ready, giving up after SaveWaitSeconds. Test: `[lifecycle] ResyncWhileSaveNotReady` (fails without the fix).

### Round 19j (2026-12-15 03:05-03:11): resyncs work; an applicant-pool resync froze the client for 91 s
- Run J1 (level-exit-coop, PR 255): the host retried B's resync until its save was ready ("B's resync started after 1.0 s");
  the in-place reload passed in 17.3 s and the digest matched. FAIL 14 only: B's main thread did not tick for 91.4 s, the
  host dropped it after 30 s, and its next resync step found no session. B rejoined by itself and the rest passed.
- The freeze began 3 s after the reload, at B's op applicant.resync: `Staff_PoolClear` (RemoveAllApplicants) hit at
  03:08:21.4, the first `Staff_PoolAdd` 25.6 s later, the "pools resynced" line after that, and B asked again at once
  (the freeze counted as time waited). Matches 2026-12-14 ("the client froze for minutes after" resyncs) and maybe C1's
  125 s stall after a join. Why the game's RemoveApplicant/AddApplicant are this slow here is not known yet.
- Change: applicant.full applies only the differences (keeps matching applicants, removes and adds the rest), times
  each phase in its log line (SLOW over 1 s), and restarts the ask timer after applying. The pool fingerprint ignores
  list order. Also seen: at the rejoin, the game said client GuestGroup_1099511630657 was "destroyed twice" (the direct
  purge and the level teardown both destroy it), followed by 9 CharacterAppearance "Destroy hasn't been called" warnings.

### Round 19k (2026-12-15 10:22-10:28): the freeze is in reading the host's applicants (definition lookups)
- Run K1 (level-exit-coop, PRs 257/258): same single FAIL 14 as J1. PR 257's timing line found it: "kept 8, removed 0 in
  0 ms, added 1 in 0 ms, read 62185 ms". Applying is instant; reading 9 applicants took 62 s (STALL 77.7 s, host
  dropped B). A smaller STALL of 23.1 s came during the first in-place reload (PASS 10 took 39.4 s).
- Cause: reading an applicant looks up its traits and qualifications with GameIds.Def, whose miss path rescans every
  loaded asset of the type (Resources.FindObjectsOfTypeAll) at most every 2 s by real time. A scan takes seconds, so
  during a long read every miss rescanned again.
- Change: GameIds.Def asks the level's DefinitionsDatabase for staff, qualification, character, upgrade, trait and guest
  group definitions; a miss rescans at most every 2 s or 20x the last scan's length (from the scan's end), never twice
  for an id missing at the last scan (30 s); scans over 0.5 s are logged ("ids: scanning loaded X assets took N s").
- Still open: "GuestGroup_<client id> ... destroyed twice" at the rejoin's level exit even with PR 258 (6 CharacterAppearance
  warnings after it); the teardown must reach the group some other way than GuestsManager._groups.

### Round 19l (2026-12-15 10:33-10:44): level-exit-coop passes; museum-all dies at a resync on a host-range leftover guest
- L1 (level-exit-coop, PR 259): PASS, the first clean pass (A 12/0, B 15/0). Both resyncs reloaded in place; digests
  matched. The applicant read is down from 62 s to about 5 s right after a reload (STALL 5.9 s and 5.1 s) and 0-1 ms later
  in museum-all; no "ids: scanning" lines. No "destroyed twice".
- L2 (museum-all): A FAIL 111 conflicts expect-no-resync (host saw n.staff desyncs: host 3/here 2, 3/4, 5/4; the third
  forced a resync); B FAIL 123 economy n.loans -1 (known). During the forced in-place reload B died (-36863): the game
  said "_lookupLevel isn't empty. 1 remain, including Guest_1615: Ginny Barnacle" — a host-range id, which the direct
  purge and the level-exit clean (client range only) both skip.
- Change: on a co-op client, the VerifyOnLevelExit clean drops every guest still registered, whatever its range, and logs
  how many were in the host's range.
- Open: staff-count desync in museum-all; the ~5 s first applicant read after a reload; TakeLoan FAIL 123.
- Staff desyncs in L2 (from the logs): #1 is conflicts.txt's same-applicant race. The host's hire counted at once, and B
  counted it only at the hire.place a second later, so there was one desync notice (A's FAIL 111). #2/#3 (staff-ops.txt
  13-15): the host's hire.place named an applicant B's pool no longer had ("replay of GameSpecific #26 ... that applicant
  is no longer available"), so B was resynced, and that resync is the one where B died.
- Change: every copy keeps a hire reserved for the hiring player until that player's drop (the hiring copy too), and the
  digest's n.staff adds hires in flight. The `hire` test step counts StaffManager.Staff itself. hire.place carries the
  applicant's full record ("app"), so a copy missing it re-creates it before replaying the hire.

### Round 19m (2026-12-15 10:53-11:00): M1 museum-all: the 60 s applicant read is back early on; host-range leftovers still kill B
- B froze 135.6 s and then 99.9 s at its first two applicant-pool resyncs, a few minutes after joining ("read 63479 ms",
  "read 69875 ms"; adding one applicant took 1073 ms). There were no "ids: scanning" lines, so the PR 259 scan throttle was not
  the cause: making the game objects while reading is slow early (and fast later, as in L2).
- B rejoined twice. On the second (an in-place reload) the level-exit clean dropped 2 host-range guests (e.g. 1631), and B
  still died right after. Dropping them from the directory at VerifyOnLevelExit is too late.
- Change: an applicant record is read as plain values; its game objects are only made for applicants actually added,
  with per-phase timings logged over 200 ms (traits, qualifications, attributes; definition, AddApplicant, identity,
  SetAppearance). The direct purge before an in-place reload also destroys host-range guests that CharacterManager does
  not list (the teardown would not reach them), and it runs even when no client-range guests remain.

### Round 19n (2026-12-15 11:05-11:45): M2 museum-all: making applicant qualifications takes ~20 s each; then barrier lockstep
- TIMEOUT at 40 min, no crash. B froze 665 s right after joining: 31 lines "applicant X: making its game objects took
  17.5-23.9 s (traits 0, qualifications ~21000, attributes 0)". Adding took ~3 s each (AddApplicant ~1.5 s, identity ~1.5 s).
  The PR 262 purge worked: "destroyed 50 guest(s) (1 unlisted in the host's range)", with no level-exit death.
- Native: `new Qualification(def, level, fc)` calls QualificationDefinition.CreateXPLevel(level), whose
  SpecialisationXPLevel.CalculateTotalXPFromLevel loops once per level. The level comes from WriteQual's
  `q.XP.Level`, read through the IXPLevelReadonly interface wrapper of a boxed struct, so it was likely garbage (huge) [guess].
- After B's freeze, every barrier timed out (300 s each) with the copies a barrier apart.
- Change: the qualification level is read through SpecialisationXPLevel (TryCast) and kept to 0..20 on write and on read,
  logging out-of-range values (5 at most). The same reader is used for the training and XP hooks. A timed-out barrier
  now aborts the run (critical=0 keeps the old way), so run-autotest fails fast.

### Round 19o (2026-12-15 11:54-12:32): O1 museum-all reaches step 355; host-only hire reservation; host native crash
- PR 263 worked: no slow applicants, no STALL, no barrier lockstep. The level clamp fired on the host 5 times
  ("qualification level -1051617008 (read)"), confirming the garbage level. 56 in-place reloads on B, none fatal.
- From #72 on the host's n.staff was the client's +1 for the rest of the run (329 desync lines, 56 resyncs). The host's
  `hire` steps also stalled twice ("waiting for the staff member on the cursor"). Cause [inferred]: since PR 261 a
  reservation counts as a hire in flight. A reservation the host kept for B after B reloaded (B's own reservations clear on
  its level load) counted on the host only, and it lasted 180 s per hire.
- The host (A) crashed natively at 12:32:29 (0xC0000005 in coreclr.dll +0x1d1fdd; dump TPM.exe.33128.dmp in the results)
  while B ran rooms `room-plan copy dx=12`. Not analysed yet.
- Other open items: items digest drift late in the run (newest.id host=1815 here=2868; n.items 815/869); ev.auction
  host=1 here=0; n.campaigns / ev.sponsors / ev.adoptads "host has no value"; TakeLoan FAIL 123.
- Change: when a player finishes (re)loading or leaves, the host drops that player's hire reservations (PlayerJoined/PlayerLeft).
- Host crash follow-up: the PC has no debugger (no cdb/WinDbg/dotnet-dump), so the dump is unread. B's log shows the host
  accepted the copy and streamed back 61 new ids (host 1885-2015) before it died; the room-plan step places with no
  placement check (dx=12), in a session that was desynced (rooms 24 vs 22). Change: run-autotest -Deploy sets BepInEx
  `[Logging.Disk] InstantFlushing = true` in each test copy (the host's LogOutput lost its last 12 s), and the host logs
  before and after building another player's room.

### Round 19p (2026-12-15 12:41-12:58): P1 museum-all: B dies 0.3 s into a resync load; host-range ids taken during loads
- B exited with -36863 0.3 s after "step join save" for a resync, with the last trace hit at MarketingCampaignManager.RemoveCampaign
  (the teardown). Its LogOutput stops 4 lines earlier than its autotest log even with InstantFlushing set, so the purge lines
  (if any) are lost. Cause not known yet. The host was fine. TakeLoan FAIL 123 did not recur.
- The resync came from "replay of GameSpecific #32 from player 0 failed: no such plot", after "ids: host counter 1854 is
  taken here; not pinned". Items drift had the same cause (newest.id host=1756 here=2807): the client's counter moves to
  the client range only once the level is up (JoinFlow), so objects made during the load take host ids from the save's next id on.
- n.staff still one apart from #115 (62 desync lines vs 329 in O1); no "hires: dropped" lines, so the stale reservation is
  not the (only) cause.
- Change: while the host's save loads, JoinFlow checks the level id counter every frame and moves it to the client range as soon
  as it is in the host's range (EnterClientRange accepts a counter that was already moved).
- Also: a replayed hire whose applicant is missing on the client ("waiting for its hire.place") now reserves it there too, as
  the host does. Without that the host counted a hire in flight that the client did not, one likely source of the n.staff gap.

### Round 19q (2026-12-15 13:15-13:56): Q coop-two hiccup, Q2 coop-two PASS, R museum-all to step 311 on a5c5985
- Q: the host never started hosting at wait-session; the rerun Q2 passed (A 17/0, B 24/0) with hosting on time. One-off.
- R (results 20261215-132347): reached pairs step 311 (~31 min, the furthest clean stretch since O1). No slow applicants and no
  level-exit deaths, so the PR 262/263 fixes hold.
- The early counter move fired (43 "moved the counter" lines) yet 141 "host counter N is taken here" lines remain, every
  other id (1617, 1619, ...). So some ids are still taken on the client in the host range after the move.
- n.staff host=5 here=6 from #218 (later 6/7), n.items 813/867, rooms 24/22 late, sum.salary host=21679 here=43361
  (doubled on B, step 138), newest.id host=1756 here=2807. ev.auction 1/0; ev.sponsors and ev.adoptads "host has no value";
  n.loans FAIL 123 is back. The host's `hire` step stalled "waiting for the staff member on the cursor" at 218 and 303.
- B loaded the epoch 43 resync and was out of step again within 1 s (n.staff 6/7, n.items 813/867): the save or the first
  ticks after it leave B ahead. The host asked again at 13:56:06 (B logged no resync start) and at 13:56:09; B quit with
  -36863 about 1 s after that save arrived (LogOutput lost its last ~5 s again).
- Log digging (read-only): the clashes start in coop-two right after joining: every guest group the host makes (host ids
  1617, 1619, ... one group plus one guest each) finds its id already taken on B, so B skips the group and makes the host's
  guest as a fallback 3 s later. Nothing should hold ids at or past the host's counter after the load, so something on B does.
  At the first digest n.items matched (814) but B's newest item was 2661 against the host's 1606. Neither copy logs a staff or
  item roster on a desync, so the extra staff member and items cannot be named from these logs.
- Changes: (1) core: a resync that did not help (the same keys out of step within 20 s of the load) holds the next automatic one
  back 30 s after the load, doubling to 300 s; "resyncing" is only logged when a load really starts. (2) Museum: the join logs
  a census of objects in the host's free range (host counter up to the client range) when the level comes up and when it is
  declared up, and each "is taken here" line names the type that holds the id.

### Round 19r (2026-12-15 15:48-16:25): S museum-all on 7b7c88e (PR 267): the client's ids of the host's museum differ
- Ran 37 min to step 355; the host died natively in coreclr+0x1d1fdd (0xc0000005, .NET Runtime 1023) 0.3 s after the client
  sent a room-plan copy right after a resync, the same as O1. Dump: results\20261215-154806\A\TPM.exe.28528.dmp.
- The repeat-resync hold works: 48 "did not help" lines, 21 resyncs (about 56 in R over a similar span), no client death at a
  resync. Resyncs never fixed n.items/n.rooms: the load itself recreates the difference.
- The id census found the cause of the clashes: after every load the client holds ~1046 objects in ids from the host's
  counter up (567 GameItemInstance, 412 ProceduralConnectionPoint, 16 RoomInstance, 16 FloorAreaPlotInstance, 22
  InteractionInstance, 14 InteractionLocator). Loading a save gives these objects fresh ids from the save's counter, so the
  client's ids for the museum's items, rooms and plots are not the host's. The 42 "is taken here" lines name GameItemInstance
  (33), ProceduralConnectionPoint (8), FloorAreaPlotInstance (1).
- Likely crash cause: RoomPlan.Capture (and many client requests) sent the client's own ids. After a resync those ids are
  ones the host has since given to its own new objects, so the host built the room under the wrong parent area.
- Changes (IdAlign): the host's counter jumps past the joiner's load range when the snapshot's save data is made; the snapshot
  (format 2) carries a table of the host's items, rooms and plots by definition and place, and the client maps every object
  whose id differs once the level is up. Client requests and room plans now carry host ids (BuildNet.Id = HostId; item,
  area, room, plot, support, station, main and reno args use GameIds.Str).

### Round 19s (2026-12-15 16:50-17:20): T museum-all on d36beca (PR 268): ids align; both copies die after the room copy
- Id alignment works: each load maps 599 objects (261-266 same id), the host's counter jumps ~2150 per snapshot, nothing
  sits in the host's free range any more, "is taken here" fell from 42 to 14 (staff, guest groups, items made at the edges).
- 116 host objects are never found on the client after the 5th load (host n.items 934, client 818). The log gave no names;
  it now lists up to 8 missing or short keys with the item definition's name.
- Once (step 235) the client's reload brought up its OWN museum of the same level (30 rooms, 1276 items, 1 staff): the table
  matched 0 of 979. Now the client asks for the host's save again when under a quarter of the host's objects match.
- Both copies died in the same second (coreclr+0x1d1fdd, FailFast, 4th time) right after the host built the client's copied
  room (61 items) and the client built it from the host's broadcast. No exception text, LogOutput lost the end, and the
  first-call trace had long gone quiet. Building a room from a plan now re-arms the trace and notes each stage (area, items,
  events, done), so the next run shows the last hook that ran.
- Both copies also logged "Trying to place destroyed item ... Item_Door_Building_Museum_NH_Side_V1 Entity.Null" at 17:17:15.

### Round 19t (2026-12-15 17:29-17:58): U museum-all on d477f1a (PR 269); the room-copy crash found in the dump
- Both copies died ~6 s after the copied room was built, with no hook in between (trace: room plan 1-4 done, then only
  per-frame hooks). Run T's host dump (58 MB, staged and read with python minidump): faulting thread stack
  GameApp.Update -> GameModeSandbox.OnUpdate -> GameSystems.Update -> NavMesh.OnUpdate -> NavMeshInstanceData.OnUpdate ->
  Level.AddToNavSources -> NavMeshUtils.AddToNavSources/AddFloorArea/AddFloor -> AddWallsUsingNavSourceMesh+0x29, which reads
  FloorAreaInstance field 0xa8 (get_Visual) with no null check. Our Building.Create made the floor area with its
  constructor and never ran Initialise/CreateVisual, so the next nav mesh rebuild (a few seconds later) hit a null Visual.
  The access violation in game code ended in coreclr's FailFast because GameApp.Update runs under our patch.
- Fix: Building.EnsureVisual runs Initialise (when Wallpaper is null) and CreateVisual (when Visual is null) on a floor area
  we create, and logs what it had to do.
- The 116 missing items are named now: landscape scenery (Item_Editor_Scenery_* trees, bins, block piles) that the host has
  twice at the same spot and the client once ("short ... 1/2"). Where the host's second copies come from is still open.
- Also seen: sum.salary about double on the client (25884/50473), n.staff off by one around staff-ops, ev.auction 1/0, and
  n.campaigns / ev.adoptads "host has no value".

### Round 19u (2026-12-15 18:00-18:50): V and W museum-all on PRs 270-271
- V: the host quit by itself (exit -36863, no dump, no log line) about 34 s after a host hire at defs-sweep step 240. Open.
- W (3da2518): reached the room copy; the host died (coreclr+0x1d1fdd, 0xC0000005) right after "room plan 1 area". The dump's
  saved fault context (CONTEXT record on the stack, found by its ContextFlags) puts the fault at
  FloorAreaVisualWallOccluders.Rebuild+0x24d reading OwnerRoomInstance (FloorAreaInstance field 0xd8) as null, called from
  RefreshTileData -> OnTilesChanged -> RebuildVisual -> FloorAreaVisualBuilding.RebuildWalls -> RebuildCorners ->
  WallCorners.Build. With PR 270 the area had a visual, so the wall pass now ran before the RoomInstance existed.
- Fix: Building.Create makes the RoomInstance first, then EnsureVisual / RefreshTileData / RebuildVisual (trace note
  "room plan 1b visual").
- Also seen: sum.salary about double on the client from the first staff check (staff.sal now lists each salary), hires at
  steps 301-303 time out waiting for the staff member on the cursor, the "conflicts" hire gives +2 staff on both copies, a
  fire (step 159) does not reach the client, and the client reloaded once around step 235.
- Tip: an.py now takes the exception's thread; for a FailFast dump, read the CONTEXT record on the stack, not the stream's.

### Round 19v (2026-12-15 19:00-19:25): X museum-all on bba0d94 (PR 274); the room copy works, the room move crashes
- The copied room is built on both copies now (rooms 40702 and 40836, 61 items each, "initialised, has a visual").
- The host died (0xC0000005, no dump) applying the client's room.move on the copied room (last line "host applied request
  GameSpecific room.move from player 1", step 361). Reconcile set LocalPosition / SetParent on an area still registered in
  its parent's tile data. Fix: Building.MoveArea follows the game's room cursor (pick up: DeregisterChildren, Deregister,
  RebuildWalls(false), SetParent(null); place: SetParent(target), target.RefreshTileData, OnTilesChanged,
  RefreshTileDataChildren, Register, RegisterChildren, InvalidateAllItemBounds), with trace notes "room move 1-5".
- A 220 pass / 14 fail, B 290 / 24. Open: n.staff host 2 / client 1 right after both hired at once (first desync, then
  resyncs all run); n.items off by one both ways (97 desync lines); +2 instead of +1 at conflicts 91, items 173, pairs 311;
  host hire at 303 times out on the cursor; client n.loans no -1 at economy 123; client stuck Loading at 138/245/263/290;
  n.campaigns, ev.sponsors, ev.adoptads "host has no value"; ev.auction 1/0. staff.sal never compared (client Loading).
- Harness note: the Museum repo on the PC is D:\tpm-coop-test\repo; pass -Build after a pull.

### Round 19w (2026-12-15 19:31-20:01): Y museum-all on 17d02ca (PR 275); the room move works, the delete crashes
- The host's room move ran all five stages ("room move 1-5 done"). The client's own move step (360) still timed out at
  14,82 (want 26,88): the host applied the request only after the step had given up.
- Both copies died (0xC0000005, no dump) at the delete step 365: the host in RoomInstance.Close -> SellBuilding ->
  ExecuteSellItem -> OnBalanceUpdated, the client in RoomInstance.Close for its own room.open open=0 on the same (copied,
  moved) room. Run X died at the same step: its last LogOutput line (room.move) only lagged.
- The dumps were in C:\Users\Admin\AppData\Local\CrashDumps (Windows' default; no LocalDumps key for TPM.exe). Host:
  SellBuilding -> RoomInstance.Destroy -> DeregisterInternal -> EvictOccupants+0xee; client: delayed Room/Close ->
  BuildLogic.OnRoomClose+0x12b. Both read a DynamicBuffer of the room's ECS entity (GetBuffer on Entity.Null: a garbage
  pointer). Building.Create never called RoomInstance.CreateEntity, which CursorModeRoomBuild.CompleteBuildInternal calls
  right after the constructor. Fixed; Create also logs a floor area or room left with no entity.
- Salary: every client staff salary is exactly double (5427 / 10855, 5000 / 10000, 2520 / 5040). StaffUtils.CalculateSalary
  reads SandboxManager (IsSandboxGame), and the sandbox rules (SandboxSettings.SalaryMultiplier and the rest) live in the
  sandbox slot's settings file, not in the level save, so the joiner kept its own. Fix: snapshot format 3 carries the host's
  sandbox settings (SandboxSync); the client sets them when the level comes up.
- Also: the conflicts hire gives +2 on both copies with no refusal logged (maybe two different applicants: pools drift);
  hires 301/303 (host) and 239 (client) time out on the cursor; client n.staff -2 at 153 and 0 at 159; n.loans no -1 at 123;
  newest.id differs at 326 (host 19105, client 5568).

### Round 19x (2026-12-15 20:14-20:39): Z museum-all on 5a42f28 (PRs 276, 277)
- The host died at "room plan 1 area" building the client's copy: dump (CrashDumps) shows FloorAreaInstance.CreateEntity ->
  AddECCursorSelectable -> FloorAreaECSUtils.RebuildTileBuffer -> GridArray.get_Item on a null grid. PR 277's fallback created
  the area's entity right after Register, before any tile data. Now it runs after RefreshTileData/RebuildVisual, only if
  the area still has no entity.
- "sandbox settings (level up): no SandboxManager here yet" x13 on the client: the client plays the host's save in career
  mode (GameModeCareer), so there is no SandboxManager and CalculateSalary never reads sandbox rules there. sum.salary still
  off (host 29135 / client 39941). Fix: after every hire's drop the host sends the salary it got (SetSalary, silent), so
  every copy ends with the host's value (HirePlace.HostSalary).
- Same open list as Y: n.items off by one (382 desync lines), n.staff +1 after the conflicts hire, hire cursor stalls (239,
  303), n.loans no -1 (123), ev.* "host has no value", ev.auction 1/0, client Loading during resyncs, and "room-plan needs a
  co-op session" right after a resync (354).

### Round 19y (2026-12-15 20:48-21:10): AA museum-all on af53647 (PR 278)
- Copied rooms built on both copies; "no ECS entity after its tile data; creating it" fired for both areas (no crash); the
  host's room move ran; no salary mismatch all run (the host sent 9 SetSalary).
- New: the client failed to replay the host's SetSalary for the host's own hires ("no such staff member", 5 times, each a
  resync): it arrived while the client was still dropping the hire (up to PlaceSeconds). Fix: the host's own hire carries its
  salary in hire.place ("sal"), set when the hire lands on the other copy; only a client's hire gets a SetSalary, after the
  host's replayed drop lands (the client already has that staff member).
- The host died at the delete (step 365) in BuildLogic.OnRoomClose+0x12b: the client's room.open open=0 and the host's
  DeleteRoom landed in one frame; Room/Close is a delayed event, so its listener ran on the sold room with no entity. Fix:
  a prefix drops Room/Close for a room that is no longer registered (logged).
- Still open: n.items off by one (555 desync lines), n.staff after conflicts (91) and fire (311: -2), host hire cursor stall
  (303), client move step (360) times out before the host applies the move, ev.* host-has-no-value, ev.auction 1/0.

### Round 19z (2026-12-15 21:24-21:44): AB museum-all on a4ee3bc (PR 279)
- Hire salaries line up (the client logs "salary 10540 here, the host's 5270" and takes the host's); no "no such staff
  member". sum.salary differs only at 141/144 after the client's own SetSalary on a staff member whose id drifted on the
  client (host 3511 = local 1099511631287): the host applied it, the client's sum did not change. Open.
- The host died ~7 s after DeleteRoom (365) in the same BuildLogic.OnRoomClose+0x12b, and the PR 279 guard never logged, so
  the room still read as registered. Now the guard also needs the room's entity to exist, and room.open refuses a room that
  is not registered or has no entity ("that room is being removed").
- Reached suite 13 of 15 (rooms). museum-all needs -TimeoutMinutes 120 once it gets past the rooms suite.

### Round 19aa (2026-12-15 21:52-22:12): AC museum-all on 8f28d06 (PR 280)
- Same crash: host, BuildLogic.OnRoomClose+0x12b, delayed Room/Close of the copied+moved room, right after the client's
  close and the host's delete. Neither PR 280 guard logged: room.open found the room registered with an existing entity,
  and the OnRoomClose prefix never runs (GameEvents calls listeners through delegates holding the original method pointer;
  an Il2CppInterop detour swaps the MethodInfo pointer). The buffer header read is garbage on a live entity, so the room's
  entity lacks the buffer OnRoomClose expects.
- Next run bisects: the host closes and reopens the copied room BEFORE the move (rooms.txt), and the autotest log now gets
  room.open / room move (entity before and after) / delete lines with each room's entity index:version.
- Also: n.staff host 2 / client 1 from step 90 (staff-actions), fire at 159 had no effect on both, sum.salary off by 40 at 245.

### Round 19ab (2026-12-15 22:21-22:46): AD museum-all on 1800a28 (PR 281); the move is what breaks the room
- The host closed and reopened the copied room before the move: both passed on both copies (room entity 2682:1 on A).
- The client's move request ran on the host only (room move 1-5, room entity 2682:1 still there and registered); the
  client never logged a move (its step 366 timed out at 14,82). Then the host's delete of the MOVED room crashed (OnRoomClose,
  as before), while the client deleted the same, unmoved room with no trouble.
- Fix attempt: MoveArea raises GameEvent.FloorArea.BeingMoved at pick up and FloorArea.Moved after the drop, as the room
  cursor does (ProcessRaisePendingBeingMovedEvent / Place). ApplyEdit now logs each room.move it applies (request or
  replay), to find why the client never applies the host's move.

### Round 19ac (2026-12-15 22:55-23:19): AE museum-all on 3e8fc41 (PR 282); the crash is a delayed close, not the move
- A 233 PASS / 6 FAIL, crashed after step 371 (DeleteRoom); B 302 / 16, stopped by fail-fast. Dump TPM.exe.40916-runAE-A.
- The dump's stack: GameEvents.ProcessEvents -> DelayedGameEvent.Raise -> GameEvents.Invoke -> BuildLogic.OnRoomClose+0x12b.
  The client's step 372 closed the room (room.open 0) 6 ms before the delete: Room.Close raises a DELAYED Room.Close that
  ran on the next frame, after SellBuilding had destroyed the room's entity and its buffers. Run AD's "the move breaks it"
  was the same timing. Fix (PR 284): a delete within 3 frames of a close we applied is sold 3 frames later.
- The client logged the host's room.move replay but never moved (no trace); PR 283 logs what Reconcile compares and any
  replay the client refuses.
- Other FAILs as in AD: resyncs (161, 281, 350), sum.salary (141, 144, 245), "host has no value" for campaigns/adoptads/
  sponsors, hire stall at 301-303 (n.staff 6), n.staff +2 at conflicts 91, n.loans at 123.

### Round 19ad (2026-12-15 23:36-23:59): AF museum-all on c82fea7 (PR 284); rooms suite passes its deletes
- PR 284 held: both room deletes ran without a crash. A crashed later, at gaps-sweep's g-staff barrier: dump
  TPM.exe.38076.runAF shows our managed code (coreclr frames under MonoBehaviourCallbackHooks.Update) calling
  BufferHeader.EnsureCapacity -> SetCapacity on a garbage header: staff.count (HandlerSync2.StaffCountRaw) wrote the room's
  EDBStaffJob buffer through a header it read before StaffWorkSchedule.AddEntityJob, and never checked the entity has the
  buffer. Fix (PR 286): Exists + HasComponent<EDBStaffJob>, header re-read and sanity-checked after AddEntityJob.
- room.move: the host's reconcile saw moved=True, but its final plan (sent to B) had the old spot: the game places a floor
  area by its LocalAnchorGrid and the test only shifted LocalPosition. PR 285: the test shifts the anchor too.
- rooms "both delete": B resolved $newroom after the host's delete arrived and deleted a second room (n.rooms -2).
  PR 285: new pin/unpin steps; rooms.txt pins $newroom before the barrier.
- Still open: resyncs (13 on A), doubled counts (n.staff +2 at 91, n.items +2 at 168, n.staff -2 at 311), sum.salary at
  141, campaigns/adoptads/sponsors/auction digests, n.loans at 123, hire stall at 303.

### Round 19ae (2026-12-16 00:56-01:23): AG museum-all on b6130eb (PR 286); rooms suite and staff.count clean
- A 249 PASS / 11 FAIL, B 343 / 25. B exited by itself (-36863, no dump) in gaps-sweep's wait after price.item.
- Fixed by 285/286, confirmed: the client applies the room move (reconcile replay moved=True, room move done on both); the
  just-closed room is sold 3 frames later on both; the pinned double delete removes one room (host toast "no room" for the
  loser); staff.count on a room without jobs is refused ("that has no staff jobs") instead of crashing.
- PR 287: price.item / cafe.slot used local ManagedEntityDirectory ids on both sides (the client's replay could price some
  other entity; SetPrice writes the component unchecked): now host ids via GameIds, and price.item is refused for an
  entity without ECIndividualPricing. Steps.Verbs gains pin/unpin (load-time "unknown step" FAIL).
- Still open: resyncs (14 on A, replayFailures=2 on B), sum.salary (141/144, 235/245), campaigns/auction/visits/sponsors/
  adoptads digests, pairs newest.id/pos (326), client stuck Loading in resyncs (272, 302, 333), n.staff +2 at conflicts 91,
  hire stall at 301/303, n.loans at 123.

### Round 19af (2026-12-16 01:30-01:52): AH museum-all on 5a8eeb9 (PR 287)
- A 249 PASS / 9 FAIL, B 351 / 15. B exited again (-36863, no dump, no exception in any log) 0-3 s after gaps-sweep's
  g-items barrier. price.item was refused as PR 287 intended. Of the item-page ops sent for the plain exhibit $item, only
  analysis.cancel, ride.open and wild.theme reached the game: their handlers called ECExhibitRide.CloseRide /
  HabitatUtils.SetHabitatTheme / AnalysisRoomManager.RemoveExhibit on an entity without the component.
  PR 288: UiActions.Has<T> guards (ride.open, ride.reset, exhibit.temp, wild.theme, analysis.cancel).
- Desyncs: n.items host 813 / client 814 from pairs/rooms on (resyncs don't clear it: the client gains it back), n.staff
  off by one (conflicts 91 +2, pairs 311 -2, hire stall 303), applicant pools drift (7 pool resyncs), sum.salary 141/144/245,
  host has no value for n.campaigns/ev.adoptads/ev.sponsors, n.loans at 123.

### Round 19ag (2026-12-16 01:57-02:24): AI museum-all on dac530b (PR 288); gaps-sweep passes, then both copies exit
- A 281 PASS / 7 FAIL, B 402 / 20. gaps-sweep passed end to end on both (item-page ops, rooms, generic groups; n.items
  digests matched at 424/445/486). Then both copies exited by themselves at the same moment (-36863, no dump, no exception) at
  fuzz's first hires (A step 490 [host] hire, B 491 [client] hire); B's last trace: Staff_RankScope, Inv_NoCursor ->
  CursorManager.PushMode. Next: bisect with the new gaps-fuzz scenario (gaps-sweep + fuzz only) and fuzz alone.
- Non-fatal on both at ~02:21: IndexOutOfRangeException in FinanceMenu_Sponsorship.RefreshData from Eco_SponsorAnswer.
- n.items desync (host 813 / client 814) starts during pairs' simultaneous hires at max speed (between digests #440 and #447).
- Still: hire stalls at n.staff 8 (303, 385/386), pairs 311 -2, resyncs, sum.salary, ev.* "host has no value", n.loans.

### Round 19ah (2026-12-16 02:28-02:36): bisect AJ1 (fuzz alone) and AJ2 (gaps-fuzz) on 5d8d8bb
- AJ1: fuzz alone ran to AUTOTEST DONE on both (A 18/1, B 18/0; 120 s fuzz, 71 + 60 actions). One FAIL: n.staff notices
  from the host's second hire: B's replay of GameSpecific #14 failed "no such staff member" (the host's staff.jobs for the
  new hire arrived before its hire.place, we think). PR 290: a staff.jobs replay for a staff member not here yet is retried
  for ~300 frames instead of failing.
- AJ2: A died silently (-36863) 0-2 s after gaps-sweep's g-rooms barrier, B lost the connection and quit 2 s later. The
  g-rooms ops on plain room 4 that reached the game: room.spirit (SetThemeForRoom), cafe.menu/cafe.slot
  (SetFoodOptionDefinitionInSlot on a non-cafe), workshop.cancel (RemoveProject with no project), AssignResearch end
  (EndProject with no project). PR 290 guards them: cafe needs EDBCafeFoodOptionSlot, spirit needs ECSpiritRoom, workshop
  cancel needs an active project, research end needs a running project. Every applied op is now traced to the flushed
  autotest log ("[coop] apply ...") so the last op before a silent death is visible.

### Round 19ai (2026-12-16 02:40-02:44): AK1 gaps-fuzz on 4044e14 (PR 290)
- B exited silently (-36863) 0.3 s after replaying gear.equip (staff 3477 onto plain exhibit 9) and gear.unequip
  (ExhibitUtils.UnequipExhibitGear); the new apply trace named them. A lost B and ended too. PR 291: gear.equip/unequip need
  ECExhibitGear on the item. The g-items refusals all showed as intended (dice, temple, analysis, ride, track ride, habitat,
  tour, price, upgrade, temperature, enhancer).
- Early in the run the first join was dropped ("the host could not save", retried and rejoined), then n.staff host 2 /
  client 1 from the opening hires, with resyncs every 3 mismatches.

### Round 19aj (2026-12-16 02:47-02:50): AL1 gaps-fuzz on a843446 (PR 291)
- gear ops were refused as intended. A (host) then died silently (-36863) ~3 s after the g-items barrier; B lost it and quit.
  Of the item ops only upgrade.cancel, cust, tint and item.archetype changed anything on plain exhibit 6. item.archetype did
  EM.SetComponentData<ECSelectGuestArchetype> on an entity that may not have it, and upgrade.cancel raised CancelUpgrade for
  an item not being upgraded. PR 292: both need their component (ECSelectGuestArchetype / ECItemUpgrade). Audit: every other
  SetComponentData in the plugin is behind a TryGetComponentData on the same type.

### Round 19ak (2026-12-16 02:54-03:43): AM1 gaps-fuzz and AM2 museum-all on 53d1f11 (PR 292); first full museum-all
- AM1: AUTOTEST DONE on both (A 52/6, B 106/5), no silent exit; item.archetype and upgrade.cancel apply on the host.
  FAILs: resync loop through gaps-sweep (142 notices, 3 resyncs), first join refused once ("host could not save") then
  Loading, ev.sponsors/ev.adoptads host has no value, sum.salary host 12048 / client 17048 (exactly 5000) after fuzz.
- AM2: museum-all to AUTOTEST DONE on both copies for the first time (~38 min; A 312 PASS / 14 FAIL, B 446 / 27; no crash).
  FAILs: hire never reaches the cursor (8 x 120 s timeouts, ~16 min: A 134/301/303/490/492, B 135/302/491); resyncs (107
  notices, 11 resyncs, 1 replay failure); client stuck Loading after resyncs (123, 260, 290); host lacks ev.sponsors/
  ev.adoptads/n.campaigns; ev.auction host 1 / client 0; n.staff +2 at conflicts 91 and -2/0 at 153/159; sum.salary 318;
  after session-life's bad join and rejoin the client has one extra item and staff member (525, 539).
- PR 293: the hire step fails at once when JobApplicantManager.CanSpawnMoreStaff is false and gives up after 20 s when the
  hire never reaches the cursor (was 120 s), naming the staff cap if that is the reason.
- PR 294: the host sends its salary after a payrise (silent SetSalary); a hire step that lost a race picks another
  applicant; hire traces and a cursor report on a timed-out hire. PR 295: one guard per event digest key (err:<type>).

### Round 19al (2026-12-16 09:23-09:56 PT): AN museum-all on 199f5f3 (PR 294)
- AUTOTEST DONE on both (33 min, was 38; A 315/11, B 451/22), no crash or dump; the hire timeouts went from 8 x 120 s to 2 x 20 s.
- Hire: both timeouts were the host's second of two back-to-back hire steps. The first had passed on n.staff rising from the
  client's hire while its own was still on the cursor; the next press lost it (cursor CursorModeRoomBuild at 303, Select at
  492, 2 reservations left). The race retry worked once on B. Salary: 318 passes now; 245 is off by 230.
- Still open: n.items resync loop on the host ("out of step again after its resync", 5 resyncs, 68 notices); ev.auction
  host 1 / client 0 then "no auction is running" on the accept replay; ev.* keys missing on the host (run predates PR 295);
  n.staff -1 timeouts at 159 and 311; n.loans -1 at 123; client Loading during a resync at 311; session-life n.items +3.
- Fix: the hire step passes only when its own applicant (by name) is on the staff list, drops our own mode by key, drops a
  hire left on the cursor before pressing, and waits up to 5 s for another cursor mode to end. auction.start replays trace
  whether the auction started on the client.
- PR 297: n.items leaves out creatures (wildlife, fish, ghosts, birds; test digest n.creatures) and both copies trace their
  item lists on an n.items mismatch. PR 298: targeted item repair (decision items.list) before a whole-museum resync.

### Round 19am (2026-12-16 10:03-10:35 PT): AO museum-all on 6bc1047 (PR 296)
- AUTOTEST DONE on both (32 min; A 309/17, B 460/13), no crash. 8 resyncs, 4 "out of step again" (all n.items, session-life
  639/645). ev.sponsors err:NullReferenceException (Offers enumeration); n.campaigns and ev.adoptads have values now.
- Host hires: still lost. The host's cursor sat in CursorModeRoomBuild from about the plots-rooms plot.start on (both
  copies logged it at the same times), and every hire pressed in that mode never reached the cursor (238, 301, 303); four
  more waited 120 s because the client's hire raised n.staff (134, 218, 385, 490).
- Salary: 3526 at 5648 on the host and 2250 on the client (rank rise on the host only), and the host's hire 3527 exists on
  the client only under a local id at 4500 (pairing failed). conflicts 91: the race retry made the loser hire someone else.
- Fix: a room build mode pushed while another player's action is applied is skipped, and every room build push is traced
  with the action being applied; the hire step leaves room build mode (PopMode) after 5 s, fails at 20 s whatever n.staff
  does, and passes once its own drop is counted; "hire race=ok" (conflicts) passes when it loses. Salaries ride the host
  state ("sal") and the client sets any that differ. ev.sponsors counts SponsorshipManager._offers.

### Round 19an (2026-12-16 10:41-11:04 PT): AP museum-all on 904e869 (PR 299)
- AUTOTEST DONE on both in 22 min (was 32; A 316/10, B 462/11), no crash. Resyncs 2 (was 8), no "out of step again",
  session-life n.items passes, no 120 s hire waits, ev.sponsors has a value.
- items.list repair worked 4 times: the client had a litter puddle of its own, and twice 5 extra scenery items (hedges,
  tree, barrier, potted cypress) after a reload; all removed, none missing.
- Room build mode: BuildLogic.SellItem pushes it, in replays of both players' sells; the hire step left it twice.
- Open: conflicts 91 +2 (the second press skipped the reserved applicant); host hires 385/490/492 still never reach the
  cursor (cursor in Select, 1-3 reservations); concurrent hires get swapped or client-local staff ids (the salary sync
  then swaps 3514/3515's salaries; sum.salary off at 138/245/305); n.staff -1 timeouts at 159/311; n.loans -1 at 123.
- Fix: no room build push while anything is applied for the session; litter is left out of n.items like creatures;
  "hire same=1" (conflicts) presses the first applicant even if reserved.

### Round 19ao (2026-12-16 11:09-11:28 PT): AQ museum-all on 5a30b5b (PR 300): host crash
- The host died (0xC0000005, dump TPM.exe.28744-runAQ.dmp on the PC) at pairs 301: it had pressed its own hire (on its
  cursor) and 48 ms later applied the client's hire.place, whose staff member's cursor mode went on top of the host's; the
  drop landed, the host sent its SetSalary, then the crash. The two earlier "never reached the cursor" hires (218, 238)
  had the same overlap.
- Hire ids on the client: its own hires get local ids and pair on staff.hired (fine); the host's hires come out one id
  above the host's (3514 -> 3515 ...), so staff.hired finds another staff member under that id until the pairing maps it.
- Items: the client's newest item kept a local id at 169/174/190 and n.items +1/-1 never landed (173, 189).
- Fix: another player's hire.place waits until this copy's cursor is free (select mode, no staff member being placed),
  up to 120 s, then raises the hire and drops it as before.

### Round 19ap (2026-12-16 11:33-11:54 PT): AR museum-all on 809de33 (PR 301)
- No crash; AUTOTEST DONE on both in 21 min (A 316/10, B 463/10); 1 resync, no "out of step again". Pairs 301 (the AQ
  crash) passes; one client hire.place waited 5 s for the host's room build cursor, then landed.
- items.list: once 50 missing (after the nuke, left to the resync), then twice 2 scenery extras after a reload (Victorian
  lamppost, giant hedge), removed.
- Staff ids: host 3519 exists on the client only under a local id (4500, career 2x) and 3518 holds 3519's salary: the
  pairing required the host id to be free, and the host's hires come out one id above it on the client.
- Open: host hires 385/490/492 and client hires 219/239 never reach the cursor (cursor Select); n.staff -1 after a fire
  at 159/311 on both; n.loans -1 at 123; conflicts 91 +2.
- Fix: staff.hired pairs an unmapped staff member of that name even when another object holds the host id here.

### Round 19aq (2026-12-16 11:58-12:18 PT): AS museum-all on 9df04fc (PR 302)
- No crash; AUTOTEST DONE on both in 20 min (A 317/9, B 466/7); salary (138/141/144) and conflicts 91 pass; 1 resync.
- Client hires 219/239/302: the client pressed the same stale applicant three times; the host refused it each time ("no
  longer available") and the client kept it at idx 0.
- Host hires 385/490/492: HireStaff went out (the client replayed it) but the applicant never reached the host's cursor
  and the reservations piled up (1, 2, 3); no client activity at all around 492.
- staff-ops 157: both players fired 3520 20 ms apart, both applied, and the staff member never left (n.staff -1 at 159).
- Fix: a "no longer available" refusal removes the applicant on the client; the hire step picks another when its applicant
  is gone; the host checks its own hire 5 frames later and, if it is not on the cursor, traces balance / staff cap / pool /
  cursor and frees the reservation; a second fire of a staff member already fired is refused ("already leaving", silent)
  or skipped in replays.

### Round 19ar (2026-12-16 12:24-12:43 PT): AT museum-all on b60c5d1 (PR 303)
- No crash; AUTOTEST DONE on both in 19 min; A 322 PASS / 4 FAIL, B 467 / 6 (best so far). No lost hires at all.
- staff-ops 157 fired $staff = 3510, which 151 had fired and was still walking out: both refused as already leaving,
  n.staff -1 never came (159). economy 123 and items 173: the client marked after the host's act had landed (change 0).
  session-life 525: the client had the two procedural hedges it gets after every reload (repaired 2 s later) and one
  extra staff member.
- Fix: $staff/$staff2 skip fired staff and copy-only ids; barriers before the client's mark where the host acts next; the
  host sends items.list about 3 s after any player finishes loading.

### Round 19as (2026-12-17 04:45-05:05 PT): AV museum-all on 99abbcd (PR 311, first run with the gap tests)

No crash. A (host) AUTOTEST DONE 202/7 (153 skips after a critical abort); B stopped at gaps-progress 329 by the runner's
fail-fast. Resyncs A 2, B 0; items.list sent 3 times, B already had the same items each time (no repair needed).

- gaps-progress 330 (critical): the host's barrier after `exped claim` timed out at 300 s while B's claim waited up to 400 s.
  The expedition never left Loading 0% (staff boarding), so `exped skip` found nothing in flight. Fix: skip waits up to
  120 s for one in flight, claim skips after 200 s, then `exped cancel` cleans up.
- applicants 164-176 and conflicts 91 (n.staff +2 on both): the client's pool 0 differed from the start. Pool 0 is the expert
  pool (JobApplicantPoolExpert), which overrides AddApplicant and GenerateApplicant natively: the base patches never saw it,
  so the host's expert applicants were never sent and the client generated its own. Both copies' "same applicant" hire then
  took different people. Fix: Staff_ExpertAdd (emit, deduped against a base call) and Staff_ExpertGenerate (blocked on
  clients). The Twitch pool's overrides are 16-byte stubs shared with thousands of methods (patchcheck): not hooked.
- Still open: staff-ops 150/162 expect-no-resync (notices 5 and 51, 2 resyncs on A), B 154 n.staff -3 after one fire
  (B was reloading at 155), act-sweep 253 and events 298 one notice each, staff-actions 64.

### Round 19at (2026-12-17 05:05-05:11 PT): gaps-edges on 99abbcd

No crash, 5.8 min. A 20/2, B 27/3. The version refusal works: B claiming 0.0.1-test was turned away at once with "the co-op
mod: B runs 0.0.1-test, the host 0.1.0 ...", then joined with its real version (one "could not save the game to send it"
refusal first, then in after 25 s). Host quickload with the client connected: back in the museum after 12 s.
- Map 1, mode 1: the client had 31 rooms to the host's 32 from its join on, through 2 resyncs (141 notices "n.rooms:
  host=32 here=31"). Each copy now traces its room list on an n.rooms mismatch (DigestCounts.RoomDump) to name the room.
- Run AV's applicant lines: the client's pools lose applicants on their own (the host's removals find them "already gone")
  and pool 0 (experts) never got the host's adds; the expert half is fixed in PR 312.

### Round 19au (2026-12-17 05:11-05:16 PT): gaps-career on 99abbcd

No crash, 4.3 min, A 15/0, B 20/1, 0 resyncs. The host was in its career level (1003, Memento Mile) and the client joined
it in 51 s; hire, place and the renovation all matched. The one FAIL was the bot: `room-plan grow` read the move-only
target (null) while waiting and threw; the renovation itself applied (n.rooms/n.items matched at #12). Fixed.

### Round 19av (2026-12-17 05:19-05:41 PT): AW museum-all on d7a3008 (PR 314): client crash

B died with 0xC0000005 9 s into an in-place resync load (dump F:\TPH\dumps\TPM.exe.29404-runAW-B.dmp, not analysed: no
debugger on the PC). Just before: the bot's `room-plan grow` (renovation request) on the lowest-id room never changed
B's tiles (timed out), and n.items split 817/820. Likely trigger [guess]: the new column overlapped the neighbouring room;
the host applied the renovation unchecked, and its save then broke the client's load. Changes:
- Host: a renovation request whose new shape covers a sibling floor area is refused (Renovations.Overlap). A tile outside
  the parent area is only logged (the grid frame is a guess).
- Bot: `room-plan grow` without src= picks the lowest-id room that can grow without overlap or leaving its parent, or skips.
- Expeditions split: the host's stayed Loading while B's flew to Reward (332/335). Stage changes are now the host's
  (Exp_Stage blocks a client's own UpdateStage; the host emits exped.stage), and exped.start names the helipad by host id.
- Good: every applicants check passed (expert pool fix); items.list created a missing building door twice (first repair
  that created an item). Still open: staff-ops n.staff notices (60 at 162, 2 resyncs), B 154 fire not counted.

### Round 19aw (2026-12-17 11:20-11:43 PT): AX museum-all on a345b19 (PR 315): host crash

A died (0xC0000005, dump F:\TPH\dumps\TPM.exe.32748-runAX-A.dmp) applying the client's `draw wall`: "apply proc from player
1", "hit ItemX_ProcCommit -> CursorModePlaceProceduralItem.ProcessAndBroadcastItemPlacement", then nothing. The cursor's
commit needs its own mode's state, which a remote apply lacks, and the source "drawn item 9" was not a procedural definition
at all. Fix: ApplyProc refuses a non-procedural definition and always uses add + Item/Place; the bot copies only items whose
definition IsProcedural.
- Expedition: both copies now agree (exped matched 3 times), but it stays Loading 0% for 7 min on both (no exped.stage). Open:
  the staff never board.
- Open: host hires in pairs/gaps-sweep never reach the cursor ("reserved 1/2" left over), pairs 368 fire not counted, the
  staff-ops n.staff notices, room-plan grow not reached (B mid-resync).

### Round 19ax (2026-12-17 21:39-22:06 PT): AY museum-all on 69503dc (PR 316)

No crash, 26.6 min, both DONE: A 348/14, B 520/6. The client's drawn wall now applies on the host (AX crash fixed).
- Host hires that never reach the cursor (pairs 358/360, gaps-sweep 442, fuzz 558/560), "reserved" climbing 1->2->3; four of
  five came within 50 ms of a client HireStaff/hire.place. CheckOwnHire said nothing, so every outcome is now traced, and the
  host's OnHire logs whether it queued Staff/Hire; the failing hire step frees its own reservation.
- Expedition: copies agree, but it stays Loading 0% on both (open).
- items.list removed the 4 post-reload extras twice (hedge, subway archetype, arrival) as designed.

### Round 19ay (2026-12-17 22:05-22:12 PT): gaps-edges on 69503dc

No crash, 6.9 min, A 20/2, B 27/3. The missing room is plot room 652 (floor area 651): on the host from the start, never on
the client (its join and three resyncs load the host's save), and gone from the host too after the host's quickload. So it
looks like a plot room the save does not keep [guess]. The room dump now adds plot flags (b being built, u owned, t
construction over time) to name the kind. Item repair could not create two items whose floor areas (6650, 6687) the client
lacks; it removed 6 and created 4 Treetops benches.

### Offline (2026-12-17 22:30 PT): why the expedition stays Loading 0%

The call graph (museum/tools/xrefdump) shows the path: the Expedition ctor gives each staff member a leave-level behaviour
to the helipad (SetupStaffBehaviour -> CharacterLogic.LeaveLevelInner), ESExecuteTaskOnExpedition boards each one on arrival
(AddStaffToExpedition), and Expedition.Update reads the pad's ExpeditionItemVisualComponent animator state and the nav island
before it moves the stage on. `exped skip` and `exped claim` now trace `[coop] exped loading ...` every 30 s while waiting:
each staff member boarded or not with distance to the pad, and the pad's visual state (animator details were dropped after run AZ: the AnimationModule reference broke the PC build with CS0656 IsUnmanagedAttribute). One guess to test:
the pad's animator is culled off camera in a muted, windowed copy, so the take-off state never comes.

### Round 19ba (2026-12-17 22:30-23:07 PT): museum-all and gaps-edges on 7fc0dcb

(19az: the PC build failed on PR 319's AnimationModule reference, CS0656; PR 321 dropped it. gaps-edges then ran on the old DLL.)
No crash. museum-all 30.8 min: A 343/19, B 516/10. gaps-edges 6.0 min: A 20/2, B 27/3 (the same as AY).
- Expedition: three crew boarded on both copies, staff 9300 never did (walked near the pad on B, stood 29.5 m away on the
  host), so it stayed Loading. `exped start` filled slots with the lowest free ids of any job; it now fills each slot only
  with staff its RequiredStaff accepts (IsValidForExpedition), as the team UI does.
- Host hires: "hire create" named no applicant on every hire, because OnHire clears HireMenuCVUI.JobApplicant before the
  postfix. So the host sent no staff.hire (clients made the staff member under their own id after 10 s), and CheckOwnHire
  returned at once. That fits B staying one n.staff ahead (294 desync lines, resyncs did not cure it). The applicant is now
  taken in the prefix. Five host hires still never reached the cursor (same applicant at idx 0 each time); the next run's
  "host hire of" lines should say why.
- n.rooms: the room dump's only flag is /u on plot 20 (both copies); the missing plot 652 has none, so it is an empty,
  unowned plot the client never gets (open).

### Round 19bb (2026-12-17 23:23-23:53 PT): museum-all on 31602b7, CLIENT CRASH

B died ~1 s into the solo main menu after session-life's leave (exit -36863, no dump, no exception in any log). The leave came
while B was still loading the host's museum in place after level.nuke (session=Loading); the quit to the menu cut that load
short (breadcrumbs: Level_City, Main, LevelSelect, Main within a second). Fix [guess at the cause]: LeaveHostGame now waits for
a level load in flight (GameApp.IsLoading, LevelManager.LoadingLevel/Loading; at most 120 s) and quits to the menu after it.
gaps-edges not run (paused after the crash). The harness now also collects the game's newest tpm-log per copy.
- Host hires: "hire create" now names the applicant; 7 of 14 host hires went through, the 7 that failed stayed in the pool
  ("did not reach the cursor ... still in pool True"). B is still one (later two) n.staff ahead; 14 resyncs, all n.staff.
- exped start skipped: no free staff valid for the slots (experts needed). Scenario needs an expert hire first (open).
- Every in-place client reload logs a save warning: a String field cannot hold WorldMapLocationPOI+ExpeditionExhibitFoundSaveData[]
  (game side, the mod does not touch POI saves; open, may be benign).
- Client sponsor.answer: IndexOutOfRange in FinanceMenu_Sponsorship.RefreshData (game UI, caught; open).

### Round 19bc (2026-12-18 07:14-07:51 PT): museum-all and gaps-edges on 9552d04

No crash. museum-all 31 min: A 341/21, B 513/12. gaps-edges 6 min: A 20/2, B 27/3 (as before; plot 652 still missing on B).
Session-life after level.nuke went through leave, solo, rejoin, bad join, rejoin and host end on B (BB died here). The
put-off quit did not trigger (the leave came before the game started loading), so the crash fix is not proven.
- n.staff: B exactly one ahead in every diff (523 lines, 12 resyncs). Cause: the host's failed own hires. The host freed its
  reservation (CheckOwnHire), but each client kept the one its replayed HireStaff made for up to 180 s, and the digest's n.staff
  counts hires in flight. New op hire.cancel: the host's failed hire (CheckOwnHire, or the hire step giving up) frees it everywhere.
- 8 of 15 host hires still never happened (cursor back on Select, applicant still in the pool). OnStaffHire pushes the
  place-character cursor, so something ends it: AbortPickup and RequestExit on a new hire's cursor are now traced with callers.
- The BB save warning (ExpeditionExhibitFoundSaveData[]) did not recur.

### Round 19bd (2026-12-18 07:57-08:31 PT): museum-all and gaps-edges on eb1674e

No crash. museum-all 28 min: A 347/15 (BC 21), B 515/10 (BC 12). gaps-edges as before (plot 652).
- hire.cancel worked: n.staff diff lines 523 -> 69, session notices 537 -> 72, resyncs 13 -> 9.
- All five host hire FAILs were one applicant (Experts_MarineLife_Male_0): the game aborted its pickup (AbortPickup(False),
  from the game) 4 ms after each press, inside OnHire. Not a co-op path [guess: a rule of that expert]. The hire step now
  leaves an applicant whose pickup the game aborts and picks another (up to 3 tries).
- New in the game logs: B "SceneManager.SetActiveScene failed; invalid scene" (museum-all) and "GuestGroup destroyed twice"
  (gaps-edges), once each (open).

### Round 19be (2026-12-18 08:35-09:06 PT): museum-all on 2471fef, CLIENT CRASH

B died with an access violation during the level-exit teardown (after ManagedEntityDirectory.VerifyOnLevelExit) in
session-life: it left 0.6 s after a resync load finished, then the bad join to port 1 connected while the host's museum was
still being torn down. Dump F:\TPH\dumps\TPM.exe.46836-runBE-B.dmp (not committed). gaps-edges not run (paused).
Fix: JoinFlow.JoinBlocked() holds a new join (bot step, UI, hotkey) until the quit to the menu has reached the frontend
(at most 90 s) or a put-off quit has run. [guess at the mechanism: with a client session already live, Ids_LevelExitClean
treated the solo teardown as a client's and dropped every guest from the directory mid-teardown]
- Host hires: the game aborted the host's pickup for every applicant tried (10), so skipping them drained the pools (558/560:
  no applicants). The exclusion is gone. The bot closed the CV menu in the same frame as OnHire; it now closes once the staff
  member is dropped or 3 s after the press [guess: the close ends the pickup]. B's client hire at 559 passed.
- n.staff diff lines 51 (BD 69).

### Round 19bg (2026-12-31 11:09-12:24 PT): museum-all-hold, gaps-edges, gaps-career on 08ada4d

(19bf, Dec 18: cut off 2 min in when the PC went down; 0 FAILs at step 23, nothing to recover.)
No crash anywhere. The hold flow worked end to end on one launch: suite -> HOLD -> rerun-failed (7 batches) -> finale -> quit.
Suite at HOLD: A 342/16, B 497/13. Totals: A 575/31, B 837/28.
- Finale: after level.nuke, both rejoins loaded a save that showed the pre-nuke museum (n.rooms host=17 here=30, n.items
  472 vs 1268). A ready snapshot was matched by level id only, and a nuke keeps the id. HostSave now also compares the Level
  object it captured.
- gaps-edges: every join refused; A's game log: "Refusing to write repaired level save 1002 - a save is already in progress
  (active type Metagame, 0 queued)" for each try. Cause open; HostSave now logs the save system's state when it is busy.
- gaps-career: level=0 was 1000=Config_Level_Blank, which never loads; career-level skips Blank levels now.
- Host hires: every host hire failed, "the game aborted the pickup ... before our drop" 14x. The host raised its stashed
  Staff/Hire inside OnHire (cursor pushed while the CV menu was still open); it now raises it 3 frames later.
- Room-plan copy steps still hit "the room would overlap floor area 3" (scenario clash; PR 346 text did not clear it).
- n.staff: B sometimes behind now (staff-ops 162 "changed by -3"); slow.staff.lv diffs 3; ev.sponsors host=4 here=3 in gaps-sweep.
- New game-log lines: FloorAreaInstance.SetParent NullReferenceException on quit (A), Graphics.CopyTexture null destination (B, 2x).

### Round 19bh (2026-12-31 13:27-13:45 PC): smoke-solo, coop-two, museum-all-hold on f75407c; client crash in rooms
- smoke-solo A 13/0; coop-two A 24/0, B 31/0; every expect-ui step passed (PR 344/352/355 window, players, look, waiting).
- Hold suite: B died silently (-36863, no dump, no WER entry) at 13:45:06, 0.3 s after its own room-plan move (rooms 408) of
  the host's copied room (area 15308): anchor 14,23 -> 20,26, which is exactly the client's own copy (room 187 moved 0,4 tiles
  under parent 3) and touches the source room. The host had applied the move unchecked. The host now refuses a client's
  room.move / EditRoom whose tiles cover a sibling floor area (Renovations.Overlap, the build check of 27a). Museum PC runs paused.
- At death: A 264/9, B 352/9. Room copies now pass (PR 369: "moved 0,4 tiles", "moved -6,0"); all 6 host hires pass (PR 365).
- B did 6 in-place resyncs in 8 min: n.staff host=6 here=7 again 0.3 s after each load ("resync 3 in a row did not help");
  act-sweep 328 / defs-sweep 338 n.staff +1 on B, staff-ops 235 "changed by -2", conflicts 141/148 n.upgrading 0. Sent to
  the gaps thread (staff.leaving is host-only; a fresh load may count staff walking out).
