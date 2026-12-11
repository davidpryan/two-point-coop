# Two Point Campus hook candidates (not confirmed)

Nothing here has been read from Campus's files. Each row gives the Hospital name (TH20, Mono, `hooks/hooks-1.30.0.txt` and `docs/PLAN.md`) and the Museum name (TPS.Game, IL2CPP, `museum/hooks/candidates-12.1.249096.txt`), and what to look for in Campus. Campus sits between the two in time (2022), so expect Museum-like names where Museum kept Hospital's. The plugin's `BepInEx\campus-recon.txt` (written by `src/Game/Names.cs` at load) answers the "found/absent" part on the first PC run; update this file and `Names.cs` together.

| Concern | Hospital | Museum | Campus: look for | Used by |
|---|---|---|---|---|
| Speed | `GameTime.TimeScaleIndex` setter | `GameTime.IncreaseTimeScale / DecreaseTimeScale / set_TimeScaleIndex` | same | `Patches.SpeedUp/SpeedDown` |
| Pause | `GameTime.IsPausedByUser` setter | `GameTime.TogglePause / set_IsPausedByUser`; menu pause stays local | same; keep menu pause local | `Patches.TogglePause` |
| Level running | `Level`, `App.LoadLevel` | `LevelManager.Instance.Level`, `LevelManager.LoadingLevel` | `LevelManager` | `ReflectGame.InLevel` |
| Balance | `FinanceManager.Balance` | `FinanceManager.Balance`, `ModifyBalance*` | `FinanceManager.Balance` | host state mirror |
| Calendar | `TimelineManager.TotalGameDaysPassed` | `GameTime.time` | academic year / term manager | `ReadCalendar` (TODO) |
| Rating | hospital stars | museum rating | campus stars / level objectives | `Rating` (TODO) |
| Save for join | `App.QuickSaveInstantly`, save manager | `LevelSaveDataCreator.CreateSaveData`, `SaveSystem.SaveRepairedLevel` | `SaveSystem`, `LevelSaveDataCreator` | `SaveLevel` (step 3) |
| Load for join | `App.LoadLevel(cfg, ...)` | `MetagameMapManager.ExecuteLoadLevel`, `GameApp.QuickLoadRoutine`, `LevelManager.LoadSaveData` | `LevelManager.LoadSaveData` | `LoadLevel` (step 3) |
| Build room | `BuildingLogic.TryAcceptRoomChanges`, `TransitionToNullState` | `CursorModeRoomBuild.CompleteBuild` | `CursorModeRoomBuild`; Campus also builds whole buildings | step 4 |
| Place / sell item | `CursorRoomItem.PlaceItem`, `BuildEvents.OnCursorDeleteObject` | `CursorModePlaceItem.PlaceItem`, `OnItemSell` | `CursorModePlaceItem` | step 4 |
| Plots | plot purchase | `Building.cs` buy/expand plot | plot manager | step 4 |
| Hire / fire | `CharacterEvents.OnStaffHireEvent`, `Staff.Fire` | `JobApplicantManager.OnStaffHireCompleted`, `StaffManager.AddStaff/RemoveStaff` | `JobApplicantManager`, `StaffManager` | step 5 |
| Applicants (host-only) | `JobApplicantPool.AddApplicant`, `AssignRandomQualifications` | `JobApplicantManager.RefillAllPools` | same | decisions, step 5 |
| Courses (Campus only) | none | none | `CourseManager`, `Course`, `CourseDefinition`, `CurriculumManager` | `OpFeature` ops `course.*`, step 5 |
| Tuition (Campus only) | treatment prices (`SetPrice`) | `TicketPriceManager.SetTicketPrice` | tuition per course or global | `ValueFeature("tuition")`, step 5 |
| Student intake (host-only) | patient spawn (`CharacterManager.SpawnNewPatients`) | `VisitorManager.CreateGroup` | student manager, start-of-year arrival | decisions, step 5 |
| Clubs, parties, events | none | none | `ClubManager`, `PartyManager`, `EventManager` | ops, step 5 |
| Loans, marketing | `FinanceManager` loans, marketing | `LoanManager.TakeOutLoan / RepayLoan`, marketing campaigns | same | step 4 |
| Event bus | `CharacterEvents`, `BuildEvents`, `HospitalEvents` | `TPS.Core.GameEvents` (518 `GameEvent/*`) | either | listen instead of patching generics |
| Entity ids | `Entity.ID` + `NetIds` | `ManagedEntity.ID`, `ManagedEntityDirectory.NextLevelID` | `ManagedEntityDirectory` | step 4 |
| Per-frame pump | UMM `OnUpdate` | `GameApp.Update` postfix (ClassInjector broken on Unity 6) | own `CampusPump` MonoBehaviour; `GameApp.Update` as fallback | `Plugin` |
| ECS | none | Unity Entities + Burst + Latios | check for `Unity.Entities.dll` | decides step 6 |

## Checked against Hospital 1.30.0 (TH20, read by reflection from the project's Managed copy, 2026-12-11)

Campus is the next game in the same codebase, so these real Hospital shapes are now fallbacks in `src/Game` (Names.cs, ReflectGame.cs, GameRunnerPort.cs, Patches.cs):

- `TH20.GameTime` is **not** a singleton: it is `App.Instance.Level.GameTime`. It has `TimeScaleIndex` (int), `IsPausedByUser` (bool), `IsPausedByMenu`, `IsSuperPaused`, `Init()`, `Update()`, `TogglePause()`, `IncreaseTimeScale(1 arg)`, `DecreaseTimeScale(1 arg)`, and `Destroy()`. ReflectGame now finds GameTime through the level when no postfix has seen it.
- `TH20.FinanceManager.Balance` is an int, reached as `Level.FinanceManager`, not a singleton. ReflectGame falls back to the level.
- `TH20.App` has `Level`, `IsLoading`, `IsQuitting`, `QuitToMenu()` (**saves first**), `QuitToMenuDontSave()`, `AutoSaveDeferred/AutoSaveWithOverlay/QuickSaveInstantly/QuickSaveDeferred/Save(name)/SaveMetagameInstantly/SaveMetagameDeferred`, `LoadLevel(4 args)` and `QuickLoad()`. The quit-to-menu list now holds only no-save variants (Museum uses `GameApp.Debug_QuitToMenuDontSave`). The save guard patches these save names, void methods only.
- `TH20.Level` has `GameTime`, `FinanceManager` and `HandlePauseLogic()`.
