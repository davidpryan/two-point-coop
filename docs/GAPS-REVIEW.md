# Hospital co-op gap review (2026-12-11, mod 0.10.9; status updated for 0.11.x)

A second read for anything players see that is still not synced or can drift, after the work in docs/FEATURES.md (W1 to W8,
(a) (b) (c), open items O1 to O8). Gaps already being closed elsewhere are left out: kudosh purchases, bankruptcy, sandbox
settings mid-game, remote held item, map ping, moving a queued patient, patient names, client quit, the resync button.

Source: this repo's code and notes (docs/FEATURES.md, docs/REVIEW-bridge.md, docs/recon/*, hooks/hooks-1.30.0.txt). The
1.30.0 `Assembly-CSharp.dll` could not be copied off the test PC for a fresh decompile in this pass (the file in `F:\TPH` is a
hard link, which the file copy refuses), so items marked [check] need the decompile to confirm. Everything is [IL]: nothing
here was run in the game.

## P1

| # | Gap | Where | Fix |
|---|---|---|---|
| R1 | **A replay that fails on a client only logged a line.** The host applied the action, the client could not (unknown id, a changed room, a stale state), and the copies stayed different. The digest compares counts (rooms, items, staff, patients, job exclusions, room settings, electricity), so a moved item, a price, a policy, a plot, a loan, a research assignment, a salary or a cosmetic that failed to replay was never noticed or repaired. | `CoopSession.ApplyOrdered`, `GameBridge.Digest` | **Fixed on this branch**: the client asks the host for a resync after a failed replay (at most once per `SessionOptions.ReplayResyncSeconds`, 30 s; the host's own `MinResyncSeconds` still applies). Test: `ReplayFailureAsksResync` (CoopSoak). Follow-up: hash request-first state into the digest (item definition + tile + rotation per item, plots owned, loans, prices, salaries), so drift with no failed replay is caught too. Optimistic values (policy sliders, cosmetics while dragging) must stay out of it. |
| R2 | **A client can load another save, quick-load or start a new game while connected.** Saves are blocked on clients, loads are not (`App.Load` has only a probe, `App.QuickLoad` nothing). The session carries on against a different hospital: host state is written into it and every replay fails. With R1 the client is now pulled back to the host's save by a resync, but the player gets no warning first. | `LifecyclePatches.cs` | Block `App.Load`/`QuickLoad` and the new-game buttons on a client with a toast ("leave the co-op game first"), or treat them as leaving. Fits with the client-quit work. |

## P2

| # | Gap | Where | Fix |
|---|---|---|---|
| R3 | **Pests ("mono-beasts", `MonoBeastManager`) run on each copy.** Spawns (random), the click-to-shoot and their splats are local, so each player sees different pests and a client's shot does not happen on the host. [check] whether a shot pays kudosh: if so, the kudosh mirror takes it back on clients. | none | Host decision for the spawn (keyed like ghosts), a `DlcAction`-style `pest` action for the shot. FEATURES 3.4 lists this as local, W8 left it out. |
| R4 | **Staff XP and "ready for promotion" are per copy.** A client can see a promotion letter or button the host refuses ("not ready yet"); rank is in the digest, XP is not. | FEATURES 1.4/3.2 | Mirror XP in the entity frames (staff are already there) or make readiness a host decision. |
| R5 | **Item upgrade level is not mirrored.** The request is synced; the handyman's completion runs per copy, and `UpgradeLevel` is in neither the entity frames nor the digest. | FEATURES 3.3 | Add `UpgradeLevel` to the item condition mirror (`icond`). |
| R6 | **Year-end awards race.** A client whose review screen evaluates before the host's `awards` decision keeps its own result. | REVIEW "Still open" | Hold the client's awards screen until the decision arrives (or a timeout). |
| R7 | **Small visible leftovers already noted in REVIEW-bridge.md:** hire row stays after a client's hire click until the host's `applicant.remove`; optimistic changes refused by an edit lock stay on the requester until the next replay; VIP / guest trainer look and VIP route per copy; aliens and paparazzi per copy; patient needs, queue order inside a room and staff energy per copy (by design). | - | - |
| R8 | **Mouse input inlined into game code** outside `InputManager` can still see clicks over the co-op window. | REVIEW Wave 4 | Needs an in-game check. |

## To confirm with the decompile [check]

These are player actions the feature matrix does not list; they may not exist in 1.30.0 or may already go through a synced
chokepoint. Worth one grep of the decompile:

* Stopping a training course or taking a pupil out from the training room menu (only `TrainingMenu.OnStart` is hooked; a pupil
  picked up and dropped elsewhere goes through the synced staff drop).
* Any hire-menu option that costs money or changes the applicant pool besides hire and reject.
* Inbox letters with choices other than diagnosis, treatment, optional objective, promotion, staff challenge and challenge
  notices (each would need the host-owned letter treatment of W5).

## Status after the fix round (branch claude/project-thread-dl1m2e, [IL], compiled against 1.30.0, reflect-check 0 FAIL)

A fresh decompile of 1.30.0 was swept for player actions (UI layer against every hook target) and simulation systems
(random rolls, money/metagame/spawn paths, timers). Items found by that sweep are N1 to N9.

| # | Status | Where |
|---|---|---|
| R1 | Fixed: resync after a failed replay; digest adds `world.itemhash`, `world.research`, `world.plots`, `world.loans`, `people.salaries`; counts no longer differ while an item is moved or a room is in blueprint edit | CoopSession.cs, DigestHashes.cs, GameBridge.Digest |
| R2 | Fixed: client loads, quick-load, map launches, main menu buttons blocked with a toast | Lifecycle/ClientLoadGuard.cs |
| R3 | Fixed: pests are host decisions (`pest` spawn/end), client shots are `DlcAction op=pest` | Sim/SimPests.cs |
| R4 | Fixed: promotion readiness follows the host (`rdy` frame prop); XPMaxReached once per rank on clients | Sim/SimPromotion.cs |
| R5 | Fixed: upgrade levels ride on `icond` | Sim/SimItems.cs |
| R6 | Fixed: client's yearly review is held until the host's awards (15 s of running host, 120 s cap) | Sim/AwardsHold.cs |
| R7 | Hire row fixed (HireRow.cs); the rest of R7 is by design; R8 still needs an in-game check | - |
| N1 | Fixed: restart level blocked on clients (host restart is a level change) | ClientLoadGuard.cs |
| N2 | Fixed: online challenges blocked during a session | ClientLoadGuard.cs |
| N3 | Fixed: post-spawn follow-ups (`pspawn`: challenge patients, aliens, anachronistic, time portal) | Sim/SimSpawnFollowups.cs |
| N4 | Fixed: horde / special-patient / earthquake-patient state (`chstate`, `horde` decision, income multiplier) | SimChallenges.cs, SimSpawnFollowups.cs |
| N5 | Fixed: time tunnel era (`ttunnel`) | SimSpawnFollowups.cs |
| N6 | Fixed: challenge reward research points (`rpick`) | SimSpawnFollowups.cs |
| N7 | Fixed: training "Cancel course" (`TrainStaff cancel=1`), random pupil drop (`tdrop`) | Training.cs |
| N8 | Fixed: "apply to all" room style default (`default=1`) | Intercepts/Actions cosmetic |
| N9 | Fixed (follow-up round): raccoon raids (`racoon`), alien flash appearances (`alienfx`), low-hygiene status effects (`hyg`). Still local: eco rating from clutter (unconfirmed), an alien's queue jump and diagnosis-room pick (queue order and routing are per copy by design) | Sim/SimHostRolls.cs |

The three [check] items: training can be cancelled (N7, fixed); the hire menu has no other paid option (only hire and
reject); every letter with a choice is handled except restart level (N1, fixed).

## Sweep 2 (2026-12-11, read-only audit against the 1.30.0 decompile, [IL])

Scope: (1) every `UnityEngine.Random` / `RandomUtils.GlobalRandomInstance` / `RandomItem` / `WeightedRandomItem` site in TH20 against
the SimGate decisions in `src/Mod/Bridge/Sim/`; (2) UI-driven mutators against `ActionKind`; (3) state not in the save or not re-applied
after a resync. Result: no new unguarded gameplay roll and no missing `ActionKind` was found, so nothing was changed in code.

Checked and already covered (not gaps): patient spawn / illness choice (`NextPatientSelector`, `IllnessDefinition.ChooseDefinition`, sex,
traits, applicants), treatment outcome incl. `ToughLuckBalancer` (host rolls; the client's balance value is never advanced, harmless
unless a client ever becomes host), ghost on death (`CharacterEvents.PatientDied` -> `SpawnGhostFromCharacter` hooked), random research
reward (`rpick`), staff challenges, challenge schedule / epidemic / special-patient / earthquake-patient / ambulance picks, time tunnel era,
portal landing slot, alien spawn chance, pests, fire and wreckage.

Local by design, documented elsewhere: transient sim items (earthquake debris, raccoon litter, explosion debris; `SimSpawned`), rival
ambulance timers and league stats (`RivalAmbulance`, `AmbulanceDepartmentStats`), tannoy / radio line injection, animal-magnetism visuals
(it saves and restores the global Random state), idle / emote / animation picks, `Room` staff-patient interaction choice, `WorldState`
entrance pick, `ElectricShockComponent` flicker. (The low-hygiene status effect pick is the host's since the follow-up round, N9.)

UI mutators: every `SelectMenu*` / `HoverMenu*` / `Inspector*` / `Ribbon*` action maps to an existing kind or hook; the only unhooked ones are
the room UGC export buttons (local file) and the landscape / plot editor (`CursorEditHospital*`, dev editor, already "out of scope" in
FEATURES). `Debug_*` console commands (open/close hospital, assign ambulance) are not player actions.

Deferred, with reason:
* Low-hygiene status effect (`LowHygieneComponent.ChooseRandomStatusEffect`): not confirmed whether any of its effects change shared
  state (happiness, infection); needs the asset list (`CharacterManager.LowHygieneStatusEffects`), which is not in the decompile.
* `ToughLuckBalancer._currentBalance` on clients: only matters if roles can swap in a session; not reachable today.

## Review of the fix round (2026-12-11, [IL])

A bug review of the PR #54 code found 8 issues, all fixed: `world.itemhash` and the held-item count used `Persistent`
instead of `Counted` (sim props in the hash, false resyncs); `rpick` picks were a plain FIFO (now tagged by reward key);
a client learned spawned definitions locally (now only the host's set counts); `pspawn` re-ran setup rolls and challenge
side effects on patients the entity frames recreate (now registration only); the awards hold was lost on a resync; restart
and map launches were allowed after a session ended while the host's hospital was still loaded; a hidden hire row never came
back after a timeout; pupils set aside for a lost `tdrop` waited forever (now 30 s).

## Sweep 3 (2026-12-11, driven by real-game results, [IL])

1. `people.staffjobs` transient under 200 ms / 5% loss: real, fixed. Job exclusions are optimistic (the requester shows its list at once;
   `JobsGate`), yet they were hashed in `people.staffjobs`. A digest compared while a client's own StaffJobs request was still open
   (or being resent after a loss) differed by exactly that. At an equal stream number an open request is by definition not yet in the host's
   state, so the client now hashes the chain's last confirmed list for such a staff member (`OptimisticChain.ConfirmedWhileOpen`,
   `StaffJobsDigest`). No ordering bug; rank follows the stream (autopromote decision, PromoteStaff).
2. `people.patients host=18 here=17` after the VIP Inspect start: not reproduced from code, deferred. The inspector is a `Visitor` (`CharacterManager._visitors`),
   never in `Patients`, so it is not counted on either copy; VIP spawn only shares the arrivals queue (`ArrivalsManager`) with patient arrivals, and
   host and client patients are created from the host's `patient` decisions, not that queue. No code path found that counts it early. Needs the
   PC log around the mismatch (look for a `despawn`/`patient` decision or a parked patient near the VIP start). It cleared by itself.
3. Staff challenge missing on the client: real, fixed. `StaffChallenge`s are in `LevelScriptManager.StaffChallenges`, not `ActiveObjectives`
   (`AddObjective`), and `ApplyChallengeResponse` only scanned `ActiveObjectives`, so every staff intro/outro answer ("no such active
   challenge") was lost on clients and the notice sat until it timed out (the s189 case). The creation and the key (`s<staff NetId>`) were fine.
   `FindObjective` already scanned both lists. Now `ApplyChallengeResponse` scans both.
4. Challenge dialogue superPause: read-only check, no change. `ApplyChallengeResponse` -> `Notifications.Remove` -> `MessagePresenter.Remove` ->
   `CloseCurrentOpenMessage` closes the dialogue and clears `IsSuperPaused` unless `_wasPausedOnOpen` (the copy was already super-paused when it
   opened, e.g. the map or another dialogue: it then stays paused, which is right). The mod never sets or syncs super pause. The one way a
   dialogue stayed was finding 3 (staff intro never removed); fixed with it. A queued message opens after the close with its own `_wasPausedOnOpen`.

## Sweep 4 (2026-12-11, session lifecycle, [IL])

Added bot steps (`src/Mod/Bot/LifecycleOps.cs`): `leave-session`, `join-host`, `kill-link` (`CoopRunner.KillLink`), `wait-clients`, `wait-reload`,
`quickload` (host loads; a client must be refused three times, `GameBridge.LoadRefusals`), `saves-mark` / `expect-saves-unchanged`. `quicksave` already existed.
Scenario `tests/scenarios/coop-lifecycle.txt` covers (a) leave and rejoin, (b) host quicksave then quickload with the client following, (c) client save files
untouched, (d) killed link, (e) ClientLoadGuard refusals; run line in AUTOTEST.md. Read-only review of the lifecycle code found no new real gap:
edit locks and item holds are released on a drop (`bridge.ReleaseEditLocks`), a returning key keeps its slot, a rejoin before the drop is noticed replaces the old
connection, a load during a pending request is covered by `CoopHardenTest.ResyncDuringLoad`/`LeaveDuringLoad`. Open risks for the PC run: `QuickLoad` needs a
recent save (the scenario quicksaves first); a client script line after `leave-session` must use `[B]`, since the role is Solo until it joins again.

## Sweep 5 (2026-12-11, join/resync snapshot and DLC levels second pass, [IL])

(a) Join and resync snapshot.

| # | Finding | Status |
|---|---|---|
| S5-1 | A room the host has in blueprint edit is out of `WorldState.AllRooms` (BuildingLogic.cs:219) but still saved (`_editRoomBlueprintState.RoomBeingEdited`) and put back by the loading copy (PostConstruct -> `LeaveCurrentState(false)` :366-375). `HostNumber` walked `AllRooms` only, so `HostSync` pruned the room's and its items' NetIds: the joiner could not bind them (second resync) and the host's later EditRoom named a new NetId that clients already in the session lacked (failed replay, resync for all). | Fixed: `SyncedRooms` adds the edited room (SnapshotHeld.cs, Entities.CollectSynced). |
| S5-2 | A staff member on the host's cursor is saved with its `StaffPickedUpState` (Entity._components); the loading copy has no cursor for it, so it floated (frames and the drop replay skip carried staff). A new hire on the cursor (in `StaffMembers` from the pickup, not hired) stayed on the client as an extra staff member, and the host's HireStaff then made a second one. | Fixed: after the host's level loads, a client ends each pickup not already being let go with the game's `AbortPickup` (new hire destroyed, staff put back where picked up); unhired pickups are never numbered (`IsUnhiredPickup`). |
| S5-3 | The loading copy credits the blueprint refund (`FinanceManager.OnRoomCancelled`) of the host's open room edit. | Not a gap for the balance (HostState mirror); the client's finance history may show the refund line. Low, left. |
| S5-4 | Level script tree is `[DontSave]` and restarts on load (LevelScriptManager.cs:40-44, RestoreFromSave -> Initialise); `_expiredTasks` stops finished tasks repeating, but a plain BT `Wait` (TH20.BTA/Wait.cs, `UnityEngine.Random`, not saved) restarts from zero after a client reload. | Deferred: same as a vanilla reload; what follows such a wait is in the level script assets (not in the decompile). Spawns and objective ends are host-owned anyway. |
| S5-5 | Mod books after a resync: `ClientBind` -> `ResetLevelState` clears sim books, `pspawn` FollowupBook, `rpick`, `tdrop` pupils, pests (rebound by `LooseBind`), chstate timer; the awards hold is kept on purpose; letters and challenge notices are saved and keyed by content (`LetterKey`). `Bridge_WorkLife.Waiting` (an unsent slider drag) survives: it is the player's request, harmless. | Not gaps. |

(b) DLC levels, second pass.

| # | Finding | Status |
|---|---|---|
| S5-6 | Level script random named timers: `WaitNamed` IsRandom -> `TimerManager.CreateTimerRandom` -> `Timer` ctor rolls the length with `GlobalRandomInstance` (Timer.cs:40) and `Timer.Reset` re-rolls every loop with RerandomiseOnReset (:51). Each copy rolled its own lengths, so a script step repeated "every A to B days" ran at different times on host and clients and drifted further each loop. | Fixed: in a session the length is `SharedRoll.Next(name, previous length, min, max)` (src/Core/SharedRoll.cs, test `SharedRoll`), the same on every copy and continued from the saved length after a join (Sim/SimTimers.cs). Solo play unchanged. A non-looping random timer fires on its first tick in vanilla (the ctor never sets TimeRemaining): same on every copy. |
| S5-7 | Challenge types not referenced by the mod (`ChallengeBudget`, `ChallengeEco`, `ChallengeElectricity`, `ChallengeRivalItem`, `ChallengeObjective`) have no random rolls or spawns; their ends and scores follow the host's challenge decisions. `ChallengeGhosts` spawns through the hooked `SpawnRandomGhost`; BTA `PatientSpawn` through the gated `CharacterManager.SpawnPatient`; `ElectricBoltManager` uses `UnityEngine.Random` for visuals only. | Not gaps. |
| S6-1 | Edited-room `.AllRooms` sweep (room in blueprint edit is out of AllRooms on the editor copy only). Swapped to `GameBridge.SyncedRooms`: Snapshot RequiredDlc (host editing hid its DLC items from joiners), SimItems condition mirror (`alive` pruning dropped the edited room items and resent them after), SimTunnelTick (same pruning), training pupil lookup (client could keep the pupil in the room), cosmetic Raise and WhoCanUse (the select menu closes on Edit and the room cannot be picked, so mostly unreachable; only a customisation menu left open could hit it, now covered). Bot/ walks left alone (test tooling). | Fixed 0.14.6 |
| S7-1 | Held-state sweep of src/Mod (not Bot): staff/patient/item/room walkers vs held new hire, carried staff, moved item. Digest `people.staff` (HeldNewHire), `people.salaries`/`ReadEntities` (HeldNewHire skipped), `StaffJobsDigest` (IdOf, unnumbered), `CollectSynced` (IsUnhiredPickup), `StreamPatientCount`, outfit/exclusion walks (harmless), item counts/hash (held/heldFrom), snapshot (PutHeldItemBack). Carried existing staff: entity frames send its position on purpose (others see it move), own copy skips it (Entities.cs:356), host refuses its job changes (Actions.cs:943). Only residue: SimItems condition mirror `alive` set omits a moved item while held (one resend of that item after the drop). | Not gaps; no code change. |


## Sweep 6 (2026-12-11, held-object walks, money flows, client UI, [IL])

(a) Walks that miss a held object, after the `SyncedRooms` fix (S6-1). Checked every digest key, NetId numbering, mirror and decision walk
in `src/Mod/Bridge`: `world.rooms/items/hospital-items/itemhash/research` (DigestRooms: edited room added, moved item counted at its
`MoveOrigin`; `HeldItem` only returns `Existing` non-blueprint items, so a new item on the cursor is never hashed), `world.roomsettings`
(SyncedRooms), `people.staff/staffjobs/salaries` (host's held new hire skipped by `HeldNewHire` or by NetId 0), `people.patients`
(parked patients stay in `Patients`, dying ones skipped), `HostNumber` (run inside `PutHeldItemBack`, unhired pickups skipped), the entity
frames, the `icond` mirror (a held item is pruned and resent after the drop: harmless), patient routing (`!target.IsOpen` skips a room in
blueprint edit here), staff drops into a room under the host's blueprint (`RoomIdsOfArgs` pos lock, G13). No new instance found.

(b) Money. FinanceManager subscribers (decompile): LevelStatsDatabase (mstats mirror), ReputationTracker charges (rep mirror),
HospitalFailState/Metagame/menus on OnBalanceUpdated (host balance through the setter), SFX, advisor and hospital events (presentation),
StaffRecordManager.OnStaffPaid (per staff record, local), SubGoalEarnMoney (fixed below), MetagameSubGoalEarnMoney (the client's own career
goals, by design), RewardNotificationMenu. Every mod-side `CanAfford` in an apply path is host-only, so a lagging client balance never
refuses a replay. `IncomeMultiplier` setters: horde configs (chstate) and sandbox settings (join). `YearlyTargetsManager.SetActiveTarget` has
no caller in 1.30.0, so the yearly targets never pay. Left local (low): `Room.OnRevenueEarned` per-room revenue and the in-world +/- popups
come from the client's own charges (vending machine uses are local sim), not mirrored.

(c) Client UI.

| # | Finding | Status |
|---|---|---|
| S6-2 | Objective and staff challenge sub-goals count from each copy's own events (`SubGoalEarnMoney._earnedAmount` from OnMoneyEarned, which the client's ModifyBalance prefix still raises for local charges and vending; `SubGoalCureRate` history, `SubGoalCharacterUseItem`, `SubGoalMaintenanceJob`, `SubGoalDaysSinceLastDeath`...). The end is the host's, so a client's panel could show "Done" for long stretches while the host was short (or the reverse), and a hi-score objective's score differed. | Fixed: host sends each live objective's sub-goal counters ("sgoal", ObjKey + per sub-goal type and FieldBlob of the saved simple fields below LevelObjectiveSubGoal) every 2 s when changed; the client re-applies the last values every second and calls UpdateProgress (Sim/SimSubGoals.cs). Per-frame sub-goals (Attractiveness, ThermalComfort) stay local. |
| S6-3 | Patient diagnosis %, health, happiness, staff XP/energy/readiness ride on the entity frames; reputation and prestige (hospital level) on host state; research and training progress are capped below completion on clients until the host's decision; attractiveness is derived from the synced items. Room queue length and order stay per copy (by design, R7). | Not gaps. |

## Sweep 8 (2026-12-11, input paths that reach a hooked effect by another method, [IL])

Decompile read-only against 1.30.0: for each synced feature in FEATURES.md, every caller of the underlying state change checked against `hooks/hooks-1.30.0.txt`.

| # | Finding | Status |
|---|---|---|
| S8-1 | Items: delete key / right-click sell / SelectMenuRoomItem / SelectMenuResearch all raise `BuildEvents.OnCursorDeleteObject` (CursorSelect.cs:157, CursorRoomBuild.cs:331, SelectMenuRoomItem.cs:495), handled by the hooked `BuildEvents.CursorDeleteObject`. Pick up: hold, drag, select menu, research menu, ctrl-click copy all end in hooked `StartItemEdit` or `PlaceItem` (repeat-place loops inside `PlaceItem`). Rotate only exists on a held item. Repair/upgrade: single caller each (SelectMenuRoomItem.cs:504-521), no inspector or bulk version. | Not gaps. |
| S8-2 | Staff: fire (SelectMenuStaff.cs:208, InspectorDataStaff.cs:546) both hooked lambdas; promote (select menu, inspector, letter) all go through `ShowReadyForPromotionMessage` then `OnStaffPromote` (hooked); hire from either ribbon button (RibbonMenuHireState.cs:222, 537) is `OnStaffHire`, reject (234, 547) is hooked `RemoveApplicant`; every `SetSalary` caller (pay rise, review, satisfy, all +%) hits the hooked method; job toggle/row/column/alt-toggle all hooked; train start has one caller, cancel (inspector, select menu) is the hooked parameterless `CancelTraining`; outfit apply-to-all hooked. The resignation letters are display only. | Not gaps. |
| S8-3 | Rooms, money, policy: room delete (select menu, inspector, key, map) all end in hooked `DeleteRoomInternal`; open/close has two UI callers, both hooked; who-can-use, priority, extra staff, use type, era each have one setter path; price bulk buttons (all +/-, reset) call `PriceModifiers.SetModifier` per row (hooked); all six `HospitalPolicy` properties hooked; loans, campaigns (start, cancel from select menu and inspector), research assign/remove (menu, select menu, inspector), plots, every kudosh unlock (`Metagame.UnlockItem`) hooked. Patient: send home, send to treatment, queue move (4 UIs) hooked. Unhooked callers found are debug console commands, scenario/level start, dev plot editor, and AI. | Not gaps; no code change. |

## Sweep 9 (2026-12-11, two players acting on the same thing within one round trip)

Traced the host's second request (`Actions.cs` Apply: EditGuard, HostHoldGuard, ItemHoldGuard, then the per-kind checks) and what the requester's copy keeps. The host applies requests in order and replays each result to every copy, so the second request either lands on the first one's result or is refused.

| # | Finding | Status |
|---|---|---|
| S9-1 | Same item picked up, moved or sold by two players (host and client, or two clients): host pickup vs client hold (`HostPickupConflict`, `ApplyItemHold`), host sell/delete (`HostBlockedByLock` via `HoldConflict`), client sell/move (`ItemHoldGuard`), a replay that touches the item this copy holds (`ReleaseHeldFor`/`LetGoOfHeld`), a refused hold (`ItemHoldRefused`), a refused move (`OnActionRefused` puts the item back), a second sell ("unknown item", Actions.cs:690). The client never places or charges locally, so nothing is duplicated or charged twice. | Not a gap. |
| S9-2 | Fire/fire (`ApplyFire` refuses a leaving staff member, Actions.cs:745), hire/hire of one applicant (second is "unknown applicant"; the host's own held applicant is refused; the requester's row returns via `HireRefused`), fire vs drop/training (refused "gone", optimistic drop resyncs via `RestorePolicy`), promote/promote (second "not ready"), resign vs fire (no-op), job/salary on a staff member already leaving (applies on every copy, no divergence). | Not gaps. |
| S9-3 | Room vs room: delete/delete (second "unknown room"), delete vs edit/place item/open-close/cosmetic (`EditGuard` while a client holds the lock, "unknown room" after the delete), overlapping builds (`CheckRoomSite`, second refused), host and client entering the same room's editor (`TryAcquire`; the loser's edit is cancelled by `EditGuardPrefix`/`EditRefused`). One narrow case: a client whose lock request is still in flight when the host's native delete of that room replays is left in the editor of the deleted room; its accept is dropped ("edit-room dropped: room has no NetId", Intercepts.cs:157) and nothing reaches the host, so no copy differs. | Not a gap (cosmetic, left). |
| S9-4 | Money: loan take/take (second "loan offer not available"), repay/repay ("no such active loan"), take vs repay (applied in host order, both replayed), campaign start/start ("already running"), research assign/assign ("already researching"), plot buy/buy ("already bought"), upgrade/upgrade ("already upgrading"), repair/repair (idempotent, no charge), kudosh unlock twice (`KudoshRefusal` owned). Every charge is the host's after its own `CanAfford`. `SellPlot` has no guard but is only reachable from the dev plot editor (S8-3) and `Sell` is idempotent. | Not gaps. |
| S9-5 | Same slider/policy set by two players (price, policy, work-life, cosmetics, jobs): last write wins on the host; the replay stream is totally ordered, so every copy ends on the host's last value. A refused optimistic write is put back by `OptimisticChain` only if it is still the value this request set. | Not a gap. |

No mod code changed, so no version bump.

## Sweep 9b (gap thread; 2026-12-11, bug review of the sweep 5/6 code and 3-4 player cases, [IL])

(a) Sweep 5/6 code (SnapshotHeld.cs, Sim/SimTimers.cs, src/Core/SharedRoll.cs, Sim/SimSubGoals.cs and their call sites), checked against the decompile.

| # | Finding | Status |
|---|---|---|
| S9-1 | Sub-goal counters ("sgoal") that arrived before the client's own level script had added the objective were dropped (`FindObjective` null). The host sends only changes, so that client showed its own counts until the next change on the host. Objectives come from each copy's level script, so this is a timing race, not an edge case. | Fixed: the entry is kept for 30 s and looked up again by the 1 s tick (SimSubGoals.cs). |
| S9-2 | SharedRoll: input is the timer name (same string on every copy), the previous length as raw float bits (no formatting or culture), and min/max from the saved timer. The arithmetic is in double, then cast to float, the same on every x86-64 Mono. The first roll uses previous 0. A timer saved before the session started continues from its saved length. Not a gap. One quirk: a random timer that is removed and later created again under the same name gets the same first length every time (vanilla rolls a new one). That is the same on all copies, so it is harmless for sync. Left as is: mixing in the game day would bring back the per-copy drift. | Not a gap (low, documented). |
| S9-3 | sgoal re-apply vs the client's own increments: the 1 s re-apply puts back the host's values. Only events that happen on the client alone (vending, drinks) make the client's count run ahead between re-applies, so a bar can flick back by that much once a second. `_previouslyCompleted` (on ObjectiveSubGoal, not mirrored) can play the sub-goal-complete sound early on a client; its only listeners are SFXManager and a horde wave menu item (presentation). Writes skip objectives that are no longer Active. On 3-4 players the decision is a broadcast stream item, so every client gets it, and a late joiner starts from the snapshot's saved counters. | Not gaps (presentation). |
| S9-4 | Roles: `EndLoadedPickups` runs only when Role == Client, and only from the client's snapshot load (`_loadDone`). The host and solo never call `AbortPickup` from here. The SimTimers patches act only in a session, and the same way on host and client (by design). SubGoalTick branches on Host/Client. Every per-frame tick (SubGoalTick, AwardsHoldTick, HireExpiryTick, TrainingDrops) catches its exceptions. Resets: `_sgHost`/`_sgSent` go through SimReset (bind, new level, session end). | Not gaps. |

(b) 3-4 players.

| # | Finding | Status |
|---|---|---|
| S9-5 | **An item hold outlived a client's resync.** A client moving an item has a host-side hold (ItemHolds). A resync reloads that client (the cursor and the item on it are gone), and while it reloads the session refuses its requests, so no release could be sent. The host kept the hold for `MaxSeconds` (180 s). During that time every other player, and the host's own pickup, got "X is moving that item", and edits and deletes of that item's room were refused. Edit locks already had a release after a reload; item holds had none. | Fixed: the client remembers the item it asked the host to hold. `ResetLevelState` turns it into a release that EditTick sends 2 s later, unless this player has picked that item up again. If the host refuses the release (host away), it is retried up to 5 times. A release of an item this player no longer holds changes nothing (`ItemHolds.Release` checks the holder). Actions.cs, EditSync.cs, GameBridge.cs. |
| S9-6 | Join pause with several joiners: `JoinPauseBegin`/`End` are per peer (`PausedJoin`), so the game resumes only when the last joiner is in, and a joiner that drops mid-load ends only its own share. | Not a gap. New CoopFour test `TwoJoinsOnePause` (three joins loading at once, one drops, the last resumes exactly once). |
| S9-7 | Per-player state checked: ItemHolds and EditLocks are keyed by peer index and released per player on leave. Refusals go only to the requester (`ActionRefused` of its own pending request), so the hire-row mark is per client. When two clients hire the same applicant, the second is refused "unknown applicant", its row comes back, and then the applicant is gone with the first hire. Remote cursors and held labels are per player (`ShowCursors`). HostState has no per-player field. Decisions and confirmed actions are broadcast to every loading or active peer. The AwardsHold and LoadGuard are per copy. Two shots at one pest: the second is refused "that pest is gone" (the kill streak is the host's, shared by all players). TrainingCancel and a pupil drop from another client are ordered on the host's stream: a second cancel is refused "no course is running", and `tdrop` comes before the replay that caused it. | Not gaps. |

## Sweep 10: saving on every copy

| Id | Finding | Result |
|---|---|---|
| S10-1 | Client saves: every game save path goes through `App` (`AutoSave`/`QuickSave`/`Save`/`SaveMetagame`; `SaveSystem` has no other caller, SaveSystem.cs:504-535, App.cs:1081-1135) and each is skipped by `Bridge_AutoSave` ... `Bridge_SaveMetagame` (Intercepts.cs:1303-1331) while `SavesBlocked` (JoinFlow.cs:84: client role, join in progress, or the host's level/metagame still loaded after the session). So a client writes nothing mid-session (no half-applied or optimistic state, no mod data) and its own hospital is saved once, before the join (`SaveOwnGame`, JoinFlow.cs:297). Quit and save-and-quit (App.cs:1270, 1347) call the blocked saves, then quit normally. Host saves contain only vanilla data (no NetIds or mod books), so they load solo. | Not a gap. |
| S10-2 | Stalls: the standalone platform save is synchronous (StandaloneSave.cs:28; `AllowAsync` is only a flag), so no write thread runs behind the sim. Host autosave/quicksave/save-as announce `NoteHostSave` (LifecyclePatches.cs:12-49) so clients hold their clock for the stall (covered by the lifecycle sweep). | Not a gap. |
| S10-3 | Host autosave vs a join snapshot: both run on the main thread; `AutoSaveWithOverlay` yields one frame between the asset unload and the save (App.cs:1088-1094) but the save itself is one synchronous call, and `SaveSnapshot` redirects only inside its own call (`SnapshotRedirect` set/cleared in a try/finally, Snapshot.cs:41-44; matched by save name, Intercepts.cs:1339), so an autosave can never be redirected into the scratch file nor the snapshot into a slot. | Not a gap. |
| S10-4 | Quit paths: host Alt-F4 / Quit saves via `QuickSaveInstantly` (vanilla), then `CoopRunner.OnDestroy` stops the session (Bye, else clients see a dead link and keep the host's hospital paused and unsaved). Client quit: saves blocked, session stops the same way. Host quit to menu with save: lifecycle sweep. | Not a gap. |
| S10-5 | Two real PCs: slots and Steam cloud are per account/PC. The join scratch file is under `Application.temporaryCachePath/coop` (not cloud); two installs on one PC would share it, but that is not two-PC play. A sandbox join creates an empty `TwoPointCoop-join` folder in the client's sandbox saves (JoinFlow.cs:405) that is never removed (no settings file inside, so the sandbox menu most likely ignores it; not checked in game). | Recorded, low. |

## Sweep 11 (gap thread: performance of the gap-fix code)

Target: a large late-game hospital, about 2000 counted items, 150 staff, 250 patients, 40 rooms, host + 3 clients. CPU figures are on the build machine (Mono 6.8; the game's Mono is maybe 2-3 times slower); `mono bin/test.exe PerfBench` now also times the digest item hash at 2000 items. Nothing here could be run in the game ([IL]).

CPU per second (before this sweep):

| Code | Runs | Host | Client |
|---|---|---|---|
| Digest: `DigestHashes` + the counts walk (`world.itemhash/research`, `people.salaries`) | every digest, 1/s on the host and on each client (`OnDig`) | about 3 ms/s in one frame: 2000 item lines (6 string allocations each) and a sort, 1.7 ms (PerfBench); `SimItems.Counted` twice per item with an enum `ToString` each, 4000 x 0.27 us = 1.1 ms; `GetComponent<ResearchProjectComponent>` per counted item; 150 salary lines; about 0.5 MB/s of garbage | the same |
| `sgoal` (SimSubGoals) | host every 2 s, client every 1 s | a few objectives: FieldBlob encode with an uncached `GetField` per field, LINQ over the objective lists; well under 0.1 ms | FieldBlob.Apply (split/parse) per sub-goal, uncached `GetField`; well under 0.1 ms |
| `ttunnel` (SimTunnelTick) | host 1/s | 40 rooms, two `Refl.Get` per tunnel (uncached `GetField`); < 0.02 ms | none |
| `pspawn` retries (FollowupBook) | client 2/s while the book is not empty | none | one dictionary lookup per waiting entry, 2 small lists; < 0.01 ms |
| `icond` upgrade section | host every 10 s | +2000 `Ids.IdOf` and dictionary lookups, 0.2-0.4 ms per 10 s | per upgrade only |
| `rdy` frame prop | every entity tick (2/s) | 150 `Inv.S` strings per tick | compare per staff |
| SimTimers, SimPests, ClientLoadGuard, SnapshotHeld | events only (timer reset, click, load, snapshot) | nothing per frame (SimTimers keeps its FieldInfos) | the same |
| AwardsHold, HireRow expiry | every frame | none (client only) | one bool / count check unless holding |

Bytes per second per client added by the gap work:

| Field | Bytes |
|---|---|
| Digest keys `world.itemhash`, `world.research`, `world.plots` (one char per plot), `world.loans`, `people.salaries` | about 160 B per digest, so 160 B/s (the `dig` message goes from about 150 to about 310 B/s) |
| `sgoal` | only on change, at most every 2 s per objective: 100-250 B each; a money or cure counter changes all the time, so 0.1-0.4 KB/s with 3-5 live objectives and challenges |
| `rdy` | about 2 B per staff in a keyframe (150 staff every 30 s: 10 B/s); deltas only when readiness changes |
| `pspawn`, `ttunnel`, `pest`, `horde`, `rpick`, `tdrop`, `ispawn`, `icond` upgrades | per event: tens of bytes per arriving patient with a follow-up, era switch, pest, wave, reward or upgrade; under 20 B/s on average |

Total: about 0.3-0.6 KB/s per client on top of the 4.6 KB/s measured steady state, inside the 10 KB/s budget.

Changed (values unchanged; no protocol change):

- `DigestHashes` keeps each item's line between digests (`ItemLineCache` in src/Core/DigestLines.cs: keyed by the item object, checked against the definition key and the rounded half-tile x/z and degrees, so the text is what `DigestLines.Item` gives) and reuses its lists. `LineHasher` returns the last value when the lines are the same as last time in the same order (the walk order is stable), without sorting and hashing again; any change computes `DigestLines.Hash` as before. PerfBench at 2000 items: 1.66 ms per digest before, 0.22 ms unchanged, 0.81 ms with 5 items moved; equal hashes over 200 digests.
- `SimItems.Counted` keeps the definition part (clutter, price) per `RoomItemDefinition` (fields set only by deserialisation, RoomItemDefinition.cs:115/303/370); the learned spawned set is still asked every time, UGC definitions every time.
- `Refl.Field` (behind `Refl.Get/Set`) and `FieldBlob` keep found FieldInfos per type and name; a missing name is looked up again (Refl still throws; FieldBlob names in an Apply blob come from the network, so misses are not kept).
- Tests: `DigestLinesTest` checks the cached lines and hashes against the plain ones over 60 passes of moves, turns, float noise, definition swaps, items that come and go and a reversed walk; PerfBench `DigestHashing` checks the values and the time (budget 2 ms unchanged / 5 ms with moves per digest).

Left: `GetComponent<ResearchProjectComponent>` per counted item per digest (a component could be added later; not cached), the `rdy` strings (small), the 2 s `sgoal` resend of a counter that changes all the time (a slower rate would change what the client panel shows).

## Follow-up round (2026-12-11, [IL])

N9's host rolls are now decisions (`src/Mod/Bridge/Sim/SimHostRolls.cs`, game-free parts in `src/Core/HostRolls.cs`, tests in
`tests/HostRollsTest.cs`):
- Raccoon raids (`ChallengeRacoonAttack.AttackNextBin`): the client's own raid is blocked; the host sends the raided bin and its remaining
  list (`racoon`), which becomes the client's (`RaccoonBins.Merge`). The litter stays local clutter; the raid's end was already the host's (`chend`).
- Alien flashes (`AlienComponent.SetAlienAppearancePending`): blocked on clients; the host sends the patient and its next countdown (`alienfx`).
- Low-hygiene effects (`LowHygieneComponent.ChooseRandomStatusEffect`, `DisableStatusEffect`): the roll and the removal are the host's
  (`hyg` on/off); the component's Destroy still removes the effect on every copy. Hygiene itself stays per copy.
- Events for a character not on the client yet wait up to 60 s (`RollQueue`).
- Bot digest keys `racoons`, `aliens`, `hygiene` (coop-features). Not run in the game yet.

Also: coop-joinedge step (4) checks the sweep 9b fix in game (client holds an item, resyncs, the host moves it; `pick-up-item`,
`move-item`). The 4-player simulator passed 300 seeds (`COOP_FOUR_SEEDS=300`, 0 failures).

## Sweep 12 (gap thread: silent drift, test coverage)

Question: which player-set state has an action but no session digest key, so a replay that failed or never arrived leaves the copies
different with nothing to notice it? Found: user-given names (characters, rooms), staff rank and qualifications, marketing campaigns,
hospital policy. coop-features ran those actions but compared only counts. Added bot text keys `names`, `training`, `marketing`, `policy`
(`src/Mod/Bot/DigestPlayer.cs`) and a compare after each of those sections. Not added to the resync digest: training progress and
campaign time run per copy, so only state that changes by action is compared. Also new: `tools/scenario-lint.py` (unknown steps,
misspelt options, filtered barriers) in `tools/test.sh` and CI.

| S13-1 | Join during a host blueprint edit: `BRIDGE bind: host item #215 Item_Vomit_1 ... has no local match` (two resyncs). Vomit is sim clutter (G1) that a loading copy does not reliably keep for the edited room (BuildingLogic.cs:216-232 takes the room out of AllRooms and its items out of the world; the load path LeaveCurrentState :366-375 re-adds them). Fixed in 0.14.14: `CollectSynced` (Entities.cs) gives no NetId to non-persistent items (`SimItems.Persistent`) on host or client, so both lists stay symmetric; clutter is not mirrored by NetId anyway (digest, `icond` already skip it). After a cancel the host keeps its vomit and the client its own, after an accept the game moves or destroys items under the new footprint (RoomAlgorithms.MoveOverlappingItemsOutOfRoom :1191); either way each copy's sim handles it. |
| S13-2 | PC run 92: a client's hire-menu reject left the applicant in the client's pool; its next hire named it and the host refused ("unknown applicant h1.13"). Cause: host emitters guarded by `GameBridge.Active` are silent inside `Apply` (ApplyDepth > 0), and the RemoveApplicant postfix was one. Fixed in 0.14.20 (ApplyReject emits `applicant.remove` itself; bot digest key `applicants`). Sweep of the same class: other sim emitters use `SimGate.HostReports` (safe inside Apply). Open, unconfirmed: `Bridge_CreateNewChallenge` / `Bridge_ChallengePlay` (Intercepts.cs) and the AddApplicant seed capture use `Active`; harmless only if no client action's host Apply (ApplyPlotChallenge, ApplyChallengeResponse, ApplyHire) reaches them. Not changed blind: a client replays those actions itself, so a host decision there could double the challenge. |
| S13-3 | PC run 98 (coop-suite over `-Net bad-link`): one "out of sync" notice while the client moved a bench (`world.hospital-items` 2 vs 1, `world.itemhash` 31 vs 30). A client's MoveItem leaves its copy of the item off every floor plan until the host's replay, so the digest walk missed it for the round trip. Fixed in 0.14.22: in-flight moves count at their origin, like an item on the cursor. |

## Sweep 14 (2026-12-12, UI handlers vs hooks, sandbox menu in a level, [IL])

Cross-check of every button/toggle/confirm handler on SelectMenu*, Inspector*, Ribbon* (97 methods) and every letter answer on
Notification* (5) against `hooks/hooks-1.30.0.txt`: the unhooked ones are navigation, filters and refreshes, or reach a hooked setter
(`Room.SetHighPriorityJobs`, `Staff.SetSalary`, `OnStaffPromote`, `OnCursorSelectObject`, ...); the training-required letter only opens the
training menu.

| # | Finding | Status |
|---|---|---|
| S14-1 | A client could apply changed sandbox settings to the host's sandbox from the town map: `SandboxMenu.ApplyAndSaveSettings` saves the settings file into the player's own sandbox saves and `SandboxSettings.Apply(level, playingLevel: true)` (SandboxSettings.cs:119) changes illnesses, patient arrival rate, income multiplier, temperature, applicants config and unlocks on that copy only (the host's own change already resyncs everyone). | Fixed: `Guard_ClientSandboxApply` refuses it while saves are blocked and the menu edits the loaded sandbox (toast "Only the host can change this sandbox's settings"); editing another sandbox stays allowed. Core rule `LoadGuard.BlocksSandboxApply`, tested. |
| S14-2 | Open item from S13-2 (challenge creation inside a host Apply would skip the decision): the only callers of `CreateNewChallenge` are the console, the level-script action `ChallengeStart` (TH20.BTA, runs on the behaviour tree's update) and `ChallengeSchedule.Play` (timeline update). None runs inside an Apply. | Closed, no change. |
| S14-3 | Player docs were stale: KNOWN-ISSUES still listed award winners, the ping marker and pest shots as unsynced; FEATURES still called the awards ceremony local. All three are synced (awards: `AwardsHold`; ping: topic `ping`; pests: DlcAction op pest, passed in game on 0.14.30+). | Docs updated. |
| S14-4 | Sandbox settings changed mid-game by the host: applied live on the host and resynced to every client (`Life_SandboxApplied`, 1.5 s later). | Already handled. |

## Sweep 15 (2026-12-13, level-script popups after the 0.14.45 fix, [IL])

Follow-up to the PC finding fixed in 0.14.45 (a client that never closed the welcome popup stayed an objective behind the host).
`TH20.BTA.ShowMessage.ResponseDelegate` only sets `_messageDismissed`; `OnUpdate` returns Running until then when `_showImmediately`.

| # | Finding | Status |
|---|---|---|
| S15-1 | The reverse of the 0.14.45 bug: a client whose player closed its copy first ran its level script ahead of the host (objectives created early), for good if the host's player never closed theirs. | Fixed: a client's close is a request (ChallengeResponse stage `lsmsg`, permission None) and its script stays held; the host closes its copy, or does so when its script reaches it, and its `lsmsg` decision releases the client. A host already-closed key is ignored (race). Bot step `close-level-message`; coop-career part (0). |
| S15-2 | Nothing in the live digest compares level-script state, so an objective divergence is invisible outside a bot `expect-same-digest objectives`. | Fixed in sweep 17 (S17-1). Was open: objectives are created on each copy's own clock, so a plain key would flap; a key over objectives older than a few seconds, or a counter compared only at stream barriers, would catch lasting drift. |


## Sweep 16 (2026-12-16, untested paths that could break a run)

Question: which game paths that real players hit has no PC run ever exercised, so a crash, freeze or desync there would first show up
in someone's game? Sources: `docs/COVERAGE-MAP.md` (now also lists every host decision domain, the scenarios that force it and its
count in the `BRIDGE sim summary` lines of the PC logs; regenerate with `python3 tools/coverage-map.py --logs <pc-logs>/runs/*/Player-[AB].log`),
`src/Mod/Bot/Ops.cs` and the `pc-logs` branch (0.14.38 runs: suite, systems, events, pairs, random, soak, marathon, both links).
Ranked by how likely each is to break a real session. Each row is a to-do: the fix is a bot step or scenario that forces it, then a PC run.

| # | Untested path | Why it can break a run | What would test it | Status |
|---|---|---|---|---|
| T1 | Yearly review and year-end awards (`awards`, `AwardsHold`) | `Ops.PrepareForUnattended` sets `AllowYearlyReview=false` for every bot run, so the review popup that `AwardsHold` holds on a client until the host's results arrive has never opened in a test. Every real session hits it once a game year: a hold that never releases freezes the client's popup; a wrong result gives the client a different award payout (balance digest, resync). No `awards` decision appears in any sim summary. | Bot option to leave the yearly review on (e.g. `unattended review=on`), a `close-yearly-review` step on both copies, and a scenario that crosses a year end at speed 3 (marathon tail or a `set-date` jump), then `expect-same-digest`. | Test added: coop-gaps (`unattended review=on`, `set-date`, `close-yearly-review`). Not yet run on the PC. |
| T2 | Bankruptcy and foreclosure | `DisableBankruptcyFailure=true` in every bot run. The co-op foreclosure path (`LifecyclePatches`: bankruptcy follows the host; `ClientLoadGuard` refuses the client's own map-close reload; `KeepSolo` and `JoinFlow` bankrupt checks) is [IL] only. A real host that goes broke ends the level: the client must follow, not reload alone or hang. | Scenario with bankruptcy left on, `set-money` below `FailStateBalanceGameOver`, wait for the foreclosure letter, expect both copies to leave the level together (or the client to show the host-ended notice). | Test added: coop-gaps, last section (`unattended bankrupt=on`, `set-money`, `answer-message 1`). Not yet run on the PC. |
| T3 | Machine explosions, wrecks and item fires (`iexpl`, `iwreck`, `ifire`) | Never decided in any run: every scenario repairs or never wears machines down far enough. An explosion removes an item (NetId), can kill or injure people nearby and leaves a wreck; a client that misses or doubles it loses item and patient sync. | `[host] break-item <item> explode` (maintenance to 0, then the game's own breakdown), and a fire if the base game can start one, then digests. | Test added: coop-gaps (`break-item any level=100`). Not yet run on the PC. |
| T4 | Course completion and trainee drops (`squal`, `tdrop`) | Clients hold a trainee's points just under the total until the host's `squal`; neither domain has ever been decided in a run (courses never finish in the scenarios). If `squal` is lost the client's trainee never leaves the training room. | `train-staff` with the shortest course and a `wait-until` the qualification, both copies; a fire or move of a trainee mid-course for `tdrop`. | Tests added: coop-gaps `finish-training` ("squal") and, before it, `train-drop` ("tdrop"): a second trainee desk (`place-item trainee-desk in=Training`), a full course (`train-staff trainees=2`), then one desk sold. Not yet run on the PC. |
| T5 | Research completion and random research rewards (`research`, `rpick`) | `AssignResearch` is covered, a project finishing is not; `rpick` (an objective reward without a project) never ran. A client putting points on another project diverges research and unlocks. | `research` with a cheap project and a wait until it completes; an objective whose reward is research points. | Tests added: coop-gaps `finish-research` ("research", text key `research-done`) after `research-reward` on every copy, which gives the project a reward of research points for a random project ("rpick"). Not yet run on the PC. |
| T6 | Career stars and level completion (`star`) | coop-career never reaches a star. Awarding a star opens popups and can unlock the next level on the host's career; the client must not run its own. | A career scenario that seeds the 1-star objectives as met (or a bot `award-star` via the game's own path) on a co-op level. | Test added: coop-career (`award-star index=0`, text key `stars`). Calls Metagame.AwardStar directly, so the level script's own star popups are not covered. |
| T7 | Tutorial and advisor popups | `DisableTutorialMessages=true` in every bot run. New players get advisor messages that super-pause the game (the class of bug fixed for level messages in 0.14.45, "lsmsg"). | One career-level run with tutorials on and the existing close steps. | Test added: coop-gaps runs with `unattended tutorials=on`. A sandbox may show few tutorials; a career run with tutorials on is still to do. |
| T8 | Patient deaths on the host (`pdeath`) | No `pdeath` decision in any run. In coop-marathon the client blocked three local deaths of infected patients that the host never had; they were parked until the host's despawn (the designed fallback), so this is the only path deaths take today. | A forced death (patient health to 0 on the host), then `expect-same-digest outcomes`. | Test added: coop-gaps (`kill-patient`, digest key `outcomes`). Not yet run on the PC. |
| T9 | Auto-promotion (`autopromote`) | Never decided; the policy is off in every scenario. | `policy` with auto-promotion on and a staff member at the XP threshold (`ready-promotion`). | Test added: coop-gaps (`policy StaffPromotion 1`, `auto-promote`; skips if no staff member is fully trained). Not yet run on the PC. |
| T10 | Raccoon attacks (`racoon`) | coop-events forces `start-challenge type=RacoonAttack`, but the sandbox has no such config so the step skips; never decided. | A level that has the challenge (career scan list) or a seeded config. | Test added: coop-events now places the bins raccoons raid (`place-item racoon-bin`) before the attack and makes a raid due at once (`racoon-raid`). The earlier note was wrong: the attack does start in a sandbox, but with no bins it ended at once without a raid. Not yet run on the PC. |
| T11 | Dead code: `qualify` | `ApplyQualifyDecision` (StaffManagement.cs) handles a domain nothing emits; course completion is `squal`. | Remove it, or wire it if it was meant to replace `squal`. | Fixed: `qualify` and `ApplyQualifyDecision` removed. |
| T12 | DLC-only paths: `alienfx`, `ttunnel`, `ambpat`, RoboJanitor, era room settings, electricity | The PC test copies have no DLC installed, so these can never run there. They are [IL] plus simulator only; a player with the DLC is the first to run them. | Needs a copy with the DLC; until then call it out in `docs/players/KNOWN-ISSUES.md`. | Test added: coop-dlc (`elec`, `tunnel-switch`, `room-setting ... era.*`, `alien-flash`, ambulance emergency). Each DLC step skips without the DLC, so on the PC only the electricity panel runs (its EcoCity challenge needs no DLC). The rest waits for copies with the DLC. Still open: RoboJanitor and ambulance dispatch (no bot step, and they need DLC). |

Coverage after the tests were added: every host decision domain in `docs/COVERAGE-MAP.md` is now forced by a scenario. alienfx and ttunnel are forced by coop-dlc, but only on copies that have the DLC.

Already tracked elsewhere and not repeated here: Steam between two real accounts, the update check, `PatientOrder.requeue` (coverage map).

## Sweep 17 (2026-12-18, state the live digest never compared, [IL] + Core tests)

Question: what state must match on every copy but is in no live digest key, so a lasting difference is never resynced? Keys before:
world.rooms/items/hospital-items/itemhash/research/plots/loans/roomsettings/electricity, people.staff/staffjobs/patients/salaries.

| # | Finding | Status |
|---|---|---|
| S17-1 | Level objectives (S15-2): each copy's level script creates them on its own clock, so they were left out, and a client left an objective behind (PC coop-career 906, 0.14.45) drifted with no resync. | Fixed: new "slow.*" digest keys (Core `SlowKeys`, `SessionOptions.SlowKeySeconds` = 30): the client counts a difference only once it has lasted 30 s without a match; a key that differed that long before a load and again for 30 s after it is muted for the session and reported once ("still differs after a resync"). `slow.objectives` = live objectives and staff challenges by type and sub-goal types (sorted, no progress). Core test `SlowKeysInSession`; bot `drift-objective` + `wait-resync`, coop-career part (5). |
| S17-2 | Finished qualifications per staff member were in no key (courses end by the host's `squal`, hires bring theirs). | Fixed: `slow.quals` (complete qualifications by staff NetId; courses in progress, leaving staff and the held hire left out). |
| S17-3 | Left out on purpose, unchanged: policies, prices, cosmetics (optimistic), balance, day, stats, marketing campaigns (end on each copy's clock), kudosh (host state, compared by the bot). | No change. |

## Sweep 18 (2026-12-20, item and staff paths outside the definition registry, [IL] + Core tests)

| # | Finding | Status |
|---|---|---|
| S18-1 | Workshop items (`RoomItemDefinitionUGC`, not a `RoomItemDefinition`) went straight past `Bridge_PlaceItem` (its `def == null` early return): placed or moved natively with no action on either role. A host's item existed only on the host until a resync; a client's only on that client until a resync removed it. | Fixed: refused in a session on every copy with the toast `LoadGuard.NoWorkshopItems` (rule `LoadGuard.BlocksWorkshopItem`, LoadGuardTest). Not PC-testable (test copies have no workshop items). |
| S18-2 | `ApplyStaffDrop` refused only fired staff; a drop on a resigned staff member (the host's resignation decision arriving while the client carried them) teleported and interrupted the walk out. | Fixed: `IsLeaving` with the shared "already leaving" text (no restore on the optimistic client). |
| S18-3 | Room blueprints from workshop room templates can carry workshop items; `RoomPlan.Capture` skips them, so the host's room has items the clients' does not. | Open: refusing the accept needs an in-game check of the blueprint state (PC testing is paused). Rare: workshop room templates only. |
| S18-4 | `PatientOrder.requeue` (drag a patient onto another room's queue) was the last patient order no scenario ran. | Test added: `patient-order requeue` (GameBridge.RequestPatientOrder, the UI's native move + `RaiseIfMoved`), coop-events after a second GP's office. Not yet run on the PC. |
| S18-5 | FEATURES.md still listed XP/readiness as partial and resignations as in progress. | Fixed: both rows now say what the code does (`SimPromotion.cs` "rdy", `autopromote`; staff challenges, `StaffResign`). |

## Sweep 19 (2026-12-20, menus outside sweep 14, hotkeys, level challenges, coverage gaps, [IL])

Checked with no new finding: the 138 button/toggle handlers on the other `*Menu*` classes (StaffMenu pay-all and satisfy-pay go through
the hooked `Staff.SetSalary`; prices through `PriceModifiers.SetModifier`; objective dismiss is `Bridge_ObjectiveDismiss`; foundation
rename and collaborative research are the player's own metagame; collaborative and online challenge objectives live outside
`ActiveObjectives`, so `slow.objectives` does not see them); every delete hotkey path ends in the hooked `BuildEvents.CursorDeleteObject`;
earthquake damage is mirrored item condition and its debris is local clutter.

| # | Finding | Status |
|---|---|---|
| S19-1 | Ward use-type settings (RoomSetting diag/treat) ran only without a race or refusal, and coop-races was not counted as a race scenario by the coverage map. | Test added: coop-races ward contest (client and host set diag at once) and race (client's treat change in flight while the host sells the ward). `tools/coverage-map.py` counts coop-races as a race scenario. Not yet run on the PC. |

## Core ordering (2026-12-31, batch 28a, Core tests)

| # | Finding | Status |
|---|---|---|
| O-1 | A decision the host made while applying an action (a client's request or its own) went out before that action: `HostApplyAndBroadcast` numbered the action after `IGameBridge.Apply` returned, while `Decide` sent at once. A client handler needing the action's state (Museum tempexhibit.end after an offer choice, objects the action made) could miss it. | Fixed in `CoopSession.Host.cs`: entries made inside an apply are held and numbered right after the action (also for a refused or throwing apply; nested applies stay behind the outer one). `SessionOptions.DecisionsBeforeAction` keeps listed domains ahead (Hospital: `roomid`). Test: CoopSession `DecisionsAfterTheirAction`. |

### What is left needs the PC

Cloud review after sweeps 17 to 19 has nothing further to fix without a game. These wait for PC testing (all scenarios and steps exist):
- Sweep 17: coop-career part (5) (`drift-objective`, one `slow.objectives` resync) and watching all runs for unplanned `slow.*` lines.
- Sweep 18: `patient-order requeue` (coop-events), the resigned-staff drop refusal (raced only by chance in random runs).
- Sweep 19: the coop-races ward contest and race.
- S18-3: workshop room templates with workshop items (needs a workshop item on the test copies, and an in-game check of refusing the blueprint accept).
- DLC-only paths (T12): need copies with the DLC.

## Sweep 20 (2026-12-31, failure and reconnect paths, Core tests)

Silent deaths and odd timings around a level change, the join and a resync, found with failing simulator tests (`tests/InternetTest.cs`, `tests/LifecycleTest.cs`). Every row's test failed before the fix.

| # | Finding | Status |
|---|---|---|
| S20-R1 | A client waited forever for a host that died while away (level change, menu): its silence timer reset while away, it stopped its heartbeat, and the host sent nothing while away. | Fixed: the host repeats "away" every 2 s, the client keeps its 1 Hz heartbeat and applies the long limit (BusySilenceSeconds, 300 s) while away. Test `HostDiesAway`. |
| S20-R2 | A client never gave up in the handshake or the save transfer (timer reset whenever not Active). | Fixed: the silence limit applies in the handshake and while loading until SaveEnd (own game loading after that is free). A joiner is told "busy" before the host's join save, so a long save still waits. Tests `HostSilentInHandshake`, `HostSilentMidTransfer`; `NoFalseSilence` still passes. |
| S20-R3 | A client that died while the host was away held everyone paused for LoadTimeout (120 s) after the new level. | Fixed: the host counts silence of active players while away (they heartbeat), so it drops them before the load. Test `ClientDiesWhileHostAway`. |
| S20-R4 | A resync asked during the join load (ClientBind before done) was taken by the host as a broken save: an immediate second save and NoPack for that peer. | Fixed client-side: kept and sent after Ready (the host's MinResyncSeconds retry then serves it). Test `ResyncDuringJoinLoad`. |
| S20-R5 | A host action or decision during a same-level away was dropped while the stream number advanced: gap, then resync. | Fixed: stream messages are kept while away (cap 5000), sent after "back", discarded for a new level. Test `SameLevelStream`. |
| S20-R6 | Waiting for its new level's save, the host paused and resumed on every retry. | Fixed: a level change keeps the join pause while the peer waits for the save; OnReady/DropPeer end it. Test `SaveWaitPausesOnce`. |
| S20-R7 | A resync refused only by MinResyncSeconds was logged as "the host's save is not ready yet". | Fixed: the log says it waits for the rate limit. Checked in `ResyncDuringJoinLoad`. |
| S20-S1 | Host: a refused new BuildRoom (plan.Build returned null) left its `new Room` alive with no floor plan; it stays subscribed to the level's events and threw at later machine fires. [IL] | Fixed: ApplyBuildRoom discards it (`DiscardPlan(null, room)`). PC: any refused build in coop-races. |
| S20-S2 | Client: a staff drop, an item found by position, a hire's drop and a "roomid" announcement on a plot still building on this copy found no room (only BuildRoom finished bought plots first). [IL] | Fixed: `RoomAtAfterPlots` finishes bought plots and looks again. PC: coop-random-long. |
| S20-S3 | Host: a show-immediately level message shown a second time under the same key was "closed already", so a client's close of it was swallowed and the client's script stayed held. [IL] | Fixed: the host forgets a closed key when the message shows again. Not on the PC yet (no level found that repeats one). |
| S20-S4 | Client: slow keys muted (or suspect) in one level stayed muted for the whole session. | Fixed: `SlowKeys.NewLevel` on a level change. Core test in `SlowKeysInSession`. |

Not yet run on the PC: coop-lifecycle (level change, quickload, kill-link reconnect) covers these paths.

## Sweep 21 (2026-12-31, state that outlives a session, [IL])

| # | Finding | Status |
|---|---|---|
| S21-L1 | Client: a level message closed here and held for the host's "lsmsg" decision stayed held after the session ended, so a player going on alone had the level script stuck. | Fixed: EndSession answers it (`EndSessionLeftovers`). |
| S21-L2 | Client: the host's patients parked here (hidden, frozen) stayed in the character manager after the session ended. | Fixed: released at EndSession while the host's hospital stays loaded. |
| S21-L3 | Host: `SimItems.Capturing` stayed on for the whole process if SwitchToWreckage threw, so sim-spawned definitions were never learned again. | Fixed: a Finalizer clears it. |
| S21-L4 | NetIds, the numbered level, the lsmsg level and the clock lead kept the old level alive after EndSession. | Fixed: cleared at EndSession. `_dhLines` and `_occ` left (small). |
| S21-L5 | Client: the host's sim-spawned item set carried over to the next host joined in the same game process. | Fixed: forgotten at EndSession. |
| S21-L7 | `Bridge_SimTreated.AllowDeath` kept a Patient if Treated threw. | Fixed: a Finalizer clears it. |
## Sweep 21 fuzz (Dec 31)

Malformed or hostile input from a peer (buggy or modded player, truncated packet, other mod version). New suite `WireFuzz` (`tests/WireFuzzTest.cs`, fixed seeds 2101-2107): 40,000 mutated real messages into `Protocol.Decode` / `DecodeSaveChunkView` (only data errors, no hang, no kept memory), length/count/varint bombs, 20,000 garbage field sets into the Wire readers, zip bomb and broken deflated saves into `Squeeze.Unpack`, a welcomed raw client sending hostile messages, a resync loop, join churn, and 6,000 broken host messages into a client. Already sound: framing (TCP and P2P lengths capped at 1 MB), SafeReader, varints, chunk view, Unpack size limit, names/chat/cursor cleaning, request replays (answer cache), Ack/seq numbers.

| # | Finding | Status |
|---|---|---|
| S21-F1 | An action request whose `blob` was not base64 threw FormatException in `Wire.ReadAction`: caught by the frame guard, but logged as a stack trace and never answered (the client waited for its timeout). | Fixed: `Wire.TryFromB64`; `ReadAction` returns null, the host answers "unknown action". |
| S21-F2 | A player's `Bye` text went into the host's log raw: up to 1 MB, line breaks (forged log lines), markup. | Fixed: cleaned and cut to 120 characters (`PlayerNames.Clean`). |
| S21-F3 | A loading client answering every save with Resync ("my save was broken") made the host save its game again at once each time, outside the resync limit (seconds of stall per save in a big hospital, for everyone). | Fixed: at most 3 broken saves in a row (reset on Ready); the 4th drops the player with "it reported 4 broken saves in a row". One broken save is still resent at once. |
| S21-F4 | Dropped players stayed in the host's `_peers` (with their answer caches, up to 2048 each) forever: join churn under new names grew it without end; `NameOfPlayer` returned the first (possibly departed) holder of an index. | Fixed: `PruneDropped` keeps only the newest dropped peer per index (above 2 x MaxPlayers entries), answer caches cleared on drop, `_droppedAt` pruned to kept slots, `NameOfPlayer` takes the newest holder. |
| S21-F5 | Client: a game that threw synchronously in `LoadSnapshot` on a broken save left the client in Loading until the host's 120 s load limit. | Fixed: treated as a failed load (Bye "load failed", closed with a clear reason); not if the load had already answered. |
| S21-O1 | TCP receive queue is not capped per connection: over a fast LAN a peer could queue many 1 MB messages while the host's frame is held by a long save (the flood limit drops it on the next frame). | Open (low): a cap must not hit a client's legitimate 512 MB save stream. |
## Sweep 21 tests (Dec 31): checks that could pass without proving anything

| # | Finding | Status |
|---|---|---|
| S21-T1 | A digest that threw reads "error: X" (`Digest.TryGetText`); two equal errors compared equal, so expect-same-digest passed on a broken key. | Fixed: `Digest.IsError`; `Sync.SameDigest` counts an error on either side as a difference (retried until the step times out). |
| S21-T2 | answer-message passed when answering threw ("? Exception") or found no message object (null). | Fixed: both fail (`GapOps.AnswerMessage`). |
| S21-T3 | random-actions failed only when a sub-step threw. | Fixed: also fails when no pick passed (refusals count as passes) or when fail+timeout+bad > n/2; timeouts get their own tally "timeout" (were "skip"). |
| S21-T4 | Host manual-resync passed after 30 s without seeing a reload or any resync. | Fixed: the host needs `CoopSession.Resyncs` to rise (it waits until its timeout otherwise). The 30 s "reload never started" timer also counted from the step start, not the request (`Get<double>` of a float). |
| S21-T5 | coop-two, coop-three, coop-client-actions and coop-ux had no expect-no-resync, so an automatic resync could heal a desync before expect-same-digest. | Fixed: added at the end (coop-ux: before its manual resyncs). |
| S21-T6 | Any number of skips counts as a pass, with no overview. | Kept (role skips are normal); the AUTOTEST DONE line appends "(N skipped)", collect-results.ps1 prints "scenario X on <copy>: N skipped". |
| S21-T7 | Nothing flagged an action with no check after it. | scenario-lint.py warns (never fails) on an action line with no expect*/include before the next `section end` or EOF. No current scenario warns. |

Not yet run on the PC.
## Sweep 21 PC objectives (2026-12-31, runs 260 coop-events and 263 random-long bad link, 0.14.67)

Three unplanned resyncs, all `slow.objectives`, and one bot FAIL.

| # | Finding | Status |
|---|---|---|
| S21-P1 | coop-events #166-174 (host 5, client 4): four `Challenge_VIP_Inspector` live at once (forced starts) all had the key `cChallenge_VIP_Inspector`. The host's ends, VIP numbering and answers for one went to whichever the client found first: the client ended other visits, bound host VIPs 198 and 199 to one visitor (198 then "missing=1"; the host had really spawned two VIPs, one per visit) and kept a different set live. | Fixed: a challenge started while another of its config is live gets a host tag `coop#<k>` in its `UniqueReference` (saved, so a resync keeps it), sent with the `challenge` decision (config and sched); its key is `c<config>#n<k>`. `FindObjective` falls back to the config both ways when only one is live (a copy that lacks a tag). [IL] |
| S21-P2 | random-long #962 (client 3, host 2): resignation threats (`StaffChallengeResignation`) were made by each copy's own `WorkLifeBalanceManager.UpdateResignations` (its own clock and happiness order) and started when that copy's warning letter went. The client's threat for doctor 168 ran ahead (its Failed blocked 5 times) while the host's had not started; the host's Failed came after the resync. | Fixed: host-owned `rthreat` decision ("new": staff, definition; "start": staff). Clients block `UpdateResignations` and the threat's own `Objective.Start`; "start" removes the client's warning letter (which starts it) or calls `Start`. Hooks added to `hooks-1.30.0.txt`. [IL] |
| S21-P3 | random-long #1238 (host 3, client 2). "objective s294/s311 is not active here" is benign: the host's intro decline (ChallengeResponse) is replayed first and abandons and removes the client's staff challenge, then the host's `objective` decision finds nothing (the order PR 343 makes general). The objective the host had alone could not be named from the logs; most likely a resignation threat started on the host only (S21-P2). | Probably fixed by S21-P2. Logging added: on a `slow.objectives` mismatch both copies log every objective with key and state ("BRIDGE diff detail (...) objectives"); staff challenges log on send and apply. Next run: compare the two detail lines if it recurs. |
| S21-P4 | coop-events FAIL 126 `[client] patient-order queue`: no patient queued behind another for 60 s. Test setup: the failed special-patient wave's patients had just been removed (7 VIP patients destroyed), the hospital was near empty, and the next arrivals (a horde wave) came at 58 s. No mod fault seen. | Scenario waits 150 s; the step's failure now says how many patients were leaving, first in a queue, in no queue or without a NetId. |

Next PC run: coop-events (VIP section: no "missing=1" after the second VIP, no slow.objectives desync; look for "is cChallenge_VIP_Inspector#n" lines), random-long on the bad link (look for "resignation threat ... (sent)"/"(host)" pairs and no `slow.objectives` desync; if one recurs, diff the two "diff detail ... objectives" lines).

## Co-op window review (2026-12-31, two independent reviews of the merged UI code)

17 findings and 10 per-frame costs, by tracing the code; fixed in the same PR except where noted. Hospital: window taller than 720p, second reload after a restore, Unity Mod Manager's
panel overwritten, banner over the chat and badge, markers tiny at 4K, key repeats, keyboard focus left behind. Museum: Steam join to the previous friend, second reload, game keys
held twice, Esc and Close reaching the game, typed settings lost, overlay off for good after 4 errors. Left: typing in Museum looks up about 65 keys a frame while IMGUI sends none.
In-game proof still needed: `expect-ui parts|players|look|editing|waiting` (smoke-solo, coop-ux, Museum smoke-solo and coop-two).

## Sweep 22 (2026-12-31, locale, [IL])

| # | Finding | Status |
|---|---|---|
| S22-L1 | `world.roomsettings` appended -1 with the PC's culture; Mono writes U+2212 for the minus in sv, nb, fi and others, so a host and client in different locales never matched and resynced over and over. | Fixed: `Inv.S`. Also staff ranks and the electricity digest (not negative today). |
## Sweep 22 threads (2026-12-31, TCP transport, UPnP, log)

Review of the background threads in `src/Core/Net/Transport.cs`, `src/Core/Net/Upnp.cs` and `src/Mod/Log.cs`. Tests: new suite `Transport` (tests/TransportTest.cs) and two cases in `Upnp`. Game-free only; not yet run on the PC.

| # | Finding | Status |
|---|---|---|
| S22-N1 | `ReceiveLoop` caught only IOException/ObjectDisposedException/SocketException: an InvalidOperationException (GetStream on a client closed by a failed send) escaped a background thread, which kills Mono (the game). | Fixed: a last `catch (Exception)` in the receive and send loops closes the connection and queues an Error event with the reason. Test calls both loops with an unconnected client. |
| S22-N2 | `Adopt` checked `_disposed` before inserting into `_conns`; a Dispose in between missed the new connection (its send loop then closed it, but a Connected event was still announced). | Fixed: re-check after the insert and close silently. Test (`TestAdoptHook` disposes the host mid-Adopt): no Connected event, peer sees the close. |
| S22-N3 | An exception in `Adopt` on the accept thread (NoDelay on a reset socket) leaked the accepted TcpClient. | Fixed: AcceptLoop closes it. Test: hook throws, peer sees the close, host keeps accepting. |
| S22-N4 | UPnP renewal `Add` could race Dispose's `Remove` (Remove finished first: port forwarded until the lease ended, up to an hour); Remove could also run twice. | Fixed: SOAP Add/Remove under one lock, Add refuses once disposed, Remove only if mapped and at most once; Run removes when it sees `_disposed` after an Add. Tests: fake router with a slow Add (threaded), dispose during the first Add and during a renewal: last finished call is the one Delete. |
| S22-N5 | UPnP logs via `Log.Write` from its thread: the file write was locked, but `Time.frameCount` and UMM's logger are main-thread only. | Fixed: `Log` records the main thread in `Init`; off-thread lines still go to probe.log at once (frame -1) and are queued for UMM, handed over by the next main-thread Write or `Log.Flush()` at the top of `CoopRunner.Update`. |
| S22-N6 | No receive backpressure: a game slower than the link (frame hitch during a save stream of up to 512 MB) let the event queue grow without bound. | Fixed: per-connection `Queued` bytes (Interlocked, up on enqueue of Data, down in TryDequeue); over `HighWaterBytes` (32 MB) the receive thread stops reading and waits on a ManualResetEvent in 100 ms steps (rechecking Closed/_disposed; Close sets it) until below `LowWaterBytes` (16 MB). Overshoot is at most one message (1 MB). Tests: 30 MB through a 2 MB cap to a slow consumer, all in order, peak under cap + 1 MB; close and dispose during a stall end the receive thread within ms. |
## Sweep 22 time (2026-12-31)

Review of the clock, freeze and speed paths. A day is 4 game seconds (GameAlgorithmsConfig.SecondsPerDay).

| # | Finding | Status |
|---|---|---|
| S22-C1 | HIGH. `HostFrozenWatchdog` cleared `HostFrozen` after 3 s without a HostState. With the host in its pause-time menu and the link quiet 3-30 s (`-Net bad-link`, under the 30 s silence limit) the client ran alone and got days ahead; the next HostState planned a Jump (lead > 1.5 days) and wrote the date back, so TimelineManager crossed those midnights again: day logic, month end (stats, salaries) and `OnYearCompleted` (awards) twice on the client. | Fixed: within a live session only the host's `frozen` flag clears it (EndSession clears it; last resort 300 s of silence, `CoopSession.BusySilenceSeconds`, logged). `ClockSync.Plan` never goes back across a midnight: ahead up to 120 days holds the calendar (Bridge_ClockHold), beyond that holds and asks for a resync (`HoldAndResync`, every 30 s at most); Jump is forward only. The no-totals fallback (`ClockSync.FallbackJump`) writes the host's date only when it is later or the same day. Test `ClockFrozenHostSlowLink` replays the case with TimelineManager's loop: midnights/month/year ends match the host's. [IL] |
| S22-C2 | ClockSync tests used 60 s days; at the game's 4 s the fixed 2 s same-day tolerance is half a day. | Tests at spd 4 added (same day, midnight both ways, a week ahead, 200 days ahead, 300 behind, fallback). Tolerance is now `min(2 s, half a day)` (`ClockSync.Tolerance`): not tighter, since a HostState is up to ~0.5 s real old (1 game s at 2x, 2 at the bot's 4x) and nothing fires inside a day. |
| S22-C3 | Host `ApplySpeed` took any index from a client (dev speeds up to 64x via `IncreaseTimeScale(useDevSpeeds)` / the index setter). | Fixed: `SpeedRule.Allowed` limits a client (player != 0) to `GameTime.ReleaseMaxTimeScaleIndex` (2 = 2x) or the host's current index (the bot fast-forwards the host at index 3; a client's unpause may carry it back); logged when limited. No scenario has a client ask above 2 except `coop-systems` (expects refused by permissions). |

Not yet run on the PC. Next run: coop-client-actions, coop-systems, coop-lifecycle and random-long on `-Net bad-link`: no "BRIDGE host frozen flag cleared" during play, no date written back (no day count going down in client digests), "holding its calendar" after a host menu then catching up, no "resync wanted: clock" in normal runs.

## Sweep 23 regressions and long-session growth (2026-12-31)

| # | Finding | Status |
|---|---|---|
| S23-R1 | `FindObjective` config fallback worked both ways: the host's plain `c<cfg>` matched a client challenge tagged `c<cfg>#n<k>` (another visit), bringing back S21-P1. | Fixed: a plain host key never falls back onto a candidate with a host instance tag (`#n<digits>`, `HostTagged`); emergency suffixes and tagged host keys still fall back. |
| S23-R2 | Host removing a key from `_lsmsgClosed` on a new showing let a client's in-flight close of the first showing close the second. | Fixed: the host numbers its closes per key and sends the number in the `lsmsg` decision (trailing int); the client sends the last number it saw (`seen`) with its close; `seen < host closes` = a close of an earlier showing, ignored and logged. No `seen` (none received yet) is taken as before. Both tables clear with the level. |
| S23-R3 | `HostFrozen` cleared only by a host state or 300 s silence, but host states are not applied while the host is away or a snapshot is coming: a host frozen in a menu that quit/loaded left the client at timeScale 0. | Fixed: `ClearHostFrozen` on the client's "away" and "reload" lifecycle events (LifecycleClient), also used by EndSession. |
| S23-R4 | `ClockLead` survived a resync/level load. | Fixed: reset in `ResetLevelState` (snapshot bind, replaced level, session end). |
| S23-G1 | Staff (and other non-patient character) NetIds were never released. | Fixed: `PruneIdsTick` every 30 s (host and client, from MainScript.Update): forgets characters with `HasBeenDestroyed()` seen destroyed on two passes in a row; never parked patients or staff a live staff challenge/resignation threat names (their keys carry the id). |
| S23-G2 | `Sim.ChallengeKeys` kept every finished challenge. | Fixed: dropped in the FinishChallenge postfix once finished/complete (not on a client's blocked per-frame call); finished challenges are not re-cached (key recomputed identically from config + saved tag, so late host decisions still resolve). |
| S23-G3 | `_upgSent` never pruned. | Fixed: ids not seen in the 10 s item walk are dropped. |
| S23-G4 | probe.log opened per line and grew forever; "ApplyEntities snapped=" logged each entity frame. | Fixed: one StreamWriter (AutoFlush, FileShare.ReadWrite/Delete, still under the S22-N5 lock); over 20 MB at startup it becomes probe.log.1. The snapped line is once per 10 s with frame/snap totals (at once when characters were created). |
| S23-G5 | Host occurrence tables (Core `CoopSession._occ`, Mod `Entities._occ`) never cleared. | Fixed: Core clears on `HostLevelReady(false)` (new level), Mod in `ResetLevelState`. Occurrences are informational on clients. Test `OccurrencesPerLevel` (lifecycle). |
| S23-G6 | `CurrentMode.ToString()` per staff per entity frame. | Fixed: cached names (`ModeName`). |

Not yet run on the PC. Next run: coop-suite and career-hostfirst (lsmsg "earlier showing" lines, no stuck scripts), coop-lifecycle (host quits from its pause menu: client banner clears), marathon (probe.log size, "BRIDGE ids: released" lines, no new desyncs).

## Review of the Dec 31 merges (PRs 338-356 taken together, independent review)

Both mods build and every cloud test passes; nothing below has run in a game. Fixed:
- Core: a level change while a client still loaded the level before left the new level unpaused; a removed player's game could start loading the save; requests refused before sending all had id 0 (wrong marker).
- Hospital: a client replaying a declined challenge no longer ends it itself (the host's `chend` does), so a same-config twin survives; a resignation threat waiting for the host's `rthreat start` starts when the session ends.
- Museum: no reload for a refused plain staff drop; a client without Build can't sell a perk and lose the money; a host cancel clears the "upgrade asked" mark; the repeat guard compares room plans; the network list's Join honours `allow_other_version`.
- Both: `password=abc  # note` reads as `abc` again (`CfgText.ReadPassword`).
- Scripts: `run-scenarios.ps1 -Deploy` deploys to every copy, not only the first scenario's; `rerun-failed.ps1` fails on a missing or unfinished log and on failures it could not queue; Museum's firewall rules cover Private networks only.

Open: Museum's host save is taken earlier than the stream number sent with it (Museum thread has it); a hire dropped outside any room can finish a client's plot under construction early (rare, no desync). `patchcheck.sh` needs the Cpp2IL dummies, which the shared reference folder lacks, so today's Museum hooks were not checked for folded methods in this review.

## Sweep 24 speed (2026-12-31)

Timing from PC runs 259 (career), 260 (events), 263 (random-long bad link) on 0.14.67.

| # | Finding | Status |
|---|---|---|
| S24-T1 | Client hire/reject-applicant in random-actions pended on an empty pool until the sub-step timeout (run 263: 26 of them, 20 s each, counted as "timeout" = bad). A client cannot fill the pool. | With `wait=` on a client and an empty pool, `Ops.Hire`/`ActionOps.RejectApplicant` return `Steps.Waiting` (expect=either: skip). coop-random-long adds `[host] fill-applicants Assistant 2` after each `fill-applicants Janitor 3`. ~250-500 s per random-long run. |
| S24-T2 | `Steps.Waiting` held every missing-target sub-step (wait=1) for a second. | wait<=1 ends on the first poll when `Requests.Settled` (host always; client in step, no buffered host steps, none of its last 50 requests pending); otherwise it waits the second as before. ~1 s per missing target. |
| S24-T3 | coop-events: L97 client challenge-answer expect=either sat out the default 20 s; requeue waited 60 s with no patients (run 260). | `wait=3` and requeue `wait=15 timeout=45` (both skip, never fail). `speed 3` already holds from L141 to L164, so none added; no wait-until condition exists for queued patients, so `wait-seconds 20` stays (it overlaps the client's queue step). `racoon-bin`: run 260's "unknown item" predates f3006d8 (falls back to the plain "Bin"; the game's bin list is in asset data, not the decompile), no change. ~17-62 s. |
| S24-T4 | Research shelve on a client waited a fixed 15 s for the replay, ignoring `wait=`. | `min(15, wait)`. Run 263: 3 shelves with nothing to shelve, ~14 s each. |
| S24-T5 | coop-career part 5 waited ~33 s for the 30 s slow-key threshold. | New test step `slow-key-seconds <s\|default>` (sets `CoopSession.Options.SlowKeySeconds`, read on every compare); the client uses 8 s for the drift and restores the default after `barrier drift`. ~22 s. |
| S24-T6 | Could skipped applicant waits trip random-actions' "more than half bad" rule? | No: they now end as skip, which counts for neither side (before, they were "timeout", which counted as bad). |

Not yet run on the PC. Next run: coop-random-long (RANDOM lines "no Janitor applicant", fewer timeouts), coop-events, coop-career (resync within ~15 s of drift-objective).
## Sweep 24 saves

| # | Finding | Status |
|---|---|---|
| S24-S1 | A failed join/resync load could delete or overwrite the client's own save: App.LoadLevelCoroutine, on a restore exception, calls `BackupSaveBox.ShowLevelBackup(host level config, backup)`, which works on the client's `CurrentSaveSlot`: no backup = `DeleteLevelSave(..., deleteBackups:true)` at once; with one, "Restart" deletes and "Load backup" overwrites. | Fixed: `Bridge_BackupLevelBox` prefix skips the box while `GameBridge.JoinLoadInProgress` (the join's Loading step, or the game's load coroutine still running after a mid-load cancel, `_joinLoadInFlight` cleared by `JoinLoadTick`/OnLevelLoaded) and calls `JoinFail` with `LoadFailure` "your own saves were not touched". Defence in depth: `Bridge_DeleteLevelSave` / `Bridge_ApplyBackupLevelSave` refuse during that window (only BackupSaveBox calls them; ApplyBackupLevelSave is small and may be inlined, the box guard is the real fix). Hooks regenerated. |
| S24-S2 | Copies on one PC shared `temporaryCachePath/coop/coopsnap.sav`: a host's snapshot for a third copy rewrote the file another copy was still loading. | Fixed: per process and role, `coopsnap-<pid>-host.sav`, `coopsnap-<pid>-join.sav`, `coopsandbox-<pid>.set`; deletes only touch this process's names; once per process, `coopsnap*`/`coopsandbox*` files older than a day are removed. |
| S24-S3 | Scratch files were never removed. | Fixed: host deletes its snapshot right after reading it into memory (nothing on disk is needed to send it); client deletes its save/settings copies in `EndJoin` (load over, either way) or, if the load coroutine is still running after a cancel, when it ends; `EndSession` deletes this process's files too. |
| S24-S4 | A joining player's own profile, Steam achievements and PlayFab leaderboard stats are changed by career progress mirrored from the host (CareerMirror AwardSilver/AwardStar, region achievements, UserProfile.SaveToFile on unlocks). | Intended: ol chose on 2026-12-31 that joining players earn it along with the host. Not gated. |

Not yet run on the PC. Next run: any join/resync (no `coopsnap*` file of that process left in `temporaryCachePath/coop/` after the join; per-pid names), a 3-copy join if available, check-owner-untouched.

## Sweep 25 edit

| # | Finding | Status |
|---|---|---|
| S25-E1 | Lost refunds on client room edits: a blueprint item has no owning room, so a client's delete in the blueprint ran the native sell locally (refund dropped by the balance mirror); a resize's PendingSkip items left the blob unsold; the host's `ApplyBuildRoom` edit branch only sold the "sell" list, so old purchased items no FromSrc entry continued vanished without a refund. | Fixed: host edit branch (`DroppedPurchased`) fires `OnRoomItemSold` (FinanceManager credits `SellValue()`) for each purchased old item (not hospital window, cost > 0, not UGC) that no FromSrc entry carries and the "sell" list does not sell; the affordability check counts the credit. Host's own edits are `done=1` (native refund, no Apply), so no double refund. Log "BRIDGE EditRoom room N: refunded K purchased item(s)". Scenario: coop-client-actions section (bench deleted in a blueprint edit, both balances rise), bot step `edit-room-delete`. |
| S25-E2 | Free duplicate: moving an item out of a room being edited checked only the destination room (`RoomIdOfArgs` returns "room" first); an edit start/lock ignored item holds in that room. | Fixed: `RoomIdsOfArgs` adds the item's own room; `ApplyEditLock on=1`, the host's edit start guards (`EditGuardPrefix.Allowed(room, edit)`) and the host's `EditTick` acquire refuse while `HoldConflict(EditRoom, room)` finds another player's hold in that room. |
| S25-E3 | Items an edit sells ("sell") were not checked against holds. | Fixed: `HoldConflict` (EditRoom/BuildRoom) refuses when another player holds a "sell" item; `MenuTargets` adds the sell items (and BuildRoom) so `HostHoldGuard` and the client's `ReleaseHeldFor` see them. |
| S25-E4 | Room changed before the client's lock arrived: the host trusted the blob's Purchased flags; an EditRoom was applied without a lock check; the client's blueprint stayed stale. | Fixed: host `HostPurchasedFlags` keeps Purchased only for FromSrc entries and hospital windows of the room type's window definition (others charged, logged); host refuses EditRoom unless `Locks.HolderOf(room) == a.Player` (host's own edits are done=1); client `CancelStaleEdit` cancels its blueprint (log + toast) when another player's replay (Place/Move/Sell item, Delete/Edit/Build room) touches the room it edits. No Core logic changed. |

Not yet run on the PC. Next run: coop-client-actions (or coop-suite): "refunded 1 purchased item(s)" on the host, both `wait-until balance > 2000000` pass; coop-contest, coop-joinedge, coop-races (no new "without its edit lock" refusals).
## Sweep 25 DLC and players

| # | Finding | Status |
|---|---|---|
| S25-D1 | The join's DLC list (`RequiredDlc`, Snapshot.cs) came from the level, rooms and items only, not illnesses. | Fixed: adds the `DLCPackRequired` of every illness in CharacterManager `_illnesses`, `_illnessesTimePortal`, `_illnessesAmbulance` and of every live patient's illness. |
| S25-D2 | No DLC check of other players during a session (Actions skip DlcMissing on a client). | The Hello already carries the joiner's DLC list and Hospital's join requires the same set, so this only matters when that is relaxed (Museum's `JoinerMayHaveMoreDlc`) or a peer is let in without a list. Core: `Peer.Dlcs` kept from the Hello, `CoopSession.PlayersLackingDlc(id)` (host; peers with no list are left out). Hospital host refuses a client's new room/item whose DLC a connected player lacks, naming them. Host's own builds are not gated (same DLC set at join). Test in CoopSessionTest Refusals. |
| S25-D3 | Host didn't check unlocks for clients' new rooms/items. | Fixed: `Defs.Unavailable` (WorldState.AvailableRooms / AvailableRoomItems) refuses a client's new BuildRoom and PlaceItem ("isn't unlocked in the host's hospital"). Not gated: edits, moves, items inside a room's blueprint plan, host's own actions, replays. Only availability is checked, not the silver-locked state. Bot's fallback item pick skips unavailable items. |
| S25-D4 | ApplyResearch never checked `ResearchProject.IsValid(level)`. | Fixed: host refuses an invalid project (finished, excluded, prerequisites not met). |
| S25-D5 | Electricity digest left out the total and the Rooms allocation. | Fixed: `world.electricity` = Applicants/PatientFlow/Rooms/TotalElectricity. |
| S25-P2 | A second joiner wasn't paused after a player took over the first join's pause (`any = _peers.Any(PausedJoin)`). | Fixed: JoinPauseBegin pauses whenever `!_pausedByJoin` (PauseForJoin skips an already paused game). Test CoopSessionTest SecondJoinAfterTakenPause. |
| S25-P3 | A refused slider drag could undo another player's accepted change (chain base only moved by own replays). | Fixed: `OptimisticChain.OtherAccepted` sets the open chain's base on another player's replay of the same key (key built without needing "was"). Test in OpenItemsTest Chain. |
| S25-P4 | Host's "closed already, decision on the way" sent nothing, so a copy that loaded after the decision stayed held. | Fixed: Core `MessageCloses.Judge` returns Resend when the player's baseline covers the host's last close and the host has it closed: the decision is sent again with the same number; clients that already saw that number ignore it (`IsRepeat`). A player that saw the last close and closes again while the host has it closed now marks it pending (Later) instead of being dropped. |
| S25-P5 | A client sent `seen` only when it had one, so a missing value closed a newer showing. | Fixed: the client always sends `seen` (0 default); the host keeps a per-player baseline (close counts at the last SaveSnapshot, assigned when that player's load ends via PlayerJoined), so seen < closes is stale unless the baseline covers it. Tests in OpenItemsTest LevelMessageCloses. |

Not yet run on the PC. Next run: coop-dlc (world.electricity now has four fields), coop-career (level messages, a late join after a closed message), coop-joinedge (two joins in a row with a resume between), coop-client-actions (unlock refusals should not appear in a sandbox).

## Sweep 26 soak

| Id | Gap | Status |
|---|---|---|
| S26-K1 | CoopSoak seed 9309 (far-away+chaos): S3 "replay of RepayLoan #89 failed: no loan". A host state sent at #372 was held back (reorder chaos) behind act #373 (TakeLoan); the client applied it at #373, which set loans back to 0, so the host's repay at #375 failed. The bisect to merge 165501831a was a seed shift: its conflict resolution only touched player rows. Only reachable with reordering (TCP and Steam keep order), so not player-facing. | Fixed: `CoopSession.OnHostState` drops a state whose `sq` is behind the client's applied stream (the next state includes those actions); a state ahead still waits. Test `HostStateBehindStreamDropped` in CoopSoakTest. Soaks 400 from 9100 and 400 from 20001 clean. |

## Co-op window, random clicks offline (`tools/ui-check`)

| Id | Finding | Status |
|---|---|---|
| UI-F1 | `CoopRunner.Reach` (the UPnP advice, set on a background thread) was read during drawing, so an answer between Layout and the event after it changed the number of controls ("Getting control N's position", window garbled for that event). | Fixed: read once per Layout (`WatchLinksCore`). Museum places its controls by hand, not affected. |
| UI-F2 | The chat box closed by itself (resync, level change, chat switched off) while it had the focus: `keyboardControl` stayed set, so the chat, ping and look keys did nothing until the next click. | Fixed: that path and the exception path give the keyboard back. |
| UI-F3 | Hospital: a chat line was one 640-wide line, so a message over about 100 letters lost its end (the limit is higher). | Fixed: wrapped at 90 letters, as in Museum. |
| UI-F4 | Museum: with the window and the chat box both open, the quick-chat row lay on the window's bottom buttons and took their clicks. | Fixed: the window shrinks to leave the chat its place. Left over: at the smallest text size (1280x720, full lobby with the help open) both do not fit. |
| UI-F6 | Hospital: a session that ended with the chat box open (`ResetSession`) left the focus behind, as UI-F2. The sync badge cut off three long names. A window that scrolls stayed too tall after a change to a smaller resolution. | Fixed. |
| UI-F5 | Museum: chat lines of wide letters wrapped once more than counted and lost the last line. | Fixed: wider place for the lines. |

300 (Hospital) and 200 (Museum) runs of 1,500 frames clean after the fixes; in Hospital's, planted faults (no scrolling, a narrow button, focus left behind, chat left open, a live list, a missing End) are all caught.

## Sweep 27 staff and money

| Id | Gap | Status |
|---|---|---|
| S27-S1 | Two players answering the same patient letter: the host's "that letter was already answered" made the client resync (RestorePolicy treated every PatientOrder as optimistic, but only queue moves change anything locally). | Fixed: `RestorePolicy.NeedsRestore` treats a PatientOrder as optimistic only for order=queue/requeue. Test in UxTest. |
| S27-S2 | A staff drop or queue move touching a room another player is editing ("X is editing this room"), or a drop of staff the host carries ("the host is moving that staff member"), forced a full resync. Clients keep no lock table, so the Gate can't pre-check. | Fixed: NeedsRestore exempts those refusals for AssignStaffJob and PatientOrder (staff spot and queue are this copy's sim; the digest is the net). Room settings refused by a lock still restore. Test in UxTest. |
| S27-S3 | Host accepted staff already in (or heading to) training for a second course, and more trainees than the room seats. | Fixed: ApplyTraining (host) refuses when the trainer (not a guest) or a trainee fails `IsReadyForTraining`, or trainees > `FloorPlan.MaxCapacity`. |
| S27-S4 | ApplyReject lacked ApplyHire's held-applicant check. | Fixed: refuses "the host is placing that applicant". |
| S27-M1 | A client behind the host wrote the host's completed month/year onto its still-open period; its own month/year end then added staff counts, salaries and month sums again. | Fixed: `mstats` m/y never apply to the current period (`TryApplyStats(allowCurrent:false)`); they wait in PendingStats and ClientPeriodEnd (OnTimelineUpdated postfix, after the game's month/year end) applies them to the closed period. |
| S27-M2 | ApplyResearch lacked the greenlight-fee check, ApplyTraining the guest trainer upfront + per-pupil check. | Fixed: host-only CanAfford checks (greenlight skipped for blueprint items, as the game charges none). |
| S27-M3 | Medical reputation mirror had no effect: ReputationTracker.Update rebuilds the total from per-illness records every frame. | Fixed: HostState extra `rep.ill` ("def:value;...") carries per-illness reputations; the client sets its records (adds missing, zeroes absent) and the next Update recomputes normalised values and totals. |

Checks: build, reflect-check 0 FAIL, patch-check 0 failed, scenario-lint clean, ALL SUITES PASSED (55), soak 400 from 31001 clean. Not yet run on the PC: coop-gaps (training/research), coop-features (letters, staff drops during edits), a month end with a lagging client.
## Sweep 27 join

| Id | Gap | Status |
|---|---|---|
| S27-J1 | Session ended during the client's level load (Stop → EndSession → CancelJoin unhooked OnLevelLoadedForSnapshot): `_hostLevel` never set, so the host's hospital ran unpaused (saves only blocked by `_hostMetagame`), no banner; GiveUp did nothing while loading; EndJoin(false) cleared the join sandbox settings while the restore still read them. | Fixed (JoinFlow.cs): CancelJoin with `_joinLoadInFlight` hands the load to a one-shot `OnOrphanLevelLoaded` (sets `_hostLevel`, applies sandbox settings); `OrphanTick` pauses it once in the level (the usual paused/never-saved + Keep playing solo state), or QuitToMenuDontSave when GiveUp ran meanwhile (`LeaveAfterOrphanLoad`). EndJoin keeps settings while the load is in flight; a load that ends without the level clears them (`EndOrphanLoad`). A new join takes over. Not run in the game yet. |
| S27-J2 | Permanent load failures (restore refused, no level, scene missing) retried 5 times silently; `Tell = !Reached && Attempt == 1` never told a failure after the welcome. | Fixed: those set `LoadFailurePermanent`; ReconnectPolicy tells when `Attempt == 1` or the host let the player in for the first time. Test WindowLogicTest Reconnect. |
| S27-J3 | After a failed career join `_hostMetagame` still named the player's own career (saves blocked, host rewards mirrored). | Fixed: EndJoin(false) with the host level not shown (and no load in flight) clears `_hostLevel`/`_hostMetagame`. |
| S27-J4 | Host dropped players (load timeout, flooding, slow link, broken saves, save wait) with a bare disconnect. | Fixed: `DropTold` sends a Reject with the reason, closes 0.5 s later. Retry=true except broken saves (refusal, the client stops). Tests CoopSoakTest DropsSayWhy, WireFuzz ResyncLoop. |
| S27-J5 | A Steam invite accepted mid-session was held and used after the session. | Fixed: CoopRunner takes it every tick; while hosting or in a game (not a stopped join) it is dropped with a log line and a warning toast. |
| S27-J6 | Stop hosting during a join left the host paused (Dispose didn't undo `_pausedByJoin`). | Fixed: Dispose resumes first when `_pausedByJoin` (a pause a player took over stays). Test CoopSoakTest HostStopsDuringJoin. |

Checks: build, reflect-check 0 FAIL, patch-check 0 failed, tests all passed, soak 400 from 32001 clean. Next PC run: coop-lifecycle (leave/kill-link during the client's load), coop-joinedge.

## Sweep 28 challenges

| Id | Gap | Status |
|---|---|---|
| S28-C1 | Declined/dismissed epidemic: FinishChallenge looked the reward up with score 3 (Abandoned), then ChallengeEpidemic.OnChallengeFinished set Failed, and the chend postfix recomputed CalculateChallengeScore = 0 (success); clients paid the success reward. | Fixed: host records the score FindRewardForScore received inside its FinishChallenge (Bridge_SimChallengeReward prefix, `RewardLookup`/`RewardScores`) and chend carries it. coop-events adds a declined epidemic (challenges, balance). |
| S28-C2 | Challenge start and debrief run on each copy's calendar (`_daysUntilStartingChallenge`/`_daysUntilIssuingDebrief`): a client behind the host had no debrief when the host's answer came (handler did nothing), then showed it later. | Partly fixed: a client replay of a host debrief answer for a challenge still WaitingToIssueDebrief calls IssueChallengeDebrief first. Open: the client issuing its own debrief (and start) ahead of the host; a host-owned "chdebrief" decision (like rthreat) was left out (needs a domain, join/resync handling). |
| S28-C3 | A VIP/inspector visit in progress at a join/resync was never bound (EmitVip only at OnVisitorSpawned; visitors not in the bind manifest). | Fixed: HostNumber sets `VipResend`; the host tick re-sends "vip" for each live ChallengeVIP visitor with a NetId (as ispawn's Dirty). Copies already bound ignore it. Assumes the loaded ChallengeVIP keeps `_vipVisitor` (else it waits in PendingVip). |
| S28-K1 | Career join: client kudosh could stay above the host's (own AwardSilver, e.g. BTA; CareerMirror resends only when the host's bytes change); MirrorKudosh was sandbox-only. | Fixed: MirrorKudosh also runs for the career join metagame (`_hostMetagame`); both it and CareerMirror set the host's TotalSilver. |
| S28-K2 | Join-time ApplyMeta AwardStar → UpdateLevelProgression queued "hospital unlocked" entries the next star popup showed. | Fixed: after a mirror pass that awarded stars, the three Metagame.GetAndClearNewly* lists are cleared (as debug AwardStar does). |

Checks: build, reflect-check 0 FAIL, patch-check 0 failed (261 patch classes, hooks unchanged), scenario-lint clean, ALL SUITES PASSED (55). Not run on the PC: coop-events (declined epidemic), a join during a VIP visit, a career join with kudosh/stars.
## Sweep 28 items

| Id | Gap | Status |
|---|---|---|
| S28-I1 | Upgrade levels were sent once (`_upgSent`); a client whose item was missing or on a blueprint floor plan skipped silently, and `Bridge_SimUpgradeHold` held its handyman at 0.999 for good. | Fixed (SimItems.cs): every 6th icond send (~60 s) carries every level > 0; ApplyUpgrades skips items already at that level, applies (and ends the held upgrade component) otherwise, and logs a skip for a missing or blueprint item once per item and level. |
| S28-I2 | Condition mirror sent only host-side changes (`ItemCondBook.Changed`), so client drift was never corrected. | Fixed: every 6th send (~60 s) carries the whole set. |
| S28-I3 | The 99 cap stopped every non-explosion breakdown on clients (RoomItem `Equals(100f, OnBrokenDownEvent)`; IsFunctional fails at MaintenanceFunctionalLevel). | Fixed: `ItemCondBook.Delta(local, host, capped)`; the cap applies only to items with a RoomItemFlammableComponent; others follow the host to 100 (overshoot by 1, clamped, so the Equals(100) callback fires) and a breakdown ignores the tolerance. Test ItemCondTest. FEATURES.md 3.3 updated. |
| S28-I4 | A throwing wreck decision on a client skipped `Ids.Remove`/`Bind`. | Fixed: caught and logged; Remove, and Bind when the wreckage exists, run in finally. |
| S28-T1 | coop-suite FAIL "coop-ux: expect-no-resync :: notices=0 resyncs=2" (joinedge's scripted resyncs counted). | Fixed: new bot step `mark-resyncs`; expect-no-resync counts from the last mark of the same session. coop-ux body starts with it. |
| S28-T2 | coop-events racoon-raid: "no bins left to raid" on the second raid (3 bins, round(bins x 0.5) targets, the attack's own timer may raid first). | Fixed: 8 bins placed before the attack (>= 4 targets), both raids kept. |
| S28-T3 | coop-events patient-order queue: no suitable patient after 150 s (9 of 10 leaving after the challenge section). | Fixed: the queue move runs right after "staged" (2 days after opening, before the challenges), with its own barrier and people.patients compare. |

Checks: build, reflect-check 0 FAIL, patch-check 0 failed (no patch changes, hook inventory unchanged), scenario-lint 0 errors, ALL SUITES PASSED (55). Next PC run: coop-suite, coop-events, a session with machine breakdowns and an upgrade during a client's room edit.

## Sweep 29 research

| Id | Gap | Status |
|---|---|---|
| S29-R1 | `SimGate.ClientBlocks` is false during any replay, so `Bridge_SimResearchPoints` / `Bridge_SimResearchComplete` let vanilla run there: an objective reward replay (ApplyObjectiveDecision → Finish → GiveAllRewards → AddPoints) could complete a project on the client only. Side case: the host completes a repeatable project from a reward; its "research" decision goes before the objective decision, so the replayed reward added the points again to the restarted project. | Fixed (SimProgress.cs `ResearchGate`): on a client in a level, CompleteResearchProject runs only for the project ApplyResearchDecision is completing (`ResearchGate.Deciding`); AddPoints during a replay is blocked (the host's points arrive with "rpts"), live sim points keep the 0.999 hold. |
| S29-R2 | A campaign's natural end ran on each copy's day count (`OnTimelineUpdated` counts a day only with staff in the room); `EndCampaign(false)` was not gated. | Fixed (SimResearchMirror.cs, Intercepts.cs `Bridge_EndCampaign`): host postfix sends "cend" (item NetId); a client's EndCampaign(false) is blocked outside it (`GameBridge.CampaignEnding`). "cdays" (host's days remaining per running campaign, changed ones every 10 s, all every 60 s) written on clients. Digest key `slow.campaigns` (item, campaign, days). |
| S29-R3 | Research progress was never mirrored. | Fixed: "rpts" every 10 s (changed projects; all under way every 6th send): client sets ResearchedPoints, capped at `ResearchHold.Cap` x total, so completion stays the host's decision. |
| S29-R4 | `ApplyPrice` wrote any int from a request. | Fixed: the host clamps to the prices menu's range (`LevelConfig.GetPriceModifiablesConfig()`: rooms diagnosis min/max, illnesses treatment min/max, FinanceModifier rows their Modifiable's; defaults -50..50) and broadcasts the clamped value. |

Checks: build, reflect-check 0 FAIL, patch-check 0 failed (261 patch classes, hook inventory unchanged), scenario-lint clean, ALL SUITES PASSED (55). Not run on the PC: a campaign running to its end, research completion through an objective reward, coop-features prices.
## Sweep 29 patients

| Id | Gap | Status |
|---|---|---|
| S29-P1 | Treatment outcome nearly always local first: `Bridge_SimTreatOutcome` assumed a roll at treatment start (`SetupStaffPatientInteraction`, not in 1.30.0). The only roll is `DiagnosisTreatmentComponent.ProcessTreatment` (DTC.cs:121) at the end, when `PendingTreatmentOutcome` is Unknown (nothing sets it), so a client usually rolled and applied its own outcome (health, traits, cured/fatal events, achievement, career streak) and was relabelled or killed afterwards. | Fixed (Sim/SimTreatFlow.cs): host `DoctorSeePatient.OnUpdate` prefix (TH20.BTA, by reflection) rolls once with ProcessTreatment's own call and inputs (`CalculateTreatmentOutcome(patient, doctor, room)`, once the patient is in its interaction or 2 s passed; a task without a doctor uses the room's only working staff member) and emits ptreat then; ProcessTreatment's call returns the kept outcome for the same patient/doctor/room (no second draw or ptreat), another doctor/room rolls afresh. Client: when the duration is up and no host outcome, the end is held (start time moved) up to 20 game s; the host's ptreat sets `PendingTreatmentOutcome`; after the timeout the old local-first path (corrections, "latest host outcome wins") runs. Logs: "rolled early on the host", "is due here before the host's outcome; holding", "held N s ... it came", "waited 20 s ... rolled here"; summary "treatment rolls: early N (used M), at the end K" (host) / "treatment holds: N (host outcome came M, timed out K)" (client). |
| S29-P2 | Entity frames snapped patients more than 4 m off the host's position twice a second, fighting local walks out of the hospital and room interactions. | Fixed (Entities.cs `KeepLocalWalk`): not snapped while leaving on either copy (host prop `lv`), using a non-corridor room here, or standing in one here or at the host's position (`WorldState.GetRoomAtWorldCoord(pos, false, true)`). Log line "not snapped (leaving or in a room)=N". |
| S29-P3 | `Patient.LeaveHospital` had no hook: per-copy causes (no diagnosis room left Patient.cs:613, challenge patients, aliens) made a patient leave on one copy only. | Fixed: `Bridge_SimLeaveHospital`. Client: blocked for host-numbered patients outside replays ("local pleave blocked"). Host: reports those leaves as `pleave` (patient, reason), applied with `LeaveHospital(reason)`. Left alone everywhere: after Treated (outcome set), inside a send-home / rage-quit / death mode change (own decisions), already leaving, a re-leave with the saved reason (`FixupMissingBehaviour`). Despawn/parking unchanged. |
| S29-P4 | Park timeout with the host still listing the patient destroyed it and the next frame recreated it (`CreatePatient`): a fresh patient that started its visit over. | Fixed: `UnparkInPlace` turns behaviour and visual back on and snaps it to the host's position, state kept ("unparked in place"); if its sim removes it again it is parked again. Fallback to the old release when the character is gone. |
| S29-P5 | The digest saw patients only as a count (`people.patients`). | Added `slow.treated`: hash of "NetId:outcome" of treated stream patients. The host lists those treated 15 s ago or more (real time) and sends them as entity prop `tx`; a client lists only patients its frames showed as such, so it never runs ahead; slow.* counts only after 30 s. Diff detail logs "treated N: id:outcome ...". |

Checks: build, reflect-check 0 FAIL, patch-check 0 failed (263 patch classes on 228 methods, +2), scenario-lint 0 errors, ALL SUITES PASSED. Hook inventory regenerated (DoctorSeePatient.OnUpdate, Patient.LeaveHospital); the inventory tool now takes Unity modules the cloud reference copy lacks from tools/patch-check's made-up libraries (Behavior Designer's Task names Physics2DModule). Not run in the game. Next PC run: coop-suite, coop-marathon, coop-random; grep the client log for "treatment holds", "timed out", "pleave", "unparked in place", "slow.treated".

## Sweep 30 (2026-12-31, regression review of sweeps 25-29, [IL])

| # | Finding | Status |
|---|---|---|
| S30-1 | `UnparkInPlace` (S29-P4) also brought back patients parked because they had already left, were sent home or died on the client; they kept that mode, were never snapped again and stood frozen or parked again every 180 s. | Fixed: only a patient not leaving comes back in place; others are recreated as before. |
| S30-2 | `cdays` was sent only when the host's value changed (or every 60 s), while each copy counts campaign days on its own; `slow.campaigns` could resync. | Fixed: every running campaign is sent every 10 s tick. |

## Sweep 31 staff (2026-12-31, [IL], not run in the game)

| # | Finding | Status |
|---|---|---|
| S31-A1 | `ApplyEntities` snapped every staff member more than 4 m off the host's position (only a carried one was skipped), pulling a client's staff out of breaks, need visits, treatments and rooms. | Fixed (`KeepLocalStaff`, Sim/SimStaffBreaks.cs): not snapped while on break or requesting one on either copy (host prop `mode`), satisfying a need or in an interaction on either copy (new host prop `busy` 0/1), using a non-corridor room here, or standing in a room here or at the host's position. Counted in the snap line's "not snapped (leaving, busy or in a room)". |
| S31-A2 | Breaks ran per copy: start from each copy's energy callback / `Idle` / `WorkLifeBalanceManager` quota pick, end on each copy's `BreakTimeOver`; the host's `mode` prop was ignored. | Fixed with a host decision `sbreak` (staff, 1/0). Host: `TakeBreakModeChange.Update` entering Break emits on; `StartWork` / `Idle` leaving Break emit off. Client: a non-forced `TakeBreakModeChange` of a host-numbered staff member ends without a break ("local sbreak blocked"); forced ones run. "on" = `ForceOnBreak` (as ApplyStaffBreak). `IsFitForWork` is false for a client's staff on break until "off" released it ("held on break until the host's sbreak off"); "off" sets the break time up (or cancels a pending request), the local scheduler ends it. Join/resync/lost decision: a break state differing from the host frames' `mode` for 10 s real is applied ("from the host's frames"). Chosen over only applying the frame `mode`: decisions stay ordered with hires, fires and training of the same staff member. |
| S31-A3 | Staff need start values come from `RandomUtils.GlobalRandomInstance` (Character.cs:598), not shared by a hire replay. | Fixed: hunger/thirst/toilet mirrored in the entity frames (`hu`/`th`/`to`, tolerance 5), not while the client's staff member is satisfying a need. Patients' needs are not mirrored. |
| S31-B1 | `ChallengeVIP.OnChallengeFinished` re-derives success from the client's own `CalculateChallengeScore` and fires `OnChallengeVIPCompleted` before `Bridge_SimChallengeResult` restores the host's result. | Fixed: `Bridge_SimVipScore` returns the host's `chend` score during that challenge's replay ("VIP challenge score N (host's)"). Other challenge types' `CalculateChallengeScore` overrides are unchanged (open if their own events show the same). |
| S31-B2 | `SubGoalHygieneRating` recomputes `_currentRating` from the local hygiene map on map updates (no OnUpdate override), so mirroring its field fought the local value. | Fixed: local-only set in `SubGoalFields` (like Attractiveness and ThermalComfort). |

Checks: build, reflect-check 0 FAIL, patch-check 0 failed (268 patch classes on 233 methods, +5), scenario-lint 0 errors, ALL SUITES PASSED, hook inventory regenerated. Next PC run: coop-suite, coop-marathon, coop-random; grep the client log for "sbreak", "held on break", "from the host's frames", "VIP challenge score", and the snap line's "not snapped (leaving, busy or in a room)"; host log "break on"/"break off ... sent".

## Sweep 32 treatment flow follow-ups (2026-12-31, [IL], not run in the game)

| # | Finding | Status |
|---|---|---|
| S32-1 | A re-treatment (an interrupted treatment done again) reused the earlier session's host outcome: no hold, and the client's roll took it. | Fixed: `TreatmentBook.OnHost(id, o, at)` keeps the arrival game time; `FreshHostOutcome` counts it only when it arrived after the patient's previous session here ended (`Patient.Treated`, or a DoctorSeePatient with another start seen: `NoteTreatSession`). Used by the hold and the client roll prefix. Arrival is compared with the previous session's end, not this session's start, because the host's setup roll can arrive before the client's DoctorSeePatient starts. |
| S32-2 | Comments said nothing in the game sets `PendingTreatmentOutcome`; `SetupStaffPatientInteraction.OnUpdate` (TH20.BTA :53-57) rolls at interaction setup and sets it plus the "TreatmentOutcome" animation variables. The host counted setup rolls as "at the end", and a setup roll could take a kept early roll of an earlier session without a new ptreat. | Fixed: comments; a roll without the DiagnosisTreatmentComponent is the setup roll (counted early as "game setup", fresh draw reported, any kept early roll dropped). Client: on ptreat the host's outcome is also put in the interactions' "TreatmentOutcome" (pending variable, and live on animators that have it when the interaction has started). |
| S32-3 | After a join/resync every in-progress treatment waited 20 s (`Sim.Treatments` cleared, pending outcome back from the host's save). | Fixed: no hold when `PendingTreatmentOutcome` is set and the book has neither a host nor a rolled outcome for the patient. |
| S32-4 | Client campaign days went negative (the game ends only at exactly 0; the client's own end is blocked). | Fixed: `Bridge_SimCampaignDay` prefix on `MarketingCampaignComponent.OnTimelineUpdated` (client in level, campaign running, count <= 0: kept at 0, day skipped) until the host's cend/cdays. |
| S32-5 | `Bridge_SimResearchComplete` prefix dereferenced a null project and had no try/catch. | Fixed. |

Checks: build, reflect-check 0 FAIL, patch-check 0 failed (269 patch classes on 234 methods, +1), ALL SUITES PASSED (55), hook inventory regenerated. Next PC run: grep client logs for "treatment holds" and "treatment of net=" (held / came / timed out) and the host for "treatment rolls: early ... game setup".

## Sweep 33 performance (2026-12-31, not run in the game)

| # | Finding | Status |
|---|---|---|
| S33-1 | Host applies were not timed per ActionKind. | `GameBridge.Apply` (Bridge/Actions.cs) times each apply: over 50 ms logs `BRIDGE slow apply <kind> <ms> ms` (once per kind per 10 s, with the count held back); the worst per kind joins the 5-minute `[coop] cost:` line as `apply max <kind> <ms>, ... ms` (top 6). No Core change. |
| S33-2 | Bot digest answers and compares (Bot/Sync.cs) built the whole bridge `Digest()` once per `world.`/`people.` key. | `Digest.BeginBatch/EndBatch` (Bot/Digest.cs): one `Digest()` per answer or compare pass. |
| S33-3 | `Defs.Find` rebuilt the whole type list (FindObjectsOfTypeAll) on every miss, also for a name asked every tick that is never there. | A miss after a rebuild is remembered per (type, name) for 10 s; any rebuild of that type, a new level (`Game.Level` changed) and `Defs.Reset` forget them. |
| S33-4 | `Defs.AssetByName` scanned FindObjectsOfTypeAll on every call. | Name -> asset dictionary per type (first asset with a name wins, as before); a miss rescans at most every 5 s per type, a destroyed cached asset rescans at once; cleared on a new level and Reset. |
| S33-5 | SimItemsTick and SimResearchMirrorTick (both every 10 s) ran in the same frame after a reset; stats (15 s) and id prune (30 s) too. | First pass offsets: research mirror +5 s, stats +2.5 s, PruneIdsTick +7 s (one-time delay after a reset/start; intervals unchanged). |
| S33-6 | PruneIdsTick walked `Ids.All()` (a sorted copy of the whole table) and then `Prune` (a second walk plus an `IdOf` per entry). | Core: `NetIds.Prune(Func<int,T,bool>)` walks `_byId` once (removed ids still in id order); PruneIdsTick does both steps in that one walk. NetIdsTest covers it. |
| S33-7 | probe.log had AutoFlush (a write syscall per line). | AutoFlush off; flushed once a frame (`Log.Flush` at the top of `CoopRunner.Tick`), at once on `Log.Error`, from `Write` when the last flush is over 1 s old (no runner, e.g. mod off), on `OnApplicationQuit`/`OnDestroy` of the runner and in `Main.Stop` (unload). Rotation at Init unchanged. A hard crash can lose the last frame's non-error lines. |
| S33-8 | `ReadEntities` made a new list every entity frame. | One list reused (the host session copies the entries at once and keeps none). Per-entity objects and Props dictionaries are still made each frame (pooling them was left out as riskier). |

Checks: build, reflect-check 0 FAIL, patch-check 0 failed (269 on 234), scenario-lint 0 errors, ALL SUITES PASSED (55), soak 300 from 41001: all clean except CoopHarden seed 41127 (F2 rooms.count/rooms.ids differ after corrupted resyncs), which fails the same way on the base commit without these changes (pre-existing, open). Next PC run: grep host logs for "BRIDGE slow apply" and "apply max" in "[coop] cost:" lines.

## Sweep 34 sandbox (2026-12-31, not run in the game)

| # | Finding | Status |
|---|---|---|
| S34-B1 | SandboxMenu edits `SandboxSaveManager.CurrentSettings` in place while the host plays it (`IsPlayingLevel`, SandboxMenu.cs:207) and CloseMenu does not undo them, so the next join/resync encoded unapplied edits (Snapshot.cs) and clients applied settings the host's level never got. | New patch `Life_SandboxSettingsApply` (postfix on `SandboxSettings.Apply(Level, bool)`, which runs at the level load in SandboxStateInHospital.OnLevelLoaded and in ApplyAndSaveSettings while playing) keeps the encoded blob of the current settings; `SaveSnapshot` sends that (`HostSandboxBlob`), falling back to the live object only if no applied copy exists (logged). A client's join copy (`TwoPointCoop-join`) is never captured. |
| S34-B2 | The resync after a mid-game settings change could be dropped: `_onSandbox` ignored `Session.Resync`'s result (false while the client loads, within MinResyncSeconds, or while the host is away). | `CoopRunner` keeps a pending set per player and retries each second until `Resync` returns true; a player gone from `Players` is dropped, a new host level clears the set (everyone loads it anyway), session end clears it. No Core change. |
| S34-B3 | A sandbox settings blob that did not decode fell back to default settings and the join went on (another game than the host's). | `DecodeSandboxSettings` returns null on failure; `StartJoinLoad` sets `LoadFailure` (missing blob: host could not write it; else a different game version?) with `LoadFailurePermanent` (S27-J2 path) and calls `JoinFail`. |
| S34-B4 | A client's refused SandboxMenu apply (`Guard_ClientSandboxApply`) left the edited values in the in-memory settings, so Keep playing solo could save them. | The client keeps the last host blob (`_hostSandboxBlob`); on refusal `RestoreHostSandboxSettings` decodes it and copies every field back except Name/DisplayName/_config/_thumbnail/delegates, then the menu's `RefreshSettings` runs. |

Checks: build, reflect-check 0 FAIL, patch-check 0 failed (270 on 235), ALL SUITES PASSED (55), hook inventory updated (270 targets). Next PC run: host edits sandbox settings in the menu without applying, client joins (client log "sandbox settings applied" should show the old values); grep "sandbox settings: resync of player".
## Sweep 34 Steam (2026-12-31, not run between two real Steam accounts)

| # | Finding | Status |
|---|---|---|
| S34-N1 | Classic ISteamNetworking keeps reliable order only within a session; on P2PSessionConnectFail Steam drops its queue and the next send opens a new session silently. Frames had no sequence or length, so `Partial`/`BulkPartial` could join pieces across the gap (torn message) or deltas were lost unnoticed. | Fixed: header now 9 bytes (kind, run, per-peer sequence stamped at hand-off to Steam in `Hand`, Connect/Accept unnumbered). A number out of turn, or `IP2PSessionErrors` (new optional backend interface; Hospital's `SteamBackend` registers `Callback<P2PSessionConnectFail_t>`), calls `Break`: Note line, queues cleared, bye, Drop, so the copy reconnects for a fresh save. A host that hears a known run knock again after numbered packets drops and re-registers it. `FlatSteamBackend` has no callbacks: the numbering alone catches it there. `SessionBreaks` counts them. `Protocol.Version` 4, so a protocol 3 copy is refused at the lobby. |
| S34-N2 | `Disconnect`/`Dispose` sent the bye and closed the Steam session at once; CloseP2PSessionWithUser drops what Steam still holds (Reject, goodbye). | Fixed: `CloseWhenSent` queues the close (process-wide list) until `BytesQueuedForSend` is 0, at most 2 s (1 s when the backend cannot tell); run from any transport's Poll and `P2PTransport.PumpClosings()` (Hospital `SteamLink.Tick`, `SteamCoopLink.Tick`). Accepting or registering the user again cancels it. |
| S34-N3 | Hospital `SteamBackend`: CreateLobby/JoinLobby returning k_uAPICallInvalid waited 30 s for a result; Install did not check BLoggedOn, so Steam offline mode logged "Steam ready". | Fixed: invalid call = failed at once (as FlatSteamBackend); Install throws "Steam is not logged on" (InvalidOperationException, retried every 3 s like "not started"). |
| S34-N4 | Hospital `SteamBackend.LeaveLobby` called ClearRichPresence, wiping the game's own keys. | Fixed: clears only "connect" (`SetRichPresence("connect", "")`). |

Tests: new suite `P2PFrame` (whole pieced/bulk messages, silent loss mid-message: no torn delivery, both sides drop, fresh reconnect; reported loss; Disconnect and Dispose drain before close; PumpClosings with no transport left). `P2PSession`/`SteamFlat` (flat backend) gain `SessionLost` (silent loss mid-game, rejoin with a fresh save, converged). FakeSteam's Close now throws away the queued packets like Steam.

## Sweep 35 treatment (2026-12-31, not run in the game)

| # | Finding | Status |
|---|---|---|
| S35-T1 | PC run 282 (0.14.70 marathon): the client applied 11 `ptreat` (host: 4 early, 7 at the end) but every client treatment counter stayed 0, i.e. `Patient.Treated` never ran on B. Decompile: every treatment kind (ward, pharmacy, psych, clinics) ends the same way, DoctorSeePatient -> DiagnosisTreatmentComponent.Process (OnEnd, or the patient's ProcessDiagnosisTreatment task) -> ProcessTreatment -> Patient.Treated; there is no other path. The logs show the host's despawn destroying each of those client patients (B `DestroyCharacter` in the same barrier interval as A's) with the client never treated: the client's session started later or kept restarting (long ward sessions; in 0.14.70 client staff inside rooms were still snapped to the host's positions, fixed in S31-A1), and the host's patient walked out first. Treated-caused leaves are not sent (`pleave` owns only per-copy leaves), so nothing ended the client's copy. | Fixed: the host's entity frames carry `tdn` (the outcome, at once) for a treated patient; a client whose DoctorSeePatient treatment runs when it sees that makes the session due now (ends with the host's outcome through the normal Treated; counted "caught up"). A patient the host despawns after its treatment ended and that was never treated here counts "ended by the host first" (TreatmentBook.HostEnded), one log line per room kind plus the first 5 with the patient's state (mode, reason, room, last session seen). Diagnostics (first 5 / first per room kind): "treatment session of net=X running here", "host's treatment of net=X ... ended ... before this copy's; here: ...", "net=X treated here". Summary: "treatment sessions seen here N, host's ended first N (caught up N, gone before treated here N)" and "treatments: host first, caught up, local first, agreed late, corrected, ended by the host first". Test SimAuthority. |
| S35-T2 | coop-lifecycle / coop-joinedge never cut the link during the client's level load (S27-J1 asked for it; no step did it: (d) kill-link runs in the level). | Fixed: `kill-link when=loading [after=S]` waits for the join flow's App.LoadLevel and the game's load coroutine, cuts S s in (default 2), logs "[coop] test bot: LINK CUT DURING THE CLIENT'S LEVEL LOAD", fails if the load ends first. coop-lifecycle (f): leave, join-host, kill-link when=loading, reconnect, digests, saves unchanged. |

Checks: build, reflect-check 0 FAIL, patch-check 0 failed (270 on 235), scenario-lint 0 errors, ALL SUITES PASSED (56). No patch changes (hook inventory unchanged). Next PC run: marathon client summary shows non-zero "treatment sessions seen here" and "caught up"/"host first" (or "ended by the host first" with per-kind lines saying where the patient was); coop-lifecycle shows the LINK CUT line, then the reconnect PASS.
## Sweep 35 frames (2026-12-31, not run in the game)

PC runs showed worst frames of about 205-219 ms with nothing in the log about what ran then.

| # | Finding | Status |
|---|---|---|
| S35-F1 | No per-frame attribution: the 5-minute `[coop] cost:` line gave the session's worst Update, not what a long frame spent its time on. | `src/Mod/FrameBudget.cs`: exclusive sections switched by `Enter/Exit` (one Stopwatch timestamp each, fixed arrays, no garbage). Sections: `session` (CoopRunner.Tick minus what follows: core session, TCP transport, encode), `net` (SteamLink.Tick, LanLink.PollHost), `apply` (GameBridge.Apply), `decide` (ApplyDecision), `hoststate`, `entities`, `digest` (also the bot's), `snapshot` (Save/LoadSnapshot), `pump` (Bridge_Pump postfix), `sim` (SimTick, awards hold, hire expiry, training postfixes), `bot` (TestBot.Update), `ui` (CoopUi OnGUI/DrawWindow, Overlay.Update, cursors), `log` (Log.Flush). The first Enter of a frame closes the previous frame with `Time.unscaledDeltaTime`; frames while loading, out of a level, and the frame a load ends in are skipped. A frame of 100 ms or more logs `[coop] slow frame 212 ms (mod 31.4 ms: apply 25.0, digest 4.1, session 1.2; game 180.6 ms; actions BuildRoom; decisions ispawn x3) f12345` (sections of 0.1 ms or more, largest first; up to 4 kinds/domains each, the 4th also counts the rest), the first 10 then one a minute with "(N more since the last line)". `LogCost` adds `[coop] worst frame: ... , N over 100 ms` per period (5 min and session end); the bot adds `TIMING worst frame: ...` for the run; `collect-results.ps1` puts that line and the probe.log slow-frame count in summary.txt. Time inside the game's own code with our Harmony prefixes/postfixes on gameplay methods (gates, intercepts) counts as `game`. |
| S35-F2 | `Probe_UpdateTimeScale` and `Probe_TimelineUpdate` (per-frame postfixes) built their lambda's closure at method entry (it captures `__instance`), so every frame allocated even when nothing was logged. | The `P.Hit` call moved into a `Report` helper, so the closure is made only on a change. |
| S35-F3 | Looked for other self-made hitches: timed full-snapshot encodes or file writes on the main thread, LINQ / string building in per-frame paths. | None found worth a change: SaveSnapshot and the join-file writes run only on join/resync (now visible as `snapshot`); per-frame ticks (Pump, SimTick, Lifecycle, AwardsHold, Hire/Training expiry, LocalActivity) return early or run on 0.5-30 s timers; `Settings.Save` only on clicks; the bot's `File.AppendAllText` per autotest line is test-only. Left: `Probe_ModifyBalance` logs every balance change via reflection (per transaction, not per frame); per-entity objects in `ReadEntities` (S33-8). |

Checks: build, reflect-check 0 FAIL, patch-check 0 failed (270 on 235), ui-check Hospital OK, ALL SUITES PASSED (56). No Core change, no patch target change (hook inventory unchanged). Next PC run: grep probe.log for "[coop] slow frame" and "[coop] worst frame"; summary.txt has the "TIMING worst frame" line.

## Sweep 36 regression review (2026-12-31, cloud only)

Independent review of `git diff 3449540 6077654 -- src tests scenarios tools/autotest` (PRs 387, 388, 391, 392, 393: sweeps 31-35).

| # | Finding | Status |
|---|---|---|
| S36-R1 | S35-T1 catch-up never ran for a client session that restarted after the host's `ptreat` came (the cause the S35-T1 note names: a client's doctor interrupted, DoctorSeePatient restarted). `FreshHostOutcome` (S32-1) treats an outcome that arrived before the previous session here ended as an earlier session's, so with `tdn` seen the catch-up branch (`_hostDone && FreshHostOutcome >= 0`) was false; the client held 20 s, rolled its own and was corrected later. Also the catch-up left `PendingTreatmentOutcome` as this session's local setup roll. | Fixed: `TreatmentBook.HostDone` (from `tdn`; Patient.Treated runs once, so it is final) makes `HostOutcomeSince` return it for any session; the catch-up sets `PendingTreatmentOutcome` (and the animation variable) to the host's before making the session due. Forget/Clear drop it. Test SimAuthority. |
| S36-R2 | P2PTransport.Hand allocated a 4-byte array per packet (`BitConverter.GetBytes`) and the header used host-endian BitConverter on both ends. | Fixed: explicit little-endian write/read of the sequence number (same bytes on x86/ARM). Test P2PFrame: the numbering wraps past uint.MaxValue on both sides with no drop. |
| S36-C1 | Sequence gap check: wraparound, Connect/Accept unnumbered, Trim/Break dropping queued packets. | Rejected: equality on uint with unchecked increments; numbers are stamped at hand-over, so trimmed or failed sends leave no hole; a repeated Connect of the same run only drops when RecvSeq != 0. |
| S36-C2 | Stale `P2PSessionConnectFail` (static queue) breaking a reconnected peer. | Rejected: errors for unknown users are drained while the new transport has no peer (taken before TryRead, joiner registers on Accept). |
| S36-C3 | Pending close from an old transport killing a new session with the same user. | Rejected: one SteamBackend per process, Register/AcceptUser cancel the close (match by backend). |
| S36-C4 | Sandbox resync retries never ending. | Rejected: `_sandboxPending` drops players gone from `Players`, is cleared on a new level, a non-host role and Stop; Resync refusals (loading, MinResyncSeconds, level away) all end. |
| S36-C5 | Applied sandbox settings aliasing (S34-B1) / restore copy (S34-B4). | Rejected: the applied copy is an encoded byte blob taken at Apply; the restore copies fields from a freshly decoded object that is then dropped. |
| S36-C6 | FrameBudget section left open by an exception. | Rejected: every Enter is paired with Exit in finally; Roll also resets a section left open in an earlier frame; Enter cannot throw (frameCount guarded). |
| S36-C7 | `_entityList` reuse (S33-8) aliasing. | Rejected: the only caller (CoopSession.Host EntitiesTick) copies each entry at once. |
| S36-C8 | Timers while paused: break grace (real s), treatment hold (game s), sandbox retry (unscaled), closings (Stopwatch). | Rejected: each matches what it waits for; GameTime.time is used on both sides of HostOutcomeSince. |
| S36-C9 | Harmony prefixes added (SimBreakStart, SimCampaignDay, SimVipScore) skipping game code on an exception. | Rejected: all wrapped, return true on catch. |
| S36-C10 | State not cleared: `_breakReleased`/`_breakDiffSince` (SimReset), `_hostDone`/sessions (TreatFlowReset), Defs misses/asset cache (new level), Digest batch (finally). | Rejected: all reset; `_hostSandboxBlob` (client) is only read by the in-session load guard. |

Checks: build, reflect-check 0 FAIL, patch-check 0 failed (270 on 235), scenario-lint 0 errors, ALL SUITES PASSED (56), soak 300 from 81001 clean. No patch changes (hook inventory unchanged).
## Sweep 36 systems (2026-12-31, [IL], not run in the game)

| # | Finding | Fix |
|---|---|---|
| S36-S1 | A cancelled blueprint edit (`BuildingLogic.LeaveCurrentState(false)` :370-379) calls `Room.Open()` unconditionally, on the editor's copy only: a room the players had closed came back open there and stayed closed on the host and other copies (no action, no digest key; patients and staff used it on one copy). | `EditSync.cs`: `Bridge_EditBlueprintOpenRecord` keeps the room's open state from before the edit, `Bridge_EditCancelReclose` closes it again after a cancel (`DigestLines.CloseAfterEditCancel`). Accepted edits open on every copy (ApplyRoomChanges' Close/Open runs in every apply/replay). New slow key `slow.roomopen` (closed room NetIds; the room in local blueprint edit reports its pre-edit state, `DigestLines.ReportedOpen`). Joiner loading a save made during the host's blueprint edit: fixed in S38-J1. |
| S36-S2 | `RoomWhoCanUse` (request-first, only the two room menus call `ToggleMember`) was in no digest key: a refused/lost toggle drifted silently. | `world.roomsettings` lines carry the membership flags (`DigestLines.Groups`). Tests in `DigestLinesTest`. |
| S36-S3 | Checked, fine: marketing (start/cancel gated, `cend`/`cdays`, `slow.campaigns`); hospital policy (six setters gated, optimistic, saved with Level; left out of the digest on purpose); queue reorder (menu, inspector, drag, cursor all PatientOrder); training incl. guest trainers (TrainStaff, tdrop); ghosts (spawn decision, capture is sim); earthquakes (icond, debris local); kudosh shop (KudoshUnlock); pay-review rows (SetSalary hook); renames (all InspectorData paths). | none |

Checks: build, reflect-check 0 FAIL, patch-check 0 failed (272 on 236), ALL SUITES PASSED (56), hook inventory updated (+2 targets). No bot step for a blueprint cancel exists, so no scenario step. Next PC run: coop-features/coop-random (watch "edit cancel: room" lines and `slow.roomopen` mismatches).

## Sweep 36 PC follow-up (0.14.71 client-actions)

| Id | Finding | Fix |
|----|---------|-----|
| S36-P1 | edit-room-delete any failed: "no sellable 'any' item" in the GP office (door, desk, 2 filing cabinets, window). place-item Bench put a Filing Cabinet there (Bench is not for GPOffice), and filing cabinets are a required group of the GP office, so "any" skipped them; steps 323-324 failed after it. | "any" falls back to a required group's item while another item of the group stays in the blueprint (JoinEdgeOps.RequiredGroupCount). Not run in the game yet. |

## Sweep 37 systems (2027-01-01, [IL], not run in the game)

| # | Finding | Fix |
|---|---|---|
| S37-S1 | The applicant pools (JobApplicantPool.Applicants) were in no real digest key, only the bot's `applicants` key: a lost or extra `applicant`/`applicant.remove` on a client (the S13-2 class) drifted until a hire or reject of that applicant was refused "unknown applicant". Adds and removes are host-only (Bridge_AddApplicant/RemoveApplicant block clients outside Apply; timeout removal in JobApplicantPool.Update :154 goes through RemoveApplicant), keys survive joins (NetBind applicant binding). | New slow key `slow.applicants` (SlowDigest.cs): "Type:key" per applicant, order-free (`DigestLines.Applicant`, "?" without a key). Slow (30 s) because a hire held on the host's cursor can keep the pools apart briefly. Mismatch logs "diff detail ... applicants" (ApplicantDigest). Tests in `DigestLinesTest`. |
| S37-S2 | Checked, fine: room staff restrictions (no player restriction exists besides StaffJobs/job exclusions and AssignStaffJob drops; `Room.AssignedStaff` is runtime work state); janitor job priorities (StaffJobs, `people.staffjobs`); repair/upgrade (SelectMenuRoomItem Repair/Upgrade are the only callers of the four BuildEvents, ItemMaintenance, `icond` levels); VIP outcomes (S31 host score) and yearly awards (`awards` decision, AwardsHold); loans (TakeOutLoan/RepayLoan are the only entry points, gated, final monthly repayment allowed through, `world.loans`, saved); finance prices (SetPrice); ward/pharmacy beds and counters (sim picks, no player assignment); item replace (no such command in 1.30.0; pick-up is MoveItem); hire pool refresh (host decisions, no paid refresh in 1.30.0). | none |

Checks: build, reflect-check 0 FAIL, patch-check 0 failed (272 on 236, no patch change), scenario-lint clean, ALL SUITES PASSED (56). Next PC run: any scenario with hires (watch `slow.applicants` mismatches and "diff detail ... applicants").

## Sweep 38 review (2027-01-01, regression review of 6077654..HEAD: PRs 394-398, [IL], code read only)

| # | Suspect | Verdict |
|---|---|---|
| S38-R1 | `slow.roomopen`: the room in blueprint edit is out of AllRooms on the editor only. | Rejected: `SyncedRooms` adds it back, and `EditOpenState.Reported` gives its pre-edit state; other copies never closed it. |
| S38-R2 | `slow.roomopen`: another player opens/closes a room while it is being edited, so `WasOpen` goes stale. | Rejected: client OpenCloseRoom is refused by `EditGuard` (room lock), the host's by `Gate` -> `HostBlockedByLock`, and a client's request on a room the host edits hits the host's lock (player 0, EditSync.cs:231). |
| S38-R3 | Record hook: TransitionToEditRoomBlueprintState calls LeaveCurrentState(false) first, so the prefix could read the edit-closed state of the same room. | Rejected: an edited room is out of AllRooms and cannot be picked again; editing room A then B cancels A (reclose runs for A) before B is recorded. A start refused by the lock guard leaves EditedRoom != room, so nothing is recorded. |
| S38-R4 | EditRoom apply on the host/replays overwrites `EditOpenState` of the host's own edit. | Rejected: `ApplyBuildRoom` does the edit steps by hand (RemoveRoom/Close/ApplyRoomChanges), never TransitionToEditRoomBlueprintState. |
| S38-R5 | Accept leaves `EditOpenState.Room` set. | Rejected: harmless; Reported needs the room to be in blueprint edit now, and each new edit re-records. |
| S38-R6 | Client accept (turned into a cancel) re-closes, then the host's replay must open it. | Rejected: the replay's ApplyRoomChanges opens it on every copy; a refused edit leaves it closed on both. Transient only (slow key). |
| S38-R7 | Joiner loading a save made during the host's blueprint edit of a closed room. | Known gap (already in S36-S1): the load-time cancel opens it there; at most one resync, after which SlowKeys mutes `slow.roomopen` for that session (a difference the load did not end). Left open: a fix needs the host's pre-edit state in the bind manifest. |
| S38-R8 | `world.roomsettings` who-can-use: per-copy or unsaved state. | Rejected: `Room._whoCanUse` is saved (not [DontSave]), kept by ApplyRoomChanges (same Room), only the two room menus call ToggleMember (hooked), and the "last member stays on" rule runs the same in the host's toggle and the replay. |
| S38-R9 | `slow.applicants`: refresh timing differs per copy, so the key flaps. | Rejected: clients never add/remove outside Apply (Bridge_AddApplicant/RemoveApplicant); the timed removal (Pool.Update :156, host's hireMenuClosed only) and host rejects go through RemoveApplicant -> `applicant.remove`; hire removals (OnStaffHiredEvent, under Nested) travel with HireStaff. A hire held on the host's cursor keeps the applicant in the host's pool until placement, same as the client. |
| S38-R10 | `slow.applicants`: local-only keys ("e" fallback, "?"). | Rejected: "e" keys only when the manifest was not whole (the copy differs anyway); host key-less applicants are keyed by KeyNewApplicants when the manifest is built; order-free hash. |
| S38-R11 | `TreatmentBook.HostDone` kept across patients/sessions or NetId reuse. | Rejected: removed in Forget (despawn, SimPatients.cs:178/229) and Clear (SimReset on bind/new level/session end); only outcomes > 0 (Unknown = 0) are kept. |
| S38-R12 | SplashScreen skip reaching players. | Rejected: SecondInstance.Apply patches only with coop-test.flag present, and the postfix acts only while `TestBot.Running` (set by Begin from Settings.AutoTest). |
| S38-R13 | `JoinEdgeOps.RequiredGroupCount`: deleting a required group's item breaks the blueprint. | Rejected: 1.30.0 RequiredItem has no count (any one item of the group satisfies it); the spare is used only when >= 2 are present. Bot-only. |
| S38-R14 | P2PTransport seq bytes. | Rejected: Hand and the reader use the same little-endian byte order. |

No code change. Checks: build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed (272 on 236), scenario-lint clean, ALL SUITES PASSED (56).
### Sweep 38 join mid-edit

| Id | Gap | Fix |
|---|---|---|
| S38-J1 | A joiner (or resynced client) loading a save made while the host had a closed room in blueprint edit got it open: the save holds the room in the edit, closed, and the loading copy's load-time cancel (`LeaveCurrentState(false)` :378) calls `Room.Open()`. The host reports the pre-edit state (closed) in `slow.roomopen`, so the copies differed; the resync repeated it, and `SlowKeys` then muted the key for the session (its general rule: a slow key that a load did not fix is muted, left as is). | `BindManifest.ClosedInEdit` (NetIds, new tail after kudosh; an older manifest decodes with none): the host adds the room in its blueprint edit when it was closed before (`EditOpenState.ClosedBeforeEdit`), the client closes those rooms after the bind (`GameBridge.CloseRoomsClosedInEdit`). Accept/cancel afterwards already match (replay opens, cancel recloses). Test: NetBindTest round trip and old-layout decode. Checks: build, reflect-check 0 FAIL, patch-check 0 failed (no patch change), ALL SUITES PASSED (56), soak 200 from 95001 clean. PC: join while the host edits a closed room's blueprint; expect "BRIDGE bind: room N closed" and no slow.roomopen mismatch. |

### Sweep 39 fire race

| Id | Gap | Fix |
|---|---|---|
| S39-F1 | coop-random-badlink on 0.14.71: no "unknown staff" refusals in the logs; the 8 lines were "that staff member is already leaving" (4 host `Apply FireStaff refused`, 4 client `action FireStaff refused`, also on the normal link: 12/18). Not a network race: the bot's fire-staff picked the first janitor even when already walking out (host 169 fired at step 22, client asked to fire 169 at seed 2 steps 1/11 and later; host also fired 177 twice natively, guarded since by the host check). Client rename/jobs/salary on a leaving staff are applied and go with them (harmless, no ghost: every fired staff was destroyed on both copies). | Bot `FireStaff` skips leaving staff. `GameBridge.Gate` now refuses a fire/break/train on a staff member this copy sees leaving on the client too (fires and resignations only come from the host), so nothing is sent; `RefusesLeaving` logs once per staff+kind with a running count (`LeavingRefusals`). Ids picked by `CoopText.LeavingCheckIds` (UxTest). |
## Sweep 39 inspector actions (2027-01-01, [IL], not run in the game)

Player actions on one patient or staff member from the inspectors, menus and letters, checked against the 1.30.0 decompile.

| Id | Finding | Status |
|---|---|---|
| S39-I1 | Send home was broadcast even when the host's game ignored it. `Patient.SendHome` only queues a `SendHomeModeChange` (priority 1) via `Character.ChangeMode`, which fails while a death (3) or rage quit (2) change, or another send-home, is pending; the host's apply (`ApplySendHome`) and its own clicks (Gate raises "done" before the native call) still broadcast it, and a client whose patient was not dying yet sent it home on that copy only (the host's later death decision then killed a sent-home patient there). Same for the "send home" answer (choice 0) of the diagnosis/treatment letters. | Fixed: `SendHomeRule.Refusal(mode, pending change)` (src/Core/SimAuthority.cs, test SimAuthority). Host: client requests refused ("the patient is dying", ...); its own inspector/menu click runs natively and is not broadcast ("BRIDGE host send home of net=N not sent"); a letter answered with send home for such a patient is answered on the host (removal goes out as `letter.rm`) and the order refused / not broadcast ("BRIDGE host letter ... not sent"). |
| S39-I2 | Vaccinate likewise: `ChallengeEpidemic.VaccinateCharacter` returns early for an already-vaccinated or never-vaccinable character, but the host broadcast it and a client that lacked the vaccination added it (extra `_vaccinated` entry, effect, icon; counters came back by the epidemic mirror). | Fixed: host refuses the request and does not broadcast its own such click (`VaccinateRefusal`). |
| S39-I3 | Checked, fine: send for treatment (`InspectorDataPatient.SendForTreatment`, PatientOrder treat, refused for leaving patients); queue +/- in inspector and menu, drag (PatientOrder queue/requeue); patient "go to appointment room" and messages (camera/inbox only); staff pick up (OnStaffPickup, drop = `CursorStaffHeld.DropComplete`); fire confirmation (whole OnStaffFired invoke blocked on clients, FireStaff); promote (letter -> OnStaffPromote, PromoteStaff); train (TrainingMenu); break toggle (StaffBreak, `sbreak`); pay rise slider (`Staff.SetSalary`, `people.salaries`); pay review / jobs / outfits (menus hooked); rename (SetUserSpecifiedName). No "cure now", bonus or assign-to-room button exists in 1.30.0. Letters survive a join (`Notifications._messages` is saved; answers keyed by patient NetId). | none |

Checks: build (Compilation succeeded), reflect-check 0 FAIL (`Character._modeChange` checked by hand), patch-check 0 failed (272 on 236), hook inventory unchanged, scenario-lint clean, ALL SUITES PASSED (56). Next PC run: grep the host log for "send home of net=", "letter ... not sent" and client toasts "the patient is dying".

| S41-L1 | Fixed: coop-pairs FAIL 34, client's edit-room lock granted in the same ms the host placed an item in the room (the host's placement was applied before the lock arrived; its replay closed the client's editor). Host gates were already in place after the lock (cursor prefix, bot HostPlacementBlocked, Gate, EditGuard). Now the host notes each room an item/room action changes (EditLocks.NoteChange) and refuses another client's lock within EditLocks.RaceWindow (1.5 s) with "<name> just changed this room". Unit tests in EditLocksTest; coop-pairs step (3) client start now expect=either. |
| S41-L2 | Fixed: lifecycle FAIL 518, `kill-link when=loading after=2` missed fast loads. The cut now fires min(after, 0.2) s after the first loading frame (LifecycleOps.CutDelay); scenario line after=0.2. |

## Sweep 42 (Jan 1, PC run 297 on 0.14.76, **bot fixes not yet run in the game**)

| Row | What |
|---|---|
| S42-1 | Fixed: coop-events FAIL 60, second `racoon-raid` found "no bins left to raid (2 raccoons out)": the attack's own timer plus the first raid had sent raccoons to all 4 targets. With no target left and raccoons out the raids (host "racoon" decisions) already happened, so the step passes ("every target bin already raided"); no bins and no raccoons still fails. `GapOps.RacoonRaid`. |
| S42-2 | Fixed: coop-gaps FAIL 31, `train-staff trainees=2` got 1 pupil after 150 s. Not busy staff or a sync bug: the step took the first course with a trainer and one pupil (Psychiatry_1), and which doctors can still take a course depends on the hired doctors' own qualifications (random), so the second doctor was never eligible. The step now picks the course with the most eligible pupils (stops at one that fills `trainees`). `ActionOps.TrainStaff`. |
| S42-3 | Checked: `requeueable` uses the same predicate as `patient-order requeue` (`HasSiblingQueue`: queuing for a room, not a reception, with another room of that type), so the key is right; run 297 had 12 live patients and none queuing for any room (the old breakdown "0 first in a queue, 0 in no queue" counted only for `queue`). The requeue "no suitable patient" line now says where patients were (queuing with no second room, at a reception, in a room, walking to one, elsewhere). Scenario kept (skip-after=20 costs the old fixed 20 s when it skips). Open: make a GP queue form before gp2 if the next run shows them all in rooms or walking. |
| S42-4 | Checked, no change: the 661 ms frame "BuildRoom, MoveItem, RoomWhoCanUse, RoomSetting x14" was on the client (B) replaying a burst. B's cost line: apply max BuildRoom 347, HireStaff 339, DeleteRoom 102, BuyPlot 92, SellPlot 91, MoveItem 67 ms; RoomSetting/RoomWhoCanUse are not in the top 6 (< 67 ms). `ApplyRoomSetting`/`ApplyWhoCanUse` only set fields (no nav, no validation) and `world.roomsettings` is built with the digest, not per action. The cost is the game's own room build on the client. |

Checks: build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed, scenario-lint clean, ALL SUITES PASSED (56). No patch changes (hook inventory not rerun).

| Row | Finding and change |
|---|---|
| S43-1 | Fixed (test setup, not run in the game): coop-events gp2 `wait-until requeueable` skipped after 20 s on both copies in every PC run, so the client's `patient-order requeue` never ran. New every-copy step `queue-at [RoomType] [n=3]` (`OrderOps.QueueAt`): the first n idle patients by NetId go to the lowest-NetId room of that type (`Patient.GotoRoom`, reason Diagnosis) and join its queue at once (`Room.AddToQueue`, local sim, no request). gp2 now: `[host] speed 1` (moved up from section 7), `barrier gp2-built`, `queue-at GPOffice n=3 wait=10`, `wait-until requeueable >= 1 timeout=20 skip-after=10`; the requeue still goes client -> host, `expect-same-digest keys=people.patients,outcomes` after it unchanged. TEST-SPEED Round 4, AUTOTEST step row. |
### Sweep 43 (policy menu)

| # | What |
|---|---|
| S43-2 | Added, **not run in the game**: a client's real policy-menu change. New step `policy-ui <Name> [value]` (`ActionOps.PolicyUi`) opens the overview, presses the Policy tab and sets the `PolicyTabOverviewPanel`'s own slider/toggle (the click/drag setters fire the panel's onValueChanged delegate, which writes `HospitalPolicy` through the PolicyGate setter hooks), then closes it with the close button's handler. Numeric digest keys `policy.*`. coop-features: `[client] policy-ui QueueWarningLength 9` and `StaffTrainingRequests 0`, each followed by a barrier and `[host] wait-until policy.queue == 9` / `policy.trainreq == 0`. |
| S44-1 | Fixed: opening the policy menu (`PolicyTabOverviewPanel.Setup()`) sent transient policy writes. A fresh slider is 0, so setting `minValue` clamps it to the minimum and fires the panel's write handler, then the captured value is written back (run 312, B: QueueWarningLength 1 (was 7), 7 (was 1), then the real 9). New hook `Bridge_PolicyPanelSetup` (prefix/finalizer) opens a `PolicyWrites` populate scope; `PolicyGate.Raise` forwards nothing inside it, on the host or a client (the local policy ends unchanged). The Reset button's `HospitalPolicy.Reset()` runs outside the scope and is still forwarded. Test suite `PolicyWrites`. Expect 1 request per `policy-ui` step in the next coop-features run. |
| S44-2 | Fixed (not yet run): `queue-at GPOffice n=3` found no patient in run 310 (19 patients: 13 with a `RoomUsing`, i.e. the hospital building, 5 walking to a room, 1 leaving). Now picks any patient not leaving/dead, not called into a room, not in a room with a queue (building, corridor and rooms without a queue are fine), not at a reception; walking to or queuing at another room is fine (GotoRoom leaves that queue); patients already in the target's queue count. NetId order. The wait message now breaks down the states. The requeue target is the second GP's office the host builds just before (`build-room GPOffice auto 5 5`, passed in run 310); queue-at uses the lowest-NetId office. |
| S45-1 | Fixed (real bug in the parking-return path, not a transient): marathon run 320, one strike `people.patients host=29 here=28` at #381. B parked net=205 (its own sim removed it), the host still listed it after the park limit, `UnparkInPlace` declined (the patient was already leaving here), so `ReleaseParked(hostHasIt)` destroyed it and put it in `Sim.Returning`; the next host frame recreated it ("back from the host's frames after parking"). In that one-frame gap `StreamPatientCount` did not count it while the host did. Now Core `StreamPatients.Count(live, frameMade, returning)` counts a returning patient until it is back (and once after); `SimHostFrame` forgets a returning id the host's whole frames have not listed 3 times in a row (missed despawn). Test in suite SimAuth. |
| S45-2 | Fixed (not yet run): `queue-at GPOffice n=3` in run 316 sent 18 patients and none stayed queued. Decompile: `Character.GotoRoom` always succeeds (leaves the old queue), `Room.AddToQueue` queues only at an open room (`_isOpen`; closed by a blueprint edit, player close or electricity). queue-at now picks the lowest-NetId **open** room of the type; none open waits (`c.Note`, wait message) instead of sending patients; the first refusal's reason (room closed / still queuing elsewhere / being called in / not in the queue) is logged once per step and added to the wait message. |
| S46-1 | Fixed (not yet run): coop-events gp2 `queue-at GPOffice` waited with "every GPOffice is closed". Decompile: the `ChallengeElectricity` constructor closes every built room, its end (`OnChallengeFinished`) does not reopen them, and `Room.Open` does nothing while one runs without spare allocation (`CanBeOpened` / `HasSpareAllocation`); the challenge started at "ev-elec" was still running at gp2. New host steps `end-challenge type=Electricity` (`Challenge.Abandon`: leaves the active list at once, clients replay `chend`) and `reopen-rooms` (inspector open path, open actions) run right after ev-elec, each followed by a digest compare (`challenges`, then `challenges,slow.roomopen`). queue-at's wait note now says "electricity challenge active, no spare allocation" when that is why. |

## Sweep 47 flows (2027-01-01, [IL], not run in the game)

Saving, leaving the level, year end, speed/pause and letters with a deadline, checked against the 1.30.0 decompile.

| Id | Finding | Status |
|---|---|---|
| S47-1 | Focus loss: the game has no pause of its own on focus loss (`MainScript/App.OnApplicationFocus` only resets Rewired input and calls an empty online hook), so what happens is Unity's `Application.runInBackground` player setting. Only the test bot turned it on (TestBot.cs:104), so PC runs never showed it: with it off, an alt-tabbed host's `Update` stops (heartbeats, HostState, frames, digests all come from `CoopRunner.Update`), clients hit the 30 s dead-link limit; an alt-tabbed client is dropped the same way. The player setting's value is not in the managed code (not verified). | Fixed: `CoopRunner.KeepRunningInBackground` turns it on while a session exists and restores the player's value after (Core `BackgroundRun`, test in LoadGuard). Log "[coop] run in background on for the session". |
| S47-2 | A client's quicksave (pause menu button, quicksave key) or save-as was skipped silently (`Bridge_QuickSaveDeferred` / `Bridge_SaveAs`): no message that nothing was written. | Fixed: toast "Saving is off in someone else's game..." (after the session with the host's hospital loaded: the existing "return to the main menu first"), log "BRIDGE save guard: refused ...". No toast for autosave, the save on quit (QuickSaveInstantly) or the quicksave at the end of a level load (App.cs:1059, `IsLoading`). `LoadGuard.SaveRefusal`, tests in LoadGuard. |
| S47-3 | Host requeue (`RequestPatientOrder` "requeue", bot `patient-order requeue`) took the first other room of the type even when closed; `Room.AddToQueue` does nothing at a closed room (`_isOpen`), so the patient had left its queue and stood in none, and `RaiseIfMoved` found no queue spot and raised nothing (no "BRIDGE local action PatientOrder" line, other copies kept it queued). `Gate`/`Raise` itself always logs the local action line. `ApplyRequeue` had the same stranding for a target closed on the applying copy. | Fixed: open rooms only (log "no other open ... room"); if the target did not take the patient it goes back to its old spot (logged); `RaiseIfMoved` returns whether it raised. `ApplyRequeue` skips a closed target ("that room is closed here"). |
| S47-4 | Checked, fine: host manual/auto/quick saves announce `NoteHostSave` (clients hold their clock); client saves all blocked (S10-1); save during a join (S10-3); save during a blueprint edit (S38-J1); client load/quickload/map launches refused with a toast (R2). | none |
| S47-5 | Checked, fine: host to the map / main menu / another level (`HostLevelChanging`/`HostLevelReady`, away/reload events clear `HostFrozen` S23-R3, level books reset S23-R4); client map close into a load refused; stars/level completion host-owned (`star`, CareerMirror, S28-K2); bankruptcy follows the host (Life_ForeclosureLetter). | none |
| S47-6 | Checked, fine: year end. The client's yearly review is held until the host's `awards` (AwardsHold, R6); the host reading its review freezes clients with a banner ("frozen"/"frozenWhy"); a client reading its own review only pauses itself and ClockSync advances it after (no midnight twice, S22-C1). Each player dismisses their own screen. | none |
| S47-7 | Checked, fine: speed/pause. Every setter goes through `TimeGate` (toggle, IsPausedByUser, +/-, index); client speeds capped (`SpeedRule`, S22-C3); the map's local pause is skipped (`LocalPauseScope`); the host's pause-time menus and popups freeze clients (`HostFrozen`), a client's own menu pauses only that copy. | none |
| S47-8 | Checked, fine: letters with a deadline. `NotificationMessage.HasTimedOut` counts per copy (unscaled minus paused time, or scaled); a client's time-out answer is dropped (`LetterTimeout` scope: patient letters, challenge notices, objective offers) and the host's answer/`letter.rm` decides. A client whose letter timed out first loses it a moment early (no desync). | none |

Checks: build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed (273 on 237), hook inventory unchanged (273 targets), scenario-lint clean, ALL SUITES PASSED (57), ui-check hospital OK, soak 300 from 140001 clean. No bot step fits (the bot's `quicksave` calls QuickSaveInstantly, which gets no toast by design; no focus step). Next PC run: any session log should show "[coop] run in background" only when the setting was off (the bot turns it on first, so expect none); by hand: alt-tab the host for over 30 s, a client should stay connected.

## Sweep 48 (Jan 1): prewarm, background-run log, client quicksave test

| # | finding | change |
|---|---|---|
| S48-1 | The Round 2 sandbox prewarm is wired right (armed by TestBot.WantsPrewarm, called every frame of the client's `wait-session`, JoinFlow.PrewarmSandbox presses Sandbox when at the main menu with no join yet) and did fire once: run311 (0.14.79, bad link) logs `test run: starting sandbox mode while the host loads`. On a normal link the host's join info arrives 0-1 s after B's splash fades (runs 310/316/320/322: `Fade in finished` then `join info` two lines later), so `_join` is already set when the menu is up and the Decide presses Sandbox itself; the gain needs B to boot earlier. The 4 s-gap batch's logs are not on any pc-logs branch, so why it showed no line there is unverified. | `src/Mod/Bot/TestBot.cs` logs `client: sandbox prewarm armed`; `JoinFlow.PrewarmSandbox` logs once `test run: sandbox prewarm not used (the host's join info came before the early press could run, N s after start)` when the join came first. Every client test run now shows which way it went. |
| S48-2 | CoopRunner's S47-1 line was written only when it changed the setting; the test bot had turned it on already, so PC logs never showed it. | `BackgroundRun.Note`: one `[coop] run in background: on (was on/off)` at session start and `run in background: on/off again (the setting before the session)` at the end, whether or not it had to change. LoadGuardTest covers both notes. |
| S48-3 | No step pressed a client's quicksave the way a player does (the bot's `quicksave` calls QuickSaveInstantly, which has no toast). | New `quicksave-refused` step (client): calls `App.QuickSaveDeferred` (the pause menu's Quicksave listener, PauseMenu.cs:48); passes on the `Saving is off in someone else's game` toast and no change under `SaveSystem.SaveLocation` 2 s after the press. In `coop-client-actions` body (so coop-suite too) as `[client] quicksave-refused critical=0`. Never run in the game yet. |

Checks: build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed (no patch changed, hook inventory untouched), scenario-lint clean, ALL SUITES PASSED (57). Next PC run: Player-B should show `sandbox prewarm armed` and either `starting sandbox mode while the host loads` or `sandbox prewarm not used`; both players `[coop] run in background: on (was on)`; coop-client-actions/coop-suite `quicksave-refused` PASS.
| S49-1 | coop-contest FAIL 259 (run 347, 0.14.84): the client's cursor dropped a bench back at its own spot (-22,0,8) but on the neighbouring pharmacy's floor plan (room 158); the host's "put back where it stood" test compared local positions on the same floor plan only, so it moved the bench into the pharmacy's plan, where the spot is outside the room, and refused it ("Invalid start location(s)", the building-navmesh recheck failed the same way). The item's own occupancy was not the cause. | `Actions.MoveIsNoOp` (host): a MoveItem to the item's current world spot and facing on the same map (`ItemRules.SamePlace`, Core, tested in ItemCond) is accepted as is, nothing lifted or validated; the broadcast is rewritten to the item's real room, local spot and rotation so the requester and other copies put it back on the host's floor plan. |
| S49-2 | coop-ux FAIL 463 (run 347): B's camera stayed 82.2 m from A's ping for 20 s after the look (no "cannot move there" toast, so LookAt set the target). Root cause not proven from the log: no super-pause or menu lines; candidates are the camera bounds clamping the target, input moving the target, or a pause-time menu stopping TopDownCameraLogic.Update. Nothing in PR 424/427 touches the camera or the look path. | `expect-ui look` now says why it waits (super-paused / pause-time menu open / target moved off the ping or held by bounds / still moving) and looks again once a second when the target was moved off the ping. Next PC run: read the note if it fails again. |
| S50-1 | PR 429's MoveIsNoOp / ItemRules.SamePlace never ran in game: the bot's `move-item Bench` always found a free spot 0,1 away. | New `move-item <Item> same-spot [plan=neighbour]`: puts the held item down at its own world spot and facing through the cursor's ValidatePlacement + PlaceItem (a player's drop; on a client Bridge_PlaceItem sends the MoveItem). `plan=neighbour` (client only) first hands the cursor the floor plan of a room within 3 tiles (CursorRoomItem.SetFloorPlanEditing, as UpdateRoomPlacingItemIn does; the run 347 case). Passes when the host accepts and the item is back on a floor plan, in the same room, same spot (<5 cm) and facing (<0.5°), within 5 s of the accept. coop-contest (4b): both variants as [client] lines (critical=0), then expect-same-digest on the item keys. Not yet run on the PC. |
| S50-2 | Sweep of item move/rotate/place/sell paths (Actions.cs, EditSync). No clear bug found; notes: rotate-only move takes the full lift/drop/validate path (MoveIsNoOp needs the same facing; the "Invalid start location(s)" recheck falls to CursorCheckPasses), fine. Move into another room's floor plan that is valid: normal path; the game's Set validation checks CanBePlacedIn; source-room prestige is not re-fired on lift, same as vanilla StartItemEdit. Stale move (host sold the item): refused "unknown item", the requester puts it back (OnActionRefused); host moved it meanwhile: holds stop that race, a move after it applies as the client's new spot. Room in edit by another player: RoomIdsOfArgs checks both the target room and the item's own room (S25-E2). Open (minor): the lock check runs before MoveIsNoOp, so a put-back that the cursor attributed to a neighbouring room that another player is editing is refused (harmless: the item goes back, no desync). | Listed only. |

Checks (S50): build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed (no patch changed, hook inventory untouched), scenario-lint clean, ALL SUITES PASSED (57). Next PC run: coop-contest (4b) same-spot lines.

| S51-1 | Real resync on coop-suite-badlink (run 353, 0.14.86): host "desync ... slow.treated", host "treated 1: 193:1", client "treated 0:". The host's Ward treatment of net=193 ended first ("tdn") and this copy had no treatment session, so `p.TreatmentOutcome` stayed Unknown and `TreatedDigest` skipped the patient, although the host's "tx" (settled, counted on the host) had arrived; wrong until despawn. | Fixed: `TreatmentBook.DigestOutcome(local, hostShown)` (Core): no "tx" from the host → no row; treated here → this copy's outcome; not treated here → the host's "tx" outcome. So "no session here" and "session ends later" both list one row with the same value (unit tests, both orders); a different local outcome still shows. The host's TxSettleSeconds is the settle time. The patient's record is not changed. Client report: "treated digest rows from the host's outcome N". |
| S51-2 | coop-suite-badlink FAIL 123 `[client] train-staff` timed out after 90 s with no request and no log. The hire lines show why: that run's random applicants all had every qualification slot full (doctors rank 0/q1, 3/q4, 3/q4; nurses 2/q3, 0/q1; assistant 1/q2; janitor 2/q3; MaxQualifications = rank + 1), so no course had a possible pupil (`ValidForExcludeIncomplete`). Not a sync issue. | `train-staff` leaves out leaving staff (the gate refuses them, S39-F1), logs "train-staff waiting (...)" every 10 s with counts (staff, busy, full slots, courses with trainer / possible pupil), sets the step note for a timeout, and skips after 10 s when no staff member can take any course and nobody is in a training mode change. |

Checks (S51): build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed (no patch changed, hook inventory untouched), scenario-lint clean, ALL SUITES PASSED (57), soak 300 140001: 1134 checks passed, 0 failed.

| S52-1 | coop-client-actions bad link FAIL 347 (0.14.87): the overspend step set the balance to 100, but a Pharmacy payment of 6000 arrived ~5 s before the client's build request, so the host rightly applied it. Test side. | `set-money 100 hold`: the host's bot keeps the balance at 100 or below each frame until the next set-money. |
| S52-2 | coop-events FAIL 162 (0.14.87): `ready-promotion Doctor` passed with "rank 4: ready for promotion False" (4 is the top rank), so the client had nobody to promote. Test side. | `ready-promotion` takes a doctor below rank 4 (hires one if none) and fails if nobody ends up ready. |

Checks (S52): build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed, scenario-lint clean, ALL SUITES PASSED.

## Sweep 53 (Jan 2): prices, research completion, epidemic, test speed

| Row | Finding and change |
|---|---|
| S53-1 | Fixed (digest gap, not run in the game): the prices menu's modifiers (`FinanceManager.PriceModifiers._modifiers`, written only by `PricesMenu2Row` through `SetModifier` = SetPrice requests) were in no session digest key, only in the bot's `prices` key. A lost or misapplied SetPrice would leave a copy charging other prices with no resync. New key `world.prices` (DigestHashes.cs): hash of `DigestLines.Price(type, name, value)` lines (Core, tested in DigestLinesTest); 0 has no line because a row never touched has no entry. Request-ordered like `world.loans`, so not slow. coop-features: `[host] set-price first -5` + barrier + `expect-same-digest keys=prices,world.prices` (critical=0), and `world.prices` added to the client set-price check. Protocol unchanged. |
| S53-2 | Fixed in S54-1 (was: listed, not changed). research completion state comes from each copy's own Metagame at level load (`ResearchManager.AddAllProjects`: `metagame.HasCompletedResearchProject`), and CareerMirror only adds the host's completed projects, never removes the client's own. A client with more research done in its own career has those projects complete locally. A `slow.research` key was tried and dropped: it would resync every such session (the reload uses the same metagame) and then mute. ApplyResearch on a client does not check IsValid, so desk assignments (world.research) still match. Needs a design decision (drop the client's extra completions from the in-memory metagame before level load, like career unlocks). |
| S53-3 | Checked, fine: epidemic. Infections are host `infect` decisions, vaccinations Vaccinate requests (the host refuses what the game would ignore, S39-I2), the counters and `_finished` mirrored by `chstate`; `_vaccinated` follows the actions. Marketing start/cancel both go through StartCampaign (cancel="1"), natural end `cend`. |
| S53-B1 | Speed: coop-joinedge's three `[B] wait-seconds 5` between leave-session and join-host are now 1 s. In every joinedge rejoin on the PC (0.14.38 normal link, run 358 bad link) the host's `wait-clients 0` passed (0.1-0.6 s) before B's leave-session did (1.0-1.2 s), so the wait guarded nothing. coop-lifecycle (a) keeps its 5 s (the host plays on meanwhile on purpose). ~12 s per coop-suite run. TEST-SPEED Round 6. |

Checks (S53): build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed (no patch changed, hook inventory untouched), scenario-lint clean, ALL SUITES PASSED (57), soak 300 from 150001 clean. Next PC run: coop-features `econ-price-host` lines; watch for a `world.prices` desync (none expected).

## Sweep 54 (Jan 2): completed research follows the host

| Row | Finding and change |
|---|---|
| S54-1 | Fixed (S53-2; [IL], not run in the game). Found: completed research is career data. `Metagame._completedResearchProjects` and per-project points (`_availableResearchProjects`) are career-wide; `ResearchManager.AddAllProjects` (ctor and RestoreFromSave) builds the level's `ResearchProject`s from them, and `ResearchProject.IsComplete` is points-based. The level state drives diagnosis upgrades and treatments (`IllnessDefinition` :229/:332, cure rates), the metagame list drives qualifications (`QualificationDefinition` :127). CareerMirror only added the host's names to the metagame list, never to the level's projects, and never removed the client's extras; `rpts` skips projects complete on either side. Save safety: the client's metagame is never saved while it holds the host's level (SavesBlocked/HostDataLoaded), leaving co-op quits without saving, and "Keep playing solo" writes only an EMPTY career slot, so in-memory changes (as the unlock drops already do) never reach the player's own career on disk. Change: `CareerMirror.SyncCompletedResearch`, on every metagame message: the metagame list becomes the host's set (adds and removes), the level's non-repeatable projects the host has done are `SetComplete` (desks released, no rewards: unlocks come from the unlock mirror), the client's extra ones go to 0 points (the `rpts` full send gives the host's progress within 60 s) and a career points entry at the cap is lowered so a resync's reload does not complete it again. A project a host `research` decision completed here is never taken back (ordering safety), rule `ResearchSync.Plan` in Core (SimAuthority.cs, 4 checks in SimAuthorityTest). New digest key `slow.research` (SlowDigest.cs: sorted names of completed non-repeatable level projects). coop-gaps T5: `expect-same-digest keys=slow.research critical=0`. Not changed: the available (unlocked) research list still only gains the host's entries (a client's extra available projects can show in its menu; the host validates AssignResearch). Protocol unchanged (no wire format change; a new digest key, as S53-1). |

Checks (S54): build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed (no patch added, hook inventory untouched), scenario-lint clean, ALL SUITES PASSED (57), soak 300 from 160001 clean. Next PC run: log `BRIDGE career: ... research done` / `level research` lines on B at join when A and B careers differ; watch for a `slow.research` desync or mute (none expected).

## Sweep 55

- **S55-1** (Fixed (test step)): Bot `finish-research` (host) called CompleteResearchProject without filling the points, so a one-off project read "complete False" on the host, and it picked the first assigned project, often the repeatable sandbox money grant (not in slow.research). It now does what ResearchProject.AddPoints does (SetComplete, complete, reset a repeatable to 0, the same as the client's ApplyResearchDecision) and prefers a one-off project.

## Sweep 56 (Jan 2): policy and work-life balance, awards, plots/loans, weather

- **S56-1** (Fixed, digest gap; [IL], not run in the game): the hospital policy menu (`HospitalPolicy`, six settings) and the work-life balance sliders (`WorkLifeBalanceManager._balanceData[].Value`, per staff type/rank; the staff menu writes rank -1) change only through optimistic requests (HospitalPolicy, StaffWorkLife; gated, put back on refusal), but no session digest key compared them (only the bot's `policy` key; DigestHashes left policy out as optimistic). A lost or misapplied request left a copy diagnosing, queueing, auto-sending or sending staff on breaks (SetWorkLifeBalance also sends the lowest-energy staff on break) by other settings with no resync. New key `slow.policy` (SlowDigest.cs `PolicyDigest`): Core `DigestLines.Setting` / `DigestLines.WorkLife` lines ("name=value", "wlb/type/rank=value", floats in "R" text as the requests carry them), a value this copy has a request open for counts as the host's last confirmed one (`OptimisticChain.ConfirmedWhileOpen`, like people.staffjobs). Slow because a work-life drag is held 0.3 s before it is sent. Both are saved with the level, so the join snapshot carries them. Diff detail logs the lines ("diff detail ... policy"). DigestLinesTest covers the lines. coop-features: `[host] work-life Janitor 0 0.6` + `expect-same-digest keys=slow.policy` after the client's work-life steps, and `keys=policy,slow.policy` after the policy steps (critical=0).
- **S56-2** (Checked, no key added on purpose): awards. Results are the host's (`awards` decision, AwardsHold), but `HospitalAwardsManager.AwardsWon` changes only when each player closes the yearly review or runs the ceremony (ViewYearlyReviewMenu.OnCloseMenuClicked -> ProcessEndOfYearAwardsSilently; OverviewMenuAwardsTab.TriggerAwards), i.e. on each player's own click. A player who leaves the review open for 30 s would trip a `slow.awards` key, so none was added; money/kudosh come from HostState/CareerMirror anyway.
- **S56-3** (Checked, fine): plots and loans. HospitalPlot.Buy/Sell are gated (the other callers are console commands and the level editor's CursorEditHospital, not reachable in play; SetBoughtNoBuild only from SandboxSettings, synced by S34); `world.plots`, `world.loans` compare them; LoanManager has no other writers than TakeOutLoan/RepayLoan and the monthly tick (S37).
- **S56-4** (Checked, fine): weather/temperature. There is no weather system; temperature is `HospitalAttributeMap` built from `WorldState.Config.initialTemperature` and placed items (radiators etc., request-first), the sandbox temperature option goes through SandboxSettings (S34). Nothing rolled per copy.

Checks (S56): build (Compilation succeeded), reflect-check 0 FAIL (537 ok, `_balanceData` verified), patch-check 0 failed (no patch changed, hook inventory untouched), scenario-lint clean, ALL SUITES PASSED (57), soak 300 from 170001 clean. Protocol unchanged (digest keys are free-form). Next PC run: coop-features `slow.policy` expect lines; watch for a `slow.policy` desync or mute (none expected).
- **S55-2** (Fixed, test step): `research select` also prefers a one-off project (0.14.90 still selected the repeatable sandbox money grant at step 38, so finish-research had nothing else to complete); it says "(repeatable: no one-off project available)" when it has to fall back.

## Sweep 57 (Jan 2): staff breaks, janitor jobs, clutter, VIP/inspector, rating, expansions

- **S57-1** (Test gap, scenario lines added): client job-exclusion toggles were only run for doctors and nurses (room job keys). Janitor jobs use other keys (`maint:<Description>`, `JobUpgradeDescription`, ghost) in `JobKey`/`ApplyStaffJobs`. coop-features now runs `[client] staff-jobs Janitor` twice (excluded, then allowed again) with `people.staffjobs` in the expect-same-digest (barriers a17j1/a17j2, critical=0). All four game writers of `Staff.JobExclusions` (StaffJobToggle.OnToggled, StaffMenuRowProvider OnColumnPressed/OnRowPressed/OnAlternativeTogglePressed) are hooked; the robo-janitor kit's `JobExclusions.AddRange` runs inside the host's spawn result.
- **S57-2** (Checked, fine): staff breaks/energy. Break starts (`Staff` energy callback -> `WorkLifeBalanceManager.RequestBreak`, quota pick) are `sbreak` decisions; the inspector's Break button (`InspectorDataStaff.ToggleBreakMode`, the only player caller) is StaffBreak; energy, happiness and needs ride on the frames (S31). TPH has no separate motivation stat; the staff room is items only.
- **S57-3** (Checked, no key on purpose): priority repair/upgrade. `SelectMenuRoomItem.RepairButton/UpgradeButton` are the only callers of OnRoomItemRequestRepair/CancelRepair/RequestUpgrade and both are gated (ItemMaintenance, stale checks on host). `Job.HighPriority` is saved (JobMaintenance.RestoreFromSave reads it), so joins get it. No digest key: the job ends when each copy's own janitor finishes the repair, so a key would differ for as long as janitors differ.
- **S57-4** (Checked, fine): litter, vomit, medical waste, ghost goo are local sim clutter (SimSpawned, `ItemRules.IsClutter`), left out of item digests; plants (WiltedPlant), vending (OutOfStock), toilets (BlockedToilet) and machines share `RoomItem.MaintenanceLevel`, mirrored by `icond`. Janitor job counts (StaffRecord: PlantsWatered, LitterCollected) feed only the awards, which are the host's.
- **S57-5** (Checked; open cosmetic): VIP and inspector visits. ChallengeVIP's visitor is bound by `vip` (resent after a snapshot, S28-C3), the end is the host's `objective` with its score (Bridge_SimVipScore, S31-B1), OnChallengeVIPCompleted only feeds SubGoalVIPSatisfied (sgoal-mirrored). Open, cosmetic: the tour route (`VIPComponent`, GlobalRandomInstance) and the live score on the objective panel are this copy's until the end.
- **S57-6** (Checked, fine): rating. Reputation (HostState + per-field/illness mirror), prestige/hospital level (`prestige` in Extra, `PrestigeTracker.Modify`), stars (`star` decision), kudosh (HostState/CareerMirror); star-rating challenge prerequisites are evaluated by the host's schedule. Expansions are plots (S56-3); 1.30.0 has no floors.

Checks (S57): build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed (no patch changed, hook inventory untouched), scenario-lint clean, ALL SUITES PASSED (57). No src/Core change (no soak), Protocol unchanged, no CHANGELOG entry (nothing player-visible). Next PC run: coop-features `staff-jobs Janitor` lines.

## Sweep 58

- **S58-1** (Fixed): run 368, coop-random-long 0.14.92 normal link: B "replay of RenameCharacter #284 from player 0 failed: unknown character 234", then a resync. Staff 234 was Dan Peach, a janitor B fired much earlier. B's copy had finished walking them out and destroyed them (B line 1902), but on A they were still leaving (A: "host StaffJobs not done: staff #234 is already leaving"). A's bot then renamed #234 natively and broadcast the rename. The hire lines the report pointed to were a false trail. Client `ApplyHire` never cleared the `HirePending` mark on success, so every successful client hire logged "got no answer in time" 15 s later. No host result was dropped. Fixes:
  - `CoopText.LeavingCheckIds` now covers character renames, so the host does not do (and a client does not send) a rename of a staff member who is leaving.
  - New `CoopText.GoneCharacterReplayIsHarmless`: a client replay of a character rename or a one-staff outfit change whose character has already left this copy counts as done. `ApplyStaffOutfit` had the same resync path ("that staff member has left").
  - The client hire replay clears its pending mark.
  - Tests are in UxTest.
  - Late answers: a client timeout (`ClientTick`, "the host did not answer") only raises ActionRefused: the hire row comes back and optimistic values are reverted. The host's `ActDone` stays on the ordered channel and is replayed whatever `_pend` holds. So hire, fire, build and the optimistic kinds never drop a late host result. `PendingTargets` (hire, step buttons) only affects the UI.
- **S58-2** (Fixed, test): coop-ux `expect-ui look` failed with the ping at (-96,95), outside B's camera bounds (the host had sold plots). The camera went as near as `TopDownCameraLogic` clamping allows. The step now also passes when both the camera and its target are within 3 m of the bounds-clamped ping (`_convexBounds.ClampToBounds`, only while `_boundCamera`).

Checks (S58): build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed (no patch changed), scenario-lint clean, ALL SUITES PASSED (57), soak 300 from 190001 CLEAN. src/Core changed (CoopText only). No protocol change.

## Sweep 59

- **S59-1** (Fixed, test): run 376, coop-gaps 0.14.95: `[host] train-staff trainees=2 wait=150` waited the full 150 s and then passed with 1 trainee (Psychiatry_1), so `train-drop` failed with "1 pupil(s) for 2 places". Why 150 s: of the three doctors, one was the trainer and only one other could still take the course, and nobody was busy training. The step's "the others may still be busy" wait had nothing it could wait for. Nobody was walking, and no assignment was refused: `StartTraining` adds pupils at once (BRIDGE line `trainees=179 done=1`). Now an explicit `trainees=N` (N>1) gets N pupils or fails. The host hires pool applicants of the trainer's staff type who can take the course (`ValidForExcludeIncomplete`: free qualification slot, not already qualified; staff who are leaving are excluded as before). It brings the next applicant in, rejecting an unfit one when the pool is full. A client waits only while a possible pupil is busy. The step fails with "trainees=N: only k of N pupil(s) for <course> ..." and checks N against the room's places (`MaxCapacity`, the same number `train-drop` needs). It also fails if the room took fewer pupils than asked. A new hire without a NetId yet waits instead of failing. Plain `train-staff` (random actions, features) is unchanged.
- **S59-2** (Test speed): the PR 453 `rN-checked` barrier saved no time (random-long `TIMING end` 269.9 s on 0.14.95 against 269.6 s on 0.14.94). There are no 0.14.95 random-long logs in `claude/pc-logs-0.14.95` (only run 376 coop-gaps), so the check uses run 368 (0.14.92, the estimate's source). Redoing the model per round (table in TEST-SPEED Round 8) gives ~42 s, but 32 s of that is two rounds (r8 14.5 s, r9 20.0 s compares), and the r8 compare included a resync. Everything else comes to ±1 s per round. So the ~43 s was the saving only for a run whose compares chase the host. The 0.14.94 run was already 47 s faster than run 368 without the barrier, which suggests its compares were short, and then the barrier costs about what it saves. Random round times (client 6–39 s per round) vary more than the saving. Real cut: each round's fixed cleanup. `edit-room GPOffice cancel settle=0.2` (new option, default 1 s) and no `[host] wait-seconds 1` before `rN-settle`: the settle compare polls until it matches, including `paused`. That saves ~1.8 s × 12 on random-long and × 6 on coop-random. No step or compare was removed.
- **S59-3** (Runner): `run-scenarios.ps1` skips a scenario whose copies are not under `-Root`, with the note "<scenario> skipped: needs copy C[, D] (not under <Root>)". A copy is there when `<Root>\<name>\coop-test.flag` exists. When the root itself is missing, as in a dry run elsewhere, nothing is checked. If no scenario is left, it exits 2. The default order keeps coop-three/coop-four. pwsh is not installed in the cloud, so no parse check was run.

Checks (S59): build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed, scenario-lint 0 errors, ALL SUITES PASSED (57). Next PC run: coop-gaps step 29 says "N trainee(s), room now has 2 pupil(s)" (or a clear fail), train-drop passes; random-long `TIMING end` ~20 s lower than the 0.14.95 run with the same pass/fail.

## Review R60

Independent correctness review of the non-test mod code merged in the 30 hours before Jan 2 (S44-1, S45, S47, S48, S49, S51-1, S53-1, S54-1, S56-1, S58-1).

- **R60-1** (Fixed, [IL], not run in the game): S54-1 race. The host's research completion goes out as its `research` decision and, via `Metagame.OnResearchProjectComplete`, in the next metagame message. When a client applied the metagame message first, `SyncCompletedResearch` `SetComplete`d the level project (no rewards) and the decision was then skipped as "already done here", so that client never got the completion's rewards, notification, objective event or radio line. The mirror now remembers the projects it completed (`_researchMirrored`, reset with `_researchDecided` per metagame, dropped when a project is taken back or decided); `ApplyResearchDecision` still replays such a decision once. Confidence the race can happen: medium (depends on how long decisions wait on the client against the metagame message, which is applied at once).
- **R60-2** (Checked, fine): `ResearchSync.Plan` / minus side: a client-only completion goes to 0 points and its career points entry at the cap is lowered, so a resync's reload (`AddAllProjects` in `RestoreFromSave` takes the career's points) does not complete it again; the host's metagame message is sent again after every load (`MetaVer = -1`), so the plus side is redone after a reload. Rooms and items built in a joined hospital come from the host's save, so taking back a client-only completion cannot remove them.
- **R60-3** (Doubtful, low): `Bridge_PolicyDiagnosis` forwards only changes over 0.0001 while the local setter always runs. Since S56-1 `slow.policy` compares the "R" text, so a sub-0.0001 local change would resync after 30 s. The policy slider moves in much larger steps, so not changed.
- **R60-4** (Doubtful, low): `slow.policy` while a `StaffWorkLife` request with rank -1 ("every rank") is open: the per-rank lines look up their own rank's chain, so the optimistic value shows until the replay (inside the 30 s slow window).
- **R60-5** (Doubtful, low): S58-1 rename replay on a character not known here returns true; a rename that reaches a client before the character's spawn (if that order can happen) would be lost quietly. Names are in no digest.
- **R60-6** (Checked, fine): MoveIsNoOp (host only, item on its floor plan, room NetId assigned through `Nid`, which announces new room ids), TreatmentBook.DigestOutcome (client lists the host's outcome only when the host shows one; a local outcome without the host's still waits), world.prices (SetPrice is request-first: the client prefix skips the setter), hire pending mark cleared by key, quicksave refusal (no toast while loading; autosave does not go through the patched methods), BackgroundRun restore, prewarm log (bot-only caller), StreamPatients returning count.

Checks (R60): build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed (no patch target changed, hook inventory untouched), scenario-lint 0 errors, ALL SUITES PASSED (57). src/Core unchanged (no soak), protocol unchanged.
- **R60-2** (Fixed): slow.policy compared the diagnosis-certainty and work-life slider values as exact text, but changes under 0.0001 are never sent, so a tiny drag could show a false mismatch. Both sides (the local value and the host-confirmed value while a request is open) are now rounded to 3 decimals before the compare.

## Sweep 61

PC run 379 (0.14.97, coop-marathon at speed 4): step 47 `[client] hire Doctor` failed with "the host refused: unknown applicant h1.13" (toast "that no longer exists").

- **S61-1** (Fixed, not run in the game): the client does **not** make applicants of its own, and the pools had not drifted. `Bridge_AddApplicant` already skips a client's own `JobApplicantPool.AddApplicant` (only the host's `applicant` decisions add, under its `h<epoch>.<n>` key; removals come as `applicant.remove`; the join/resync manifest carries every pool with keys and data, and the client creates, removes and reorders to match). The "62 vs 77 AddApplicant" count came from `Probe_AddApplicant`: Harmony runs a postfix also when another prefix skipped the original, so the client's skipped pool-timer calls were counted too (B's skipped lines show the pool size unchanged, 0,1,2,1 on 21/1; the host's batch on 23/1 then shows +1 each on both copies). Real cause: a race with the game's applicant expiry. `JobApplicantPool.Update` drops `Applicants[0]` every `TimeUntilRemoveApplicant` of game time while the host's hire menu is closed; a hire names `Applicants[0]` (bot, and usually a player's pick: the oldest), exactly the one dropped next. The expiry timer (20 units, add timer ~10) fired at about day 46, the moment the client sent its hire; the host's `applicant.remove` for h1.13 and h1.6 crossed the request, so the host refused h1.13, and the client's next hire (Nurse) already used h1.14 because h1.6's removal had arrived. Speed 4 makes the round trip cover more game time. Fix: the host keeps applicants its pool dropped outside a hire or a hire-menu reject for 10 real seconds (Core `ApplicantExpiry<T>`, noted in the `Bridge_RemoveApplicant` postfix, cleared by `ResetLevelState`); `ApplyHire` hires such an applicant anyway (clients already got the removal before the hire, so their replay finds it among the recently removed or builds it from the Blob), `ApplyReject` accepts a reject of one as done. Log lines "BRIDGE applicant hX.N (Type) left the host's pool (expired)" and "... had just left the host's pool (expired); hired anyway". The probe now names the pool type and marks a client's skipped calls. No protocol or patch-target change; `slow.applicants` unchanged. Suite `ApplicantExpiry`.
- **S61-2** (Checked): other generators that run on each copy's own clock, looked for the same "client generates on its own tick" pattern: patient arrivals (`pspawn`/`ispawn`, SpawnNewPatients/SpawnPatient/SpawnRandomPatient/CreateAmbulancePatients), aliens and anachronistic patients (spawn follow-ups), VIP/inspector visitors (ChallengeVIP, `vip`), challenges and events (ChallengeManager.CreateNewChallenge, ChallengeSchedule.Play, hordes, epidemics, raccoons, ambulance rivals), staff challenges and resignation threats (`rthreat`), ghosts, pests (MonoBeastManager.SpawnBeast), fires/explosions, low-hygiene effects, research points/completion, marketing, awards, level objectives (Objective.Start/Finish) and the applicant pools: all host-decided or skipped on clients. Day-tick subscribers with random rolls in the decompile (AliensManager, AmbulanceDepartmentStats, ChallengeManager, ChallengeSchedule, Level) are all covered. No uncovered generator found. Known harmless leftover: a client's ChallengeSchedule retries Play daily (skipped).

Checks (S61): build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed (no patch target changed, hook inventory untouched), scenario-lint 0 errors, ALL SUITES PASSED (58), soak 300 seeds from 220001 clean. Next PC run: coop-marathon; look for "hired anyway" when a client hire meets the expiry.

## Sweep 62

Client-side replays that recompute a money or stat value instead of taking the host's (after PR 464, auto-promote salary).

- **S62-1** (Fixed, not run in the game): one helper `GameBridge.TakeHostSalary(staff, salary, why)` (StaffManagement.cs): client only, sets the host's value when `GetSalary` differs, nested (Bridge_SetSalary does not re-send) and silent; logs "BRIDGE staff net=N salary after the host's <why> A -> B (host's value)". Used by the auto-promote decision (PR 464 code folded in), manual promotion (`ApplyPromote`: the host writes its `GetSalary` into the broadcast's "salary"), and hire: the new staff member's salary is `Mathf.Max(_salary, GetDesiredSalary())` = `CalculateDesiredSalary` (float maths on applicant XP, qualification and trait percents, premium multiplier, truncated by `(int)`; the same truncation shape as the 22145/22146 case). The host adds "salary" to both hire broadcasts (`ApplyHire` for a client's hire, `Bridge_StaffHired` for its own); an older host sends none and the client keeps its own value. Arg added by name, old clients ignore it: no protocol bump, no patch target change (hook inventory untouched), no src/Core change.
- **S62-2** (Checked, fine): `SetSalary` replays carry the exact int (pay review Satisfy/IncreasePay/slider/revert compute on the clicking copy, the gate sends the result); `Staff.Promote` itself only calls `SetSalary(newSalary)` (no other salary writer in the decompile besides Staff init and SetSalary); treatment/diagnosis prices (`SetPrice` carries the host-clamped value). Money that only moves the balance (room/item purchase and sell refunds, plots, training fees, loans and repayments, marketing, research, challenge rewards, level-up/prestige bonuses): the balance is mirrored from HostState and money is not in any digest, and kudosh is mirrored too, so a per-copy rounding there cannot resync. No `UnityEngine.Random` in the salary formulas. Root cause of the original 22145/22146 is not visible in the decompile (Promote sets the passed salary exactly); the helper covers it either way.

Checks (S62): build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed, scenario-lint 0 errors, ALL SUITES PASSED (58). No pure rule worth a unit test (a one-line compare); no soak (src/Core unchanged). Next PC run: grep "salary after the host's" to see whether hires or manual promotions ever differed.

## Sweep 63

Session edge cases: pause/speed, host saves, a client dropping mid-action, level end under a client's dialog, host quit vs close.

- **S63-1** (Fixed, src/Core, not run in the game): the host's own pause key, pause button and speed-up run natively and are no session action, so `PlayerPaused` (S25-P2) never saw them. A host that resumed during a client's join or resync load and then paused again was resumed by `JoinPauseEnd` when the client was in. Now `CoopSession.JoinPauseWatch` (host tick, every 50 ms while `_pausedByJoin`, not while away) hands the pause over once the join pause has shown in `ReadHostState().Paused` and the game then runs (a game that applies the pause a frame late, Museum, is not mistaken). Log "the host resumed the game during a join: the join will not resume or pause it again". Test `CoopSession` HostOwnPauseDuringJoin (fails without the fix). Bot: coop-ux `[host] manual-resync pause-toggle=1` (host resumes then pauses natively while the client reloads; fails if the end of the join resumed), then `pause off` and a `paused` compare (critical=0). Confidence high (read in the code path; the same gap S25-P2 closed for client presses).
- **S63-2** (Fixed, mod only, not run in the game): a client's pause button (`GameTime.TogglePause`) computed the target from its local `IsPausedByUser`, which only moves with the host's replay, so two presses within a round trip sent "pause" twice and the second was lost (the speed stepper had the same problem, fixed with `PendingTargets`). Pause now uses the same table (key "pause"): `TimeGate.PausedBase/Pause`, used by TogglePause, the setter, IncreaseTimeScale (unpause when paused) and DecreaseTimeScale; a refusal forgets it (`StepKey`), and any applied SetPause replay resets it. Not covered: the pause **key** (`GameTime.Update` calls the `IsPausedByUser` setter with `!IsPausedByUser`, indistinguishable from the time menu's absolute "false" without a scope patch on `GameTime.Update`; left as is, low). Bot: coop-client-actions `[client] pause twice` + `[host] expect paused == 0 timeout=20` (critical=0). Confidence medium-high.
- **S63-3** (Checked, fine): both players pausing at once (SetPause carries an absolute value; the host serialises), client menus/yearly review/popups pause locally (S47-6/7, ClockSync catches up), focus loss (S47-1 BackgroundRun), speed after a resync (`Steps.Clear` in ResetLevelState, speed/pause from HostState; `GameTime` pause fields are `[DontSave]`, so a host save during a join pause does not save the pause).
- **S63-4** (Checked, fine): host saves. Auto/quick/save-as announce `lc busy` (S10-2); the mirrors (research S54-1, CareerMirror) live on clients only and are never saved (`SavesBlocked`); the host's save holds only host state plus the host-named objective/challenge tags (harmless). No new issue.
- **S63-5** (Checked, fine): a client dropping mid-action. Edit locks and item holds freed (`ReleaseEditLocks` from `PlayerLeft`), the join pause of a loading dropper ends (`DropPeer` → `JoinPauseEnd`, grace option), cursors/edit signs go with the player list (`RetainRemoteCursors`, `SetEditing`); a client's hire or staff carry is only sent at the drop, so nothing is half-done on the host. A reloaded client with a lock asks for its release (S9-5 style, ResetLevelState).
- **S63-6** (Open, unverified, low): host level change while a client has a modal dialog open (escape menu confirm box, fax popup, yearly review): the join flow's `App.LoadLevel` tears the level down; no mod state depends on the dialog (AwardsHold and HostFrozen are reset with the level, S23-R3/R4). Needs a look in the game.
- **S63-7** (Checked, fine): host quit to menu keeps the session (clients: "the host is at the main menu", Return button); closing the game runs `CoopRunner.OnDestroy` → `Stop` → `Bye`, and the TCP Dispose flushes it and half-closes (no RST), so clients see "the host ended the co-op session" and do not retry.

Checks (S63): build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed (no patch target changed, hook inventory untouched), scenario-lint 0 errors, ALL SUITES PASSED (58), soak 300 seeds from 240001 clean. src/Core changed (CoopSession host tick, Museum shares it); no wire change, no protocol bump. Next PC run: coop-ux step "pause-toggle" note "host paused by hand during the reload and still paused"; coop-client-actions `pause twice` passes.
- **S63-8** (Fixed, test; **not run in the game**): the PC run of coop-ux (0.14.101) logged "pause-toggle not done (stage 0)" on both links: a manual resync never pauses (only a join or level change does, `StartLoad`), so the S63-1 path could not run there. The step is now `[host] join-pause-toggle` after a real leave/rejoin: the client's `[client] hold-ready 8` (autotests only, one-shot) makes the next successful save load report "loaded" 8 s late (`GameBridge.TestHoldReadySeconds`, Snapshot.cs), the host waits for Core `JoinPaused`, resumes natively (`GameTime.IsPausedByUser`), pauses again, and after the join asserts still paused and Core `JoinPauseTakeovers` rose (counted next to "the host resumed the game during a join"). `manual-resync pause-toggle=1` removed. Core: two read-only host properties, unit-tested in `HostOwnPauseDuringJoin`. Checks: build, reflect-check 0 FAIL, patch-check 0 failed, scenario-lint 0 errors, ALL SUITES PASSED (58), soak 300 seeds from 250001 clean.

## Open-items pass O64 (Jan 2, [IL], not run in the game)

Still-open items from Sweep 47 onward, checked against the 1.30.0 decompile and the mod code.

| Item | Outcome |
|---|---|
| R60-3 (policy diagnosis forwards only changes over 0.0001) | Closed: already covered by the later R60-2 fix (slow.policy rounds slider values to 3 decimals on both sides). |
| R60-4 (slow.policy mismatch while an all-ranks work-life request is open) | Real in a narrow form, fixed (mod only). `GetBalanceData(type, rank)` matches an every-rank category (StaffRank -1) for any rank, and `SetWorkLifeBalance(type, -1)` matches only such a category, so a request by rank r on an every-rank category carried a key (`StaffWorkLife|rank=r|type=T`) the category's digest line (rank -1) never looked up. `Bridge_WorkLife` now sends the category's own rank, so the request key and the digest line always agree. Note: 1.30.0 has no player UI that calls `SetWorkLifeBalance` (only the console command and the bot's `work-life`), so S56-1's "the staff menu writes rank -1" does not hold for this version; players cannot hit this. |
| R60-5 (a rename that arrives before the character's spawn is lost quietly) | Mostly not real: actions and decisions share one ordered stream (SESSION.md), so a patient's `patient` decision, a hire's replay and a robo-janitor spawn always come before a rename naming them; VIP visitors cannot be renamed (only InspectorDataPatient/Staff/Room have a rename). One real gap, fixed: a patient this copy released after parking (`Sim.Returning`, the one-frame gap of S45-1) was unbound; a rename then was taken as "already gone". `ApplyRename` now stores the name in the returning record, and the frame recreate applies it (`ForceIdentity`). Cosmetic, names are in no digest. |
| S63-2 rest (pause key, low) | Real, fixed (new hook `Bridge_PauseKey`, prefix/finalizer on `GameTime.Update`). On a client, when button 51 is down this frame, the prefix asks for the opposite of the pause already asked for (`TimeGate.PausedBase`, the "pause" step target) and the key's own `IsPausedByUser = !IsPausedByUser`, the next setter call, is skipped (`TimeGate.SkipKeySetter`, cleared by the finalizer). Host/solo unchanged. No bot step: the bot cannot press a Rewired key; `pause twice` covers the shared target logic. |
| S63-6 (host level change while a client has a dialog open, unverified) | Left open, needs a PC trial. `App.UnloadLevelIfLoaded` only fires `OnLevelAboutToBeUnloaded` (LevelEventsIntermediary) and `Level.Destroy`; whether open menus (pause menu confirm box, fax popup, yearly review) close cleanly on a programmatic load is UI state the decompile does not show. No mod state depends on the dialog (AwardsHold, HostFrozen reset with the level). |
| S57-5 (VIP tour route / live objective score per copy) | Left, cosmetic (the end and the score are the host's; not trivially fixable: the route uses GlobalRandomInstance in `VIPComponent`). |
| S50-2 (put-back onto a neighbouring room another player is editing is refused) | Real, fixed (mod only). `RoomIdsOfArgs` leaves out a MoveItem's target room when the move is a put-back (`Actions.PutBackSpot`, the read-only half of MoveIsNoOp: item still on a room's floor plan, same world spot and facing on the same map); the item's own room is still checked. Bot coverage not cheap: `move-item same-spot plan=neighbour` picks the neighbouring room on the client, so the host cannot edit that room first without a new step. |
| S48-1 (why the 4 s-gap batch showed no prewarm line, unverified) | Left: needs those logs; the S48-1 log lines answer it on the next run. |

Checks (O64): build (Compilation succeeded), reflect-check 0 FAIL, patch-check 0 failed (274 patch classes on 238 methods), hook inventory updated (274 targets, `GameTime.Update` added), scenario-lint 0 errors, ALL SUITES PASSED (58). src/Core unchanged (no soak), protocol unchanged. Next PC run: a client's double pause-key press should log two SetPause requests (1 then 0).

## Sweep 65

- **S65-1** (Fixed, PC run 395 on 0.14.103, bad link): a client's put-back of a bench named room #35 (another corridor area of the same room type on its copy) while the bench stands in room #1 on the host at the same world spot and facing. MoveIsNoOp compared floor plans/maps and said no, so the host moved it into #35's plan and refused it ("Invalid start location(s)" at -22,0,8). MoveIsNoOp now also accepts a request whose world spot (`wpos`) and facing match where the item stands, and the in-place recheck treats two floor plans of the same room as the same plan; the log line adds "same room".
