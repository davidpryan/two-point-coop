# Bridge review (game 1.30.0, branch bridge-review)

Read of `src/Mod/Bridge/*.cs` and `src/Mod/Net/CoopRunner.cs` against the decompiled game (`TH20/*.cs`, reference only).
Everything is **[IL]**: nothing here has been run in the game. Severity: **H** breaks co-op in normal play, **M** wrong
state in a common situation, **L** edge case or cosmetic.

## Fixed on this branch

| # | Sev | Where | Problem (game evidence) | Fix |
|---|---|---|---|---|
| 1 | H | Intercepts.cs `FireUi`, `Bridge_FireStaff*` | `CharacterEvents.OnStaffFired` is a multicast delegate with ~15 subscribers (StaffWorkScheduler, WorkLifeBalanceManager, RoomLogicTrainingRoom, FinanceManager, LevelStatsDatabase, objectives...). `Bridge_StaffFired` blocked only the `StaffFired` subscriber, so a client's fire click ran every other subscriber locally, and again on the host's replay. | Client blocks the invoke itself: the confirmation lambdas in `SelectMenuStaff.FireButton` and `InspectorDataStaff.Fire` (found by an IL scan for `ldfld OnStaffFired`; names are compiler-generated). `Bridge_StaffFired` stays as host raise / backstop. |
| 2 | H | GameBridge.cs `ApplyHostClock` | The `hs` a client holds is always a little old, so right after each midnight the client is on day N+1 while `hs` says N. "Date differs -> copy it" rewound the client across midnight every day, and `TimelineManager.Update` fired `OnTimelineUpdated` twice for the same day. | Compare absolute game time (`totalDays * SecondsPerDay + elapsed`); correct only beyond 2 s either way. |
| 3 | H | GameBridge.cs `Digest` | `people.patients` depends on each copy's own sim (patients leave/die through local `CharacterManager.DestroyCharacter`; only spawns are host-owned), breaking SESSION.md rule 5: 3 diffs in a row forced a full snapshot resync (everyone paused) during normal play. The host's held new hire (spawned into `StaffMembers` by `OnStaffHireEvent` at pickup, hired only at the drop) also skewed `people.staff` for as long as it was on the cursor. | Patient count dropped from the digest; held new hire excluded from the digest and from `ReadEntities` (`HeldNewHire`, via `CursorStaffHeld._newCharacter`). |
| 4 | H | Intercepts.cs `Bridge_RepayLoan` | `LoanOffer.MakeMonthlyPayment` (monthly sim, every copy) calls `LoanManager.RepayLoan` itself when `RemainingMonths` hits 0. Each client sent that as a RepayLoan request (host repaid twice: `FinanceManager.OnRepayLoan` charges `OutstandingBalance` again) and kept its own loan open. | `RemainingMonths <= 0` passes natively, never gated. Host `ApplyLoan` now refuses inactive/unavailable offers and unaffordable repays. |
| 5 | M | Intercepts.cs `Bridge_TakeLoan`, Actions.cs `ApplyLoan` | The player picks the loan amount (`LoanOffer.Amount`, min..max); TakeLoan sent only the offer index, so the host used its own copy's amount and every client replayed with its own. | `amount` arg, clamped and set before `TakeOutLoan`. |
| 6 | H | Intercepts.cs `Bridge_PlaceItem` (client, Existing) | Vanilla `PlaceItem` for EditMode.Existing calls `StopEditingRoomObject` and nulls `_roomItem`. Skipping it left `_roomItem` set, so the cancel that follows popped the cursor and `CursorRoomItem.Destroy -> DestroyRoomItem` **sold and destroyed** the item locally while the move request was in flight (later the replay destroyed it again). | Client branch does those two steps (and drops the editing visuals). A refused move puts the item back where `BuildEvents.StartItemEdit` lifted it (`Bridge_StartItemEdit`, `GameBridge.OnActionRefused`, wired in CoopRunner). |
| 7 | M | Actions.cs `ApplyPlaceItem` (MoveItem) | The replay destroyed the moved item and built a new `RoomItem` from the definition: upgrades, condition, research/marketing assignment and other components were lost on every client for every move (host moves included). | Moves keep the same object: `LiftItem` (= `StartItemEdit`) then `DropItem` (= `PlaceItem` Existing); an invalid spot on the host puts it back. |
| 8 | M | Intercepts.cs `Bridge_CancelMoveSell` | Cancelling a move (right-click, or leaving the tool) sells the item in `CursorRoomItem.DestroyRoomItem`, a path that bypasses `CursorDeleteObject`: the host sold silently (clients kept it: digest diff, resync), a client sold only its copy. | Host raises SellItem done=1; client asks the host to sell (its copy is gone as in vanilla; `ApplySellItem` tolerates the missing id on the replay). |
| 9 | M | Intercepts.cs `Bridge_PromoteScope`, `Bridge_StaffPromote` | `Staff.Promote` calls `SetSalary(silent:false)` and is also reached from the sim (`Staff.AutoPromote`, auto-promote policy), not only from `OnStaffPromote`. A client's AutoPromote sent a SetSalary request to the host (and lost its local salary). The old postfix also decremented `Nested` even when its prefix had skipped the original. | `Nested` scope around `Staff.Promote` itself (prefix/postfix with `__state`). |
| 10 | M | Actions.cs `ApplyPromote` | `Staff.Promote` checks `IsReadyForPromotion` itself; a client whose XP/training sim lagged ignored the host's promotion (rank diverged). Host did not refuse a not-ready promote either. | Host refuses when not ready; client replay marks the staff ready first (what `AutoPromote` does). |
| 11 | M | Intercepts.cs `Bridge_SetSalary`, Actions.cs | `silent:true` was never gated, but its only caller is `StaffMenuPayReviewRow.Revert` (undo of a pay rise): a real change that stayed local. | Gated with `silent` arg; replay keeps the flag. |
| 12 | H | Intercepts.cs `Bridge_PausedByUserSetter`, `Bridge_MapOpenPause` | `MetagameMap.Open` sets `IsPausedByUser = true` for its fade and restores it in a callback. On a client that became a SetPause(1) request; the restore was a local no-op (the pause had been blocked), so opening the map paused the host for good. | Inside `MetagameMap.Open` the client skips the setter (local fade pause only). |
| 13 | M | GameBridge.cs `ReadHostState`/`ApplyHostState`, Intercepts.cs `Bridge_UpdateTimeScale` | Host-local pauses (pause-time menu, map, popups: `IsPausedByMenu`, `IsSuperPaused`, `HUD.IsPauseTimeMenuOpen`; `Level.Update` also skips under the map) stop the host's sim but were not mirrored: clients kept simulating and were yanked back every 2 s. | `hs` Extra `frozen`; the client forces `Time.timeScale = 0` in a `GameTime.UpdateTimeScale` postfix while it is set (3 s watchdog if `hs` stops). |
| 14 | L | Entities.cs `ApplyEntities` | Snapping a staff member the local player is carrying (`StaffPickedUpState`) fought `CursorStaffHeld`. | Skipped. |
| 15 | H | GameBridge.cs ctor, CoopRunner | The client role was live before joining and after leaving: `Role` came from coop.cfg, so `IsClient` blocked money, spawns, applicants, challenges and saves in the player's own game, and `Gate` raised actions nobody handled; `CoopRunner` never reset anything on `Closed`. | `Role` starts `Solo`; Host from `BeginHosting` (port open), Client from the start of the host-save load; `EndSession` on close/reject/give-up/stop resets role, decision sink, frozen clock, cursors, pending join. Saves stay blocked while the host's level or the metagame that loaded it is current (`SavesBlocked`, now also `App.Save(name)` and `SaveMetagameInstantly`); the client is paused there, and quits to the menu unsaved when it gives up reconnecting. |

### Fixed: H1 every join or resync renumbered all NetIds
The host assigns a NetId once per entity for the session and never renumbers (`NetBinder.HostSync`, `GameBridge.HostNumber`): a
snapshot carries the host's existing ids in the BindManifest, only new objects are numbered, gone ones are dropped (ids never
reused). The epoch changes only when the host's level object is replaced. Applicants (no Entity.ID) get a key once
(`h<epoch>.<n>`, host counter) when they appear or are first seen; the manifest carries (type, pool index, key) and a client
takes them from there. A join or a resync of one client therefore changes nothing for the others. Tests: tests/NetBindTest.cs
(7, 8), tests/CoopSessionTest.cs `LateJoinKeepsInFlight`.

## Open (documented, not fixed)

### Fixed on branch sim-authority: Patient departures are local (was H/M)
Client-side patient `DestroyCharacter` is blocked unless applying: the patient is parked (hidden, behaviour stopped) until the host's
`despawn`, with fallbacks (host frames stop listing it for 3 frames, or 180 s) and tombstones so a late entity frame cannot recreate
it. The outcomes that make a patient leave are the host's too (treatment result, death, rage quit, send home as an action, ghosts).
`people.patients` is back in the digest (stream patients only). docs/BRIDGE.md "Sim outcomes". [IL]
Open edge: `HospitalEditEvents.StartEdit` (hospital edit mode) removes every character; clients park them until the host's despawns.

### Fixed on branch edit-fidelity: Room build/edit replays (was M4) [IL]
* Item ids per blob entry (`RoomPlan.Built`, `Args["items"]` aligned with the blob, 0 = dropped), not by position: UGC / mode-excluded / workshop items no longer shift the binding or the `HasBeenPurchased` copy.
* EditRoom keeps item state: blob `RP02` carries `SrcId`; the replay builds kept items with the game's `RoomItem(RoomItem, FloorPlan)` copy constructor (upgrades, maintenance, research, attributes) and keeps their NetId. (The object is copied, not moved: the game itself copies twice on a native edit and destroys the old floor plan's items; a literal move would have to fight `FloorPlan.Destroy`.)
* The client no longer sells anything before the host accepts: `BuildingLogic.SellInvalidItems` is skipped on a client and its list rides in `Args["sell"]`; the host sells the same items inside the edit (and the native host accept broadcasts them).
* Per-room edit lock (`EditLocks`, tests/EditLocksTest.cs): two players cannot edit one room, the host's edit protects the room from client actions and the reverse, released on cancel / accept / leave / disconnect.
* Still open: the cancel-edit popup (`HospitalHUDManager`, ~line 505) sells hospital-floor items standing on the room locally; host-native item moves/sells in a room only a client's blueprint edit locks are blocked at `Gate`d actions (sell, delete) but not at `PlaceItem`'s host postfix (the host would have to be in object-edit mode, which the lock refuses).

### Fixed on branch more-hooks: ModifyBalance events (was M5)
Client `ModifyBalance` now runs the event/popup side itself and skips only the `_balance` write and `OnBalanceUpdated` (docs/BRIDGE.md, "Money events on a client"). The first idea (run the original and restore `_balance` in a postfix) was rejected: `OnBalanceUpdated` would fire with a drifting local balance for the fail state and metagame subscribers. [IL]

### M. State changed by sim or UI without a chokepoint (was M6; partly done)
Done on branch more-hooks (see docs/BRIDGE.md): staff training start, staff drop into a room (job assignment), hospital policy, room cosmetics, research shelve, marketing cancel, challenge notice/debrief and staff-challenge intro/outro answers, plot challenge start.

Done on branch sim-authority (docs/BRIDGE.md, "Sim outcomes"): research completion (host decision, client points held under the total), challenge ends with the host's score and reward, objective/level-goal ends, stars, staff resignations and staff challenges (demands), year-end award results, ghosts, vaccination clicks (action Vaccinate), send home (action PatientSendHome); reputation totals and hospital level mirrored through HostState; staff/patient stats mirrored through entity frames.

Still open, with the reason:
* **Guest trainers**: `GuestTrainers` pool is per-copy random (`_pool`, arrival through `TrainerOnArrival`, `AddSpecialCharacter`), no NetId. Needs a host decision for the pool plus keyed trainers. A client's guest-trainer course is refused with a log line; the host's runs natively but is not broadcast.
* **Emergencies / ambulance dispatch** (`ChallengeAmbulanceEmergency.AssignAmbulance`, `EmergencyChallengeMenu`): ambulances and rival departments have no NetIds, rivals are sim-driven and call the same methods. Not safe to gate without an ambulance id scheme. The emergency's end and reward are host-owned now (challenge end).
* **Epidemic spread**: the initial infected set (`ChallengeEpidemic.OnChallengeStarted`, `RandomUtils.GlobalRandomInstance`) and contagion are rolled on each copy; the vaccinations and the challenge's end are host-owned. Needs a host decision listing the infected NetIds.
* **Year-end awards** race: the host sends its results on its year change; a client whose review screen evaluates first keeps its own result (logged `awards evaluated locally`).
* **Diagnosis room choice** (`GameAlgorithms.GetNextDiagnosisRoom` shuffles): copies may send a patient to different rooms; positions snap, certainty is mirrored, the treatment outcome is the host's.
* **Staff renames, robo-janitor spawns** (`RoomItemRoboKitComponent.SpawnJanitor`: unkeyed applicant), `HospitalScenario`/`Level.SpawnStaffMember`.
* **Guest trainers (fixed, edit-fidelity)**: the course names the guest by definition; the host picks from its pool, clients take the same definition from theirs and bind the host's NetId. Look/name of the guest object stay per copy; arrival (`TrainerOnArrival`) runs on each copy.
* **Research completion**: `ResearchManager.CompleteResearchProject` runs from each copy's own research points, so copies finish at different moments. Needs a host decision (like challenges) and blocking the local completion.
* **Emergencies / ambulance dispatch** (`ChallengeAmbulanceEmergency.AssignAmbulance`, `EmergencyChallengeMenu`): ambulances and rival departments have no NetIds, rivals are sim-driven and call the same methods. Not safe to gate without an ambulance id scheme.
* **VIPs, epidemics, inspections**: the player makes no choice there; each copy rolls them. `ChallengeSchedule.Play` is blocked on clients and only its config reaches them as the `challenge` decision (logged for `play`). Challenge answers are now host-owned, but the challenge objects themselves still tick on every copy.
* **Challenge rewards**: `RewardUtils.GiveAllRewards` runs on every copy (money through `ModifyBalance` is host-only, metagame rewards land in each player's own metagame).
* **Staff/patient/room renames, robo-janitor spawns, staff resignation (fixed, edit-fidelity)**: `RenameCharacter`, `RoboJanitor`, `StaffResign` actions (docs/BRIDGE.md). Open: `HospitalScenario`/`Level.SpawnStaffMember` (scenario scripts only), item repair/upgrade done (ItemMaintenance), who-can-use done (RoomWhoCanUse).
* Policy sliders send one request per changed value while dragged (optimistic locally); cosmetics are optimistic too, so a host refusal leaves the requester's copy different until the next room edit.

### Fixed: client-only pauses jump the calendar (was M7)
`ApplyHostClock` now plans with the game-free `ClockSync.Plan` (tests/LifecycleTest.cs): a client behind the host runs its own
`TimelineManager.Update(delta)` (every missed midnight fires `OnTimelineUpdated`, outside the apply flag so the client blocks of the
bridge stay in force); ahead inside the same day it sets the seconds back; ahead across a midnight it waits (no double day); only a
difference of over 120 days (or 1.5 days ahead) writes the fields as before. See docs/LIFECYCLE.md. [IL]

### L
* ~~Hire replay never fires `OnStaffDrop`~~ fixed (edit-fidelity): `ApplyHire` raises it with jobSearch:true.
* ~~`ClearUiState` closes every select menu~~ fixed (edit-fidelity): only menus holding the changed object close.
* A host-refused PlaceItem (new item) is invisible to the requester (no local preview was placed), fine; a refused SellItem
  or DeleteRoom leaves no trace either. Consider a toast on `ActionRefused`.
* `people.staff` counts staff that are still walking out on one copy only (fire and resignation are host-owned now, the walk out
  is not); a stream-driven count (staff NetIds bound by hire/fire/resign) would be exact.
* ~~`people.staff` counts staff that quit on one copy only~~ fixed (edit-fidelity): `Staff.Resign` is host-decided (`StaffResign`). Any other sim-side staff removal is not seen (none found in 1.30.0: `Fire` only comes from `OnStaffFired`).
