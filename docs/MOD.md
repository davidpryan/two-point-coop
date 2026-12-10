# Mod skeleton and probe mode

Namespace `TwoPointCoop.Mod`, Unity Mod Manager + Harmony 2, C# 6, built with mcs. Status: probe mode only (log, no behaviour change, no networking).

## Build

```
# once: Harmony 2 from NuGet (Lib.Harmony, lib/net472/0Harmony.dll) into local/lib/net472/ (gitignored)
tools/build-mod.sh "<TPH_Data/Managed>"        # -> bin/TwoPointCoop.dll + bin/Info.json
tools/hook-inventory/run.sh "<TPH_Data/Managed>" 1.30.0   # checks every Harmony target exists; writes hooks/hooks-1.30.0.txt
```
```
tools/reflect-check/run.sh "<TPH_Data/Managed>"   # cloud-side check of every string-named reflection lookup; exit 1 on a mismatch
```
`reflect-check` (no Unity runtime, no PC) scans `src/Mod/**` for `Refl.Get/Set/SetProp/Call`, `P.Member`, `P.Find`, `AccessTools.*`, `SetPublic` and `typeof(X).GetMethod/GetField/GetProperty("...")`, resolves the receiver type (declared type in the file, the enclosing patch class's target for `__instance`, or an entry in `tools/reflect-check/hints.txt`), and checks against the real `Assembly-CSharp` that the member exists as that kind (field vs property), is reachable with the binding flags used, that a `(T)` cast or `as T` fits the member type, that a value passed to `Set/SetProp/SetPublic` has exactly the member's value type (a boxed int into a float field throws at runtime), and that `Refl.Call`/`Invoke` argument counts fit. `AccessTools` lookups run through the real `0Harmony.dll`, so ambiguous overloads show as warnings. Lookups it cannot resolve (variable-name helpers, the network-supplied type name in `ApplyPrice`) are listed under "NOT VERIFIED". When you add a `Refl.*` call on a receiver the scanner cannot type, add a line to `hints.txt`. `tools/test.sh` runs it after the unit tests and skips quietly when the game DLLs or `0Harmony.dll` are absent (set `TPH_MANAGED` to point at the Managed folder). The patch targets themselves (`TargetMethod()`) stay with `hook-inventory`, which already loads the mod and Assembly-CSharp together in mono; going further (running `Patch()`) needs the Unity runtime.

`build-mod.sh` also compiles `src/Core/**` and `src/Mod/Testing/**` when present. Never commit game DLLs (`.gitignore` blocks `*.dll`).

## Install (TEST COPY ONLY)

Never install into the real game (F:\TPH). Make a separate copy of the game folder, install Unity Mod Manager into the copy, then put `bin/TwoPointCoop.dll` and `Info.json` into `<copy>\Mods\TwoPointCoop\`. Saves: use test saves only.

Optional `coop.cfg` in the copy's game folder (working directory), for scripted copies:
```
role=host          # solo | host | client
ip=127.0.0.1
port=7777
allow_untested=0   # 1 = run on a game version not in the tested list
name=Player        # player name shown to the others
retries=5          # client: reconnect attempts after a lost link or a host drop (0 = never); before the host was
                   #   ever reached, a refused connection is retried without limit (the host may still be loading)
retry_seconds=2    # client: first wait before reconnecting, doubled per attempt...
retry_max_seconds=30   # ...up to this
load_timeout=300   # host: seconds a joining client may take (start the game mode, load the save) before it is dropped
```
Host: if the port cannot be opened the log says `[coop] host: cannot listen on <port>: ...`, hosting stops for this run and
the test bot's `wait-session` fails at once with that reason. Client: it can join from anywhere, the main menu included
(see docs/BRIDGE.md, Join flow); a host refusal (version, DLC, full) is not retried.
The role/ip/port also show in the mod's UMM settings panel (not saved yet).

## Version gate

`GameVersionNumber.Version` must be in `Game.TestedVersions` (1.30.0). Otherwise the mod logs `REFUSED` and installs nothing unless `allow_untested=1`. The DLC list (`DLCManager.AvailableItems`, with installed flag) is logged once the App is captured.

## Probe mode

Harmony patches (log only, each wrapped so it cannot break the game). Loading fails loudly (logged, no patches kept) if zero methods patch or any expected class does not.

| Probe | Game method | Logs |
|---|---|---|
| money | `FinanceManager.ModifyBalance(ModifyBalanceParams)` | amount, flags, room, balance before |
| room commit | `BuildingLogic.ApplyRoomChanges` | edited room (null = new), floor plan, balance |
| room sell | `BuildEvents.DeleteRoomInternal` | room, balance (after confirm popup) |
| item place | `CursorRoomItem.PlaceItem` | item, position, rotation, cost, floor plan, mode |
| item sell | `BuildEvents.CursorDeleteObject` | target type, item |
| plot | `HospitalPlot.Buy` | index in WorldState.HospitalPlots, cost, name |
| patients | `CharacterManager.CreatePatient` (7-arg factory) | illness, position, ambulance id; result id |
| despawn | `CharacterManager.DestroyCharacter` | type, id, name |
| staff spawn | `CharacterManager.SpawnStaff` | applicant, position; result id |
| applicants | `JobApplicantPool.AddApplicant` | pool, applicant count after |
| fire | `Staff.Fire` | id, name |
| speed/pause | `GameTime.UpdateTimeScale` | only when `Time.timeScale` changes: old -> new, index, pause flags |
| day tick | `TimelineManager.Update` | on each day change: date, balance |
| load | `App.Load` | save name, level id, save version |
| save | `App.QuickSaveInstantly` | balance |
| challenge | `ChallengeSchedule.Play` | (fires when a challenge is chosen) |
| capture | `MainScript.Update` postfix | not a probe; captures the App instance |

## Reading probe.log

File: `Mods/TwoPointCoop/probe.log` in the test copy, appended each session (`==== session start ====`). Line format:
`[HH:mm:ss.fff] [f<frame>] PROBE <Class.Method> key=value ...` (frame is `Time.frameCount`). Startup lines list the game version, DLCs, every `patched ...` method and the final `probe mode active, N patches`. Lines starting `ERROR` are failures. Suggested first run: load a test save, build a room, place and sell an item, hire and fire, change speed, pause, save, and check each action appears once, in order, with sane arguments.

## Overlay

`Overlay` (IMGUI) draws a green marker at our own cursor (`CursorManager.WorldPosition`) as a test, and a red marker for `Overlay.SetRemoteCursor(Vector3, label)`.
