# Co-op feature matrix (game 1.30.0)

Every player action and every simulation system of Two Point Hospital that changes shared state, with its co-op status
on `main` (0.6.0, branch `feature-audit`), the evidence in our code, the gap and a proposed approach. Built from the
decompile (`TH20/*.cs`, `TH20.UI/*.cs`, reference only) and `src/Mod/Bridge/*.cs`. Everything here is **[IL]** unless
marked **[run]** (the person's report that the feature works in the real game).

**Status words**

| Status | Meaning |
|---|---|
| **synced** | Request to the host, host applies through the game's code, `act.done` replay on every client (docs/BRIDGE.md "Actions"). |
| **decision** | Host-only outcome; clients block their own roll and replay the host's (`dec` stream). |
| **mirrored** | Host value copied to clients in `HostState` (balance, date, speed, pause, frozen, kudosh). |
| **local** | Each copy runs it itself from its own simulation. "by design" = harmless (cosmetic, per-player UI, per-player profile). |
| **partial** | Some entry points or some effects covered, others not. |
| **MISSING** | A real player action or shared outcome with no co-op handling: on a client it changes only that copy (or nothing). |
| **in progress (a/b/c)** | Being done now by another agent; not re-proposed here. |

**In-progress workstreams (other agents, December 2026)**

* **(a) host-authoritative sim outcomes**: patient leave/death/cure, staff quit, research completion, emergencies/VIP/epidemic/inspection, challenge rewards.
* **(b) session lifecycle**: level change, host save/load/autosave, career joins, metagame unlock sync, client-only pause calendar.
* **(c) room edit fidelity and small actions**: room edit replay (item ids per blob entry, per-item state), staff rename, robo-janitor, guest trainers, hire drop event, host menus closing.

**Priority**: **P0** a normal co-op session desyncs or breaks without it; **P1** a commonly used feature; **P2** rare or cosmetic.

Evidence short forms: `I.` = `src/Mod/Bridge/Intercepts.cs`, `A.` = `src/Mod/Bridge/Actions.cs`, `E.` = `src/Mod/Bridge/Entities.cs`,
`G.` = `src/Mod/Bridge/GameBridge.cs`, `J.` = `src/Mod/Bridge/JoinFlow.cs`.

---

## 1. Player actions

### 1.1 Rooms

| Action | Game entry point(s) | Status | Evidence | Gap / approach | Pri |
|---|---|---|---|---|---|
| Build room (new, copy room, from template) | `BuildingLogic.TransitionToNewRoomState`, `TransitionToCopyRoomBlueprintState`, `TransitionToCopyRoomTemplateBlueprintState` (all end in state NewRoom) -> accept `TransitionToNullState(true)` -> `ApplyRoomChanges` | synced [run] | `I.Bridge_TransitionToNullState`, `I.Bridge_ApplyRoomChanges`, `A.ApplyBuildRoom`, `RoomBlob.cs` | - | - |
| Edit room blueprint (resize, walls/doors) | `InspectorDataRoom.EditRoom`, `SelectMenuRoom.EditButton` -> `TransitionToEditRoomBlueprintState` | synced [run], fidelity **done [IL]** (edit-fidelity; cancel-edit popup sells: open-items O8) | same as build, `edited` arg | Item ids per blob entry, item state kept (copy constructor), `SellInvalidItems` on the host, cancel-edit popup sells raised as `SellItem` (docs/REVIEW-bridge.md "Room build/edit replays", "Open items"). | - |
| Edit room objects mode | `InspectorDataRoom.EditRoomObjects` -> `TransitionToEditRoomObjectsState` | synced via items | items go through `Bridge_PlaceItem` | - | - |
| Delete (sell) room | `InspectorDataRoom.SellRoom`, `SelectMenuRoom.SellButton` -> `BuildEvents.DeleteRoom` -> popup -> `DeleteRoomInternal` | synced | `I.Bridge_DeleteRoomInternal`, `A.ApplyDeleteRoom` | - | - |
| Open / close room from the **select menu** | `SelectMenuRoom.OpenCloseButton` | synced [run] | `I.Bridge_OpenCloseRoom`, `A.ApplyOpenClose` | - | - |
| Open / close room from the **room inspector** footer | `InspectorDataRoom.CloseRoom` / `OpenRoom` call `Room.Close()` / `Room.Open()` directly | **done [IL]** (W2: `RoomSettings.cs` `InspectorDataRoom.CloseRoom/OpenRoom`, `OpenCloseRoom`) | the intercept only patches `SelectMenuRoom.OpenCloseButton` | A client's inspector close/open changes only its copy (patients routed differently, room stays open on host). Patch `InspectorDataRoom.CloseRoom/OpenRoom` with the same gate as `Bridge_OpenCloseRoom` (reuse `ActionKind.OpenCloseRoom`). Small. | **P1** |
| Who can use the room (male/female/doctors/nurses/janitors/assistants toggles) | `WhoCanUseRoom.ToggleMember(group, member)` from `SelectMenuRoom.CreateWhoCanUseButtons` lambda and `InspectorSubItemRoomInfo.Set` lambda | **done [IL]** (`RoomWhoCanUse`, `Edit/SmallActions.cs` `WhoCanUseRoom.ToggleMember`) | none | New `RoomSetting` action (`room`, `setting=whocanuse`, `group`, `member`, `value` absolute). Patch `ToggleMember` (only caller is UI) to gate; replay sets membership to the absolute value (toggle is not idempotent). | **P1** |
| Janitor high-priority jobs for the room | `InspectorDataRoom.ToggleJobPriorities` -> `Room.SetHighPriorityJobs(bool)` | **done [IL]** (`RoomSetting`, `RoomSettings.cs` `Room.SetHighPriorityJobs`) | none | `RoomSetting` `setting=priority`. Patch `InspectorDataRoom.ToggleJobPriorities` (sim never calls it). | P1 |
| Extra staff slots (wards etc.) | `InspectorSubItemRoomInfo` lambdas -> `RoomExtraStaffJobsComponent.AddJob/RemoveJob` | **done [IL]** (`RoomSetting`, `RoomSettings.cs` `RoomExtraStaffJobsComponent.AddJob/RemoveJob`) | none | `RoomSetting` `setting=extrastaff`, absolute `NumExtraStaff`. Patch `AddJob/RemoveJob` (UI-only callers). | P1 |
| Room use type (diagnosis / treatment) | `InspectorSubItemRoomInfo` lambdas -> `RoomUseTypeComponent.Diagnosis/Treatment` setters | **done [IL]** (`RoomSetting`, `RoomSettings.cs` `RoomUseTypeComponent` setters) | none | `RoomSetting` `setting=usetype`. Patch the setters with a UI scope (like `Bridge_Cosmetic*`). | P1 |
| Room era (A Stitch in Time DLC) | `RoomUseEraComponent.EraPrehistory/EraMedieval/EraPresent` setters | **done [IL]** (`RoomSetting`, `RoomSettings.cs` `RoomUseEraComponent` setters) | none | `RoomSetting` `setting=era`. | P2 (DLC) |
| Room cosmetics (floor/wall style, apply to all) | `RoomCustomisationMenu.SelectRow/ApplyToAllRoomType` -> `FloorVisualOverride/WallVisualOverride` | synced (optimistic) | `I.Bridge_Cosmetic*`, `A.ApplyCosmetic` | Host refusal leaves the requester's copy different (REVIEW "M"). UGC styles skipped. | P2 |
| Kudosh purchase of a room style | `RoomCustomisationMenu` -> `Metagame.UnlockItem(spendSilver:true)` | **done [IL]** (`KudoshUnlock`) | - | The host spends and unlocks; the career mirror carries it back. | - |
| Rename room | `InspectorMenu.HeaderTitleInputAccept` -> `InspectorDataRoom.SetUserSpecifiedName` -> `Room.SetUserSpecifiedName` | **done [IL]** (`RenameCharacter`, `Edit/SmallActions.cs` `Room.SetUserSpecifiedName`) | none | Same mechanism as the staff rename in (c): add `room` to it (`Rename` action with `kind=room`). | P2 |
| Save / rename / delete room template | `InspectorSubItemRoomTemplatesList.*`, `InspectorRoomTemplateRow.*` -> `App.RoomTemplatesManager` | local by design | templates live on `App`, per player profile | Placing a template is a normal BuildRoom. | - |
| Room queue reorder (drag in room inspector) | `InspectorSubItemRoomQueue.OnQueueItemDragEnd` -> `Room.AddToQueue(patient, idx)` | **done [IL]** (`PatientOrder`, `PatientOrders.cs` `InspectorSubItemRoomQueue.OnQueueItemDragEnd`) | none | See patients (1.6). | P1 |

### 1.2 Items

| Action | Game entry point(s) | Status | Evidence | Gap / approach | Pri |
|---|---|---|---|---|---|
| Place item (room or corridor) | `CursorRoomItem.PlaceItem` (New) | synced [run] | `I.Bridge_PlaceItem`, `A.ApplyPlaceItem` | - | - |
| Move item (pick up + drop, hold-to-pick-up) | `SelectMenuRoomItem.PickupButton` / `SelectMenuResearch.PickupButton` / `BuildEvents.CursorHoldUpdated` -> `StartItemEdit` -> `PlaceItem` (Existing) | synced [run] | `I.Bridge_PlaceItem`, `I.Bridge_StartItemEdit`, `A.LiftItem/DropItem` | Two clients cannot hold one item (EditLock `item`, open-items O7); a join/resync while the host holds an item saves it where it was picked up (O1). | - |
| Rotate while placing | `CursorControlRotatePlace` -> `OnRoomItemRotated` | synced (rotation rides in the place/move) | `rot` arg | - | - |
| Sell item | `SelectMenuRoomItem.SellButton` -> `OnCursorDeleteObject`; `SelectMenuResearch.SellButton`; cancelled move `CursorRoomItem.DestroyRoomItem` | synced [run] | `I.Bridge_CursorDeleteObject`, `I.Bridge_ResearchSell`, `I.Bridge_CancelMoveSell`, `A.ApplySellItem` | - | - |
| Request / cancel repair priority | `SelectMenuRoomItem.RepairButton` -> `BuildEvents.OnRoomItemRequestRepair` / `OnRoomItemCancelRepair` (subscriber `StaffWorkScheduler`) | **done [IL]** (`ItemMaintenance`, `Edit/SmallActions.cs` `SelectMenuRoomItem.RepairButton`) | none | New `ItemJob` action (`item`, `job=repair`, `on`). Gate `SelectMenuRoomItem.RepairButton` on the client (the events are multicast, block at the button as was done for fire). Replay invokes the same event. | **P1** |
| Request / cancel upgrade | `SelectMenuRoomItem.UpgradeButton` -> `OnRoomItemRequestUpgrade` / `OnRoomItemCancelUpgrade` (`StaffWorkScheduler.CreateUpgradeJob/CancelUpgradeJob`, adds `RoomItemUpgradeComponent`) | **done [IL]** (`ItemMaintenance`, `Edit/SmallActions.cs` `SelectMenuRoomItem.UpgradeButton`) | none | `ItemJob` `job=upgrade`. The upgrade completes by the handyman's local sim on each copy (level is per-copy afterwards, see 3.6). | **P1** |
| Robo-janitor kit (choose janitor, spawn) | `SelectMenuRoomItemRoboKit`, `RoomItemRoboKitComponent.SpawnJanitor` | **in progress (c)** | - | - | (c) |
| UGC item info button | `SelectMenuRoomItem.UGCButton` | local by design (opens a page) | - | UGC items are not synced (BRIDGE "Definition names"); placing or moving one in a session is refused with a toast (Bridge_PlaceItem, sweep 18). | P2 |
| Landscape items, hospital plot editor | `CursorEditHospital*`, `LandscapeObjectsMenu`, `HospitalEditEvents` | out of scope | dev level editor; `Bridge_PlaceItem` skips landscape | - | - |

### 1.3 Plots

| Action | Entry | Status | Evidence | Gap | Pri |
|---|---|---|---|---|---|
| Buy plot | `SelectMenuHospitalPlot.BuyButtonPressed` -> `HospitalPlot.Buy` | synced | `I.Bridge_PlotBuy`, `A.ApplyPlot` | - | - |
| Sell plot | `HospitalPlot.Sell` | synced | `I.Bridge_PlotSell` | - | - |
| Start plot challenge | `SelectMenuHospitalPlot.StartChallengePressed` | synced | `I.Bridge_PlotChallenge`, `A.ApplyPlotChallenge` | - | - |

### 1.4 Staff and hiring

| Action | Entry | Status | Evidence | Gap / approach | Pri |
|---|---|---|---|---|---|
| Hire (pick up applicant, drop) | `RibbonMenuHireState` -> `CharacterEvents.OnStaffHire` -> `CursorStaffHeld` -> `OnStaffHired` | synced [run]; drop placement **in progress (c)** | `I.Bridge_HireStart`, `I.Bridge_StaffHired`, `A.ApplyHire` | Replay spawns at the entrance, no `OnStaffDrop` -> (c). | (c) |
| **Reject applicant** | `RibbonMenuHireState` reject buttons (two lambdas) -> `JobApplicantPool.RemoveApplicant` | **done [IL] (W4, `RejectApplicant`)**; was MISSING on clients (host: decision `applicant.remove`) | `I.Bridge_RemoveApplicant` blocks a client's call without raising anything | A client's reject silently does nothing. New `RejectApplicant` action (`applicant` key); host runs `RemoveApplicant`, whose postfix already emits the decision (or broadcast the action and skip the decision under `Applying`). | **P1** |
| Fire | `SelectMenuStaff.FireButton`, `InspectorDataStaff.Fire` confirm lambdas -> `OnStaffFired` | synced [run] | `I.Bridge_FireStaff*`, `I.Bridge_StaffFired` | - | - |
| Pay rise, pay review, satisfy all, all +% | `InspectorSubItemStaffInfo.OnPayRiseConfirm`, `StaffMenuPayReviewRow.GivePayRise/Revert`, `StaffMenuRowProvider.SatisfyPayRequest/IncreaseAllPay` -> `Staff.SetSalary` | synced | `I.Bridge_SetSalary` | "All" sends one request per staff member (fine). | - |
| Promote (button, inbox letter) | `SelectMenuStaff.PromoteButton`, `InspectorDataStaff.Promote`, `NotificationStaffPromotion.OnDecision` -> `OnStaffPromote` | synced | `I.Bridge_StaffPromote`, `A.ApplyPromote` | Host refuses if its copy is not ready yet (XP is local): a client may see "not ready" for a letter its copy showed. Resolved by 3.3 (host-owned XP/promotion readiness). | P2 |
| Auto-promote (policy on) | `Staff.AutoPromote` -> `Staff.Promote` | **done [IL] (W4)**: host decision `autopromote`, client blocks local AutoPromote; was partial: the promotion itself ran per copy | `I.Bridge_PromoteScope` (Nested, not broadcast) | Rank and salary diverge for a while or for good (different XP). Host: broadcast its AutoPromote as `PromoteStaff`; client: block `AutoPromote` unless applying. | **P1** |
| Train staff | `TrainingMenu.OnStart` -> `RoomLogicTrainingRoom.StartTraining` | synced [run] | `I.Bridge_TrainingStart`, `A.ApplyTraining` | Guest trainers: host picks from its pool, clients bind the NetId and take the host's name (`gfirst`/`glast`); look per copy. Completion of the course slot is a host decision `qualify` (G12, W4). | - |
| Assign staff to a room (drop) | `CursorStaffHeld.DropComplete` | synced [run] | `I.Bridge_StaffDropComplete`, `A.ApplyStaffDrop` | - | - |
| **Job assignment toggles** (Staff menu "Jobs" view: per staff per job, column toggle, row toggle) | `StaffJobToggle` click -> `Staff.JobExclusions.Add/Remove`; `StaffMenuRowProvider.OnColumnPressed/OnRowPressed/OnToggleChanged` | **done [IL] (W4, `StaffJobs`, digest `people.staffjobs`)** | `StaffManagement.cs` | Commonly used (e.g. doctors off GP duty, janitors off maintenance). New `StaffJobs` action (`staff`, `excl` = csv of job description names, absolute list). Postfix the three provider methods and `StaffJobToggle`'s handler: diff the exclusion lists of the staff touched, send one action per changed staff, optimistic locally like policies. Replay replaces the list. | **P1** |
| Force / cancel break | `InspectorDataStaff.ToggleBreakMode` -> `Staff.ForceOnBreak` / `StartWork(null)` / `CancelModeChange` | **done [IL] (W4, `StaffBreak`)** | none | `StaffBreak` action (`staff`, `mode`). Staff AI is per copy, so this only aligns intent; still worth doing because the host's copy is the one whose staff earn money. | P2 |
| Work-life balance sliders (break threshold per staff type/rank) | `StaffTabOverviewPanel` -> `WorkLifeBalanceManager.SetWorkLifeBalance(type, rank, value)` | **done [IL] (W4, `StaffWorkLife`)** | none | `HospitalPolicy`-like optimistic setting: patch `SetWorkLifeBalance` (UI only caller) with `name=wlb.<type>.<rank>`, reuse the `HospitalPolicy` kind or a new `StaffPolicy`. | **P1** |
| Staff outfit (one, apply to type, default outfit) | `StaffCustomisationMenu.SelectRow/ApplyToAllStaffType` -> `CharacterVisual.SetCustomisationOption`, `CharacterManager.Default*CustomisationOption` | **done [IL] (W4, `StaffOutfit`; silver purchase of an outfit: `KudoshUnlock`)** | none | `StaffOutfit` action (`staff` or `type`, `option` def name). Cosmetic. Kudosh purchase of an outfit: `KudoshUnlock`. | P2 |
| Rename staff | `InspectorDataStaff.SetUserSpecifiedName` | **in progress (c)** | - | - | (c) |
| Vaccinate staff (epidemic) | `InspectorDataStaff.Vaccinate`, `SelectMenuCharacter.VaccinateCharacter`, `CursorVaccinate.CursorUpdate` -> `ChallengeEpidemic.VaccinateCharacter` | **done [IL]** (sim-authority: `Vaccinate` action, `Sim/SimPatients.cs` `ChallengeEpidemic.VaccinateCharacter`) | none | `Vaccinate` action (`char` NetId) gated at `ChallengeEpidemic.VaccinateCharacter` (only UI callers). Needs (a)'s host-owned epidemic. | P1 (after a) |
| Staff resignation letter / warning | `StaffResignationWarningNotificationUI`, `WorkLifeBalanceManager` | **in progress (a)** (staff quit) | - | - | (a) |
| Staff challenge intro/outro answers | `StaffChallenge.IntroMessageResponse/OutroMessageResponse` | synced | `I.Bridge_StaffChallenge*` | - | - |
| Training-required letter "open training" | `NotificationStaffTrainingRequired.OnDecision` (opens `TrainingMenu`) | local by design | - | Start is synced. | - |

### 1.5 Finance, prices, marketing, research, policies, time

| Action | Entry | Status | Evidence | Gap | Pri |
|---|---|---|---|---|---|
| Treatment / item prices | `PricesMenu2Row` -> `PriceModifiers.SetModifier` | synced | `I.Bridge_SetPrice`, `A.ApplyPrice` | Slider sends a request per step while dragged (optimistic). | - |
| Take / repay loan | `LoanMenu` -> `LoanManager.TakeOutLoan/RepayLoan` | synced | `I.Bridge_TakeLoan/RepayLoan`, `A.ApplyLoan` | - | - |
| Marketing campaign start / cancel | `MarketingCampaignMenu` -> `MarketingCampaignComponent.StartCampaign/EndCampaign(true)` | synced | `I.Bridge_StartCampaign`, `I.Bridge_EndCampaign` | - | - |
| Research assign / shelve | `ResearchProjectMenu`, `SelectMenuResearch.ShelveButton` -> `ResearchManager.AssignProject/RemoveResearchProject` | synced | `I.Bridge_AssignResearch`, `I.Bridge_RemoveResearch` | Completion -> (a). | - |
| Hospital policy (6 values) | `PolicyTabOverviewPanel` -> `HospitalPolicy` setters | synced (optimistic) | `I.Bridge_Policy*`, `A.ApplyPolicy` | - | - |
| Pause, speed | `GameTime.*`, HUD/keys | synced [run] | `I.Bridge_TogglePause` etc. | Client's own pause menu -> (b). | - |
| Electricity allocation (Off the Grid DLC) | `ElectricityAssignmentItem.OnAddButtonPressed/OnSubtractButtonPressed` -> `ChallengeElectricity.IncrementAllocation/DecrementAllocation` | **done [IL]** (W8: `DlcAction op=elec`, `DlcActions.cs`) | none | `ChallengeSetting` action (`key` as in `ChallengeResponse`, `type`, absolute allocation). Gate the two buttons. | P2 (DLC; P1 on those levels) |
| Emergency ambulance dispatch, ambulance routes (DLC) | `AmbulanceSelectionMenu.OnRowAssignClicked` -> `ChallengeAmbulanceEmergency.AssignAmbulance` + `BeginGettingReady`, `PlayerAmbulance.QueueNewEmergency/UnassignNowOrOnReturn` | **synced [IL]** (sim-remaining) | `DlcAction op=amb` (`item` = ambulance item NetId, `emerg` = config#suffix, `mode`), Sim/SimEmergency.cs | Ambulance routes on the map and the rival league table stay per copy (cosmetic). | - |

### 1.6 Patients

**Done (W5, branch w5-orders-review, [IL])**: `PatientOrder` (`src/Mod/Bridge/PatientOrders.cs`, docs/BRIDGE.md) plus the existing
`PatientSendHome` / `Vaccinate` of (a). Decision letters are host-owned: a client never shows the letters its own sim raises, the host's
letter is mirrored (decisions `letter` / `letter.rm`), an answer on a client is a request, a client's time-out does nothing.

| Action | Entry | Status | Evidence | Pri |
|---|---|---|---|---|
| Send home | `SelectMenuPatient.SendHomeButton`, `InspectorDataPatient.SendHome` -> `Patient.SendHome` | synced | `PatientSendHome` (Sim/SimPatients.cs); the letters' send home is part of their order | - |
| Send for treatment now | `InspectorDataPatient.SendForTreatment` -> `Patient.SendToTreatmentRoom(room, immediately:true)` | synced | `PatientOrder order=treat`, `Bridge_SendForTreatment` | - |
| Diagnosis-stalled letter (send home / wait for room / treat anyway) | `NotificationDiagnosisDecision.OnDiagnosisDecision(choice)` | synced, host-owned letter | `Bridge_LetterSend/Remove`, `Bridge_DiagnosisLetterAnswer`, `order=diag` | - |
| Treatment-room-missing letter (send home / wait) | `NotificationTreatmentDecision.OnTreatmentDecision(choice)` | synced, host-owned letter | `Bridge_TreatmentLetterAnswer`, `order=treatdec` | - |
| Queue position +/- (select menu, inspector) | `SelectMenuPatient.ChangeQueuePositionButton`, `InspectorSubItemPatientInfo.ChangeQueuePositionButton` | synced (optimistic, intent only: queues are local sim) | `order=queue` (`qroom` or `recep`, absolute `index`) | - |
| Drag patient to another room's queue | `CursorMovePatientToQueue.CursorUpdate` | synced (optimistic) | `order=requeue` | - |
| Drag in room queue list | `InspectorSubItemRoomQueue.OnQueueItemDragEnd` | synced (optimistic) | `order=queue` | - |
| Vaccinate | `ChallengeEpidemic.VaccinateCharacter` | synced | `Vaccinate` (Sim/SimPatients.cs) | - |
| Rename patient | `Character.SetUserSpecifiedName` | synced | `RenameCharacter` (Edit/SmallActions.cs) | - |

### 1.7 Notifications, challenges, objectives

| Action | Entry | Status | Evidence | Gap | Pri |
|---|---|---|---|---|---|
| Challenge notice / debrief answers | `Challenge.HandleChallengeNoticeResponse/HandleChallengeDebriefResponse` | synced | `I.Bridge_ChallengeNotice/Debrief` | - | - |
| Accept optional objective | `NotificationOptionalObjective.OnDecision(0)` -> `LevelScriptManager.CreateObjective(name_GUID, def, ...)` | synced (W5/W6), host-owned offer | `ObjectiveAccept`, `src/Mod/Bridge/Objectives.cs` | Dismissing (abandoning) an objective or challenge in the objectives panel is `ObjectiveAccept op=abandon` (open-items O2). The offer is a shared letter (clients show the host's); accepting creates the objective under one name chosen once, so its end (Sim `objective` decision), rewards and stars follow the host. Plot challenges had the same per-copy Guid name: `PlotChallenge` carries `objname` now. | - |
| Inbox / message dismiss, advisor, tutorial | `InboxMenu`, `AdvisorMenu`, `TutorialManager` | local by design | - | - | - |

---

## 2. Level flow and career metagame

| Flow | Game entry point(s) | Status | Evidence | Gap / approach | Pri |
|---|---|---|---|---|---|
| Join from main menu / map / other hospital | `JoinFlow` steps (`OpeningScreen.OnSandboxPressed/OnContinuePressed`, `App.LoadLevel`) | synced [run] | `J.*`, `Snapshot.cs` | Career joins -> (b). | (b) |
| Host starts / changes level (map `SelectedHospitalMenu`, `App.LoadLevel`, `MetagameMap.Open`) | `SelectedHospitalMenu`, `MetagameMap` | **in progress (b)** | SESSION.md "Not covered: level change" | - | (b) |
| Host save / load / autosave / quick load | `OptionsMenu` -> `App.Save/Load/QuickSaveDeferred/QuickLoad/AutoSaveDeferred` | **in progress (b)** | `I.Bridge_AutoSave` etc. block clients | - | (b) |
| **Client** load / quick-load / new game while connected | `OptionsMenu` load buttons, `App.Load/QuickLoad` on the client | **in progress (b)** (confirm) | saves are blocked, loads are not | Loading anything on a client should leave the session first (or be blocked with a toast). | P1 if not in (b) |
| Quit to menu / desktop | `PauseMenu`/`OptionsMenu` -> `App.QuitToMenu*`, `Application.Quit` | synced enough | `CoopRunner` closes the session, `Bye` | - | - |
| Level goals / star objectives progress | `LevelScriptManager`, `LevelObjective`, `ObjectiveSubGoal*` evaluate on every copy | **decision** (Sim `objective`, `chend`, `star`; reputation, hospital level, balance mirrored) | Sim/SimProgress.cs | Progress bars still move from each copy's sim; the end and its rewards are the host's. Fixed in w5-orders-review: a challenge's end no longer also goes out as `objective` (clients skipped its reward), Guid-named objectives (optional, plot) have one name on every copy. | - |
| Star awarded / level complete letter | `Metagame.AwardStar`, `StarAwardNotificationUI` (offers the map) | **decision** (Sim `star`) + career mirror; never saved on a client (`SavesBlocked`) | Sim/SimProgress.cs, Lifecycle/CareerMirror.cs | The mirror awards a missing star of the current level through `AwardStar` (star UI runs) instead of only setting the flag. | - |
| Bankruptcy | `HospitalFailState` (watches `OnBalanceUpdated`; mirrored balance) -> map | **done [IL]** | `Life_ForeclosureLetter` | The foreclosure letter is skipped on clients; only the host's ends the level, clients follow the level change. | - |
| Kudosh purchases (rooms, items, room styles, outfits, levels) | `RibbonMenuRoomsState/RibbonMenuItemsState.ShowUnlockItemMessage`, `RoomCustomisationMenu`, `StaffCustomisationMenu`, `SelectedHospitalMenu` -> `Metagame.UnlockItem(spendSilver:true)` | **done [IL]** (`KudoshUnlock`, `Bridge_KudoshUnlock`) | kudosh and unlocks mirrored (career mirror) | A client's purchase is a request; the host checks the price and spends. Refused when it cannot afford. | - |
| Items / rooms / qualifications unlocked by research | `ResearchManager.CompleteResearchProject` -> `Metagame.UnlockItem`, `GiveAllRewards` | **in progress (a)** | - | - | (a) |
| Yearly targets kudosh | `YearlyTargetsManager` -> `Metagame.AwardSilver` | mirrored (kudosh) | `HostState.Extra["kudosh"]` | - | - |
| Year-end awards ceremony | `HospitalAwardsManager.ProcessAwards/ProcessEndOfYearAwardsSilently` -> `GiveReward` | **decision** (`awards`, host results sent when its year changes; a client's yearly review waits for them, `AwardsWait`) | Sim/AwardsHold.cs | Falls back to the copy's own results only if the host's never arrive. | done [IL] |
| Sandbox settings at join | `SandboxSettings` bytes in the snapshot header | synced | `Snapshot.cs`, `J.*` | - | - |
| Sandbox settings changed mid-game (host via map) | `MetagameSandboxButtons` -> `SandboxMenu.ApplyAndSaveSettings` | **done [IL]** (`Life_SandboxApplied`) | resync of every client once the host is back in its level | The snapshot header carries the settings. | - |
| Metagame objectives (career-wide), Superbug / collaborative research, leaderboards, online challenges | `MetagameObjectiveManager`, `SuperBugProjectManager`, `CollaborativeResearchMenu`, `OnlineChallenge*` | local by design | - | Per-player profile and online services. | - |

---

## 3. Simulation systems

### 3.1 Patients

| System | Game | Status | Evidence | Gap / approach | Pri |
|---|---|---|---|---|---|
| Arrival / spawn (walk-in, car, helicopter, subway, time portal, ambulance) | `CharacterManager.SpawnNewPatients/SpawnPatient/SpawnRandomPatient/CreateAmbulancePatients/CreatePatient` | decision [run] | `I.Bridge_Spawn*`, `E.EmitPatient` (with `Random.state`) | - | - |
| Diagnosis progress, treatment success, cure, death, leave, rage quit, tunnel/subway departure | `Patient.*`, `DeparturesManager`, `CharacterManager.DestroyCharacter` | decision (sim-authority) | docs/BRIDGE.md "Sim outcomes" | - | - |
| Ghosts (from deaths), ghost capture by janitor, ectoplasm | `GhostComponent`, `JobGhost`, `ChallengeGhosts` | **in progress (a)** for the spawn (death); capture and ectoplasm items see 3.5 | - | - | (a) |
| Queues and room choice (next diagnosis room, best room of a type) | `GameAlgorithms.GetNextDiagnosisRoom` (shuffle with `RandomUtils.GlobalRandomInstance`), `GetBestRoomOfType`, `Room.AddToQueue` | **mirrored [IL]** (sim-remaining): the host's trip (`goto` = room NetId + reason) rides in the entity frames; a client patient heading elsewhere is sent there with `GotoRoom` once the host's target is stable 1.5 s | Sim/SimRouting.cs, `RouteBook` (tests/SimRemainingTest.cs) | Queue order inside a room stays per copy (player reorders are actions). | - |
| Patient position/mode on clients | entity frames | mirrored (snap > 4 m; not busy staff, patients walking out, or characters inside rooms) | `E.ReadEntities/ApplyEntities` | - | - |

### 3.2 Staff

| System | Game | Status | Evidence | Gap / approach | Pri |
|---|---|---|---|---|---|
| Applicant pool refresh | `JobApplicantPool.AddApplicant/RemoveApplicant` | decision | `I.Bridge_AddApplicant/RemoveApplicant` | - | - |
| Energy, breaks, happiness, needs | `Staff`, `WorkLifeBalanceManager.Update`, `CharacterHappinessComponent` | breaks: **decision** (`sbreak`); hunger/thirst/toilet: mirrored; rest local | Sim/SimStaffBreaks.cs; positions mirrored | The host decides when breaks start and end. Hunger, thirst and toilet follow the host. WLB settings must be synced (1.4). | P2 |
| Pay demands, resignation warnings, quitting | `WorkLifeBalanceManager`, `StaffChallengeResignation` | **decision** | staff challenges (`ChallengeResponse` intro/outro), `StaffResign` | Resignation objective keyed by staff id (0.14.57). | - |
| XP, ready for promotion, auto-promote | `Staff.XP` (attribute), `Staff.AutoPromote` | **mirror + decision** | `Sim/SimPromotion.cs` ("xp", "rdy"), `autopromote` | XP mirrored; readiness follows the host's "rdy" (R4); auto-promotion is the host's decision. Client promote passes on the PC (0.14.65). | - |
| Training progress and qualification gained | `RoomLogicTrainingRoom` tick -> `Staff.IncreaseLearning` | **decision** (`squal`, W6) | `Bridge_SimQualification` (Objectives.cs) | Client points stop just under the total until the host's pupil gains it. | - |
| Scripted staff (level start, scenario) | `Level.SpawnStaffMember`, `HospitalScenario` | **in progress (c)/(b)** (robo-janitor in c; level start in b) | - | - | - |

### 3.3 Rooms and items (world state that the digest checks)

| System | Game | Status | Evidence | Gap / approach | Pri |
|---|---|---|---|---|---|
| **Sim-spawned room items**: litter, vomit, splats (`CharacterAnimationEvents.SpawnItem/SpawnRandomItem`), ectoplasm (`GhostComponent`), ghost capture item (`JobGhost`), earthquake debris (`ChallengeEarthquake`), raccoon litter (`ChallengeRacoonAttack`), mono-beast splats (`MonoBeastManager`), machine debris and wreckage (`RoomItemFlammableComponent`) | all through `RoomItemAlgorithms.SpawnItem` -> `FloorPlan.AddItem` | **local**, and **counted by the digest** | `G.Digest` counts `FloorPlan.Items` for `world.items` and `world.hospital-items` | Each copy spawns and cleans these from its own sim, so the item counts differ for many seconds at a time: three diffs in a row force a resync of the whole save (everyone paused). The two-copy runs so far were 3 game days with few patients, which would not show it. **Fix A (P0, small)**: count only player-bought items in the digest (`RoomItem.HasBeenPurchased`, or skip definitions without a cost / with a cleanup job), and leave transient items local by design. **Fix B**: wreckage (replaces a machine) needs the machine-explosion decision below. Verify [run] with a long session first. | **P0** |
| **Machine breakdown: smoke, fire, explosion, wreckage** | `RoomItemFlammableComponent.StartFire/StopFire/Explode/SwitchToWreckage`, condition `RoomItem.MaintenanceLevel` | decision (G2) | Sim/SimItems.cs (`ifire`, `iexpl`, `iwreck`, `icond`) | Breakdowns without fire (a machine reaching `MaintenanceFunctionalLevel`, `OnRoomItemBrokenDown`) are threshold callbacks of the mirrored condition: they follow `icond`, which takes items without a flammable component all the way to the host's 100 (only items that can explode are held at 99 for the `iexpl` decision; sweep 28). The whole condition set and every upgrade level above 0 are re-sent about every 60 s, so drift and missed upgrades are corrected. Smoke particles local. Ambulance breakdowns are deterministic wear from trip distance. | - |
| Repair and upgrade completion | `JobMaintenance`, `RoomItemUpgradeComponent` | local | - | Upgrade level ends equal (same request, 1.2); timing local. Add the upgrade level to `ReadEntities` later if it drifts. | P2 |
| Earthquakes (disaster) | `ChallengeEarthquake`, `ChallengeEarthquakePatients` | decision (creation, seeded) + mirrored (damage) | `challenge` decision, `icond` | Item damage follows the condition mirror; injured patients are host spawns; status effect on every character, camera shake, debris and sound are deterministic or cosmetic per copy; the end is `chend`. | - |
| Room prestige, hospital level, attractiveness, temperature, hygiene | `GameAlgorithms.CalculateRoomPrestige`, `PrestigeTracker`, `HospitalTemperatureDataView` | local (deterministic from the synced world) | - | - | - |
| Research completion | `ResearchManager.CompleteResearchProject` | **in progress (a)** | `I.Bridge_ResearchCompleteScope` | - | (a) |
| Marketing campaign timer end | `MarketingCampaignComponent.EndCampaign(false)` | local, same timer on every copy | - | - | - |

### 3.4 Events and challenges

| System | Game | Status | Pri |
|---|---|---|---|
| Challenge schedule / creation | `ChallengeSchedule.Play`, `ChallengeManager.CreateNewChallenge` | **decision [IL]** (sim-remaining): scheduled challenges now reach clients (`challenge` subject `sched`: schedule, config, `Random.state`; before, clients only logged them), creation carries the host's random state | - |
| Challenge ticking, success/failure, rewards | `Challenge.*`, `RewardUtils.GiveAllRewards` | decision (`chend`, `objective`, `star`; sim-authority) | - |
| Emergencies, ambulance league, rival ambulance departments | `ChallengeAmbulanceEmergency`, `RivalAmbulanceDepartment`, `AmbulanceLeagueMenu` | **decision/mirrored [IL]** (sim-remaining): patients the host's ambulances collect are host spawns named by ambulance item (`ambpat`) and ride the client's ambulance with that item; counters (remaining, collected, death clock, scene deaths) copied once a second (`chstate`); a client's rivals collect nothing; dispatch is an action. League table and rival map routes per copy (cosmetic) | - |
| VIP visits, inspections, epidemics | `ChallengeVIP`, `VIPAppraisal`, `ChallengeEpidemic` | **decision [IL]** (sim-remaining): the VIP/inspector the host's challenge spawned gets a NetId (`vip`), clients bind their own to it (name forced, position in entity frames, departure = host despawn); infection (initial set and contagion) is the host's (`infect` by character NetId); epidemic counters copied (`chstate`); score/reward `chend`. VIP look and tour route per copy | - |
| Visitors | `Visitor` (only spawned by `CharacterManager.SpawnVisitor` for a `ChallengeVIP`) | covered by the VIP row: there are no other visitors in 1.30.0 (no vending, no spending); guest trainers are `Staff` (TrainStaff, NetId bound, host's name forced) | - |
| Eco / electricity / horde / special patient / rival item / racoon challenges (DLC) | `ChallengeEco`, `ChallengeElectricity`, `ChallengeHorde`, `ChallengeWaveObjectivesHorde`, `ChallengeSpecialPatient`, `ChallengeRivalItem`, `ChallengeRacoonAttack` | creation decision; outcomes follow (a)'s challenge mechanism; electricity allocation is a player action (1.5) | P1 (DLC levels) |
| Aliens (Close Encounters), paparazzi, mono-beasts (click to shoot), anachronistic patients | `AliensManager`, `MonoBeastManager`, `AnachronisticManager` | local | P2 |

### 3.5 Economy and score

| System | Game | Status | Evidence | Gap | Pri |
|---|---|---|---|---|---|
| Balance, income, expenses, month-end bills, salaries | `FinanceManager.ModifyBalance`, `LevelStatsDatabase` | mirrored [run] (balance); **statistics mirrored [IL]** (sim-remaining): completed months/years and the pending month/year/cumulative totals (`mstats`, FieldBlob of every number) | `I.Bridge_ModifyBalance`, `G.ApplyHostState`, Sim/SimStats.cs | Finance graphs, bank statement and reports show the host's numbers; the in-world +/- popups are still each copy's own events. | - |
| Loan monthly payments | `LoanOffer.MakeMonthlyPayment` | local, native final repay | REVIEW fix 4 | - | - |
| Reputation (overall, per illness) | `ReputationTracker` | local (read, not written) | `G.ReadHostState` sends it, `ApplyHostState` ignores it | Display and reputation-based objectives differ per copy. Mirror for display, or make objectives host-owned (section 2). | P2 |
| Kudosh | `Metagame.AwardSilver` / `TotalSilver` | mirrored | `HostState.Extra["kudosh"]` | - | - |
| Stars | `Metagame.AwardStar` | local (section 2) | - | - | P2 |
| Date, speed, pause, host-local freezes | `TimelineManager`, `GameTime` | mirrored [run] | `G.ApplyHostClock`, `frozen` | Client-only pause -> (b). | (b) |

---

## 4. Multiplayer UX

| Topic | Status | Gap / approach | Pri |
|---|---|---|---|
| Refused action feedback | toast on the requester (`CoopText.RefusedText`) | - | - |
| Who did what | **done [IL]** (W7: feed top right, `CoopSession.ActionApplied`, docs/MOD.md) | (was: no record of which player built/sold/fired what. Add a toast/event-log line on `act.done` from another player ("B built a GP office", "C fired Dr X"), and stamp the player in the game's `HospitalEventLogMenu` if cheap. `PlayerAction.Player` already rides on every action. | P2 |
| Permissions | **done [IL]** (W7: Build / Staff / Money / Speed per player, host `OnRequest` check, shown in the player list) | Host option in the co-op window: per-category allow (build/sell, staff, finance, research/policy), checked in the host's `Apply` before the game code. | P2 |
| Host editing a room blueprint while a client acts on that room | **done [IL]** (G13, sim-remaining) | The host holds the room's `EditLock` while it edits (edit-fidelity); the lock now also covers a patient order's `qroom`, the items an edit sells and a staff drop inside the room's footprint (refused "<host> is editing this room"); clients close their copy of the room while it is out of the host's world (`rlimbo`) and put it back to the host's open state after. | - |
| Two players editing the same room at once | **done**: the host's `EditLocks` refuse a second edit ("X is editing this room"). Every copy shows "Alice is editing" at the room in that player's colour (untested in-game): the host puts the locked room in the player list (`er`, `SessionOptions.EditRoomOf`), so late joiners see it too; `EditSigns` (Core) looks the room up twice a second. Museum has no edit locks: each player says which room it has open in build mode, for showing only. Hidden with the cursor tick box. | - | - |
| Menus open on the host when a client acts | **in progress (c)** | - | (c) |
| Client latency feedback (nothing happens until the replay) | **done** (display only; untested in-game): `RequestMarks` (Core) reads the session's own list of unanswered requests (`CoopSession.CopyWaiting`) and gives `Overlay` a marker at the spot after 0.25 s ("Bench: waiting for the host"), a refusal for 2.5 s at the same spot, and one line for requests without a spot after 1 s ("Waiting for the host: 2 requests"). Edit locks and other bookkeeping are left out. Spots: `Bridge/RequestSpots.cs`, `museum/src/Ui/WorldSpots.cs`. Not hidden by the cursor tick box. | A ghost of the item or room itself. | P3 |
| Remote players' held object (item, staff on cursor) | **done** (display only; untested in-game): `HeldLabel.Current` (`Bridge/HeldLabel.cs`) names the staff member, patient, room item or "room" on the local cursor; optional field `hd` on `cur` and `players` (older peers ignore it) | The label shows in brackets after the remote player's name: `Ann [Doctor Who]`. | - |
| Chat / ping marker | **done**: chat (topic `chat`, Enter/T); ping marker (topic `ping`, key `G` or the window button, `pingkey=` in `coop.cfg`; host relays, 3 pings per 6 s per player, marker with the player's name for 5 s, `PingBoard` in `CoopUx.cs`); Tab players overlay with ping | A clash of the ping key with the game's own keys is only logged; change it with `pingkey=`. | - |
| What each player is doing | **done** (display only; untested in-game): `LocalActivity` (`Bridge/LocalActivity.cs`) polls cursor mode, building state and open menus twice a second (no hooks), "away" after 2 minutes without input; words, cleaning and the away rule in Core `Presence.cs`; optional field `do` on `cur` and `players`; shown in the player list, the Tab overlay and at the cursor. An idle player still sends once a second. | - | - |
| Go to a player, look at a ping | **done** (this copy's camera only; untested in-game): "Go to" per player and the look key (`jumpkey=`, default `H`) call `TopDownCameraLogic.SetFocalPoint` (`LocalView`). The game's keyboard maps are read when a session starts: the standard H moves to the next free key if the game uses it. The feed says "Alice pinged a spot. H to look", at most once per 12 s per player (`PingNotes`). | - | - |
| Arrows to players and pings off screen | **done** (untested in-game): `Overlay.EdgeArrow`, maths in Core `EdgeArrows.cs` (also for spots behind the camera) | - | - |
| Smooth remote cursors | **done** (untested in-game): `CursorSmoother` (Core) draws cursors and edge arrows 0.2 s behind, in straight lines between the 10 Hz arrivals; no extrapolation; jumps on a move of over 40 units or after 3 s of silence. Drawing only: "Go to", pings and the session use the real positions. | - | - |
| Remove a player | **done** (host): `CoopSession.RemovePlayer` / `AllowBack` / `Removed`, `RemovedPlayers.cs`; the player leaves as on a normal leave (edit locks and holds freed) and is refused for this hosting session until allowed back. Limits: `docs/SECURITY.md`. | - | - |
| Show or hide feed, chat, other players' cursors | **done**: tick boxes in the window, kept in `coop.cfg` (`show_feed`, `show_chat`, `show_cursors`) | - | - |
| Settings in the window, first-time help | **done** (untested in-game): Core `PlayerSettings.cs` (table, key rules, file), `WindowHelp.cs`; drawn by both `CoopUi.cs`. Clashing keys are refused with the reason. | - | - |
| Quick messages | **done** (untested in-game): Core `QuickChat`, ordinary chat lines; "Look at my ping" pings the last spot pointed at | - | - |
| Who everybody waits for | **done** (untested in-game): `CoopSession.LoadingWait` ("The game is paused while Bob is getting the hospital (43%)"), drawn above the sync badge on every copy; optional fields `lp<i>` (percent) and `pj` (paused by a join) on `players` | - | - |
| Optimistic settings refused by the host (policy, cosmetic) | **done [IL]** (`RestorePolicy`: refusal triggers a resync) | On `ActionRefused` of an optimistic action, restore the host's value. | P2 |

---

## 5. Gaps not covered by (a), (b), (c)

| # | Gap | Pri |
|---|---|---|
| G1 | **DONE (W1, [IL])** Digest counted sim-spawned transient items; now only `HasBeenPurchased` items count (transient clutter stays local, see BRIDGE.md) | **P0** |
| G2 | **DONE (W1, [IL])** Machine fire / explosion / wreckage are host decisions (`ifire`, `iexpl`, `iwreck`), item condition mirrored (`icond`); `src/Mod/Bridge/Sim/SimItems.cs` | **P0** |
| G3 | Room inspector open/close bypasses the intercept | P1 |
| G4 | Room settings: who-can-use, janitor priority, extra staff, use type (era P2) | P1 |
| G5 | Item repair priority and upgrade requests | P1 |
|---|---|
| G1 | Digest counts sim-spawned transient items (litter, vomit, ectoplasm, debris, wreckage): forced resyncs in longer sessions | **P0** |
| G2 | Machine fire / explosion / wreckage runs per copy (item destroyed on one copy only) | **P0** |
| G3 | Room inspector open/close bypasses the intercept | P1 **done** (W2: `RoomSettings.cs`, OpenCloseRoom) |
| G4 | Room settings: who-can-use, janitor priority, extra staff, use type (era P2) | P1 **done** (W2: kind `RoomSetting`, digest `world.roomsettings`; who-can-use was `RoomWhoCanUse`) |
| G5 | Item repair priority and upgrade requests | P1 **done** (`ItemMaintenance`, verified every UI path, state checks added) |
| G6 | Staff job assignment (job exclusions) | P1 |
| G7 | Work-life balance sliders | P1 |
| G8 | Client cannot reject applicants | P1 |
| G9 | Auto-promote runs per copy | P1 |
| G10 | ~~Patient orders: send home, send for treatment, diagnosis/treatment decision letters (needs a)~~ done (W5) | P1 |
| G11 | ~~Optional objective accept, and level objective / star completion host-owned (coordinate with a's rewards)~~ done (W6 + a) | P1 |
| G12 | ~~Training qualification completion per copy~~ done (W6) | P1 |
| G6 | Staff job assignment (job exclusions) | **done [IL] (W4)** |
| G7 | Work-life balance sliders | **done [IL] (W4)** |
| G8 | Client cannot reject applicants | **done [IL] (W4)** |
| G9 | Auto-promote runs per copy | **done [IL] (W4)** |
| G10 | Patient orders: send home, send for treatment, diagnosis/treatment decision letters (needs a) | P1 |
| G11 | Optional objective accept, and level objective / star completion host-owned (coordinate with a's rewards) | P1 |
| G12 | Training qualification completion per copy | **done [IL] (W4)** |
| G13 | Host edit-blueprint limbo for client actions | P1 **done [IL]** (sim-remaining: EditLocks over every room an action names, `rlimbo`) |
| G14 | ~~Vaccination (after a's epidemic)~~ done (a) | P1 |
| G15 | Electricity allocation (DLC) | P2/P1 on DLC levels |
| G16 | P2 set: staff break toggle, outfits, room/patient rename (fold into c's rename), queue reorder, room era, sandbox settings mid-game, awards, reputation mirror, who-did-what, permissions, room soft lock, remote held item, chat | P2 |
| G14 | Vaccination (after a's epidemic) | P1 |
| G15 | Electricity allocation (DLC) | P2/P1 on DLC levels **done** (W8: `DlcActions.cs`, kind `DlcAction` op elec; mono-beast shots not done) |
| G16 | P2 set: staff break toggle, outfits, room/patient rename (fold into c's rename), queue reorder, room era, sandbox settings mid-game, awards, reputation mirror, who-did-what, permissions, room soft lock, remote held item, chat | P2 (room soft lock done; queue reorder and moving a queued patient to another room are done: `PatientOrder` `queue` / `requeue`; remote held item and ping marker done) |
| G16 | P2 set: (staff break toggle and outfits done [IL] in W4),  room/patient rename (fold into c's rename), queue reorder, room era, sandbox settings mid-game, awards, reputation mirror, who-did-what, permissions, room soft lock, remote held item, chat | P2 |

---

## 6. Work plan

Independent workstreams, each mostly in **its own new file** under `src/Mod/Bridge/` (the classes there are
`partial class GameBridge`, and `Intercepts.Install` picks up every `[HarmonyPatch]` class in the namespace, so a new
file needs no registration). Shared touch points, to keep conflicts small:

* `src/Core/Coop/Contract.cs`: **append** new `ActionKind` values only (kinds travel by name, `Wire.cs:33`, so order does not matter; concurrent appends conflict only textually: take both).
* `A.Apply` switch: one line per new kind. To avoid every stream editing it, a first tiny change can add a `default:` fallback to a `partial` dispatch (`bool ApplyExtra(PlayerAction, bool replay, out string)` implemented per file through a registry `Dictionary<ActionKind, Func<...>>` filled by each file's static constructor). Optional; otherwise accept one-line merges.
* `E.ApplyDecision` switch: same, for new decision domains.

**W1 Digest and machine breakdown (P0)** - files: `GameBridge.cs` (`Digest` only), new `Bridge/Breakdown.cs`.
1. Digest: count only purchased items (G1). Verify with a long two-copy session ([run]: 20+ game days, patients flowing, no `desync` toasts).
2. Machine fire/explosion/wreckage as host decisions (G2): client prefixes on `RoomItemFlammableComponent.StartFire/Explode/SwitchToWreckage` (block unless applying), host postfixes emit `item.fire/explode/wreck` with NetIds; wreckage item gets the host's NetId. Earthquake debris falls under step 1.

**W2 Room settings (P1)** - new `Bridge/RoomSettings.cs`, one new kind `RoomSetting` (`room`, `setting`, values absolute).
Inspector open/close (G3, reuse `OpenCloseRoom`), who-can-use, high-priority jobs, extra staff, use type, era (G4), room rename if (c) does not take it.

**W3 Item jobs (P1)** - new `Bridge/ItemJobs.cs`, kind `ItemJob` (`item`, `job`, `on`). Gate `SelectMenuRoomItem.RepairButton/UpgradeButton` on clients, host raises done=1 from the same buttons (G5).

**W4 Staff management (P1)** - new `Bridge/StaffManagement.cs`, kinds `StaffJobs`, `StaffBreak`, `StaffOutfit`, `RejectApplicant`; work-life balance through `HospitalPolicy` with `wlb.*` names (touches `A.ApplyPolicy` and `I.Bridge_Policy*` only if reused; else its own kind). Covers G6, G7, G8, staff break and outfits. Auto-promote broadcast (G9) touches `I.Bridge_PromoteScope`: do it here, small.

**W5 Patient orders (P1, after (a) lands)** - **done** (branch w5-orders-review, [IL]; send home and vaccinate came with (a)) - new `Bridge/PatientOrders.cs`, kind `PatientOrder`. Send home, send for treatment, decision letters (host-owned letters: suppress client letters, needs (a)'s patient ownership), queue orders, vaccinate (G10, G14).

**W6 Objectives and progression (P1, coordinate with (a))** - **done** (branch w5-orders-review, [IL]: optional objectives, Guid-named objectives, qualification decision; completion/stars were (a)) - new `Bridge/Objectives.cs`. Optional objective accept (`ObjectiveAccept`), host-owned objective completion decision, star display on clients, training qualification decision (G11, G12). Shares the "outcome decision" pattern with (a); hand it to (a)'s owner if they prefer.

**W7 UX (P2)** - `src/Mod/CoopUi.cs`, `src/Mod/Net/CoopRunner.cs`, `src/Core/Coop/CoopNotices.cs`, `CoopController.cs`. Who-did-what toasts, permissions toggles (host `Apply` check in `CoopSession.Host.cs` or `A.Apply` entry), room soft lock and host edit-limbo refusal (G13, unless (c) has it), remote held object, chat, restore-on-refuse for optimistic settings.

**W8 DLC extras (P2)** - new `Bridge/DlcActions.cs`: electricity allocation (G15), mono-beast shots if wanted.

Order: W1 first (P0, small, independent of everything). W2, W3, W4 in parallel now (separate files, no game-run dependency; test with the bot's request ops in `src/Mod/Bot/Requests.cs`, one scenario each). W5 and W6 after (a). W7 and W8 any time. At most three in parallel (docs/PLAN.md), so with (a)-(c) running: start W1, then W2+W3 as one agent and W4 as another when a slot frees.

Testing without the PC: every new Apply path can be exercised in `tests/` only at the session level (FakeHospital); the game-side
work is [IL] until a two-copy run. Batch the [run] checks: one `coop-features` autotest scenario (docs/AUTOTEST.md) that, from a
client, toggles a room's who-can-use, requests an upgrade, changes a staff job exclusion, rejects an applicant and moves a work-life
slider, each followed by `expect-same-digest` on new digest keys (`room.settings`, `staff.jobs` hashes) added with the workstream.
