# Campus co-op: review log

Running summary of reviews and gap sweeps for `campus/` (cloud only; nothing has run in the game). Newest first.

## 2026-12-11: code review of src/Shared and src/Game (11 findings, all fixed)

| # | Finding | Fix | Test |
|---|---|---|---|
| 1 | Leave / give up quit the player's **own** campus to the menu (no check that the host's data was loaded) | `GameRunnerPort.LeaveHostGame` goes through `JoinMachine.LeaveHostGame`, which quits only when `HostDataLoaded` | JoinTest "leave while still in your own campus" |
| 2 | A rejoin or resync from the host's level saved it as "your own" campus; a failed retry unblocked saves while the host's level was loaded | `HostDataLoaded` (set when a load of the host's file starts, cleared only at the main menu) skips the own save and keeps saves blocked | JoinTest "a rejoin ... never saves", "a failed load keeps saves blocked" |
| 3 | `JoinMachine.Pump` / `AtMainMenu` were never called; no save guard object | `CampusPump.Update` pumps the join and reports the main menu; `SaveGuard` (join + client role) for the coming save patches | JoinTest "a live client never saves" |
| 4 | A client still connecting / retrying had pause and speed swallowed (gate on role only) | `CampusBridge.ClientInStep` (session Loading or Active) set by `CampusLink`; gates and generation blocking use it | CampusTest "a client still connecting plays its own game as vanilla" |
| 5 | Pause/speed prefixes read reflection values before the role check, so they could throw into a solo game | Client-only check first, try/catch lets the game run on any error; `Convert.ToBoolean` for the pause flag | type-check only |
| 6 | Enum-typed properties broke setters; one failing mirror value skipped all the others | `ReflectGame.To` (enum-safe); each mirrored value in its own try, errors logged 3 times per value | type-check only |
| 7 | Join accepted an old, still-up level as the host's new one | needs a Busy frame or `SettleSeconds` in the load step; `HostLevelUp` documented to compare with the level that was up at load start | JoinTest "an old level that is still up ..." |
| 8 | A newer host save during a join failed the join | Museum's rule: a newer save replaces the running plan (old callback dropped); during a load it waits for that load | JoinTest "a newer save replaces ...", "the queued save starts ..." |
| 9 | Patch targets could resolve to inherited base-class methods; the GameTime postfix could store another type | `Names.Method` prefers methods declared on the type; GameTime tracking checks the instance type and compares native pointers | type-check only |
| 10 | Host broadcast a predicted speed (index ± 1) before the game clamped it | pause/speed gates are client-only; the host's real values reach clients through the host-state mirror | type-check only |
| 11 | A truncated snapshot header could allocate up to 512 MB | size checked against the bytes left | JoinTest "a cut-short snapshot is refused" |

## Desync check (cloud, Dec 11)

- Core already compares digests every second and resyncs a client after 3 mismatches in a row. New TCP test: a client whose state drifts behind the bridge's back is reloaded once, matches the host again, clients in step are left alone, and no resync loop follows.
- Found by a new test: the Campus digest held `balance`, `speed` and `paused`, which host state mirrors and which lag on purpose. With a balance that moves every frame the test resynced every client for nothing. The digest now follows docs/SESSION.md rule 5 (stream-ordered values only).
