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
`name`, `ip` and `port` are also edited in the mod's UMM settings panel and the co-op window, and written back to `coop.cfg` by `Settings.Save()` (lines are updated in place, comments and other settings stay, `role` is never written). Extra keys: `hotkey=F8` (any UnityEngine KeyCode name), `own_cursor=1` (draw a marker at our own cursor, for checking alignment).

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

## Player UI (co-op window, toasts, settings panel)

Plain IMGUI (no game UI), `src/Mod/CoopUi.cs`; the logic is game-free in `src/Core/Coop` with tests in `tests/CoopUiTest.cs`.

| Piece | Where | Role |
|---|---|---|
| `CoopController` | Core/Coop/CoopController.cs | What the player wants: Off / Host / Join, over TCP or Steam, port, address, lobby. `TryHost`, `TryJoin` (validates; `AddressParser` for `ip`, `ip:port`, `[v6]:port`), `Leave`. Every change bumps `Generation`. `ReportStopped` records why the runner gave up. |
| `CoopRunner` | Mod/Net/CoopRunner.cs | Always present. Each frame compares `Settings.Ctl.Generation`; on a change it stops the old session (bridge `EndSession`) and starts the new one without a game restart. A client leaving or switching away from a host's hospital goes to the main menu without saving (`GiveUp`). `Settings.Role` mirrors the mode for the test bot; `coop.cfg` role=host/client sets the controller at mod start, so the autotest path is unchanged. |
| `CoopUi` | Mod/CoopUi.cs | Window (hotkey, default F8; a "Co-op" button shows on the main menu and a one-line badge while a session runs), status = `CoopRunner.Phase`, last error, player list (colour, name, ping, loading/active), toasts. Scales with screen height. |
| `ToastQueue`, `RosterWatcher`, `CoopText` | Core/Coop/CoopNotices.cs | Toast lifetime/dedupe/fade, joined/left from successive player lists (clients see only the list), row text, per-player colour. |
| `Overlay` | Mod/Overlay.cs | Remote cursors: a coloured marker plus shadowed name per other player. |
| UMM panel | Main.OnSettingsGUI | Name, default host IP, port, Save. |

Session additions for the UI: `PlayerInfo.PingMs` / `Loading`; `CoopSession.Notice` (desync found, resync started). Ping is measured with no new message type: the client stamps its cursor message (10 Hz) with `t` and its last result `r`; the host echoes `t` plus how long it held it (`e`/`h` in the player list), the client computes the round trip, and the host's list carries each client's `r` so everyone sees everyone's ping (host shows as "host").

Toasts: other player joined/left, joined the host's game, "Not allowed (build room): ..." for actions the host refused (shown on the requesting copy), desync / resync, host refusal, listen failure, leave.

Remote cursors: `GameBridge.LocalCursor/ShowCursors` send each player's cursor world position through the session at `CursorHz` (10 Hz) and the host fans them out; drawn by `Overlay`.

### Steam status

`SteamBackend` (SteamTransport.cs) + `P2PTransport` implement lobbies (friends-only), invites, "Join Game", friend list, lobby codes, version check in the lobby, rejoin by host id; the transport has its own tests with a fake backend. `Mod/Net/SteamLink.cs` starts it against the game's own Steam session (retrying until the game has Steam up) and the window offers Host via Steam, Join by lobby code, Join a friend (reads their rich presence) and automatic join of an accepted invite. Not verified: any run between two real Steam accounts (Spacewar 480 or the real app id), Steam callbacks delivering from a mod (invites rely on them; code and friend-list join do not), the overlay invite dialog. If it does not work, TCP over a VPN (Tailscale/ZeroTier) is the supported route.

### Needs in-game checking

IMGUI clicks and typing may also reach the game underneath (typing in a text field can trigger game hotkeys; the window can be dragged away from busy areas); F8 may clash with another mod; layout at other resolutions; the main-menu button when a menu scene is loading; leaving a host's game from the window (returns to the main menu); Host pressed at the main menu then loading a save.
