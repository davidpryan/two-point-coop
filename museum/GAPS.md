# Two Point Museum co-op: full code sweep (build 12.1.249096)

Done 2026-12-11 in the cloud, read-only, from the test copy's `GameAssembly.dll` and `global-metadata.dat`. Nothing was run in the game, so every fix here still needs the live check.

## How the sweep was done

IL2CPP keeps no method bodies, but the Il2CppInterop generator scans the native code for direct calls and stores the result next to the interop DLLs (`MethodXrefScanCache.db`, `MethodAddressToToken.db`). [tools/xrefdump](tools/xrefdump/) turns them into a call graph: 233,000 resolved caller-to-callee pairs for TPS.Game and TPS.Core, plus each method's caller count. It also writes `<out>.addr`, every method compiled to each native address: more than one name on a line means identical-code folding, so a Harmony patch on one of them hooks all of them. Never commit its output (it is game-derived).

With it:

1. **Every menu handler** (1,002 `On*` methods in 294 `TPS.Game.UI` classes) was traced to the game methods it calls and compared with the mod's 196 Harmony targets.
2. **Every system with saved state** (106 `*/SaveData` types, about 130 managers) was checked for whether the mod touches it.
3. **Every mod hook** was checked for callers. A hook with no callers that is not an event listener or virtual method never fires.
4. All 527 `GameEvent/*` types were listed by area to find actions with no hook.

Limits: calls through delegates, interfaces and virtual methods, and code inlined by IL2CPP, are not in the graph. Burst/ECS jobs are native and cannot be patched at all.

For handlers the graph can't explain, [tools/annot](tools/annot/) prints a method's machine code with every call, generic instance (`EntityManager.AddComponentData<ECPlayerRequestMaintenance>`), metadata use and string named, and a type's field offsets and vtable slots. That is how the inline ECS writes and field writes in batch 1 below were read. Its output is game-derived too: never commit it.

## Fixed

**PR 57** (`Actions/UiActions.cs`): plot buy from the plot inspector, cafe menu slots, room and ride open/close, track ride reset, full repair, exhibit temperature, spirit room theme, habitat and terrarium theme, exhibit gear equip/unequip, room permissions, analysis cancel, renames (staff, guests, animals, exhibits, rides, habitats), adoption dismiss, job assignment from the staff inspector, training cancel from the training menu, and "start visit" on a client.

Two of the old hooks never fired: `BuildLogic.StartBuildPlot` and `CafeUtils.SetFoodOptionDefinitionInSlot` have no callers in the game. The plot inspector calls `FloorAreaPlotInstance.StartBuilding`, and the cafe page writes the slot itself.

**Same PR, second batch** (`Actions/SimSync.cs` and `CharDrop` in `UiActions.cs`):
- **Exhibit awards** were drawn at random on every copy (`ExhibitAwardsManager.InternalProcessAwards`, `EvaluateAward`). Now they are drawn only on the host, and clients get each winner and its inbox message.
- **Theft**: `CrimeManager.ToggleSteal` runs only on the host and is mirrored. Thieves are host guests, so on clients exhibits were never stolen, and the clients' own staff could "recover" exhibits.
- **Hand tool drops**: picking up a staff member, guest or animal and dropping it (`CursorModePlaceCharacter.PlaceInWorld`, then `Character/Dropped`) now reaches the other copies. This covers dropping staff on jobs and zones, and exhibit animals into analysis rooms, vet rooms, aquariums and terrariums.

**Batch 1 after PR 57** (`Actions/HandlerSync.cs`): maintenance priority (the `ECPlayerRequestMaintenance` tag and its icon), donation box collection (`ECDonationStand.CollectRequested`), picking or removing the staff member for a room, performance stage, full maintenance or item job (the widgets' `AssignStaffToJob`/`UnassignJob`, which write the job and staff drop links inline), lecture topic (`ECLectureTalk` plus its event), tour pause (`Tour.IsPaused`), send to vet room, and the exhibit dice spin.

**Batch 2** (`Actions/SimSync.cs`): bankruptcy now starts only on the host (`BankruptcyManager.OnBalanceUpdated` is blocked on clients, which went bankrupt too because the balance is mirrored), and its repossessions are replayed. Guest personal goals complete only on the host. The exhibit dice roll (made in the `ESExhibitDice` job) is applied only on the host, and clients get the host's number.

**Batch 4** (`Actions/HandlerSync.cs`): performance stage emotion toggles (the stage's disabled-emotion set, its callback, and the staff member unassigned) and the choice of performance (`CurrentPerformanceSelected` + `PerformanceStage.PerformanceUpdated`). A lecture topic is no longer applied twice on the client that picked it. The wildlife "sliders" listed before turned out to be read-only displays (`InspectorPageWildlifeOverview` only reads attributes into them), so they are not a gap.

**Batch 6** (`Actions/HandlerSync2.cs`, second machine-code sweep of 1,445 UI handlers and closures): temple activation (`WidgetExhibitTemple.OnClickActivate` writes `ECTemple` and spends devotion inline; a client now asks the host, which pays from its own career, then every copy switches the temple on and raises `TempleActiveStatusChanged`), the guest archetype picker (`WidgetSelectGuestArchetype` closure writes `ECSelectGuestArchetype`), the staff count +/- for rooms and performance stages (`ModifyNumberOfJobs`: every copy now runs the same `EDBStaffJob.Create` + `StaffWorkSchedule.AddEntityJob` + buffer append, or `RemoveJob` + buffer shrink, writing the room's job buffer through its `BufferHeader` as the game does inline), revealing a thief from the guest inspector (the host now runs it for the whole group: `ECGuest.HasBeenRevealed`, the reveal status effect, and `PlayerRevealCriminal` for real criminals), and removing an animal from an aquarium, habitat or terrarium (the inspector's confirm closure raises `Fish/Remove`, `HabitatAnimal/Remove` or `TerrariumAnimal/RemoveFromTerrarium`; the host now runs it and every copy raises the same event). Checked and not gaps: `WidgetPerformanceStageExpertPermission` (nothing in the game's code creates or references it, so it is unused in this build), `Visitor/DismissObjective` only hides the objective panel, tour exhibit remove/move go through the already-synced `Tour` methods, sell, sponsorship, training and firing were already hooked.

**Batch 7** (`Actions/HandlerSync2.cs`): claiming a theme enlightenment reward (`ThemeEnlightenmentMenu` -> `ExhibitKnowledgeRatings.ClaimReward`) now runs on the host first and then on every copy, so the claimed set matches. A repeat claim is refused, because the game gives the reward again on every call.

**Batch 8** (`Sync/AttrSync.cs`): the host stream now also carries two ECS components that Burst jobs write on every copy: `ECExhibit` buzz, thrill, prestige and view count, and `ECFlammable` fire state (burning flag and fire level). Clients set them where they differ. Only the simulated fields are sent; ids, theft flags and upgrade level come through player actions. Still open: `ECKnowledgeObject` (the game has no `SetComponentData` for it), wildlife animal stats, and fire start/stop effects on clients (only the component is set, not `FlammableManager`'s events).

**Batch 9** (`Actions/Decisions.cs`): seeded replays now also carry the game's second random generator. `TPS.Core.Utils.RandomUtils` (`RandomEnum`, `NextFloat`, `NextBool`, `NextInteger`) draws from its own `Il2CppSystem.Random` (`GlobalInstance`), not from `UnityEngine.Random`, so a replay that only set `UnityEngine.Random` could still pick differently (adoption offers, reward exhibit quality, expedition impacts, item spawners). The seed record now holds both states. Expedition completion (`ExpeditionManager.OnExpeditionComplete`: crew shuffle, random staff status effects, kills that make staff MIA, incident effects) is now a seeded host decision too: a client holds its own completion until the host's seed arrives and then runs it under that seed. The `annot` tool gained `usages:<text>`, which lists every metadata usage containing the text (used to check that a generic instance exists in the game).

**Batch 10** (`Actions/HandlerSync2.cs`): the demolish tools' "nuke" (clear the whole level, `FoundationsMenu` closure -> `LevelNukeManager`) now starts on every copy, and its multi-frame `OnUpdate` runs with capture off, so each copy sells its own rooms and items instead of sending hundreds of sell actions. Accepting or rejecting a sponsorship offer from the finance menu (`Sponsorship/Accept` and `/Reject`, whose listeners were not hooked; only the inbox answer and cancel were) is now synced. The staff break toggle (staff inspector and staff list; it ends a break with inline ECS writes) is synced by running the inspector's own handler on each copy. Fantasy stat points assigned to staff (`AssignFantasyStatsPanel`) are sent as the resulting values; before, the attribute stream would have put the host's old values back on the client that assigned them. Noted, not fixed: `LitterManager` relocates stray items to a random free spot on each copy (`FindRandomFreePositionForLitterItem`), and the expedition reward scene generates painting/sculpture art data (`DynamicArtManager.GenerateArtData`) only on the claiming copy.

**Batch 11** (`Actions/InventoryPlace.cs`, `Actions/MuseumSystems.cs`): the host now reads its state extras (rating, act, applicants, research, the attribute chunk) at most every 0.2 s. `ReadHostState` is polled every 50 ms for the pause/speed key, and each poll moved the attribute round robin forward, so about 5 of every 6 chunks never reached clients. Placing something new from storage was missing on the other copies: `Inventory.PlaceInventoryItem` makes a new entity from an inventory record (storage menu, ride buy, expedition "place now", reward exhibits), and its placement was reported as `MoveItem inv=1` with an id only the placing copy knew. A copy that doesn't know the id now finds the same object locally: first a stored exhibit of that item, then the matching record (exhibit and seed), else a new item of that definition. It runs the game's own inventory code with the cursor push and mouse warp turned off. Replays no longer take over the other player's cursor. Expedition "place now" stores the exhibit on every copy except the claimer's, and adoption and sponsor-item replays make the object with the host's ids but leave the cursor alone. Still open: if the player cancels an adoption or sponsor placement, the object stays unplaced on the other copies. A ride bought by a client is not charged on the host, and its upgrade level and ride data are not carried. Selling or releasing from the storage menu (`InventoryMenu.Sell`, which pays, raises `ReleasedAnimal` and removes the object inline) is now run by the host, and every copy removes the same stored exhibit or cargo. Perks belong to each player's career, so a client sells its own and only the money goes to the host. Not live-tested.

**Batch 12** (`Actions/HandlerSync3.cs`): choosing an enhancer's or a temple's type (`InspectorPageEnhancerItemOverview.AssignEnhancerType`, `WidgetExhibitTemple.AssignEnhancerType`) writes `ECEnhancerObject.TypeDefinition` and `StatusEffect` inline and raises `Item/EnhancerTypeChanged`. The host now runs it, and every copy makes the same writes and raises the same event. Not live-tested.

## Still open

### Player actions not synced yet

| Action | Game code (from the call graph) | Why it isn't done yet |
|---|---|---|
| Buy a ride upgrade from the ride building menu | `RideBuildingMenu_Item.OnClickBuyRide` places an inventory exhibit, then upgrades the item and writes `ECFunctional`/`ECExhibitRide` inline [asm] | Placement is synced (batch 11), but other copies get a base-level ride. The cost of a client's buy is not charged on the host |
| Staff outfits, entertainer outfits | `StaffCustomisationMenu`, `CharacterManager.AddOrUpdateOutfitForSpecialisation`, `EntertainerTour.AssignOutfit` | Cosmetic |
| Smelter, mulcher, item-on-item drops | `DropOnItem_Validator_*`, `Item/DroppedOnItem` | The drop goes through the item cursor: check it in the live test |
| Location map rewards, POI unlock | `LocationMapObjectivesPanel.OnClaimRewardClicked` -> `RewardUtils.GiveAllRewards`, `WorldMap.UnlockPOI` | World map, outside the level: each player's own career. Left alone (host's career wins in the level) |
| Twitch viewer events | `Twitch.*` | Host only, blocked on clients (already) |

### Career data is per player

Animal adoption offers (`Metagame.AnimalAdoptions`), kudosh unlocks (`Metagame.UnlockItem`), outfits, devotion, world map POIs and the sticker book live in each player's own career, not in the level.

**Decided: the host's career counts while joined (batch 3, `Actions/Career.cs`).** The client's career save is never changed, because it is that player's own progress. Instead, the host refuses a client's action that needs something the host's career lacks. That covers placing an item the host hasn't unlocked (refused only when the item costs kudosh, isn't initially available, and both `Metagame.HasUnlocked` and `IsAvailable` say no) and adopting an animal the host's career doesn't offer. The client gets the refusal message.

Still open: clients still *see* their own offers and unlock lists, so they can pick something that then gets refused. Showing the host's lists would mean writing into the client's career, so it is not done. Rooms, outfits, devotion and map rewards are not checked yet.

### Simulation that still runs on every copy

**Burst/ECS jobs (cannot be patched):** wildlife, fish and terrarium breeding and deaths (`ESWildlifeAnimal_Update_Job` and others), exhibit buzz, knowledge and prestige, item condition and breakdowns, staff needs and XP, fire spread (fire state mirrored now, batch 8), litter. The parts that guests drive now only change on the host (clients show guest puppets), so clients drift on exhibit buzz and knowledge, museum level and guest stats. Recommended fix: a slow host stream of per-entity values (buzz, knowledge, condition, animal stats), plus a periodic soft resync (reload the host save) as the catch-all.

**Batch 5** (`Sync/AttrSync.cs`): the slow host stream is in. Every host state (4 per second) carries the generic attribute values of the next 8 items and staff members in a round robin (`GenericAttributeLogic.CreateSaveData` on the host, `TrySetValueByID` on clients where a value differs). Item condition, staff needs and every other stat kept as a generic attribute now converge to the host's. It can be switched off with `attr_sync=0` in coop.cfg, and `attr_per_tick` sets the chunk size. Still open: values kept in ECS components rather than generic attributes (some exhibit buzz and knowledge state, `ECWildlifeAnimal` health, food and breeding), wildlife and fish entities that are not level objects, and the soft resync (reloading the host's save) as a catch-all.

**Managed systems with their own randomness or guest input:** `CrimeManager` raids and criminal assignment (theft is mirrored now), `DynamicArtManager`/`StudioManager` (random paintings and sculptures, made by an async task: needs a result mirror of the produced art data), `PerformanceStageManager`, ghost events, `FlammableManager`, `ScienceMaterialManager` (its changes come from expeditions, workshop projects, map rewards and mulching, which are synced as player actions, except mulching), analysis and vet room completion rewards, `MIAManager` (its entries come from expedition kills, seeded now), `MuseumStatsManager`, `LitterManager`, `PopUpChallengeManager`. Each needs the same treatment as awards: block on clients and mirror the host's results.

### Hooks that never fire

`TicketPriceManager.SetTicketPrice` (in Patches.cs) has no callers. The ticket price menu uses `GlobalPrices.SetPrice`, which Pricing.cs already captures, so nothing is lost. `BuildLogic.StartBuildPlot` and `CafeUtils.SetFoodOptionDefinitionInSlot` are covered by PR 57. Other zero-caller targets are event listeners, UI handlers or virtual methods, which is expected.
