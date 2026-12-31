# Session lifecycle: what survives a play session

Everything here is **[IL]**: written from decompile reading, built and unit-tested game-free, never run in the game. Game-free logic is in
`src/Core/Coop/Lifecycle.cs` and `CoopSession.Lifecycle.cs` (tests: `tests/LifecycleTest.cs`); the game side is `src/Mod/Bridge/Lifecycle/`.

## 1. The host changes level

The host's `GameBridge.LifecycleTick` (once per frame, from `Pump`) feeds `LevelWatch` with a token for `App.Level`, `App.IsLoading` and
`App.IsQuitting`. Every way out of a level goes through `App.LoadLevelCoroutine` (loading a save, picking a level on the map, level
complete -> next level) or `App.QuitToMenuCoroutine`, so each shows as *left* then *entered*:

| Host does | Flags seen | Clients see |
|---|---|---|
| load a save / start another hospital | `IsLoading` (level unloaded and replaced) | "the host is loading another hospital or a save", then the new level |
| level complete -> world map | level `null`, game mode alive | "the host is on the world map" |
| quit to menu | `IsQuitting`, then no game mode | "the host is going back to the main menu" / "at the main menu" |
| open the map / a menu over the level | level object stays | nothing (host-local pauses reach clients as `frozen`, as before) |

`CoopRunner` forwards `HostLevelLeft` / `HostLevelEntered` to `CoopSession.HostLevelChanging(why)` / `HostLevelReady(same)`:

* **Away** (`lc away`): the host stops sending `hs`, entity frames, digests and the ordered stream; requests are refused with "the host is changing
  level (why)"; new joiners are told to retry. A client holds its clock (`Time.timeScale` 0 via `Life_UpdateTimeScale`), sets the user pause, refuses
  its own actions, ignores stale stream, and shows the banner "The host is changing level. Paused until it is back." with a **Return to the main
  menu** button. A client that never hears again is not timed out (the transport does that).
* **Ready, a new level**: one new epoch for everybody, then every active client gets a snapshot (`StartLoad(levelChange)`): the host pauses (like a
  join, `PauseDuringJoin`; a loading player whose link drops keeps the pause up to `JoinPauseGraceSeconds`, default 0, Museum 20) until all are in step; each client reloads through the **join flow** (JoinFlow.cs), which already handles being in the host's
  level, on the map, in the other game mode or at the main menu. A client still loading the old level when this happens gets the new one as soon as
  it reports ready (`Peer.LevelGen`). `join.info lvl=1` makes the client toast "The host is in a new hospital: loading it...".
  If the game cannot give the save at once (`SaveSnapshot` returns null; Two Point Museum saves asynchronously), the client
  **waits** (`Peer.SaveWait`: not active, not loading, still sees the host as away) and the host asks again every second for up to
  `SaveWaitSeconds` (60) before dropping it. Log: `player N (name) waits for the host's save of its new level`, then `... gets the new level after waiting X s`.
* **Ready, the same level object** (a map overlay that flickered the flags): `lc back`; nothing reloads, no epoch change.
* Host loads a **save of the level it is in**: the level object is replaced, so it is a new level (full resync), which is what is wanted.
* Host moves career -> sandbox (or back): the join flow's `LeaveGame` quits the client's mode without saving the host's data and starts the right one.
* A host that goes to the main menu with co-op on keeps the session; clients wait. Hosting does not resume by itself: when the host loads a level,
  clients follow. `OnHello` refuses joiners while the host has no level.

## 2. Host saves, autosave, quicksave, load

* Saves stay on the host: client saves are blocked (`GameBridge.SavesBlocked`, unchanged: `AutoSaveDeferred`, `QuickSaveDeferred/Instantly`, `Save(name)`,
  `SaveMetagameInstantly`; every metagame/level save the game makes funnels through these).
* Host autosave/quicksave/save-as run on the main thread (`Resources.UnloadUnusedAssets` + serialising the level) and the host's session does not
  pump meanwhile. `Life_AutoSave` and friends call `NoteHostSave`: the session sends `lc busy` *before* the stall (the transport has its own send
  threads), clients hold their clock, and the host sends `lc idle` about 1.5 s and 3 frames later. A client's hold expires by itself after 20 s. Without
  this a client simulated ahead for the length of the stall and was then pulled back (>2 s clock correction).
* Host **loading a save** = section 1 (clients resync into it). Clients never save the host's hospital.

## 3. Career and metagame: the host's progress is the authority

`ILifecycleBridge.ReadMeta/ApplyMeta` (implemented by `CareerMirror.cs`): the host reads its `Metagame` into a `CareerState` (kudosh and cumulative
kudosh; `SilverUnlockables` tokens as `Type|asset name` for rooms, items, item upgrades, customisation, levels; completed and available research by
definition name; every hospital record's visible/unlocked/playable/played flags, stars, remix badge) in canonical order. The session sends it when the bytes
change (checked every `MetaSeconds`, 2 s) and right after a client is in step (`meta` topic).

The client applies it to the metagame its host level was loaded into (`_hostMetagame`: the client's own career for a career host, the fresh join
metagame for a sandbox host), **in memory only**:

* kudosh through `AwardSilver(diff)` (events refresh the menus), cumulative set;
* missing unlocks through `Metagame.UnlockItem(token, spendSilver:false, showMessage:false)` (fires `OnItemUnlocked`, so build menus, research prerequisites
  and level progression follow); in career mode the client's *extra* unlock tokens are removed from the in-memory list;
* completed / available research lists; hospital records copied flag by flag (only records this copy has); for the level being played, a star the
  host has is awarded through `Metagame.AwardStar` (star UI, progression; what the Sim `star` decision does) rather than only flagged, so a later star
  decision is not skipped silently; `ClearUnsavedChangesFlags`.

**The client's career on disk is untouched.** Nothing writes a metagame or level while the host's data is loaded (`SavesBlocked` covers
`app.Metagame == _hostMetagame`, also after the session ended), the join flow only saves the client's own game *before* it switches to the host's, and leaving
co-op quits to the menu with `QuitToMenuDontSave`. So the mirrored values live and die with the session. If the client quits the game process while still
in the host's hospital, the game's own quit path calls the same blocked save methods.

**Kudosh purchases** (`Lifecycle/KudoshShop.cs`): a client's `Metagame.UnlockItem(spendSilver:true)` (build ribbon, room/staff customisation) is a `KudoshUnlock`
request (`token` = the career token `Type|name`; skipped on the metagame the host's level was loaded into only). The host checks `CareerState.KudoshRefusal`
(unknown, owned, too dear), then spends its own kudosh through the same game call; the unlock and the lower kudosh reach clients with the career mirror. The client
does nothing locally, so no free unlock. A refusal is the usual "host refused" notice. The host's own purchases need no request: the mirror carries them.

**Bankruptcy**: `HospitalFailState.IssueForeclosureLetter` is skipped on a client (`Life_ForeclosureLetter`); only the host's letter acts, and its
"open the map / reload" ends the host's level, which clients follow through the level-change flow. The warning letter still shows everywhere.

**Sandbox settings changed mid-game**: `SandboxMenu.ApplyAndSaveSettings` on the host (Life_SandboxApplied) arms `SandboxChanged`; once the host is back in its
level (1.5 s, not away) the runner resyncs every active client, and the snapshot header carries the new settings.

Sandbox: items the host unlocks after the start (research, kudosh shop) now sync the same way (was a documented gap).

Known limits: the map UI of a client that already has the world map open refreshes at its next open (no `OnHospitalUnlocked` replay); an unlock the client
cannot resolve (UGC, another install) is skipped with one log line; the client's build ribbon is rebuilt by `OnItemUnlocked` for *added* unlocks only;
research *progress points* are not mirrored (only completion and availability); Workshop items are not part of the state.

## 4. Client-only pauses and the calendar (REVIEW M7)

`ClockSync.Plan(host totalDays/elapsed, mine, secondsPerDay)` decides what `ApplyHostClock` does:

| client vs host | action |
|---|---|
| same day, within 2 s (at most half a day; the game's day is 4 s) | nothing |
| behind (its pause menu, map, a hitch) | `TimelineManager.Update(diff)` outside the apply flag: each missed midnight fires `OnTimelineUpdated` (daily/monthly logic) |
| ahead, same day | set `_elapsedTime` back (nothing fires) |
| ahead across a midnight, up to 120 days | hold the calendar (Bridge_ClockHold) for the lead while the rest of the sim runs; going back would fire every midnight, month end and year end in between twice (S22-C1) |
| over 120 days ahead | hold as well and ask for a resync (at most every 30 s); the date is never written back |
| 120+ days behind (another save) | write the date fields forward (midnights skipped, none twice) |

A client's "host frozen" flag (the host's pause-time menu, map or popup) is cleared only by the host's state, by the session ending, or after 300 s with nothing from the host; it used to clear after 3 s, so a client on a slow link ran on alone and got days ahead (S22-C1).

## 5. The host leaves or crashes

* `Stop hosting`, quit, mod stopped: the host's `Dispose` sends `Bye`. The client (`HostSaidBye`) does **not** reconnect: it ends the session
  ("the host ended the co-op session"), `EndSession` pauses the hospital, and the banner offers **Return to the main menu**. Once the runner has stopped retrying (the host quit, ended the session, or the retries ran out) it also offers **Keep playing solo** (`GameBridge.KeepPlayingSolo`, Lifecycle/KeepSolo.cs): a sandbox hospital becomes a new sandbox save with a unique name ("<name> (co-op)"); a career hospital goes, with the career that played it, to an empty career slot only (the player's own slots are never written; with all slots used the offer is refused with that reason). Then the host's data stops counting as the host's, saves are allowed, co-op turns off without quitting to the menu, and the game is unpaused.
* Link lost or host crashed: the client retries with backoff (`retries`, `retry_seconds`); the banner shows the phase text and the button; after the retries
  are used up the hospital **stays** (paused, never saved) instead of quitting behind the player's back. The button, the window's **Leave** and "Join"
  to a new host all work from there; leaving goes to the main menu without saving (`GiveUp`).
* A refused client (host full, version mismatch) keeps whatever it had, paused, with the same banner.
* **Host migration is out of scope**: nobody takes over the hospital. The host's save on the host's disk is the only copy of the host's progress; a client
  never saves it.

## 6. Loads on a client, restart level, online challenges

`Lifecycle/ClientLoadGuard.cs` (rules in `src/Core/Coop/LoadGuard.cs`, tests `tests/LoadGuardTest.cs`). A client in a session, or one the join flow is
moving into the host's hospital, cannot load a save (`App.Load`: every load menu), quick-load (`App.QuickLoad`: key and pause menu), restart the
level (pause menu: `MetagameHospitalRecord.Replay` and the white fade into `GameMode.RestartLevel` are both skipped, so the player's career record
is untouched; world map: `SelectedHospitalMenu/SandboxMenu.RestartLevel`), start another hospital or sandbox from the map
(`MetagameStatePlayer/SandboxStatePlayer.LaunchHospital`; going back into the loaded hospital still works), or press Continue / New career / Save
slots / Sandbox on the main menu. Each shows the toast "Leave the co-op game first (co-op window)". Backstops: `MetagameMap.Close` into a load
(also the bankrupt reload: the host's foreclosure decides) and `App.LoadLevel`. The join flow's own `App.LoadLevel` and menu presses run inside
`GameBridge.OwnLoadDepth` and pass. The host is not guarded.

**Host restart**: `GameMode.RestartLevel` is `App.LoadLevel(same config, ignoreSave:true)`: `LoadLevelCoroutine` sets `IsLoading` and replaces the
level object, so `LevelWatch` sees *left (loading)* then a *new* level, and clients reload through section 1 like any other host load. Nothing extra
is needed (tested in `LoadGuardTest.RestartIsLevelChange`). The host's `Replay()` changes its own career record; the mirror carries it.

**Online challenges**: starting one (`OnlineChallengeSetupMenu.OnPlayPressed`) is refused on a client and on a host while hosting ("Online
challenges are not available in co-op"); abandoning (`OnlineChallengeView.OnAbandonPressed`) is refused on a client only. The challenge objective is
not part of the sync (`ObjKey` skips `OnlineChallengeObjective`), so a host's challenge would reach clients only inside the next snapshot and each
client would then run, finish and upload its own copy against its own online profile. A challenge already running when hosting starts goes on.

## What to check in the game

1. Host loads a save / another hospital while a client is connected: the client shows the banner, then reloads into the new level and the host unpauses.
   Log lines: `[coop] host ...: the host's level is away`, `... in a new level ... sending it to N client(s)`, client `BRIDGE join: ...`, `BRIDGE NetIds epoch`.
2. Host finishes a level (career): the client sees "the host is on the world map", then follows to the next level. Host stars/unlocks appear in the client's
   map and build menu (`BRIDGE career: mirrored the host's progress in memory (...)`). After leaving co-op, the client's career slot is unchanged.
3. Host autosaves (day change, if enabled) and quicksaves: the client freezes for the stall ("The host is saving...") and does not rewind its date.
4. Open the client's pause-time menu for a while: no rewind, `BRIDGE clock: ... ran its own timeline through N missed day(s)`.
5. Host presses Stop hosting / alt-F4: the client's hospital stays paused with the banner; Return to the main menu works and writes nothing.
6. Client: pause menu Quick load / Load / Restart level, the map's other hospitals and Restart: each shows "Leave the co-op game first" and nothing
   loads; the client's career slot keeps its stars. Log: `BRIDGE client load guard: refused ...`. Host: Restart level resyncs the clients.
