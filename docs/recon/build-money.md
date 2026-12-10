# TPH build / placement / money recon (Assembly-CSharp 1.30)
Paths relative to /tmp/tph-decomp/acs/TH20/ unless noted. Tags: [IL] read in code, [guess] inference.

## 0. Architecture summary
- Building is NOT a command system. It is a cursor-mode state machine (CursorManager.PushMode/PopMode of CursorRoomBuild, CursorRoomItem, CursorRoomMove, CursorEditHospitalItem) driven by mouse input in per-frame CursorUpdate, plus a BuildingLogic state machine (Null/NewRoom/EditRoomBlueprint/EditRoomObjects) [IL].
- Everything is announced through one Action-field event bus, BuildEvents (BuildEvents.cs, `_level.BuildEvents`). Gameplay systems (FinanceManager, SFX, HUD) subscribe by Delegate.Combine. Many events are invoked from the UI/cursor code itself, so they are both "request" and "commit" in one step [IL].
- No undo/redo history anywhere (grep "Undo" only hits PreferencesScreen and a UI tool) [IL].
- Money is applied by side-effect of BuildEvents handlers in FinanceManager, not by the placement code. So blocking/replaying an event also blocks/replays the charge [IL].

## 1. Room building flow
UI entry (new room):
- RibbonMenuRoomsState.cs:531-534 row click -> `BuildingLogic.TransitionToNewRoomState(RoomDefinition)` (BuildingLogic.cs:192) or `TransitionToCopyRoomTemplateBlueprintState(RoomTemplate)` (:410, template/copy path) [IL].
- TransitionToNewRoomState: leaves old state, creates `BlueprintFloorPlan` + visual, raises BuildEvents.OnBeginNewRoom, pushes `CursorRoomBuild` (CursorRoomBuild.cs) [IL].
Blueprint drawing:
- CursorRoomBuild.CursorUpdate reads mouse drag (add/subtract tiles; `BuildingLogic.ChangeRoomBuildMode(RoomAreaDragOperation)` :505 from RibbonMenuBuildState add/remove floor buttons ~:436-447) and mutates the local BlueprintFloorPlan directly. Auto-flow: when room size is valid it auto starts item placement via OnBeginItemPlacement (CursorRoomBuild.cs ~:330-345), required items (door etc.) then placed with CursorRoomItem [IL].
- Blueprint state is local-only until accept. Nothing in WorldState changes while drawing. Cost preview `BlueprintFloorPlan.ValidateCanAfford()` (BlueprintFloorPlan.cs:194) calls FinanceManager.CanAfford [IL].
- Moving the blueprint: CursorRoomBuild.cs:367 mouse-down inside plan fires `BuildEvents.OnMoveRoom` -> BuildEvents.MoveRoom (subscribed :187) -> CursorRoomMove mode; CursorRoomMove.cs:211 cancels via TransitionToNullState(false) [IL]. Local-only.
Commit (accept):
- RibbonMenuBuildState.OnAcceptBuildButton (RibbonMenuBuildState.cs:453-455) -> `BuildingLogic.TryAcceptRoomChanges()` (BuildingLogic.cs:540). If blueprint has ItemsToSell it opens a modal popup (NotificationDynamicMessage, :568-580); on yes -> SellInvalidItems then AcceptRoomChanges (:582) -> `TransitionToNullState(true)` (:444) -> `LeaveCurrentState(true)` (:330) [IL].
- LeaveCurrentState(true), case NewRoom (:343-348): `new Room(def, level)` (allocates Entity ID), `ApplyRoomChanges(room, new FloorPlan(blueprint, room), wallOverride, floorOverride)` (:465), then OnNewRoomBuiltEvent [IL].
- ApplyRoomChanges (BuildingLogic.cs:465-503) is THE commit: computes cost (room def cost if new + sum of unpurchased item.Cost), Room.Initialise, floorPlan.AddItemsToWorld, marks items HasBeenPurchased, `WorldState.AddRoom` (WorldState.cs:441), Room.Open, then `WorldState.BuildRoom(room, cost)` (WorldState.cs:433) -> raises `OnRoomBuiltEvent(room,cost)` -> FinanceManager.OnRoomBuiltEvent (FinanceManager.cs:584) charges money [IL].
- Same method is used for EDIT room blueprint accept (case EditRoomBlueprint :350-355) [IL].
Edit room:
- SelectMenuRoom.EditButton (SelectMenuRoom.cs:208-210) and InspectorDataRoom.cs:480 -> `TransitionToEditRoomBlueprintState(Room)` (BuildingLogic.cs:216: removes room from world, clones into blueprint). "Objects" button -> TransitionToEditRoomObjectsState (:307). Copy -> TransitionToCopyRoomBlueprintState (:280) [IL].
- Item pick-up inside room: BuildEvents.StartItemEdit(RoomItem, Room) (BuildEvents.cs:346) called from SelectMenuRoomItem/ResearchMenu Pickup (SelectMenuResearch.cs:~108) and cursor hold/select handlers [IL].
Cancel blueprint / edit:
- HospitalHUDManager.cs:~486-555 (cancel build button): may open modal popups (NotificationDynamicMessage / NotificationGenericDecision, :529,:546) then TransitionToNullState(false). Also RibbonMenu*.cs:658,1050,248, CursorRoomBuild.cs:376 (right click on empty blueprint), CursorRoomMove.cs:211 [IL].
- LeaveCurrentState(false): NewRoom raises OnRoomCancelled(null, refund) (:341); EditRoomBlueprint re-adds the original room to the world via WorldState.AddRoom + BuildRoom(room,0) (:357-364) [IL]. Refund uses OnRoomCancelled -> FinanceManager.OnRoomCancelled (:613).
Sell/delete room:
- SelectMenuRoom.SellButton (:230) / InspectorDataRoom.cs:520 / HospitalMap.cs:549 / BuildEvents.CursorDeleteObject (BuildEvents.cs:~665) -> `BuildEvents.DeleteRoom(Room)` (BuildEvents.cs:380). Modal confirm (NotificationGenericDecision, Yes/No) for normal rooms; on yes `DeleteRoomInternal` (:~405): room.Close, WorldState.RemoveRoom, RemoveItemsFromWorld, `OnRoomDeleted` -> FinanceManager.OnRoomDeleted (:598) refunds `GameAlgorithms.CalculateSellCostOfRoom` [IL].
- Open/close room: Room.Open()/Close() called directly from SelectMenuRoom.OpenCloseButton (:218-225) [IL]. Simple toggle, easy to hook.

## 2. Item placement
- Buy+pick item: RibbonMenuItemsState.cs:564/598 -> `BuildEvents.OnBeginItemPlacement(def, floorPlan, endOnPlace)` -> BuildEvents.StartItemPlacement (:~306) pushes `CursorRoomItem` (CursorRoomItem.cs). A real `RoomItem` (an Entity, consumes an ID) is created immediately as the cursor preview (CursorRoomItem.SetupRoomItem :103) [IL].
- Place: CursorRoomItem.CursorUpdate (:159) reads `_rotateControl.Place` (CursorControlRotatePlace.cs, also fires OnRoomItemRotated :183), calls `PlaceItem()` (CursorRoomItem.cs:567) [IL]. PlaceItem: new RoomItem(copy) (for New mode), floorPlan.AddItem, visuals, `roomItem.AddToWorld`, ValidateRoomItems, and if floor plan is a real room (not blueprint) `HasBeenPurchased=true` + `OnRoomItemPurchased` (:623) -> FinanceManager.OnRoomItemPurchased (:499) charges item.Cost. Then `OnRoomItemPlaced` (:625) [IL]. For blueprint (room being built) there is no per-item charge, charged in ApplyRoomChanges.
- Cancel/pickup-cancel: CursorRoomItem.CancelItem(:655) -> OnRoomItemCancel; DestroyRoomItem (:664) fires OnRoomItemSold if it had been purchased [IL].
- Move: StartItemEdit (above) removes item from floorplan and re-enters CursorRoomItem in Existing mode; re-place goes through the same PlaceItem. HasBeenPurchased stays true so no double charge (:617-621) [IL]. In-edit pick-up refunds via OnRoomItemSold then re-charges on place (BuildEvents.cs:~200 when cancelled) [IL].
- Rotate: during placement via CursorControlRotatePlace -> RoomItem.Rotation; committed on place [IL]. OnRoomItemRotated (CursorControlRotatePlace.cs:183) only fired during rotate.
- Sell item: (a) BuildEvents.CursorDeleteObject (BuildEvents.cs:~678-705): `OnRoomItemSold` then `OnRoomItemDestroy`; (b) CursorEditHospitalItem.cs:118,210 multi-delete; (c) SelectMenuResearch.SellButton (:126); (d) BuildingLogic.SellInvalidItems (:591) and HospitalHUDManager.cs:505; (e) RoomItem destroyed by fire/jobs (JobMaintenance:304, JobFire:300, Level.cs:1783 etc.) which are sim-side, not player actions [IL].
- Item upgrade: RoomItemUpgradeComponent; OnRoomItemRequestUpgrade/CancelUpgrade -> FinanceManager (:529,:543) [IL]. Item repair/maintenance: OnRoomItemRequestRepair [guess: also player-triggered; not traced].
- Hospital-level (corridor/landscape) placement uses the same CursorRoomItem with floorPlan = hospital map FloorPlan; owning Room is the hospital room (Room.Definition.IsHospitalOrBay). `CursorEditHospitalItem` handles selecting/moving/deleting placed hospital items (CursorEditHospitalItem.cs:46,118,210) [IL].
- Undo: none. No command objects. [IL]
- Item affordability gate: RoomItemAlgorithms.cs:406 marks an unaffordable unpurchased item invalid (placement blocked) [IL]. Hence both copies must have identical balance for a deterministic accept/reject [guess].

## 3. Plots, decoration
- Plot buy: SelectMenuHospitalPlot.BuyButtonPressed (SelectMenuHospitalPlot.cs:243-245) -> `HospitalPlot.Buy()` (HospitalPlot.cs:~237) -> `OnHospitalPlotBought` -> FinanceManager.OnHospitalPlotBought (:519) charges plot.Definition.Cost [IL]. Other callers: Level.cs:1730 (debug), `BuyAndBuildImmediately` (HospitalPlot.cs:266; used from Level.cs:1874 and CursorEditHospital.cs:55,286,317,354 = free-form/sandbox edit mode) [IL]. Plot sell: HospitalPlot.Sell (:~275) [IL].
- Plots are addressed as index into `WorldState.HospitalPlots` (List<HospitalPlot>, built from level data, same order in every copy) [IL: Debug_BuyPlot uses the index; stable order is a guess].
- Plot construction is timed (`_timeLeftToBuild`, HospitalPlot.Update) [IL], so build progress is sim time; keep game speed/time in sync.
- Challenge plots: HospitalPlot.StartChallenge (SelectMenuHospitalPlot.cs:~249) is a separate path [IL].
- Wall/floor painting: RoomCustomisationMenu (RoomCustomisationMenu.cs:197-241) sets `Room.FloorPlanVisual.FloorVisualOverride / WallVisualOverride` directly on property set (no event, no cost) for the inspected room; defaults per room type in RoomCustomisations.SetDefault{Wall,Floor}VisualOverride (RoomCustomisations.cs:11,16). Also carried through blueprint state (BuildingLogic.cs:198-205) [IL]. Cosmetic: sync as (roomId, wallDefId, floorDefId). Override defs can be UGC (workshop) objects [IL]; ids must be resolved by name/AssetID.
- RoomTemplatesManager / RoomTemplate (copy-paste of layouts) is a separate flow through TransitionToCopyRoomTemplateBlueprintState [IL].

## 4. Money
- Class `FinanceManager` (FinanceManager.cs:12). Field `_balance`, property `Balance` (:101-109): setter clamps and fires OnBalanceUpdated; getter public [IL].
- SINGLE CHOKEPOINT: `private void ModifyBalance(ModifyBalanceParams p)` (FinanceManager.cs:271). Early-outs on Amount==0 or when already game-over bankrupt; does `_balance = AddBalance(_balance, Amount)`; fires OnBalanceUpdated, OnMoneyEarned / OnSporadicExpense / OnRegularExpense, room revenue, in-world floating text. 29 call sites, all inside FinanceManager [IL]. `Balance` setter is a second write path but grep shows no external writer (external hits are reads) [IL].
- Params: Amount, ConsiderAsEarned, ConsiderAsRegularExpense, Room, InWorldMessagePosition (:40-48) [IL].
- Initial balance: `ModifyBalance` called in ctor (:~172) with Config.GetInitialBalance() [IL].
- Charges are event driven; handlers (all private, subscribed to BuildEvents or managers):
  - Item purchase `OnRoomItemPurchased` :499; item sell refund `OnRoomItemSold` :509 (uses RoomItem.SellValue(), RoomItem.cs:1489 which depends on _purchasePrice and a time-decay lerp, i.e. depends on item age/sim time).
  - Room built `OnRoomBuiltEvent` :584; room deleted `OnRoomDeleted` :598; room/edit cancel refund `OnRoomCancelled` :613.
  - Plot `OnHospitalPlotBought` :519. Item upgrade :529/:543. Research greenlight `OnResearchProjectAssigned` :634 (ResearchManager.AssignProject :165 -> -GreenlightCost; skipped if item in blueprint).
  - Staff hire fee `OnStaffHiredEvent` :573; wages/energy `PayBillsAndWages` :647 (monthly, sim).
  - Loans: LoanManager.TakeOutLoan(LoanOffer) :119 / RepayLoan :125 (these are the player entry points; LoanOffer.Take/Repay) -> OnTakeOutLoan :465 / OnRepayLoan :474; monthly OnMonthlyPayment :450 [IL].
  - Marketing: MarketingCampaignComponent.StartCampaign(def, duration) (MarketingCampaignComponent.cs:92; called from MarketingCampaignMenu.cs:168) -> MarketingManager.OnCampaignStarted -> FinanceManager.OnCampaignStarted :483 charges component.Cost [IL].
  - Patient income: ModifyBalanceFromObjectInteraction :343, OnPatientReceivedTreatment :373, OnPatientReceivedDiagnosis :398, training :423/:436, MoneyAwarded :689 (sim-side; deterministic only if sim is in lockstep, otherwise only the host should apply) [IL].
- Price modifiers (patient charge percentages): `PriceModifiers.SetModifier(IPriceModifier,int)` (PriceModifiers.cs:15), written from PricesMenu2Row.cs:171 (UI). Pure state, no money. Sync as (modifierId,value) [IL].
- Affordability: `FinanceManager.CanAfford(int)` (:158) = `_balance - amount >= 0`; used by UI gating at ~20 places (BlueprintFloorPlan.cs:197, SelectMenuHospitalPlot.cs:196, RibbonMenuHireState.cs:220/658, MarketingCampaignMenu.cs:306, LoanListItem.cs:161, ResearchProjectMenu.cs:160, RoomItemAlgorithms.cs:406, etc.) [IL].
- Design implication [guess]: for a host-authoritative scheme, keep every ModifyBalance running locally from replayed events, and have host periodically send absolute Balance to correct drift; or let client suppress ModifyBalance and only accept host's balance snapshots. Easiest single patch: prefix ModifyBalance on clients (skip) + host sends (amount,flags) or absolute balance.

## 5. RNG and IDs
- RNG: placement/room code is essentially RNG-free. Hits: RoomAlgorithms.GetRandomFreeTile/GetRandomFreeTileWithinRadius (RoomAlgorithms.cs:798/850), MoveItemToRandomLocation (:1273, used by MoveOverlappingItemsOutOfRoom after room edit, called from ApplyRoomChanges :499) and RoomItemAlgorithms.cs:620 (random offset). These use `RandomUtils.GlobalRandomInstance` (RandomUtils.cs:8, a shared System.Random, unseeded) [IL]. => Room edits that displace items give DIFFERENT positions on each copy; host must send results or seed GlobalRandomInstance identically per command [guess/IL mix].
- Game-wide: ~47 files use UnityEngine.Random, ~55 reference System.Random/GlobalRandomInstance (patients, staff, arrivals, illness). Sim is NOT deterministic across copies; lockstep is infeasible [IL counts].
- IDs: `Entity` base (Entity.cs:8). `_ID` = `Level.EntityManager.AddEntity(this)` in Entity ctor (Entity.cs:68), EntityManager.cs:163-175: a single sequential int counter (`_currentID`, starts at 1) shared by ALL entities (rooms, items, patients, staff, vehicles...). `EntityManager.GetEntityByID(int)` :190 is a linear scan [IL].
- Consequence: IDs diverge between copies because (a) patients/staff spawn in different order, (b) the cursor preview RoomItem is a real Entity created locally and consumes an ID even if cancelled. So Entity.ID cannot be used as a cross-copy key [IL/guess]. Rooms & items have no GUID/stable id. Need own id scheme: e.g. host-assigned NetId stored in a ConditionalWeakTable<Entity,int> or component, assigned in `Room`/`RoomItem` ctor postfix on host and distributed in commit messages.
- Alternative stable keys [guess]: room = (RoomDefinition type/name + FloorPlan.Anchor grid coord + size); item = (room NetId, Definition name, local position, rotation). Items inside hospital have `RoomItem.WorldPosition`/grid; `RoomItem.HasBeenRestored` exists for save/load.
- Definitions are ScriptableObject/SharedInstance assets referenced by name; AssetID tools exist (AssetIDMapping.cs, AssetIDGenerator.cs) which may give stable def ids [IL names only; unverified].
- Save/load serializes via FullInspector (fsISerializationCallbacks on RoomItem) and MessagePack formatters (dir MessagePack.Formatters.TH20): a full-state resync could reuse save serialization [guess].

## 6. Confirmation popups / modal re-entrancy
- Popups use `_level.Notifications.OpenPopup(NotificationMessage)` with a response callback `Action<int>`, not a blocking loop (callback fires later in a frame) [IL]. Instances:
  - Sell room confirm: BuildEvents.DeleteRoom (BuildEvents.cs:380-398) -> NotificationGenericDecision, response 0 = yes -> DeleteRoomInternal.
  - Accept room with invalid items to sell: BuildingLogic.TryAcceptRoomChanges (:540-580), NotificationDynamicMessage.
  - Cancel build with invalid items / generic: HospitalHUDManager.cs:~486-555.
  - Likely also hire/fire, loan menu, training (not traced) [guess].
- No nested message loop found, so deferral is natural: intercept BEFORE OpenPopup for sell-room (prefix BuildEvents.DeleteRoom captures intent) or, better, intercept DeleteRoomInternal (post-confirm, private) so host only gets confirmed intents. For accept: intercept TryAcceptRoomChanges only after popup finishes, i.e. AcceptRoomChanges (private :582) or ApplyRoomChanges.
- Time: Notifications may pause game time while open [guess]; ensure each client's pause state is separate or pop-ups do not pause shared time.
- Cursor-mode UI keeps local mutable blueprint state (BlueprintFloorPlan, preview RoomItem) per client; these must remain client-local. Only the commit points should be networked. A client-side commit should be cancelled: after sending request, call TransitionToNullState(false)-equivalent and wait for host broadcast to build it for real, else client double-builds [guess].

## Recommended hook points
1. `FinanceManager.ModifyBalance(ModifyBalanceParams)` :271, private, PREFIX. Single money chokepoint. Client: skip (accept host balance only); host: run + broadcast absolute Balance (or postfix to send delta). Also optionally postfix `Balance` setter.
2. `BuildingLogic.ApplyRoomChanges(Room, FloorPlan, wall, floor)` :465, private, PREFIX. Single commit for new-room and edit-room. Serialize blueprint (def, tile mask, anchor, items with def/pos/rot, overrides, existing room NetId) and send; on client skip original. Host: let run, broadcast resulting state and NetIds. Replays on client must bypass the prefix (reentrancy flag). Caveat: it runs after a local state transition, so clients should call LeaveCurrentState cleanup themselves.
3. `BuildingLogic.TryAcceptRoomChanges()` :540 / `AcceptRoomChanges()` :582, PREFIX (alternative to 2 at the earlier, UI level; handles popup).
4. `BuildEvents.DeleteRoomInternal(Room)` (BuildEvents.cs:~405, private), PREFIX. Runs only after the sell confirmation popup. Send room NetId.
5. `CursorRoomItem.PlaceItem()` :567, private, PREFIX (only when FloorPlan is non-blueprint, i.e. real room/hospital). Capture def, pos, rot, floorplan owner, edit mode (New/Existing), cancel local preview, send; host re-runs equivalent placement. For blueprint floorplans, no net traffic (covered by #2).
6. `BuildEvents.StartItemEdit(RoomItem, Room)` :346 and `BuildEvents.CursorDeleteObject` (~:665) / `OnRoomItemSold` invokers, PREFIX. Pick-up/move and sell. Needs item NetId lookup. Multi-delete in CursorEditHospitalItem.cs:118,210 and SelectMenuResearch.SellButton:126 bypass CursorDeleteObject, so also hook `BuildEvents.OnRoomItemSold` consumer side or each caller.
7. `HospitalPlot.Buy()` :~237 (and Sell), PREFIX. Key = index in WorldState.HospitalPlots.
8. `LoanManager.TakeOutLoan/RepayLoan(LoanOffer)` :119/:125, PREFIX. Key = offer index in LoanManager.Offers.
9. `MarketingCampaignComponent.StartCampaign(def, duration)` :92 and `ResearchManager.AssignProject/RemoveResearchProject` :165/:180, PREFIX. Key = item NetId + def name/project id.
10. `PriceModifiers.SetModifier(IPriceModifier,int)` PriceModifiers.cs:15, POSTFIX (state sync, low risk; also hook for host broadcast).
11. `Room.Open()/Close()` (called from SelectMenuRoom.OpenCloseButton :218-225), PREFIX; and wall/floor override setters in RoomCustomisationMenu (RoomCustomisationMenu.cs:218-241), POSTFIX for cosmetic sync.
12. `Entity..ctor` (Entity.cs:52-68) / `EntityManager.AddEntity` (:163), POSTFIX on Room and RoomItem only, to assign NetIds on host; also exclude cursor-preview items (RoomItem created in CursorRoomItem.SetupRoomItem) from the id table. Plus seed or capture `RandomUtils.GlobalRandomInstance` use in RoomAlgorithms.MoveItemToRandomLocation (:1273) so replays place displaced items identically (or send the resulting positions).
