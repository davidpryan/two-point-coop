# Two Point Campus co-op: first look and scaffold

Status: **cloud only, nothing run on the PC.** The co-op logic (`src/Shared`) builds and passes game-free tests here (in CI too): the bridge with a host and three clients over loopback TCP, the runner (host/join/leave at runtime, reconnects), the co-op window and hotkeys, and the client join steps. The BepInEx plugin (`src/Game`) is written and type-checked against API stand-ins, but has never been built against the real game or loaded. The Hospital mod in `src/` is still the main line, and `museum/` is the closest relative.

Tags: **[web]** from public pages, **[repo]** from this repo's Hospital/Museum work, **[test]** checked by `campus/tools/test.sh`, **[guess]** not checked.

## What we know about the game

| Fact | Value | Source |
|---|---|---|
| Steam app id | 1649080 | [web] SteamDB |
| Engine | Unity 2020 | [web] PCGamingWiki |
| Scripting backend | **IL2CPP** (SteamDB lists the UnityIL2CPP SDK), plus UnityBurst and NVIDIA Ansel | [web] SteamDB |
| DRM | Denuvo Anti-Tamper on Steam | [web] SteamDB, PCGamingWiki |
| Saves | `%USERPROFILE%\AppData\LocalLow\Two Point Studios\Two Point Campus\Cloud\` | [web] PCGamingWiki |
| Settings | `...\Two Point Campus\localpreferences.json` | [web] PCGamingWiki |
| Official mods | mod.io, **items only** (textures and meshes); no code mods | [web] ModDB, PCGamingWiki |
| Multiplayer | none | [web] PCGamingWiki |
| Exe / data folder | probably `TPC.exe` / `TPC_Data` (Hospital is TPH, Museum TPM) | [guess] |
| Code mods in the community | none found: no BepInEx or MelonLoader mod, no open-source plugin, no public cheat table for Campus | [web] searches, 2026-12-10 |

## What this means

Campus is **IL2CPP like Museum, not Mono like Hospital**. So the Hospital route (Unity Mod Manager, Harmony on `Assembly-CSharp.dll`) does not apply, and the Museum route does: BepInEx 6 IL2CPP, Il2CppInterop proxies, HarmonyX prefix/postfix only, no transpilers, no patching `GameAssembly.dll` on disk (Denuvo).

Two things should be **easier than Museum** [guess]:

1. **Unity 2020, not Unity 6.** BepInEx 6 IL2CPP and Il2CppInterop have supported Unity 2020 for years. Museum's chainloader crash (`GenericMethod::GetMethod not found`) and the broken ClassInjector were Unity 6 problems, so on Campus the plugin should be able to add its own MonoBehaviour (no preloader fix, no borrowed `OnGUI`).
2. **Less ECS.** Museum runs its visitors and staff in Unity Entities + Burst (411 systems). Campus came out in 2022 between Hospital (plain C#) and Museum, and SteamDB shows Burst but not Entities. If its students are ordinary managed objects, host-decided outcomes work the way they do in Hospital (decisions channel), not only Museum's "let visitors differ" option B. To confirm on the PC: look for `Unity.Entities.dll` in `BepInEx\interop`.

Risks: Denuvo may object to a proxy DLL (it did not on Museum); the IL2CPP metadata may be obfuscated (Museum's was not); every game patch changes the hooks.

## What carries over

| Piece | Reuse | Notes |
|---|---|---|
| `src/Core` (Transport, Protocol, Hostask, Decisions, Snapdelta, NetIds, StateHash, Joincheck, CoopSession, CoopController, Contract) | **As is**, compiled in as source | Game-free; the Campus tests run it unchanged [test] |
| Museum's bridge pattern (`Gate` on client = request, host runs natively with `done=1`, `Applying` flag, handler registry, decision hub) | **Ported into `src/Shared`, game-free** | `CampusBridge` + `ActionTable` + `ICampusFeature`, tested with a fake campus [test] |
| Museum `CoopCfg` | Copied (`port=7797` default so the three games' test copies never clash) | |
| Museum join flow (host save to scratch file, client loads it without touching its slots), window, hotkeys, `GameIds` | Patterns only; the type names will differ | Plan steps 2 and 3 |
| Museum `tools/cloud-setup.sh` (Cpp2IL + Il2CppInterop generator in the cloud) | Yes, with `TPM_GAME_ASSEMBLY`/`TPM_METADATA` pointed at Campus files and `TPM_UNITY_VERSION` set to Campus's Unity 2020 version | `il2cpp-meta-dump.py` reads metadata v31 only; Unity 2020 writes v27, so use Cpp2IL (cloud-setup) or Il2CppDumper for names |
| Hospital `src/Mod` (UMM, Mono Harmony, bot) | No | Different runtime |
| Steam transport | Done in code (simulated tests) | Flat steam_api64 backend shared with Museum: Host via Steam, invites, Join Game, relay. See `docs/STEAM.md` |

## The scaffold (`campus/`)

```
campus/
  src/Shared/   game-free co-op layer: CampusBridge (IGameBridge), ActionTable, ICampusGame port,
                ICampusFeature + ValueFeature (fees, sliders) + OpFeature (Campus-only actions), CampusLink, CoopCfg,
                CampusRunner (host/join/leave, retries; IRunnerGame port), CoopWindowModel (window rows, clicks, hotkeys),
                Join.cs (CampusSnapshot "TPC1" payload, JoinMachine client join steps over an IJoinSteps port),
                CampusIds (host-stamped object ids, client-local id range), HostOnly (seeded replay of host-only
                generation: random state + id counter travel with the outcome; IRandomState port)
  src/Game/     BepInEx 6 IL2CPP plugin: Plugin (loads, writes recon, patches, adds a pump component),
                Names (every game name in one table, found by reflection at runtime), ReflectGame (ICampusGame),
                Patches (pause/speed gates, GameTime tracking), CoopWindow (IMGUI drawer + F8 keys), GameRunnerPort,
                PendingJoinSteps (refuses joins cleanly until the save/load names are confirmed),
                ReflectIds (level id counter by name), UnityRandom (UnityEngine.Random.state for HostOnly)
  src/TpcCoop.csproj   PC build: dotnet build campus\src\TpcCoop.csproj -c Release -p:GameDir=D:\tpc-coop-test\A
  tests/        FakeCampus + CampusTest (bridge), RunnerTest, WindowTest, JoinTest, IdsTest, SeededTest
  tools/test.sh runs the tests and type-checks src/Game against API stand-ins (tools/typecheck)
  tools/il2cpp-names.py   every type and method name from global-metadata.dat, metadata v24.2 to v31
                          (layout auto-detected and validated; tested on synthetic files only)
  scripts/make-test-copy.ps1   test copy with steam_appid 1649080 and single-instance removed [not run]
  hooks/candidates.md          the name map to confirm on the PC
```

Recon aids: the plugin always writes `BepInEx\campus-recon.txt`; with `probe=1` in coop.cfg it also writes `BepInEx\campus-probe.txt`, listing which candidate game methods fire (and how often) while someone plays, which is how to find the chokepoints for courses, tuition, hiring and building in one session. Test copies only.

Design choice: **the plugin references no game assembly.** Every game type and member is looked up by name at runtime (`src/Game/Names.cs`). That lets it build before anyone has seen Campus's types, a renamed member costs one feature instead of the build, and the first PC run writes `BepInEx\campus-recon.txt` listing what resolved, what did not, and the members of every candidate type. Once names are confirmed, hot paths can move to typed references.

Release zip: `tools/package.sh campus <dir with TpcCoop.dll>` (preview; layout checked in CI; version from `tools/version.sh campus`).

Run the cloud checks: `campus/tools/test.sh` (needs `mono-mcs` and `mono-runtime`; about a second).

## Plan

1. **Loader spike (PC, ~1 hour):** test copy (`scripts/make-test-copy.ps1`), BepInEx 6 IL2CPP bleeding edge, start once. Confirms IL2CPP, whether Denuvo accepts the proxy DLL, whether ClassInjector works on Unity 2020, and whether Entities is present. Then build and drop in `TpcCoop.dll`: read `campus-recon.txt`, fix `Names.cs`.
   *Shortcut without PC sessions:* if `global-metadata.dat` (and ideally `GameAssembly.dll`) is uploaded to the project, `tools/il2cpp-names.py` lists every type and method name in the cloud, enough to fix `Names.cs` and fill in `hooks/candidates.md` before anyone touches the PC. Full signatures need Cpp2IL (Museum's `tools/cloud-setup.sh`), which needs nuget.org; this cloud environment cannot reach it.
2. **Skeleton:** co-op window and hotkeys, runtime host/join/leave with reconnects, pause and speed shared, balance mirrored. **Done in the cloud** (tested game-free); needs a two-copy run on the PC to confirm.
3. **Join:** the client half is done game-free (`JoinMachine`: own campus saved first, main menu to career to the host's level, timeouts, saves blocked until the main menu; tested). Still to do once names are known: the game steps (`IJoinSteps` on the real game), the host's save to a scratch file, and the save-guard patches (redirect loads of the host's level, block every save while joined).
4. **Building and money (1 to 2 weeks):** rooms, buildings (Campus lets you draw whole buildings), items, outdoor decor and paths, plots, loans, marketing. Object ids by host stamp (done game-free: `CampusIds`; counter names unconfirmed). Host-only outcomes (intake, events, visitors) replay seeded through `HostOnly` once each generator is named.
5. **Campus systems (2 to 4 weeks):** courses (add, upgrade, intake size), tuition, staff hire/fire/train/salary, clubs, parties and events, private tutoring, student expulsion, research-like unlocks. Host-only outcomes on the decisions channel: student intake at the start of each year, applicants, events, grades and graduation results.
6. **Students and staff in step:** decisions for their random choices if they are managed code; snapshots and puppets (Museum option A) if they turn out to be ECS.
7. **DLC:** Space Academy, School Spirits, Medieval [web/guess on scope].

## Open questions for the PC

- Exact exe name, Unity version (`TPC.exe` file properties) and IL2CPP metadata version.
- Does BepInEx 6 IL2CPP get to the plugin without a preloader fix? Does `AddComponent<CampusPump>` work?
- Is `Unity.Entities.dll` in the interop folder? Which managers exist (`campus-recon.txt`)?
- Are the namespaces `TPS.Game` (shared with Museum) or something Campus-specific?
