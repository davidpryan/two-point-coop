# Two Point Museum co-op: first look

New here? Read [CONTEXT.md](CONTEXT.md) first: a one-page summary of the code, rules and status.

Status: feature-complete first pass (join by save transfer, up to 4 players, co-op window, all major player actions, host-only outcomes). Builds in the cloud; only the skeleton has run on the PC so far, and nothing has been played in a museum yet. The Hospital mod in `src/` is the main line; this folder is the Museum spike.

Tags: **[file]** read from the installed game files, **[IL-names]** from the IL2CPP metadata (names only, nothing run), **[web]** from public pages, **[guess]** not checked.

## What the install says (BIG-DIPPER, `D:\SteamLibrary\steamapps\common\Two Point Museum`)

| Fact | Value | Source |
|---|---|---|
| Game build | `12.1.249096+2026-11-10.2358` (`version.txt`) | [file] |
| Exe / data folder | `TPM.exe`, `TPM_Data` | [file] |
| Backend | IL2CPP: `GameAssembly.dll` (385 MB), `TPM_Data/il2cpp_data/Metadata/global-metadata.dat` (23 MB) | [file] |
| Metadata | Version 31, normal magic `0xFAB11BAF`, not encrypted; 31,022 types, 170,560 methods, 154 assemblies | [file] |
| Unity | 6000.0.63f1, IL2CPP metadata v31.1 | [run] |
| Single instance | `boot.config` has `single-instance=` (on) | [file] |
| Steam wrapper | `Steamworks.dll` is a **stripped Steamworks.NET**: only 14 `Steam*` types survive (SteamAPI, SteamApps, SteamClient, SteamFriends, SteamUser, SteamUGC, SteamUtils…). **No SteamMatchmaking or SteamNetworking**, so the mod must bring its own Steamworks.NET build or call `steam_api64.dll` directly for lobbies/P2P | [run] |
| Online | PlayFab, EOS (`com.playeveryware.eos`), Twitch, Socket.IO | [file] |
| DRM | Denuvo Anti-Tamper per SteamDB; no sign it was removed | [web] |
| Simulation | **Unity Entities (DOTS) + Burst + Latios Framework**: 411 ECS systems in `TPS.Game`, 759 Burst direct-call stubs, `StreamingAssets/EntityScenes` | [IL-names] [file] |

## The big difference from Hospital

Hospital is Mono: Harmony patches any method, and the whole simulation is plain C#. Museum is split in two:

1. **Managed managers** (IL2CPP-compiled C#, reachable from a BepInEx IL2CPP plugin through Il2CppInterop). The player-facing chokepoints all live here, and they have nearly the same names as Hospital's: `GameTime.IncreaseTimeScale/TogglePause`, `FinanceManager.ModifyBalance`, `LoanManager.TakeOutLoan`, `StaffManager.AddStaff/RemoveStaff`, `JobApplicantManager.RefillAllPools`, `ResearchManager.StartProject`, `CursorModePlaceItem.PlaceItem`, `CursorModeRoomBuild.CompleteBuild`, `LevelManager.RequestSave/LoadSaveData`, plus 45 `*Manager` classes with `Save`/`Load`. See [hooks/candidates-12.1.249096.txt](hooks/candidates-12.1.249096.txt). [IL-names]
2. **ECS/Burst systems** for characters: visitor and staff AI (`ESAction*`, `*ScoreJob`, `*UpdateJob`), task graphs, needs. Burst code is native and **cannot be Harmony-patched**, and its randomness cannot be routed through our `Decisions` channel.

So the Hospital design carries over for **player actions, money, time, staff hiring, research, saves and join**, but **not** for "host decides every random roll" on visitors. For visitors and staff movement the options are, in order of preference:

- **A. Host-only spawns + entity snapshots.** Block spawns on clients (managed `CharacterManager.SpawnCharacterImplementation`, `VisitorManager.CreateGroup`), have the host send `EntityState` for each character (position, target, a few props) through the existing `Snapdelta`, and on the client freeze the AI for host-owned characters (disable their action components or the system groups) so they are puppets. Most work, best result.
- **B. Let visitors diverge.** Sync only buildings, items, money, time, staff and periodic per-manager state; visitors on clients are cosmetic and corrected by state (ratings, money) from the host. Fastest to a playable build; players may see different visitors.
- **C. Lockstep ECS.** Not realistic: frame-sliced jobs, unseeded randomness, Burst.

Recommend B first (playable sooner, proves the plumbing), then A for characters players interact with (staff, VIPs, inspections).

## Toolchain

- **Loader: BepInEx 6 IL2CPP bleeding edge** be.793 with Il2CppInterop 1.5.3: works on this game with our preloader fix (below). [run]
- **Proof injection works:** TPM Mod Engine (github.com/coding-dex/TPM-Mod-Engine) loads through a `winhttp.dll` proxy, the same method BepInEx uses, and is maintained through build 8.0 at least. So Denuvo does not block proxy-DLL loading. It is closed in method (no hook API documented). [web]
- **Fallback loader:** MelonLoader 0.7.x if BepInEx fails on Unity 6.
- **Patching rules under Il2CppInterop:** prefix/postfix only (no transpilers); generic methods, constructors and methods inlined into native callers are unreliable; virtual calls via the native vtable may skip a patch. Prefer patching the outer, non-generic manager method, and **listen to `TPS.Core.GameEvents`** (518 `GameEvent/*` types: `Cursor/ItemPlacementPerformed`, `Staff/Hire`, `FloorArea/ConstructionStarted`…) instead of patching where possible. [web] [IL-names]
- **Recon tool:** [tools/il2cpp-meta-dump.py](tools/il2cpp-meta-dump.py) lists every type and method name from `global-metadata.dat` in seconds, with no decompiler. Signatures and addresses need Cpp2IL or Il2CppDumper (GitHub downloads are blocked in the cloud container; run them on the PC).

## Denuvo

- Present. It does not stop proxy-DLL loaders (TPM Mod Engine is the evidence) [web]. It does mean **no patching `GameAssembly.dll` on disk**; everything is runtime hooks.
- Every game patch changes `GameAssembly.dll`, so BepInEx regenerates interop assemblies and our hooks must be re-checked (as `hooks-1.30.0.txt` does for Hospital). Major builds came every few months in 2025–26, plus the Rides & Relics DLC (Oct 2026). [web]
- Two copies on one PC share one machine and one Steam account, so they should not count as a Denuvo hardware change [guess].

## Two copies on one PC

Works: see "PC test results". Each copy has `steam_appid.txt` = 2185060 and `single-instance=` removed from its own `boot.config`. Product-name patch for separate save folders: [scripts/make-test-copies.ps1](scripts/make-test-copies.ps1) (written, not yet run on the PC); scripted runs with no screen control: [AUTOTEST.md](AUTOTEST.md). PlayFab/EOS sign in as the real account in both copies: treat test runs as live.

## What we reuse from the Hospital repo

| Piece | Reuse | Notes |
|---|---|---|
| `src/Core` (Transport, Protocol, Hostask, Decisions, Snapdelta, NetIds, StateHash, Joincheck, CoopSession, Contract) | **As is**, compiled into the BepInEx plugin (net6 can build C# 6 sources) | Game-free by design |
| `Net/SteamTransport.cs` | Probably, with our own Steamworks.NET | The game's copy lacks the matchmaking/networking classes; ship a full `com.rlabrecque.steamworks.net` built for net6, or P/Invoke `steam_api64.dll`. TCP first |
| `Coop/Contract.cs` `IGameBridge`, `ActionKind` | Interface yes | Needs Museum kinds (expeditions, exhibits, tours, ticket price, rides, zones). Propose as a small separate contract PR so Hospital is not disturbed |
| `src/Mod` (UMM, Harmony on Mono, Bridge) | **No**, only the patterns | New `museum/src` BepInEx plugin with its own bridge |
| tests, `tools/test.sh`, Windows test-copy scripts | Tests yes; scripts adapted | |

Rough share: the networking/session half (about 7,000 lines in `src/Core`) carries over; the game bridge is new work.

## Build order

1. **Loader spike (done, see above; live hook check pending):** test copy, BepInEx 6 IL2CPP, hello-world plugin that logs the level name and balance and subscribes to one `GameEvents` event. Answers: does BepInEx work on Unity 6 here, does Denuvo object, can two copies run.
2. **Recon (2–3 days):** Cpp2IL/Il2CppDumper on the PC for signatures; confirm each candidate hook fires with a log-only postfix; map save format (`IGameSystemSave<T>` per manager).
3. **Skeleton (1 week):** plugin builds Core, TCP join on 127.0.0.1, Joincheck, shared cursor, host-owned time and pause.
4. **Shared building and money (1–2 weeks):** place/sell/build requests, balance mirror, join by streaming the host save (option B for visitors).
5. **Staff, research, expeditions (2–4 weeks).**
6. **Characters as puppets (option A), events, DLC:** open-ended; this is where the ECS risk sits.

## PC test results (2026-12-10, BIG-DIPPER, copies in `D:\tpm-coop-test`) [run]

- **Two copies at once:** copy B started while A ran; both reached the main menu on one Steam account, no "already running" or Steam error. Changes in each copy: `steam_appid.txt` = 2185060, `single-instance=` removed from `TPM_Data\boot.config`. (Product-name patching for separate save folders not done yet: both copies write to the same LocalLow folder.)
- **Denuvo:** no dialog; the unmodded copy and the BepInEx copy both reach the menu and log in to Steam.
- **BepInEx 6.0.0-be.793** (Il2CppInterop 1.5.3, HarmonyX 2.10.2, bundled .NET 6.0.7): generates 185 interop DLLs including `TPS.Game.dll`, then the chainloader aborts: `Required target method GenericMethod::GetMethod not found` (Il2CppInterop's ClassInjector cannot set up on Unity 6000.0.63).
- **Workaround:** [hello/Patcher](hello/Patcher/Patcher.cs), a BepInEx preloader patcher (`BepInEx\patchers\`) that skips `IL2CPPChainloader.SetupUnityLogging`. With it the chainloader finishes and [hello/Plugin](hello/Plugin/Plugin.cs) loads and Harmony-patches `TPS.Game.GameTime.TogglePause` without error. The postfix has **not yet been seen firing** (needs a museum loaded and pause pressed).
- **Consequences:** while ClassInjector is broken, mods **cannot inject their own MonoBehaviours** (`AddComponent<OurType>`). The co-op session must be pumped from a Harmony postfix on a per-frame game method (candidate: `LevelManager.Update`) instead of its own component. The game's crash reporter fails to start under BepInEx.
- **Real install and saves:** unchanged (names, sizes, mtimes of 9,323 files and SHA-256 of 5 key files compared before and after; [scripts/baseline.ps1](scripts/baseline.ps1)).

Build on the PC: `D:\tpm-coop-test\tools\dotnet\dotnet.exe build hello\Patcher -c Release` (and `hello\Plugin`); references come from `$(GameDir)\BepInEx\core` and `\interop` (default `D:\tpm-coop-test\A`, override with `-p:GameDir=`). Put `TpmCoopPreloadFix.dll` in `BepInEx\patchers\` and `TpmCoopHello.dll` in `BepInEx\plugins\`.

## Plugin skeleton ([src/](src/)) [run: builds, patches install; not yet played]

`TpmCoop.dll` compiles `src/Core` in as source and runs a `CoopSession` over TCP. Built on the PC with `dotnet build museum\src\TpmCoop.csproj -c Release -p:GameDir=D:\tpm-coop-test\A`; needs the preload fix in `BepInEx\patchers`. In copy A all 7 Harmony targets patched, and the `GameApp.Update` postfix pump runs every frame (the session logged "host: waiting for a museum" at the main menu).

- `coop.cfg` next to `TPM.exe` (all keys optional, see [src/CoopCfg.cs](src/CoopCfg.cs)): `role=host|client|solo` (start in co-op at boot), `ip=127.0.0.1`, `port=7787` (default; 7777 is used by the Kingmaker test copies), `name=A`, `retries=5`, `retry_seconds=2`, `retry_max_seconds=30`, `load_timeout=300`, `max_players=4`, `hotkey=F8`, `ui=1`, `allow_other_version=0`, `digest_counts=1` (0 = leave the drift counts out of the digest). Also `password`, `lan=1`, `recent`, `show_feed`, `show_chat`, `show_cursors` (1), `pingkey=G`, `jumpkey=H`. The window writes `name`, `ip`, `port`, `password`, `recent` and the `show_` switches back; `role` is never written.
- Synced so far: pause and speed (client requests, host decides), ticket price, balance (host-owned); feature files in `src/Actions/` add the rest.
- Join streams the host's real save (below).
- Build notes: `PlayerInfo` exists in both `Core.Coop` and `Core.Net` (alias it); the interop `UnityEngine.CoreModule.dll` must be referenced with an alias because it carries its own `NullableAttribute`.
- The host listens on all interfaces (Core's `Transport.Listen`), so Windows Firewall may ask once.

## Hosting and joining (runtime, up to 4 players) [built; not yet run]

- **Window:** F8 (or the "Co-op (F8)" button at the main menu), the same parts as Hospital's: name, password, host and join by address, games on the network, recent hosts, Steam friends, addresses with Copy, download bar, sync line, resync, "Report a desync", players with permissions, Go to, Remove / Allow back, switches for feed, chat and pointers. Outside the window: notices, chat, who-did-what feed, sync badge, Tab list, other players' pointers, pings, edge arrows. Host/join/leave work at any time without a restart (same `CoopController` as Hospital 0.6.0).
- **Hotkeys** (work with or without the window): F8 window, Ctrl+F8 host on the cfg port, Shift+F8 join the cfg ip:port, Ctrl+Shift+F8 leave. In a session: Enter/T chat, Tab players, G ping, H look at a ping (T, G, H give way to the game's own keys, read from its Input System asset).
- **Permissions:** `src/OpTable.cs` says for every GameSpecific op which of Build / Staff / Money / Speed it needs, how the feed and refusals word it, and whether a refusal needs a resync (the game already changed it locally). `tests/MuseumOpsTest.cs` fails when an op registered with `ActionRegistry.OnOp` is not in it.
- **DLC check** (`src/Dlc.cs`): the content packs (`DLCName.DLC1`...) from `Platform.Instance.IsDLCInstalled`; not compared when the game cannot tell.
- **Host:** load a museum, then Host. Clients may join while you play; the game pauses while one loads (Core `PauseDuringJoin`).
- **Client:** Join from the main menu, the career map or your own museum. Needs a career save on this copy (any slot): the host's museum is loaded inside your career context. Your own museum is saved first (normal quicksave into your slot) if you join from inside it. From then until you are back at the main menu, **nothing is saved** (autosave, quicksave, career, sandbox settings are all blocked), so neither the host's museum nor anything earned in it reaches your slots. Leave (or a host refusal, or used-up reconnects) takes you to the main menu without saving.
- **Reconnects:** a lost link retries with backoff (`retries`, `retry_seconds`, `retry_max_seconds`); each reconnect reloads the host's save.

## Save transfer (join and resync) [IL names; guess where marked]

Code: [src/Join/](src/Join/). Payload = small header (magic `TPM1`, game version, level id/name, sandbox flag, `NextLevelID`) + the game's own level save file.

- **Host** (synchronous, `Snapshot.HostSave`): `LevelSaveDataCreator.CreateSaveData(level, ref data)` -> `new SaveFileHeader(ref data)` -> `SaveSystem.SaveRepairedLevel(ref data, ref header)` with `SaveSystem.GetLevelFileInfo` / `GetFileInfoFromSaveName` redirected to `BepInEx\coop-scratch\coopsnap-host.*` (per copy). Only one level file is written; no slot file. [guess: `SaveRepairedLevel` writes synchronously and may also refresh the host's career header; if no file appears the join is refused with a log line.]
- **Client** (`JoinFlow`, one step per frame, every wait has a timeout): main menu -> `GameModeFrontend.OnContinueSaveSlot(most recent slot)` -> career map -> `MetagameMapManager.ExecuteLoadLevel(host level, StartOrContinue)`; or, already in a level, `GameApp.QuickLoadRoutine(header, config)`. While it loads, `LevelManager.LoadSaveData`, `SaveSystem.GetSaveForLevel` / `GetSaveHeaderForLevelID` / `DoesLevelSaveFileExist` answer with the host's file (`SaveGuard.cs`). Done when `LevelManager.State` is Loaded and GameTime is up.
- **Sandbox hosts:** loaded in the client's career context [guess: sandbox-only unlocks may differ on the client].

## Object ids (src/Ids/GameIds.cs) [IL]

Rooms, floor areas, items and all characters are `TPS.Core.Entities.ManagedEntity` with a persistent `long ID`, drawn from `ManagedEntityDirectory.NextLevelID` (public setter) and saved as `LevelSaveData.NextManagedEntityID`; lookup via `ManagedEntityDirectory.TryGetReference(long, out ManagedEntity, bool)`. Staff jobs are not entities (int ids from `StaffJobInstanceNextID`): refer to them by room + job definition. Drift strategy: the host stamps the counter into each action (`Args["nid"]`, done by `MuseumBridge.Gate`/`Apply` and `Sys.Capture`); a client replays creating actions inside `using (GameIds.Pin(a)) { ... }` (perk add, expedition reward claim) or creates objects with an explicit savedID (`GameIds.SavedId`/`Bind`: items, rooms, floor areas); client-only spawns use a separate range (2^40 + counter); `GameIds.Rebind` re-keys an object as a last resort (not for characters: their ECS entity keeps the old id).

`GameIds` is the only id service: BuildNet's and Sys's lookups (`Ent/Item/Area/Room/SavedId/Bind/All/Def/DefId`, `Sys.Ref/Staff/IdOf/Def`) are thin forwarders, and the old name-pairing `StaffIds` map is gone. Actions always carry the host's id (`GameIds.HostId(e)`); handlers resolve it through one exception map (`GameIds.Map/Local/HostOf`, identity for nearly everything, cleared on level load). Definitions (`ScriptableObjectWithID.ID`) come from the level's DefinitionsDatabase or a per-type asset scan (a miss rescans at most every 2 s). ECS entities (perks) are named by the host id of their managed object (`ManagedEntityQueries.GetManagedID`, `ManagedEntity.Entity`).

**Staff hired during a session get the host's id on clients** [IL names; guess: `CharacterLogic.OnStaffHire` creates the StaffInstance]: the host reports its id counter at the start of that listener (decision `staff.hire`); a client runs its own `OnStaffHire` only under that counter (`GameIds.PinCounter`), holding the hire until the decision arrives (at most 10 s, then it runs with a local id). `staff.hired` (the real id, from `StaffManager.AddStaff`) is checked on the client and mapped if it still differs.

## The co-op window without ClassInjector (src/Ui/)

(a) `UiHost` adds the game's own `TPS.Core.Rendering.SRPBatcherProfiler` (a MonoBehaviour with `OnGUI`) to a DontDestroyOnLoad object and Harmony-prefixes its `OnGUI` to draw our IMGUI; its `Awake`/`Update` are skipped for our instance only (pointer check). Only IMGUI calls that survived stripping are used (`GUI.Box/Label/Button`, see `Skin.cs`); no `GUI.Window` (needs a delegate). The game never calls `UnityEngine.Input`, so IMGUI may get no mouse or key events: `UiInput` believes IMGUI once it has delivered one and reads the Input System's mouse and keyboard until then, and text boxes are our own (Core `TextEntry`). While one has the keyboard the game is told with its own `GameApp.OnEditingTextChanged`. `LocalView` reads the pointer (`CursorManager.WorldPosition`), moves the camera (`TopDownCameraLogic`) and reads the cursor mode for "what is this player doing"; each such call fails alone. [built; not yet run] (b) If OnGUI never fires within 10 s: hotkeys keep working and toasts also appear as the game's in-world messages (`InWorldMessages.ShowMessage`).

## ClassInjector experiment (hello/Patcher)

Opt-in: environment variable `TPM_COOP_CLASSINJECTOR=1` or `BepInEx\config\tpm.coop.preloadfix.cfg` `[ClassInjector] TryFix = true`. The patcher then turns Il2CppInterop's `Hook<T>.TargetMethodNotFound` into a logged no-op for the `GenericMethod_GetMethod*` hooks only, so `InjectorHelpers.Setup` carries on (only generic methods of injected classes lose their inflation hook), and leaves `SetupUnityLogging` alone. Any other missing hook still throws (then turn it off). Default stays: skip `SetupUnityLogging`.

**Il2CppInterop 1.6.0** (nuget, decompiled and diffed against BepInEx be.793's 1.5.3): the Unity 6 `GenericMethod_GetMethod_Unity6_Hook` and its xref walk from `il2cpp_object_get_virtual_method` are unchanged, so 1.6.0 alone probably does not fix our error. It does add: signature scans limited to committed, readable memory regions (`VirtualQuery`; relevant to Denuvo-protected `GameAssembly.dll`), one more `Class::Init` signature, one more `GetFieldDefaultValue` signature and a Unity 6000.3 inlining case. Swapping `Il2CppInterop.Runtime.dll` + `Il2CppInterop.Common.dll` in `BepInEx\core` is plausible (same public API; also needs `TerraFX.Interop.Windows.dll`), but untested and worth trying only together with the flag above.

## Feature coverage (built in the cloud, not yet run in the game)

Each player action is intercepted on a client (request to the host, nothing changes locally) and captured on the host (runs natively, sent to clients with `done=1`). Handlers live in `src/Actions/`, one file per area, registered in `ActionRegistry.RegisterAll`.

| Area | Synced | Files |
|---|---|---|
| Time, prices | pause, speed, ticket price, global and per-item prices, cafe food slots | TimeAndPrice.cs, Pricing.cs |
| Items | place (incl. exhibits, from inventory: storage, ride buys, expedition "place now", adoptions and sponsor items are found or made on the other copies; selling and releasing from storage, with the swatch and tint picked on the cursor), move, sell/delete, release animal; the host checks funds first | Items.cs, InventoryPlace.cs, InventorySell.cs, BuildNet.cs, Funds.cs |
| Item extras | tint colour [IL: `GameItemInstance.SetTintColors`], swatch [IL: `SetCustomisation`], upgrade request/cancel (raised again as `GameEvent/Item/RequestUpgrade`/`CancelUpgrade` [guess: FinanceManager and StaffWorkSchedule are the listeners that matter]); upgrade work is done by the host's staff only (clients skip `StaffWorkSchedule.AddUpgradeJob`) and its completion is replayed with `GameItemInstance.Upgrade` and the host's new id [guess]; procedural (drawn) items: `CreateGameItem` + `SetEndPoints` + `ProcessAndBroadcastItemPlacement` [guess: the cursor's commit] | ItemsExtra.cs |
| Queues | authored queue lanes (add, cut, entrance), fence and floor, mirrored as whole state through `AuthoredQueueBuilder.Save/Load(ref InteractionLocatorSaveData)` [IL] (nodes are (cell, flags) in an ECS buffer); a client's edit is undone locally until the host's state arrives; host charges floor cost per added node [guess] | Queues.cs |
| Track rides | edit session (`TrackStartEdit`/`TrackEndEdit` seen in ECPTrackRide's listener, raised again elsewhere), support height/banking, track piece, decoration and its position, add support, add/remove train, all through `TrackRideUtils` statics [IL]; pieces are named by their support item; the host charges a client's session the rise in `CalculateTrackRideCost` [guess] | Rides.cs |
| Rooms and plots | build, edit/resize, move, sell room, buy/expand plot (rooms carry their build-mode items); funds check before a client's room | Building.cs |
| Renovations | a client's renovation: the resulting shape, sold items and new items by world position; the host applies it at once as a resize (no construction phase) [guess]; the host's renovation areas, their cancel and their merge (`AddRenovationArea`, `ApplyCompletedRenovationArea`) [guess] | Renovations.cs |
| Construction over time | progress is the host's: clients never advance it (`SetConstructionProgress`, `SetConstructionProgressAndExit`, the `ConstructionProgress` setter are skipped) and get the host's values every 2 s while anything is being built [guess: those are the managed paths builders reach] | Construction.cs |
| Decor | floor tiles, wallpaper, landscaping | Decor.cs |
| Staff | hire/reject/advertise, fire, salary and pay rise, training, zone assignment and job exclusions; hires keep the host's staff id | Staff.cs |
| Staff extras | break settings sliders [IL], send on break / back to work [guess: replayed through a staff inspector], level-ups mirrored from the host [IL names; guess: SetLevel + CalculateRank], fantasy stats [guess], staff zones drawn/edited/renamed (whole zone state at drag end; client-made zones get ids 1,000,000 x player + n) [IL names], Twitch viewer staff blocked on clients | StaffExtras.cs |
| Perks | choose / remove a perk on an exhibit, item or staff slot (PerksManager.OnAddPerk/OnRemovePerk listeners) [IL names; guess: by-ref struct listener patch]; installs run as sim on each copy | Perks.cs |
| Economy | loans, marketing campaigns, inbox choices, sponsorship, auctions | Economy.cs |
| Research and workshop | start/end research, greenlight, workshop projects; host-owned progress and completion | Research.cs |
| Expeditions | start, dilemma choices, rewards (host decides), recall (cancel), reward claim [IL names; guess: claim = RewardClaimed listener] | Expeditions.cs |
| Other | animal adoption, tours | MuseumSystems.cs |
| Menu actions found by the call-graph sweep | plot buy from the plot inspector, cafe menu slots (the page writes the slot itself), room and ride open/close, track ride reset, full repair, exhibit temperature, spirit room and habitat/terrarium themes, exhibit gear, room permissions, analysis cancel, renames (staff, guests, animals, exhibits, rides, habitats), adoption dismiss, job assignment from the staff inspector, training cancel from the training menu, "start visit" on a client; gated only while the player's menu handler runs (`UiScope`), since the sim calls the same methods | UiActions.cs |
| Simulation made host-only by the sweep | exhibit awards (drawn on the host, winners replayed), theft (`CrimeManager.ToggleSteal` mirrored), hand-tool drops of staff/guests/animals (`Character/Dropped` raised on the other copies). See [GAPS.md](GAPS.md) for what is still open | SimSync.cs, UiActions.cs |
| Menu actions read from machine code | maintenance priority, donation box collection, picking or removing staff for room, stage, full maintenance and item jobs, lecture topic, tour pause, send to vet room, dice spin, temple activation, enhancer and temple type choice, ride regular maintenance toggle, guest archetype picker, reveal thief, staff count +/- for rooms and stages, theme enlightenment reward claims, level nuke, sponsorship accept/reject, staff break toggle, fantasy stat points, removing an animal from its aquarium, habitat or terrarium | HandlerSync.cs, HandlerSync2.cs (read with tools/annot, see [GAPS.md](GAPS.md)) |
| Host-only outcomes | applicants, temporary exhibits, sponsors, auctions, VIPs/inspections/visitor groups, level-wide events, adoption pools, objectives: generated on the host, sent through the decisions channel (seeded replay or results) | Decisions.cs |
| Host state | balance, speed, pause, ticket price, rating, act, id counter, research points | MuseumBridge.cs |
| Digest | balance, speed, pause, ticket, and counts that must match: n.rooms, n.items, n.staff, n.exped, n.loans, n.research (cached, at most once per second and after each applied action; `digest_counts=0` in coop.cfg turns the counts off) | DigestCounts.cs |
| Guests | host-only guest spawning, guest puppets on clients (position, facing), fallback/stray reconciliation, staff position snaps, guest income host-only | Sync/Guests.cs, Sync/GuestSpawn.cs, Sync/GuestEconomy.cs |

Not covered yet: perk installs (sim on each copy), staff XP between level-ups (each copy's own work), the breaks menu sliders on other players' screens (the values sync, an open menu does not move), Twitch viewer staff on clients (the host may hire them; clients then lack that staff member). Building gaps [guess]: a client's "add support" runs `AddTrackSupport` on the host, which may hand the new support to the host's own cursor; the track ride colour picker is synced only if it ends in `SetTintColors`; wallpaper on procedural walls; train runs; queue items' visitors. Guest AI runs only on the host (clients show puppets, see "Guest sync"); staff AI runs on every copy and is only position-corrected.

Research projects live in each player's own career save, so the lists can differ. The host's project ids drive: a client asking for a project the host's career lacks is refused with a toast; a client replaying a host project its career lacks keeps the room idle and remembers it (counted in the digest, so it is not drift). Points and completion are the host's (clients do not run `ResearchManager.Contribute`; `rsch` in HostState, decision `research.done`).

## Guest sync (option A, first cut) [built in the cloud; not yet run]

Code: [src/Sync/](src/Sync/). Tags as above; **[IL]** = method exists in the build 12.1.249096 interop signatures, **[guess]** = behaviour not checked in the game.

- **Spawning is the host's.** On a client in a live session: `GuestsManager.SpawnGuest()` (the arrival timer [guess]) and `GuestsManager.TryCreateGroup` are skipped [IL]. On the host `TryCreateGroup` runs and is sent as decision `guest.group` (UnityEngine.Random seed, group definition id, flags, id counter); the client replays it under that seed inside `GameIds.Pin`, so the group and [guess] its guests get the host's ids. `SpawnGuest(GuestInstance, ...)` / `SpawnGuestAdvanced` [IL] refuse a guest with a client-range id (a local path the host never saw); host-range guests (join save, replayed groups) spawn and arrive normally.
- **Entity stream (SessionOptions.EntityHz, 2 Hz).** `ReadEntities` sends every `CharacterManager.GuestInstances` entry: NetId = game id, Kind `g`, position from `CharacterInstance.Position` and Props `r` (yaw, 5° steps, from `Rotation`), `arch` (archetype id), `grp` (group id), `a` (`ECActionEvaluatorExtensions.GetCurrentActionType`), `u`=1 while not spawned; spawned staff as Kind `s` (position); a `meta` entry (NetId 0) says the host syncs guests. All managed accessors [IL]; no ECS component is read directly.
- **Client puppets.** A host guest the client has by id gets `SetActionsEnabled(false)` [IL; guess: it stops the ECS action evaluation for that character], re-asserted every 2 s, and is moved to the host's position by a per-frame interpolated `CharacterInstance.Warp` (`guest_move=lerp`, default) or a snap per frame (`snap`); > 6 m is always snapped; facing via `NavAgent.RotateTowards` [guess]. Puppets do not play walk animations [guess].
- **Reconciliation.** Host guest missing on the client for 3 s: fallback `new GuestInstance(archetype, null, null)` + `GuestsManager.SpawnGuest` at the host's position with a client-range id, mapped host id -> local id (no group) [guess]; destroyed again if the real one appears. Client guest not in the host's list for 1.5 s: `CharacterManager.DestroyCharacter`. Host guest present but never spawned on the client for 8 s: spawned at the host's position. Staff more than 8 m off are warped (at most every 5 s each); staff AI keeps running everywhere.
- **Money.** On a client, `FinanceManager.ModifyBalance` (both overloads) and `ModifyBalanceAsEarned` with guest-income budget types (Donation, ItemsIncome, TicketSales, GiftShop, FoodSales, Tours, RideTickets, VIPSale, TrackRide) or a `GuestInstance` source, and `EarnFromItem`, are skipped outside bridge applies, so the mirrored balance does not flicker and client monthly summaries do not count phantom income [IL; guess that every guest payment goes through these]. Ratings were already mirrored (`MuseumSystems`).
- **coop.cfg:** `guest_sync=1` (0 = option B: host sends nothing / client keeps its own guests), `guest_ai=0` (1 = client guests keep their AI, snapped only when 4 m off), `guest_move=lerp|snap`, `guest_fallback=1`, `staff_snap=1`.
- **Attribute stream:** the host sends the generic attribute values (condition, needs and other stats) of 8 items or staff members with each host state, round robin, and clients take them over (`src/Sync/AttrSync.cs`). coop.cfg: `attr_sync=1` (0 = off), `attr_per_tick=8`.
- **Known gaps:** VIPs/inspectors (`VisitorInstance`) and their groups are replayed by the existing `visitor.*` decisions without `Pin`, so their companions drift to fallbacks; guest stats in `GuestsManager` (paid guests, monthly counts) are not mirrored; puppets do not occupy seats/queues on the client; walking animation would need `NavMeshAgentWrapper.MoveTo(float3, ...)` (needs a Unity.Mathematics reference). First things to check in the game: log lines `[coop] guests:` (counts per frame), whether `SetActionsEnabled(false)` really freezes a guest, and whether replayed groups produce the host's ids (few "created" fallbacks).

## Live test 1 (2026-12-10) [run]

The merged plugin crashed copy A during BepInEx `Load` (APPCRASH in coreclr, `AccessViolationException` in `il2cpp_runtime_class_init` from `TPS.Game.Save.SaveSystem..cctor`): patching a type makes Il2CppInterop run its native static constructor, and SaveSystem's is not safe that early. The older skeleton started cleanly in the same copy. Fix: only the `GameApp.Update` pump is patched in `Load`; action registration and every other patch class are applied from the pump after 90 frames, each logged before it is patched, and the runner waits for that. Not re-tested: Museum must not be run on the PC for now.

## Live test 2 (2026-12-10) [run]

- Copy A at very low settings (windowed, Very Low preset, 30 fps cap): late patching applied 196 patch classes, 0 failed; the
  main menu showed the "Co-op (F8)" button and "host: waiting for a museum". The SaveSystem crash of test 1 is gone.
- Crash 1, clicking Creative in sandbox setup: `ArgumentOutOfRangeException` in `Il2CppStringToManaged` from a
  `SetDisplayName` trampoline. Cause: `StaffZone.SetDisplayName` has the same native code as 136 trivial setters (IL2CPP
  identical-code folding), so the `Zone_Rename` hook ran for all of them with non-string arguments. 4 more patch classes had
  shared targets (`Staff_PoolClear` + `Twitch_Raffle` on one address, `Block_RequestSave`, `ItemX_UpgradeDone` sharing with
  `OnCancelUpgrade`). Fixed: zone renames come from the zone list's rename box, upgrades from `DonationsTracker`, the raffle
  patch is gone (its code is `RemoveAllApplicants`), the other two are checked and allow-listed. `tools/patchcheck.sh` checks
  every target offline, `Testing/PatchGuard.cs` refuses two patch classes on one native function at run time.
- Crash 2, with `Zone_Rename` skipped: silent exit while the sandbox level loaded (Player.log ends at "Avatar Load
  Triggered"). Not found yet; the next run uses `-Trace` (first call of every hook logged) to name it.
- Starting a museum needed screen control (six clicks). Replaced by the in-game test bot and scripts: see [AUTOTEST.md](AUTOTEST.md).

## Open questions for the person

- BIG-DIPPER's Linux VM is off (hardware virtualization disabled), so on-PC steps need a Remote Control session or PowerShell by hand, as with Hospital.
