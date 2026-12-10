# Recon: Two Point Hospital 1.30.0 (build 2025-02-14)

Read from a decompile of `Assembly-CSharp.dll` (Unity 2021.3.45f1, Mono). Only names, signatures, file:line references into the decompile, and short paraphrases are kept here; no game code is committed. Tags: [IL] read in code, [guess] inferred.

- [build-money.md](build-money.md): rooms, items, plots, money, ids, popups.
- [characters.md](characters.md): patients, staff, applicants, AI, RNG, random events.
- [time-save-net.md](time-save-net.md): main loop, speed and pause, saves, levels, Steam/EOS, single instance, DLC, input and cursor.

## Headlines

- No command or undo layer. Player actions call managers directly or raise `BuildEvents` / `CharacterEvents` delegates.
- Money changes only in private `FinanceManager.ModifyBalance`.
- Rooms commit in `BuildingLogic.ApplyRoomChanges`; items in `CursorRoomItem.PlaceItem`; patients spawn in `CharacterManager.CreatePatient` and despawn via `DestroyCharacter`.
- `Entity.ID` is one per-session counter, so we need our own host-assigned NetIds.
- Two unseeded RNG streams (`RandomUtils.GlobalRandomInstance`, `UnityEngine.Random`) and frame-sliced behaviour trees: lockstep is out, host authority is in.
- Speed and pause are `Time.timeScale` via `GameTime`; many local UI states pause it, so pause must be synced deliberately.
- Saves are FullSerializer JSON of the whole `Level`, LZ4-compressed, MessagePack header with DLC ids.
- The game owns Steamworks init (AppID 535930) and has no lobby or P2P code; a second local copy needs `QuitIfNotOnSteam` skipped and TCP transport.
