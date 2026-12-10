# Game bridge (`src/Mod/Bridge`)

`TwoPointCoop.Mod.Bridge.GameBridge : IGameBridge` for Two Point Hospital 1.30.0. Reach it with `GameBridge.Instance` (created in `Main.Start`, disposed in `Main.Stop`). The session sets `Role` (`Solo` by default, from `coop.cfg`), `LocalPlayer`, `LocalName`, and `GameBridge.DecisionSink`.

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
| TrainStaff, AssignStaffJob, RoomCosmetic, SellPlot-extras | **not implemented**: `Apply` refuses "not implemented". Training and job picking are sim-driven (room logic, `StaffWorkScheduler`); cosmetic overrides have no event. | | | |

Definition names: `Defs` maps a game definition to the asset name of its `SharedInstance<T>` wrapper (`#id` appended on a clash). UGC items/definitions are not synced.

Items in a room blueprint that is still being drawn are never networked; the whole blueprint goes in one BuildRoom/EditRoom blob.

## HostState

`ReadHostState`: `FinanceManager.Balance`, `TimelineManager` day/month/year (+ `Extra`: totalDays/Months/Years, `elapsed` seconds into the day), `GameTime.TimeScaleIndex`, `IsPausedByUser`, reputation (`OverallReputation * 1000`). `ApplyHostState` (client): balance through the `Balance` setter (fires `OnBalanceUpdated` only), date by reflection on the private fields (corrects the clock when absolute game time differs by over 2 s, so a client a moment past midnight is not set back a day), speed and user pause through the setters under the apply flag. Reputation is not written (each copy's sim computes it). `FinanceManager.ModifyBalance` is blocked on clients, always. Host-local pauses (menus, popups, map) reach clients as `Extra["frozen"]`: the client holds `Time.timeScale` at 0 while it is set. A client's own local pauses stay local; the map's fade pause is never sent as a SetPause.

## NetIds and entities

`BindByOrder`: host at `SaveSnapshot` (new epoch), client after `LoadSnapshot` (host's epoch) number rooms, each room's items, staff, patients in list order; both copies agree because the client loaded the host's save. Later objects get ids from host messages. `ReadEntities`: staff and patients (position, mode, definition, illness). `ApplyEntities` (client): snap characters more than 4 m off, create up to 5 missing patients per call. Rooms and items sync by actions only.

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

`SaveSnapshot`: `BindByOrder(null)`, then the game's private `SaveSystem.SaveLevelImplementationInner(saveData, "coopsnap", 0)` with `GetFullPathFromSaveName` redirected (patch `Bridge_SnapshotPath`) to `Application.temporaryCachePath/coop/coopsnap.sav`. No Slot folder, so no Steam Cloud and no player slot touched. Result = header (magic, level id, epoch) + the file bytes. Returns null if the level is bankrupt (the game writes nothing then). `LoadSnapshot`: writes the file, `App.LoadLevel(cfg, header, false, saveOldLevel:false)`, `OnLevelLoaded` -> `BindByOrder(epoch)` -> `done(true)`; `Pump` (MainScript.Update postfix) reports `done(false)` when the load ends without that event. A client's `App.AutoSaveDeferred`, `QuickSaveDeferred`, `QuickSaveInstantly` are blocked so it never saves the host's hospital over its own slots. The client needs a career that contains the host's level.

## Cursors

`LocalCursor`: `CursorManager.WorldPosition`. `ShowCursors`: `Overlay.SetRemoteCursor(player, pos, name)` per other player; players that left are removed.

## Known gaps and risks

See docs/REVIEW-bridge.md for the review of this layer against the game code (fixed and open findings).


* Cancelling a move sells the item (vanilla); that sell is now networked as SellItem.
* `StaffDropped`/room assignment, training choice, job assignment, cosmetics are not synced.
* Visitors, staff leaving, and every sim-internal random roll (treatment outcome, diagnosis) run locally on both copies; only the listed decisions are host-owned.
* Room NetIds by list order assume the loaded save keeps `WorldState.AllRooms`, floor-plan item and character list order.
* Definition lookup uses `Resources.FindObjectsOfTypeAll<SharedInstance<T>>`; if some assets are not loaded when first asked it rebuilds once.
