# Hospital co-op gap review (2026-12-11, mod 0.10.9)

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
