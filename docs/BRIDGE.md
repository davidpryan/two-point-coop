# Game bridge (`src/Mod/Bridge`)

`TwoPointCoop.Mod.Bridge.GameBridge : IGameBridge` for Two Point Hospital 1.30.0. Reach it with `GameBridge.Instance` (created in `Main.Start`, disposed in `Main.Stop`). `CoopRunner` sets `LocalPlayer`, `LocalName` and `GameBridge.DecisionSink`.

**Role is live only during a session.** `Role` starts `Solo` whatever `coop.cfg` says (the cfg only picks which session `CoopRunner` starts). Host: `BeginHosting()` once the port is open. Client: the join flow sets `Client` when it starts loading the host's save. `EndSession(why)` (session closed, rejected, given up, listen failed, mod stopped) puts it back to `Solo`, clears `DecisionSink`, the frozen-clock flag and remote cursors, and cancels a join in progress. A client left showing the host's hospital is paused there. Saves (`AutoSaveDeferred`, `QuickSaveDeferred`, `QuickSaveInstantly`, `Save(name)`, `SaveMetagameInstantly`) are blocked by `GameBridge.SavesBlocked`: the client role is live, or a join is in progress, or the host's level or the metagame that loaded it is still the game's current one. When a client gives up reconnecting while in the host's hospital, `CoopRunner` quits to the main menu without saving.

Confidence tags: **[IL]** built from decompile reading, never run in the game (nothing here has been run). Every item below is [IL]; "conf" is my guess at how likely it works first time: high / med / low.

## Rules every intercept follows

* `Role.Solo`, and our own `Apply` / decision replays (`GameBridge.Applying`), pass straight through: vanilla.
* **Host**: the game runs the action natively. The bridge raises `LocalAction` with `Args["done"]="1"`. `Apply` on the host returns true at once for such an action, so the session only broadcasts it. (Reason: the host's own UI flow keeps full fidelity, and NetIds exist only after the game created the object.)
* **Client**: the prefix raises `LocalAction` and returns false; the host's confirmed action arrives through `Apply(action, replay:true)`.
* An action the host applies for a client (`Apply(..., replay:false)`) **mutates the action** (`Args["room"]`, `Args["items"]`, `Args["item"]`, `Args["staff"]`, `Args["pos"]`) to carry host NetIds. The session must broadcast the same object after `Apply` returns.
* Patches never throw into the game (wrapped; failure = vanilla). `Player` and `RequestId` are left for the session to stamp.
* `Intercepts.Install` patches each class on its own; a bad target is logged and skipped. `Main.PatchProbes` skips the Bridge namespace.

## Actions

| Kind | Intercept (class.method) | Args / Blob | Apply path | conf |
|---|---|---|---|---|
| BuildRoom, EditRoom | Client: `BuildingLogic.TransitionToNullState(true)` in state NewRoom/EditRoomBlueprint (accept turned into cancel). Host: `BuildingLogic.ApplyRoomChanges` pre/postfix | Blob = `RoomPlan` (magic, room def name, anchor, w/h, tile bitmap, wall/floor override names, items: def name, local pos, rot, window, purchased). Args `room` (edit: target; reply: new NetId), `items` (NetIds in blob order) | `new Room` (new), `FloorPlan(RoomTemplateFloorPlan,...)` via the game's template ctor, `RecalculateWalls`, then private `ApplyRoomChanges` and `OnNewRoomBuiltEvent`. Edit first does what `TransitionToEditRoomBlueprintState` does (remove room from world, end interactions, remove items). Host checks site (plot bought, no overlap) and `CanAfford`. | med |
| DeleteRoom | `BuildEvents.DeleteRoomInternal` (after the popup; hospital rooms ignored) | `room` | private `DeleteRoomInternal`; ids of room and items dropped | high |
| OpenCloseRoom | `SelectMenuRoom.OpenCloseButton` | `room`, `open` | `Room.Open/Close` | high |
| PlaceItem | `CursorRoomItem.PlaceItem` (only non-blueprint floor plans, not landscape) | `room` (floor-plan owner NetId), `def`, `pos` (local), `rot`; reply `item` | rebuilds the non-blueprint half of `PlaceItem`: `RoomItem`, `AddItem`, `CreateRoomItems`, `AddToWorld`, validate, `OnRoomItemPurchased` (charge), `OnRoomItemPlaced`. Host rolls back an invalid spot. | med |
| MoveItem | same prefix, cursor mode Existing (client lets go of the item as vanilla does; a refused move puts it back) | as PlaceItem plus `item` | the same `RoomItem` is lifted (`StartItemEdit`) and dropped at the new spot (`PlaceItem` Existing): upgrades and components survive; same NetId, no charge | med |
| SellItem | `BuildEvents.CursorDeleteObject`, `SelectMenuResearch.SellButton`, `CursorRoomItem.DestroyRoomItem` (cancelled move = sell) | `item` | private `CursorDeleteObject` (refund, destroy, revalidate) | high |
| BuyPlot, SellPlot | `HospitalPlot.Buy()`, `Sell()` | `plot` = index in `WorldState.HospitalPlots` | `plot.Buy()/Sell()` | high |
| HireStaff | Client: `CharacterEvents.OnStaffHireEvent` (blocks the pickup). Host: postfix of `OnStaffHiredEvent` | `applicant` (key, see below); reply `staff`, `pos` | `SpawnStaff(applicant, entrance or pos)` then `OnStaffHired` (fee, applicant leaves pool). No drop-into-room step: staff spawn at the entrance and pick jobs themselves. | low-med |
| FireStaff | Client: the confirm lambdas of `SelectMenuStaff`/`InspectorDataStaff` (blocks the whole `OnStaffFired` invoke). Host: `CharacterEvents.StaffFired` | `staff` | `OnStaffFired` event | high |
| SetSalary | `Staff.SetSalary` (silent too: pay-rise revert); not inside `Staff.Promote` | `staff`, `salary`, `silent` | `SetSalary` | high |
| PromoteStaff | `CharacterEvents.StaffPromote` (AutoPromote stays sim-local) | `staff`, `salary` | `OnStaffPromote` event; host refuses if not ready, client replay marks ready | high |
| SetPrice | `PriceModifiers.SetModifier` (level's own instance only) | `type` (CLR type), `def` (definition name), `value` | `SetModifier` | med |
| TakeLoan, RepayLoan | `LoanManager.TakeOutLoan/RepayLoan` (the final monthly auto-repay passes natively) | `offer` = index in `Offers`, `amount` (take) | same methods; host checks offer state and affordability | high |
| StartCampaign | `MarketingCampaignComponent.StartCampaign` | `item`, `def`, `duration` | same method | med |
| AssignResearch | `ResearchManager.AssignProject` | `item`, `project` (definition name) | `GetProject` + `AssignProject` | med |
| SetPause, SetSpeed | Client only: `GameTime.TogglePause/IncreaseTimeScale/DecreaseTimeScale`, setters of `IsPausedByUser` and `TimeScaleIndex`. Host and Solo run natively (host state reaches clients in `HostState`). | `paused` / `index`, `unpause` | `IsPausedByUser`, `TimeScaleIndex` setters | high |
| TrainStaff | `TrainingMenu.OnStart` (the Start button; the sim's `StartTraining` on room reopen is untouched). Client closes the menu itself | `room`, `course` (qualification def), `trainer`, `trainees` (csv NetIds) | `RoomLogicTrainingRoom.StartTraining`; host refuses unknown objects, fired staff, a room that cannot be opened. **Guest trainers are not networked** (client: refused with a log line; host: native, not broadcast) | med |
| AssignStaffJob | `CursorStaffHeld.DropComplete` (not for a new hire, not for the cancel path `AbortPickup`) | `staff`, `pos` (world) | host: interrupts the staff, stands it at `pos` (nav world out/in), `ForceUpdateRoomUsing`, raises `OnStaffDrop(staff, room, false)`; refuses when no room at `pos` or an energy plot. Replay does the same | med |
| HospitalPolicy | the six `HospitalPolicy` property setters (level's own policy only; no-change writes ignored). Optimistic: the local write stays on a client | `name`, `value` | host clamps to the policy config and writes; replay writes the same value | high |
| RoomCosmetic | `RoomFloorPlanVisual.FloorVisualOverride/WallVisualOverride` setters, only while `RoomCustomisationMenu.SelectRow` or `ApplyToAllRoomType` runs (build/load/replay writes are not actions). Optimistic. UGC styles are skipped (log) | `room`, `part` (floor/wall), `def` ("" = default) | sets the override by asset name | med |
| AssignResearch (remove) | `ResearchManager.RemoveResearchProject` (shelve buttons); `CompleteResearchProject` and `OnRoomItemDestroyed` run under `Nested` (sim) | `item`, `project`, `remove=1` | host checks the project is assigned to the item | med |
| StartCampaign (cancel) | `MarketingCampaignComponent.EndCampaign(cancelled:true)`; `Destroy` runs under `Nested` (sim), `EndCampaign(false)` is the timer | `item`, `cancel=1` | host refuses when no campaign is active | med |
| ChallengeResponse | `Challenge.HandleChallengeNoticeResponse/HandleChallengeDebriefResponse`, `StaffChallenge.IntroMessageResponse/OutroMessageResponse` (the notification answer, including time-out defaults) | `stage` (notice/debrief/intro/outro), `key` (`c<config name>` or `s<staff NetId>`), `resp` | finds the same challenge, removes its notice, runs the game's handler. Host refuses when it is no longer waiting for an answer | low-med |
| PlotChallenge | `SelectMenuHospitalPlot.StartChallengePressed` (`HospitalPlot.StartChallenge` also runs from the sim on level start) | `plot` | `plot.StartChallenge()` | med |

Definition names: `Defs` maps a game definition to the asset name of its `SharedInstance<T>` wrapper (`#id` appended on a clash). UGC items/definitions are not synced.

Items in a room blueprint that is still being drawn are never networked; the whole blueprint goes in one BuildRoom/EditRoom blob.

## HostState

`ReadHostState`: `FinanceManager.Balance`, `TimelineManager` day/month/year (+ `Extra`: totalDays/Months/Years, `elapsed` seconds into the day), `GameTime.TimeScaleIndex`, `IsPausedByUser`, reputation (`OverallReputation * 1000`). `ApplyHostState` (client): balance through the `Balance` setter (fires `OnBalanceUpdated` only), date by reflection on the private fields (corrects the clock when absolute game time differs by over 2 s, so a client a moment past midnight is not set back a day), speed and user pause through the setters under the apply flag. Reputation is not written (each copy's sim computes it). `FinanceManager.ModifyBalance` never changes a client's balance, but on a client it still runs the presentation/statistics side (see below). Host-local pauses (menus, popups, map) reach clients as `Extra["frozen"]`: the client holds `Time.timeScale` at 0 while it is set. A client's own local pauses stay local; the map's fade pause is never sent as a SetPause.

## Money events on a client

`Bridge_ModifyBalance` (client only): the prefix replays what `FinanceManager.ModifyBalance` does besides the balance, with the game's own conditions and order: `OnMoneyEarned`, `Room.OnRevenueEarned` + `OnMoneyEarnedInRoom`, `OnRegularExpense`/`OnSporadicExpense`, the in-world +/- popup. It skips only the `_balance` write and `OnBalanceUpdated`; the host's absolute balance still arrives through `ApplyHostState` (Balance setter fires `OnBalanceUpdated`). Subscribers of `OnBalanceUpdated` (fail state, metagame, menus) never see a drifting local balance. The events come from each copy's own sim, so a client's statistics cover what its own copy simulated (income from its own patients), not the host's.

## NetIds and entities

**Stable identity (host NetIds, client binding).** The game's `Entity.ID` is not per-session after all: `Entity._ID` is a serialized field and `EntityManager._currentID` is saved too (the serializer is opt-out, only `[DontSave]` is skipped; Entity.cs:10-11, EntityManager.cs:9, SandboxSaveManager/SaveSystem serializer config `DefaultMemberSerialization = OptOut`). So every saved room, room item, staff member and patient has the same `Entity.ID` on a copy that loaded the same save bytes. Objects created after the load (each copy runs its own counter, plus `ShouldSave()==false` transients) do not agree, which is why NetIds exist.

* Host, `SaveSnapshot` -> `HostNumber()`: new epoch, `Ids.Assign` for rooms, their items, staff, patients (host numbering is arbitrary), and a `BindManifest` (core `NetBind.cs`: NetId, kind, Entity.ID, definition name, position) is appended after the save bytes.
* Stable ids: the host numbers an entity once and keeps the id for the whole session (`NetBinder.HostSync`; the epoch changes only when the level object is replaced). Every snapshot, whether for a join or a resync, carries the host's existing ids in the manifest; clients already playing are not touched, and a resync rebinds only that client. Applicants have no Entity.ID: the host gives each one a key (`h<epoch>.<n>`) once, broadcasts it in the `applicant` decision, and the manifest lists (type, pool index, key) for the ones already in the pool.
* Client, `OnLevelLoaded` -> `ClientBind(manifest)`: `NetBinder.Resolve` (game-free, tests/NetBindTest.cs). Pass 1: same kind + same Entity.ID + compatible definition. Pass 2 (ids renumbered): same kind + definition, nearest first within 0.75 m. Nothing is bound by list order. Result: matched, host-only (`MissingLocal`), client-only (`Extra`).
* Unmatched: logged with kind, definition and position. Client-only patients are destroyed (`DestroyCharacter`, under the apply flag). Host-only objects, or client-only rooms/items/staff, raise `GameBridge.ResyncWanted`, which `CoopRunner` forwards to `CoopSession.RequestResync` (a `Resync` message; the host rate-limits). After 2 consecutive unclean binds it stops asking and just logs (the digest then shows the difference). A clean bind resets the counter.
* Later objects: host messages carry NetIds (Args `room`, `items`, `staff`, decisions `patient`); the client `Ids.Bind`s the object it created. Their game ids are not compared (counters diverge).
* Applicants still use order keys (`e<epoch>.<type>.<index>`, `KeyApplicantsByOrder`): they are in saved pool lists, and have no Entity.ID. Left as is.
* [IL] only: never run in the game. The assumption that Entity.ID round-trips rests on the field being saved; if the game ever re-ids on load, pass 2 (position) takes over, and a failure shows in the log as "matched N (0 by game id, ...)".

`ReadEntities`: staff and patients (position, mode, definition, illness). `ApplyEntities` (client): snap characters more than 4 m off, create up to 5 missing patients per call. Rooms and items sync by actions only.

## Decisions (host-only randomness)

Host postfixes call `DecisionSink(domain, subject, occurrence, payload)`; the client's `ApplyDecision` replays under the apply flag. Client blocks: `CharacterManager.SpawnNewPatients/SpawnPatient/SpawnRandomPatient/CreateAmbulancePatients` (backstop: `CreatePatient` returns null), `JobApplicantPool.AddApplicant/RemoveApplicant`, `ChallengeSchedule.Play`, `ChallengeManager.CreateNewChallenge`.

| domain | subject | payload | client replay | conf |
|---|---|---|---|---|
| patient | illness name | netId, illness, patient def, pos, ambulanceID, emergencyID, navDisabled, delayedVisual | `CreatePatient`, bind NetId (name/sex variant roll differs) | med |
| despawn | patient/staff | netId | `DestroyCharacter` | med |
| applicant | staff def | key, sex, rank, happiness, experience, fee %, name terms, flavour traits, trait names, qualifications | pool's own `AddApplicant`, then every random field overwritten by reflection (look/visuals stay local-random) | low-med |
| applicant.remove | all | key | `RemoveApplicant` | med |
| challenge | `config` or `play` | config name / type name | `config`: `CreateNewChallenge`; `play`: logged only | low |

Applicant keys: `e<epoch>.<type>.<index>` for pools at epoch start (`KeyApplicantsByOrder`), `h<epoch>.<n>` for ones the host adds.

## Digest

`world.rooms`, `world.items` (built rooms only), `people.staff` (without the host's new hire still on the cursor). No patient count: departures run on each copy's own sim. Host-mirrored values (balance, day, speed, reputation) are left out on purpose: they lag by design and would read as desyncs (docs/SESSION.md rule 5).

## Snapshot

`SaveSnapshot`: `HostNumber()`, then the game's private `SaveSystem.SaveLevelImplementationInner(saveData, "coopsnap", 0)` with `GetFullPathFromSaveName` redirected (patch `Bridge_SnapshotPath`) to `Application.temporaryCachePath/coop/coopsnap.sav`. No Slot folder, so no Steam Cloud and no player slot touched. Result = header (magic "PNS3", level id, epoch, host-is-sandbox flag, **for a sandbox the host's `SandboxSettings` as `sandbox.set` bytes**, DLC AppIDs the level needs) + the file bytes + the bind manifest. Returns null if the level is bankrupt (the game writes nothing then). The settings are serialised with `SandboxSaveManager`'s own private `_serializer` exactly as `SaveSandboxSettings` does (`fiSerializationManager` flags, `fsJsonPrinter.CompressedJson`, magic 50159747054 + version 5 + json), but kept in memory.

`LoadSnapshot` (client): decode the header, then the **join flow** (`JoinFlow.cs`), stepped once per frame from `Pump` (MainScript.Update postfix), each wait with a timeout and a `BRIDGE join:` log line. `GameBridge.JoinPhase` names the current step (`CoopRunner.Phase` and the bot show it).

### Join flow (client)

1. **Decide** what this copy has loaded (waits while the game is loading or quitting, 120 s):
   * host plays a **sandbox**: at the main menu -> step 3 with the Sandbox button; in career mode -> step 2; in a sandbox hospital of its own -> step 2; already in the host's sandbox level with the join metagame (resync, rejoin) -> load in place; on the sandbox map -> a fresh metagame (`GameMode.LoadMetagame(ignoreSave:true, 0)`, what `SandboxStateInHospital.Enter` does for a new sandbox; nothing is written) -> step 4.
   * host plays the **career**: this player's own career must be loaded. At the main menu -> step 3 with Continue (refused with a clear line when `SaveSystem.MostRecentMetagameSaveSlotIndex < 0`: start a career once first); in sandbox mode -> step 2; on the career map or in any level -> step 4.
2. **Leave** (120 s): save this player's own hospital the game's own way (`QuickSaveInstantly` in a level, `SaveMetagameInstantly` on the map; only when it is not the host's data, `GameMode.AllowGameToBeSaved()` and not bankrupt), then `App.QuitToMenuDontSave()`; wait for the main menu (`GameMode == null`, `OpeningScreen`, not loading, not `App.IsQuitting`).
3. **Start the mode** from the main menu with its own buttons, the private `OpeningScreen.OnSandboxPressed` (`StartSandbox`: fade, `SetGameMode<GameModeSandbox>`, `LoadAsync(ignoreSave:true, 0)`) or `OnContinuePressed` (`StartGame(ignoreSave:false, MostRecentMetagameSaveSlotIndex)`: loads the career, never `ignoreSave:true`, which would overwrite slot saves). If nothing started after 20 s, the same calls are made directly. Wait for the map (`MetagameMap.IsReadyToStart`; sandbox: top state `SandboxStatePlayer`), 180 s.
4. **Load**: preflight (below); sandbox: the host's settings are read back by the game's private `SandboxSaveManager.LoadSandboxSave(scratch file)` (runs `SandboxSettings.RestoreFromSave`), renamed `TwoPointCoop-join`, its save folder created, and made `SandboxSaveManager.CurrentSettings` (`Level.IsSandbox()` and the sandbox configs read that static during the restore). If the settings did not arrive, default settings for the level are used (logged). Role becomes `Client`; write the file; `App.LoadLevel(cfg, header, false, saveOldLevel:false)`; `OnLevelLoaded` -> sandbox: `SandboxSettings.Apply(level, restored)` (what `SandboxStateInHospital.OnLevelLoaded` does: unlocks, illnesses, arrival rate, income multiplier) -> `ClientBind` -> `done(true)`. `Pump` reports `done(false)` when the load ends without that event.

The host pauses for the joiner and waits `load_timeout` (coop.cfg, default 300 s, `SessionOptions.LoadTimeoutSeconds`) before dropping it: steps 2-4 from the main menu take a while.

**What the client can write to disk:** `Application.temporaryCachePath/coop/` (`coopsnap.sav`, `coopsandbox.set`); for a sandbox host an empty folder `<cloud dir>/Sandbox/<hash of "TwoPointCoop-join">` (SaveSystem lists the current sandbox's folder and `Directory.GetFiles` throws on a missing one; saves are blocked while it is current so it stays empty, and with no `sandbox.set` in it the sandbox menu never lists it); and, before leaving its own hospital, the game's normal save of that hospital into its own slot. Never the host's level, never a career metagame that has played the host's level (`SavesBlocked`).

**Loading a level the client's career has not unlocked.** `App.LoadLevel` -> `LoadLevelCoroutine` (App.cs:844, 895) makes no unlock check: it loads the scene named by `LevelConfig.SceneName`, then `SaveSystem.LoadLevel(path)` and `Level.RestoreFromSave(..., Metagame, ...)` from whatever file path the `SaveFileHeader` names. The unlock, visibility and DLC gates (`LevelConfig.IsPlayable`, `GetPlayableRequiredDescription`, `SelectedHospitalMenu`) sit in the world-map UI only. `App.Load` adds only version/broken/level-exists checks (`ShowMessageBoxIfSaveHeaderCantLoad`), which we skip (we call `LoadLevel` directly with our own file header). `LevelList.GetLevelConfigByID` lists every level config, not only unlocked ones. What the restore does read from the client's career is the `Metagame` object: `WorldState.SetupAvailableItems` (which rooms/items the client may *build* from; already-built items load regardless), `YearlyTargetsManager`, `Metagame.SetCurrentLevel`; a missing `MetagameHospitalRecord` only logs an error (`GetHospitalRecord`) or yields null (`?.TotalLevelStars() ?? 0`). So the chosen path is the direct `LoadLevel` with the host's file into a metagame of the host's mode: the client's own career for a career host, a fresh sandbox metagame plus the host's `SandboxSettings` for a sandbox host. Forcing sandbox mode on a career save (or the reverse) is never done: `Level.IsSandbox()` is a static (`SandboxSaveManager.CurrentSettings != null`) that changes configs (job applicants, level script, whitelists).

Preflight in `LoadSnapshot` (each failure is `done(false)` plus a log line, never a half-started load):
* `app.Metagame != null` (the join flow brought up the host's mode first; from the bare main menu there is no Metagame and `RestoreFromSave` throws, which was the NullReferenceException of the first two-copy run).
* host and client agree on sandbox vs career once the settings are current (the flag in the header).
* level id exists in `LevelList`; every DLC AppID in the header passes `DLCUtils.IsDLCInstalled`; `Application.CanStreamedLevelBeLoaded(cfg.SceneName)` (a DLC level scene that is not installed would otherwise hang the coroutine).
Limitations: (1) the client's items for *building* come from its own career unlocks, so a host-built item the client has not unlocked exists in the world but is not in the client's build menu (the host builds anyway; client build requests for locked items are refused by the host's `Apply`). (2) Level-end rewards, kudosh, stars and unlocks flow into the client's own `Metagame` while playing the host's level; not blocked yet. (3) Workshop/local UGC items the client lacks are not checked (`UsedWorkshopItem*` in `SaveFileHeader` is not forwarded). (4) The game's own MessageBox (version too new) is not shown; version equality is checked by Joincheck.

## Cursors

`LocalCursor`: `CursorManager.WorldPosition`. `ShowCursors`: `Overlay.SetRemoteCursor(player, pos, name)` per other player; players that left are removed.

## Known gaps and risks

See docs/REVIEW-bridge.md for the review of this layer against the game code (fixed and open findings).


* Cancelling a move sells the item (vanilla); that sell is now networked as SellItem.
* Not synced (see docs/REVIEW-bridge.md): guest trainers, research completion, emergencies/ambulance dispatch, VIP/epidemic/inspection events, staff renames, robo-janitor spawns.
* Visitors, staff leaving, and every sim-internal random roll (treatment outcome, diagnosis) run locally on both copies; only the listed decisions are host-owned.
* Definition lookup uses `Resources.FindObjectsOfTypeAll<SharedInstance<T>>`; if some assets are not loaded when first asked it rebuilds once.
