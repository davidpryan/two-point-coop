# Two Point Museum co-op: first look

Status: feasibility recon. No plugin code yet. The Hospital mod in `src/` is the main line; this folder is the Museum spike.

Tags: **[file]** read from the installed game files, **[IL-names]** from the IL2CPP metadata (names only, nothing run), **[web]** from public pages, **[guess]** not checked.

## What the install says (BIG-DIPPER, `D:\SteamLibrary\steamapps\common\Two Point Museum`)

| Fact | Value | Source |
|---|---|---|
| Game build | `12.1.249096+2026-11-10.2358` (`version.txt`) | [file] |
| Exe / data folder | `TPM.exe`, `TPM_Data` | [file] |
| Backend | IL2CPP: `GameAssembly.dll` (385 MB), `TPM_Data/il2cpp_data/Metadata/global-metadata.dat` (23 MB) | [file] |
| Metadata | Version 31, normal magic `0xFAB11BAF`, not encrypted; 31,022 types, 170,560 methods, 154 assemblies | [file] |
| Unity | Unity 6 (6000.0.x; TPM Mod Engine v1.5 names 6000.0.63f1) | [web] |
| Single instance | `boot.config` has `single-instance=` (on) | [file] |
| Steam wrapper | `Steamworks.dll` with `Steamworks.SteamClient`, `SteamUGC`… = **Facepunch.Steamworks**, not Steamworks.NET | [IL-names] |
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

- **Loader: BepInEx 6 IL2CPP bleeding edge** (latest seen be.793, 2026-11-05) with Il2CppInterop 1.5.x. Unity 6 / metadata v31 support is **unconfirmed** for this game; the first spike is to drop it into a test copy and see whether it generates interop assemblies. [web]
- **Proof injection works:** TPM Mod Engine (github.com/coding-dex/TPM-Mod-Engine) loads through a `winhttp.dll` proxy, the same method BepInEx uses, and is maintained through build 8.0 at least. So Denuvo does not block proxy-DLL loading. It is closed in method (no hook API documented). [web]
- **Fallback loader:** MelonLoader 0.7.x if BepInEx fails on Unity 6.
- **Patching rules under Il2CppInterop:** prefix/postfix only (no transpilers); generic methods, constructors and methods inlined into native callers are unreliable; virtual calls via the native vtable may skip a patch. Prefer patching the outer, non-generic manager method, and **listen to `TPS.Core.GameEvents`** (518 `GameEvent/*` types: `Cursor/ItemPlacementPerformed`, `Staff/Hire`, `FloorArea/ConstructionStarted`…) instead of patching where possible. [web] [IL-names]
- **Recon tool:** [tools/il2cpp-meta-dump.py](tools/il2cpp-meta-dump.py) lists every type and method name from `global-metadata.dat` in seconds, with no decompiler. Signatures and addresses need Cpp2IL or Il2CppDumper (GitHub downloads are blocked in the cloud container; run them on the PC).

## Denuvo

- Present. It does not stop proxy-DLL loaders (TPM Mod Engine is the evidence) [web]. It does mean **no patching `GameAssembly.dll` on disk**; everything is runtime hooks.
- Every game patch changes `GameAssembly.dll`, so BepInEx regenerates interop assemblies and our hooks must be re-checked (as `hooks-1.30.0.txt` does for Hospital). Major builds came every few months in 2025–26, plus the Rides & Relics DLC (Oct 2026). [web]
- Two copies on one PC share one machine and one Steam account, so they should not count as a Denuvo hardware change [guess].

## Two copies on one PC

Same plan as Hospital's `docs/TESTING.md`, adjusted:

- Copy to e.g. `D:\tpm-coop-test\A` and `\B` with hard links; private copies of `boot.config` (remove `single-instance=`), `TPM_Data/globalgamemanagers` (patch product name "Two Point Museum" so saves go to separate folders) and `steam_appid.txt` (2185060). [guess until run]
- Facepunch `SteamClient.Init(appId)` may refuse a second process; the fallback is the same as Hospital's (Spacewar 480 in B, or a second account). [guess]
- PlayFab/EOS sign in as the real account in both copies: treat test runs as live.

## What we reuse from the Hospital repo

| Piece | Reuse | Notes |
|---|---|---|
| `src/Core` (Transport, Protocol, Hostask, Decisions, Snapdelta, NetIds, StateHash, Joincheck, CoopSession, Contract) | **As is**, compiled into the BepInEx plugin (net6 can build C# 6 sources) | Game-free by design |
| `Net/SteamTransport.cs` | **No**: written for Steamworks.NET | Write a Facepunch `IP2PBackend`; TCP works for tests first |
| `Coop/Contract.cs` `IGameBridge`, `ActionKind` | Interface yes | Needs Museum kinds (expeditions, exhibits, tours, ticket price, rides, zones). Propose as a small separate contract PR so Hospital is not disturbed |
| `src/Mod` (UMM, Harmony on Mono, Bridge) | **No**, only the patterns | New `museum/src` BepInEx plugin with its own bridge |
| tests, `tools/test.sh`, Windows test-copy scripts | Tests yes; scripts adapted | |

Rough share: the networking/session half (about 7,000 lines in `src/Core`) carries over; the game bridge is new work.

## Build order

1. **Loader spike (1–2 days, on the PC):** test copy, BepInEx 6 IL2CPP, hello-world plugin that logs the level name and balance and subscribes to one `GameEvents` event. Answers: does BepInEx work on Unity 6 here, does Denuvo object, can two copies run.
2. **Recon (2–3 days):** Cpp2IL/Il2CppDumper on the PC for signatures; confirm each candidate hook fires with a log-only postfix; map save format (`IGameSystemSave<T>` per manager).
3. **Skeleton (1 week):** plugin builds Core, TCP join on 127.0.0.1, Joincheck, shared cursor, host-owned time and pause.
4. **Shared building and money (1–2 weeks):** place/sell/build requests, balance mirror, join by streaming the host save (option B for visitors).
5. **Staff, research, expeditions (2–4 weeks).**
6. **Characters as puppets (option A), events, DLC:** open-ended; this is where the ECS risk sits.

## Open questions for the person

- OK to make test copies of the Museum install on D: (hard links, real install untouched) and run BepInEx in them?
- BIG-DIPPER's Linux VM is off (hardware virtualization disabled), so on-PC steps need a Remote Control session or PowerShell by hand, as with Hospital.
