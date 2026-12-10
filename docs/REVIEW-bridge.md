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
* ~~**Emergencies / ambulance dispatch**~~ fixed (sim-remaining): player ambulances are keyed by their item NetId; dispatch is `DlcAction op=amb`; the patients are the host's (`ambpat`); counters mirrored (`chstate`); a client's rivals collect nothing.
* ~~**Epidemic spread**~~ fixed (sim-remaining): infection status effects are the host's (`infect` by character NetId), counters mirrored.
* **Year-end awards** race: the host sends its results on its year change; a client whose review screen evaluates first keeps its own result (logged `awards evaluated locally`).
* ~~**Diagnosis room choice**~~ fixed (sim-remaining): the host's trip rides in the entity frames (`goto`) and a differing client patient is redirected (`RouteBook`).
* **Staff renames, robo-janitor spawns** (`RoomItemRoboKitComponent.SpawnJanitor`: unkeyed applicant), `HospitalScenario`/`Level.SpawnStaffMember`.
* **Guest trainers (fixed, edit-fidelity)**: the course names the guest by definition; the host picks from its pool, clients take the same definition from theirs and bind the host's NetId. Look/name of the guest object stay per copy; arrival (`TrainerOnArrival`) runs on each copy.
* **Research completion**: `ResearchManager.CompleteResearchProject` runs from each copy's own research points, so copies finish at different moments. Needs a host decision (like challenges) and blocking the local completion.
* ~~**Emergencies / ambulance dispatch**~~ fixed (sim-remaining), see above.
* ~~**VIPs, epidemics, inspections**~~ fixed (sim-remaining): scheduled challenges reach clients at all now (`challenge`/`sched`, seeded; before, a client only logged them, so their `chend` found nothing), the VIP visitor is numbered (`vip`), infection and counters are the host's. The challenge objects still tick on every copy (their ends are blocked on clients and are `chend`).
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

## Wave 1 integration (sim authority x session lifecycle x edit fidelity, branch w5-orders-review)

Read of how the three wave-1 subsystems meet (src/Mod/Bridge/Sim, Lifecycle, Edit) and the older intercepts. [IL]: nothing here has run.

### Fixed

| # | Sev | Where | Problem | Fix |
|---|---|---|---|---|
| I1 | H | Sim/SimProgress.cs `Bridge_SimObjectiveFinish` (~225), `Bridge_SimFinishChallenge` | `Challenge.FinishChallenge` -> `OnChallengeFinished` -> `Objective.Finish` runs *inside* the challenge end, so the host sent `objective c<config>` before `chend`. A client finished the challenge directly from the `objective` decision (no reward by the host's score, no advisor message, no debrief, no `OnChallengeCompleted`), then skipped the `chend` because `IsComplete()` was already true. Every VIP visit, epidemic, emergency, disaster and timed challenge ended rewardless on clients. | The host does not send `objective` for the `Finish` a challenge's own `FinishChallenge` makes (`Finishing` set around it); other `Finish` paths of a challenge still go out. |
| I2 | H | Actions.cs `ApplyPlotChallenge`, Intercepts.cs `Bridge_PlotChallenge` (~900), new Objectives.cs | `HospitalPlot.StartChallenge` creates its objective as `Plot_<new Guid>`: a different unique reference on every copy, so `ObjectiveKey` (`u<reference>`) never matched. The client's own end of a plot challenge was blocked (it has a key) and the host's end found nothing ("not active here"): on clients the plot challenge never finished and the plot never unlocked. Same for accepted optional objectives (`<name>_<new Guid>`, G11). | `PlotChallenge` carries `objname`; every copy creates the objective under it (`ObjectiveNameOverride`, consumed by a `LevelScriptManager.CreateObjective` prefix). Optional objectives: `ObjectiveAccept` (below). |
| I3 | H | GameBridge.cs `ResetLevelState` (~114), Entities.cs `HostNumber` (~68) / `ClientBind` (~98) | The host never cleared its edit locks (nor the sim state) when its level was replaced. NetIds restart at 1 in a new epoch, so a client that was editing room 17 of the old level kept "room 17" locked in the new level: every action on whatever room got NetId 17 was refused with "X is editing this room" until that player left. The host's `Sim.LastYear` also carried over (awards sent for the wrong level), and the editor's `PendingSell` list survived sessions (stale NetIds could be sold by a later edit). | One reset for everything per-level (sim bookkeeping, edit locks, the client's held/retried lock, pending sells, challenge-finishing set, letters/offers, objective name override): on `EndSession`, when the host numbers a replaced level, and when a client binds a snapshot. |
| I4 | M | Edit/EditSync.cs `EditRefused` (~255), `EditTick` (~179) | A client's lock release (`EditLock on=0`) sent while the host was "away" (level change, or a map overlay that flickered the level flags, docs/LIFECYCLE.md 1) is refused by the session ("the host is changing level") and was never sent again: the room stayed locked on the host for as long as that player stayed. | A refused release is asked again 2 s later (up to 5 times; a new level clears all locks anyway). |
| I5 | M | Intercepts.cs `Bridge_CreatePatient` (~1028/1035), `Bridge_DestroyCharacter` (~1045) | Patient spawn and despawn decisions needed `Active` (no apply in progress), while the Sim outcomes use `SimGate.HostReports` (also while the host applies a client's action). A patient made or removed on the host *while applying a client's action* (a client accepting a challenge notice or starting a plot challenge whose objective spawns patients, an emergency's ambulance patients) never reached the clients. | Both use `SimGate.HostReports`. |
| I6 | M | Entities.cs `PatientFactory` / `ClientNoPatients` (~410), Intercepts.cs spawn prefixes | The client blocked patient creation only outside the apply flag, so a *replay* (challenge creation decision, plot challenge, challenge answer) let the client's own challenge code spawn unnumbered patients next to the host's (which arrive as patient decisions): extra patients only on that client. | A client creates patients only inside its own spawn decision or entity-frame creation (`PatientFactory`); every other path returns null / an empty list, replay or not. |
| I7 | M | Sim `PatientSendHome` x the decision letters (new PatientOrders.cs) | Each copy raised its own diagnosis/treatment decision letters from its own sim. A client's letter that timed out (or was dismissed) with "send home" as its answer sent a `PatientSendHome` request for a patient the host's player may have told to wait; with two clients that is two requests. | Letters are the host's (W5 below): clients never show their own, the host's letter is mirrored, answers are `PatientOrder` requests, a client's time-out does nothing. |
| I8 | L | Lifecycle/CareerMirror.cs `ApplyMeta` (~162) | The career mirror set the star *flags* of the level being played; a Sim `star` decision arriving after it saw the star as awarded and skipped it, so the client never ran `AwardStar` (star UI, level progression) for that star. | For the level being played the mirror awards a missing star through `Metagame.AwardStar` (as the decision does); other levels keep the flag copy. |

### Checked, no change needed

* **Several patches on one method** (`P.Find` targets in more than one file): `MainScript.Update` (EditSync `Bridge_EditTick`, Intercepts pump, SimCore `Bridge_SimTick`: postfixes only); `ResearchManager.CompleteResearchProject` (Intercepts `Bridge_ResearchCompleteScope`, void prefix + postfix `Nested` scope; SimProgress `Bridge_SimResearchComplete`, bool prefix blocks clients, postfix reports); `GameTime.UpdateTimeScale` (Intercepts `Bridge_UpdateTimeScale` for `HostFrozen`, LifecycleClient `Life_UpdateTimeScale` for `LifecycleHold`: postfixes, both only force 0); `CharacterManager.DestroyCharacter` (Intercepts `Bridge_DestroyCharacter` postfix: patient despawn; SimPatients `Bridge_SimDestroyCharacter`: bool prefix parks client patients, postfix reports ghosts); `App.AutoSaveDeferred` / `QuickSaveDeferred` / `QuickSaveInstantly` / `Save(string)` (Intercepts `Bridge_*` bool prefix blocks client saves; LifecyclePatches `Life_*` void prefix `NoteHostSave`, host only). Probes (src/Mod/Probes) are void log-only. **Harmony 2.3.3 rule, checked with a test program:** when a bool prefix returns false, the *later bool prefixes* of that method are skipped (void prefixes and all postfixes still run). No method has two bool prefixes today; a new patch on any of the methods above must be a void prefix or a postfix, or it may silently not run on clients.
* **HostState `Extra` keys**: `totalDays`, `totalMonths`, `totalYears`, `elapsed` (clock), `frozen` (host-local pause), `kudosh` (GameBridge), `rep.<field>` x 9 and `prestige` (Sim, refreshed once a second). No overlap; the lifecycle's busy/away travel as their own `lc` message, not in `Extra`. Kudosh is mirrored twice on a sandbox client (`MirrorKudosh` from `hs`, and `CareerMirror` from `meta`), both to the host's absolute value with `AwardSilver(diff)`: harmless, the second sees no difference.
* **Parking vs entity frames vs resync/level change**: entity frames never move or recreate a parked or tombstoned patient; `ClientBind` (every snapshot, so every resync and level change) resets the departure book with the level that held the parked characters. `EndSession` leaves parked characters hidden in a paused, never-saved hospital (fine).
* **Objective completion under the apply flag**: mirrored reputation, hospital level and balance are written under the apply flag, but `Objective.CheckForObjectiveCompletion` runs from `Objective.Update` / the timeline (outside it), so the client's blocks still hold. Stars from objective rewards on a client come from the replayed `Finish` (allowed) and the later `star` decision is skipped as already awarded: consistent.
* **Decisions emitted while the host applies a client's action** go to the ordered stream before that action's `act.done`: a hire's `applicant.remove` (handled by the recently-removed cache), a challenge answer's `chend`/`objective`, a room build's `letter.rm`. Clients apply them in that order; each replay tolerates the object already being in its end state.
* **Edit lock vs player leave**: `CoopRunner` `PlayerLeft` -> `ReleaseEditLocks`. Lock vs Sim: no Sim outcome names a `room`/`item` arg, so outcomes are never refused by a lock.

### Still open

* Hospital edit mode (`HospitalEditEvents.StartEdit`, the level editor) raises `CharacterEvents.OnDestroyCharacter` for every character on the copy that opens it (subscribers only, not traced to `CharacterManager.DestroyCharacter`, so the host may report nothing and a client may park nothing). Developer tool, out of scope; not gated.
* A client's optimistic queue move that the host's copy cannot repeat (the patient is not in that queue there) stays local; queues follow each copy's sim anyway.
* The client's own suppressed decision letter is constructed before it is dropped (its constructor shows the "decision required" status icon over the patient and fires the objective event `DiagnosisDecision`/`TreatmentDecision` locally). Cosmetic: the host's mirrored letter does the same.

## Sim remaining (branch sim-remaining)

Second sim-authority wave: routing, scheduled challenges, epidemics, emergencies, VIPs, month statistics, G13. Files: `src/Mod/Bridge/Sim/SimRouting.cs`,
`SimChallenges.cs`, `SimEmergency.cs`, `SimStats.cs`; game-free `src/Core/SimRemaining.cs` (`RouteBook`, `FieldBlob`, `SentBook`, `AmbulanceLoads`,
`PendingStats`), `EditLocks.CheckAny/Rooms`; tests `tests/SimRemainingTest.cs`. docs/BRIDGE.md "Sim outcomes". [IL]: nothing here has run.

### Fixed

| # | Sev | Where | Problem | Fix |
|---|---|---|---|---|
| S1 | H | Intercepts.cs `Bridge_ChallengePlay`, Entities.cs `ApplyChallengeDecision` | `ChallengeSchedule.Play` (the source of a level's random VIP visits, epidemics, emergencies, earthquakes) is blocked on clients and was sent as a log-only `challenge`/`play`: those challenges never existed on a client, their `chend` found nothing ("not active here"). | `sched` decision (config, schedule, `Random.state`); the client creates the same challenge on the same schedule. `CreateNewChallenge` carries the state too (an emergency's constructor rolls its patient count with `UnityEngine.Random`). |
| S2 | M | `GameAlgorithms.GetNextDiagnosisRoom`, `GetBestRoomOfType` | Each copy sent a patient to its own choice of room (global random shuffle, local queues). | `goto` entity prop and `RouteBook` redirect (SimRouting.cs). |
| S3 | M | `ChallengeEpidemic.OnChallengeStarted`, `CharacterModifiersComponent.AddStatusEffect` | Initial infected set and contagion rolled per copy. | Host-only infection (`infect`), blocked on a client in every context but its own replay (`SimEpidemic.Applying`; a challenge-answer replay can start the epidemic under the apply flag). |
| S4 | M | `ChallengeAmbulanceEmergency`, `PlayerAmbulance`, `AmbulanceSelectionMenu` | Dispatch was local, a client's ambulance came back empty (`CreateAmbulancePatients` returned an empty list there) while the host's patients appeared at the spawn point, counters drifted with each copy's rivals. | `DlcAction op=amb`, `ambpat` + `AmbulanceLoads`, `chstate`, `RivalCollectsPatients` blocked on clients. |
| S5 | M | `ChallengeVIP.OnVisitorSpawned` | The VIP had no NetId: no position sync, no host-decided departure. | `vip` binding, visitor entity frames, visitor `despawn` (`Bridge_SimDestroyCharacter` postfix no longer skips visitors). |
| S6 | M | `LevelStatsDatabase` | Finance/hospital reports on a client showed its own sim's numbers. | `mstats` (FieldBlob of every number) per period; `PendingStats` for a period the client has not reached. |
| S7 | M | EditSync.cs `EditGuard`, `HostBlockedByLock` (G13) | The lock checked only `room`/`item`: a requeue into the room (`qroom`), a sell list, or a staff drop into the footprint of the room the host was editing (out of its world: the drop landed in the corridor) went through; clients kept routing patients into a room the host had closed. | `RoomIdsOfArgs` + `EditLocks.CheckAny`; `rlimbo` closes the client's copy during the host's blueprint edit. |
| S8 | L | SmallActions.cs `ResolveGuestTrainer` | A guest trainer's name was per copy. | `gfirst`/`glast` from the host's pool; clients force the name. |

**Harmony prefix rule** (a bool prefix returning false skips the later bool prefixes of the same method): new bool prefixes are on
`CharacterModifiersComponent.AddStatusEffect`, `AmbulanceSelectionMenu.OnRowAssignClicked`, `ChallengeAmbulanceEmergency.RivalCollectsPatients`
(no other patch on them; the probes are void). `CharacterManager.CreateAmbulancePatients` keeps its single bool prefix (`Bridge_AmbulancePatients`, now
returning the host's patients) and gains a postfix; `ChallengeSchedule.Play` keeps its single bool prefix (now also capturing the seed); the other new
patches (`RemoveStatusEffect`, `ChallengeVIP.OnVisitorSpawned`, `LevelStatsDatabase.OnTimelineUpdated`) are void prefixes / postfixes.

### Still open

* Queue order inside a room, needs and wandering stay per copy (positions snap at 4 m; the routing mirror only fixes which room).
* An ambulance whose trip is futile on one copy only (ETA vs death clock read from each copy's `Time.timeScale` and staff) goes on the host and not
  here: its patients are let out at the hospital after 120 s. The rival league table and rival map routes are per copy.
* A client's own emergency `EmergencyIsComplete` still runs its side effects (department `EmergencyOver`, unassign) each tick once its mirrored
  counters say done; the end itself is `chend`.
* VIP look and tour route are per copy (the visitor is built by each copy's arrival); only identity, position and departure follow the host.
* Client month-end subscribers (`OnMonthCompleted`) see this copy's numbers at its own rollover; the host's arrive a moment later (pending month is
  mirrored every 15 s, so the difference is small).
* A client's optimistic actions refused by the lock (cosmetics, queue moves) stay on the requester's copy until the next replay.

## Wave 3 review (actions/edit, branch review-actions)

Read of the action/edit files against the decompiled 1.30.0 game: `src/Mod/Bridge/Edit/*.cs`, `{RoomSettings,StaffManagement,PatientOrders,
Objectives,DlcActions,Intercepts,Actions,Entities,RoomBlob}.cs`, `src/Core/Coop/EditLocks.cs`. Looked for exceptions in prefixes, re-entrancy,
optimistic writes never reconciled, double/missing charges, skipped host validation, non-NetId args, wrong overloads / lambda scans, broken
menus, edit-lock leaks and two players on one object. [IL]: nothing here has run. New game-free code: `src/Core/Coop/PendingTargets.cs`
(tests/PendingTargetsTest.cs).

### Fixed

| # | Sev | Where | Problem (game evidence) | Fix |
|---|---|---|---|---|
| W1 | H | Actions.cs `ApplyCampaign` | The host's affordability check read `MarketingCampaignComponent.Cost` (`_activeCampaign.LaunchCost + ...`), null before any start: a NullReferenceException, caught by `Apply` as a refusal. **Every client's marketing campaign was refused.** | Cost from the chosen definition (`LaunchCost + months * MonthlySpend`, as `MarketingCampaignMenu`); a busy item is refused. |
| W2 | H | Intercepts.cs scopes (`Bridge_StaffHired`, `Bridge_PromoteScope`, research/campaign scopes, cosmetic, map pause), PatientOrders.cs (`Bridge_LetterTimeoutScope`, letter answers), StaffManagement.cs (outfits), Objectives.cs | Counters raised in a prefix and lowered in a postfix: Harmony skips postfixes when the original throws. One exception in `OnStaffHiredEvent`/`Staff.Promote`/... left `Nested > 0` and every `Gate` returned false for the rest of the session (clients acting locally, unsynced); a leaked `LetterTimeout` (any throw in `Notifications.Update`) made every later letter/offer click on a client look like a time-out and be dropped. | Lowered in a `Finalizer` (runs on throw; checked with Harmony: `__state` reaches finalizers, the exception is rethrown). |
| W3 | M | Actions.cs `HostHoldGuard`, `ReleaseHeldFor`; EditSync.cs `ApplyEditLock` | A placed item being moved is off its floor plan and owned by a `CursorRoomItem`. Another player's sell/move of it (or delete/edit of its room) destroyed or re-placed it under the cursor: the cursor kept driving a destroyed item (NREs every frame), or a later cancel sold an item already placed elsewhere. | Host refuses such actions while it holds the item ("the host is moving that item") and refuses a lock on a room it is moving an item of. A client lets go first (item back where `StartItemEdit` lifted it, cursor popped without the sell), then the replay applies. |
| W4 | M | Actions.cs `ApplyHire` | `OnStaffHireEvent` (pickup) leaves the applicant in the pool until the drop. A client's hire of the applicant on the host's cursor succeeded; the host's drop then hired the same applicant again: two staff, two fees, on every copy. | Refused while the host places that applicant (`HeldNewApplicant`). |
| W5 | M | Actions.cs `ApplyFire` | `Staff.Fire` ignores a second call, the ~15 other `OnStaffFired` subscribers do not: two players firing one staff member (or fire vs resignation) ran them twice. | Host refuses a fired/resigned staff member. |
| W6 | M | Actions.cs `ApplyPlotChallenge`, `ApplyTraining`, `ApplyResearch` | No guards in the game methods: a second `HospitalPlot.StartChallenge` made a second objective and subscribed `OnObjectiveCompleted` twice; a second `StartTraining` replaced the teacher in a busy room; `AssignProject` on a busy desk left it in the old project's `Assigned` list. The menus prevent these for one player, not for two. | Host refuses `ChallengeActive`, `!IsAvailable`, an item with a project (and an item without `ResearchProjectComponent`). |
| W7 | M | Intercepts.cs `ChallengeGate` | Challenge notices time out in `Notifications.Update` on every copy. A client's time-out was sent as a ChallengeResponse: up to 3 requests per notice, refused once the host's own answer was in (an error toast per client per challenge), or answering for the host while it was still reading. | A client's time-out sends nothing (as letters and objective offers already did). |
| W8 | M | GameBridge.cs `ResetLevelState`, EditSync.cs `EditAfter` | (a) A client resynced while holding an edit lock: its new copy is not editing, `_lockedLocal` was cleared, no release was ever sent; the host kept the room locked (everyone else refused on it) until that player left. (b) `EditAfter` forgot a room's lock after a **refused** DeleteRoom, which is refused precisely because someone holds that lock: a third player could then edit the same room. | (a) The held room becomes a pending release (sent by `EditTick` once the copy runs, retried). (b) Only a successful delete forgets the lock. |
| W9 | M | Intercepts.cs `Bridge_StartItemEdit`, `Bridge_PlaceItem` | Host: picking up a blueprint-mode item of a room a client is editing ran `StartItemEdit` with its `TransitionToEditRoomBlueprintState` refused by our guard, after which the game still called `RemoveFromWorld`: the item stayed invisible and unusable in a live room. Host placements in a locked room went through (the postfix raises without the lock; open item of the edit-fidelity review). | `StartItemEdit` refused on the host for a locked room (now a bool prefix; no other patch on it). `PlaceItem` on the host refused for a locked room (item stays on the cursor). |
| W10 | M | Actions.cs `RevertOptimistic`; Intercepts.cs policy/cosmetic gates; StaffManagement.cs | Optimistic writes (policy, cosmetics, job exclusions, work-life) stayed on the requester alone when refused (lock, host away, staff gone, no answer). On the host a cosmetic blocked by a client's lock had already been written by the setter (postfix) and was never broadcast. | Raisers send `was`; a refused one is put back on the client if the value is still the one asked for; the host puts a lock-blocked cosmetic back at once. |
| W11 | L/M | Intercepts.cs speed, DlcActions.cs, RoomSettings.cs `RoomStepGate` | Steppers send absolute targets from the client's own value, which moves only when the replay arrives: quick clicks sent the same target again (three clicks = one step on any link slower than the clicks). | `PendingTargets`: the next click builds on the target sent (2 s hold, forgotten on refusal, cleared per level). Never steps locally while a target travels. |
| W12 | L | Actions.cs `ApplyOpenClose`, `ApplyStaffDrop`, `ApplySellItem`; Intercepts.cs `Bridge_PlaceItem`; RoomSettings.cs `Bridge_ExtraStaffAdd` | Host broadcast an open `Room.Open` silently ignored (no spare electricity); a job drop of a staff member on the host's cursor; a sell `CursorDeleteObject` ignores (blueprint item, unsellable) while the id was dropped. A client move of an item without NetId was sent as "item 0" (refused, item left off its floor plan). A reflection read outside the prefix's try. | Refused / moved locally only / wrapped. |

### Checked, no change needed

* **Every ActionKind has an Apply case**: all 44 kinds dispatch (`GameSpecific` refuses: Museum only). Raisers exist for all but `StaffResign`
  (now the Sim `resign` decision) and RoomSetting `queue` (PatientOrders queue orders), both documented and kept for older peers.
* **No action gated twice**: `SelectMenuResearch.SellButton` raises the sold/destroy events itself (not via `CursorDeleteObject`); the room
  menu and inspector open/close are separate UI paths; promote/hire/research completion/campaign destroy inner calls run under `Nested`; the
  letter's inner `SendHome` under `Nested`; the fire lambdas block the invoke so `Bridge_StaffFired` is host-only in practice.
* **Overloads / lambdas**: every `P.Find(type, name)` in these files names a method with a single overload in 1.30.0. `ClosureReading`
  finds exactly one lambda reading `OnStaffFired` in `SelectMenuStaff` and `InspectorDataStaff` (the confirm with `response == 0`).
* **Non-NetId args**: plot index (`WorldState.HospitalPlots`, level data), loan offer index (`LoanManager` config), definition names, job
  keys, work-life type/rank, who-can-use group/member indexes, applicant keys: all stable across copies.
* **Charges**: place (`OnRoomItemPurchased` only when not purchased), hire (`OnStaffHired`), robo-janitor upfront cost, sells/refunds through
  the game's sell paths; client `ModifyBalance` never writes the balance. No double charge found on the host apply paths.
* **Harmony prefix rule**: `Bridge_StartItemEdit` became a bool prefix (sole patch on `BuildEvents.StartItemEdit`); finalizers change
  nothing for other patches on the same methods.

### Still open

* Joining or resyncing while the host is moving an item: `BuildEvents._itemBeingEdited` is saved (not `[DontSave]`) and
  `BuildEvents.Initialise` sells and destroys it on load, so the joining client loses that item (bind: host-only item, one resync).
  Needs `SaveSnapshot` (Snapshot.cs) to put the held item back for the save.
* Two **clients** holding the same item at once are not detected (no per-item hold lock): the second one's replay path above lets go, but
  a client that cancels (vanilla cancel = sell) after the other's move went through sold its local copy first; the host refuses or sells.
* A refused policy *slider drag* is put back one step (each step carries the value before it); a whole drag refused while the host was
  away can stay a step off until the next change. Outfits (single and per-type) are still not put back on refusal.
* Hire menu after a client's hire click: the applicant row stays until the host's `applicant.remove`; a second click is refused ("unknown applicant").
