# Building the Museum mod without the PC (Linux / cloud)

`cloud-setup.sh` rebuilds everything the mod needs to compile, from the game's
`GameAssembly.dll` + `global-metadata.dat` only, then builds `src/TpmCoop.csproj`,
`hello/Patcher` and `hello/Plugin`. Needs the .NET 8 SDK, git, and access to nuget.org and github.com.

```sh
export TPM_GAME_ASSEMBLY=".../Two Point Museum/GameAssembly.dll"
export TPM_METADATA=".../Two Point Museum/TPM_Data/il2cpp_data/Metadata/global-metadata.dat"
museum/tools/cloud-setup.sh            # ~3 min the first time, seconds afterwards
# afterwards, just:
dotnet build museum/src/TpmCoop.csproj -c Release -p:GameDir=$HOME/tpm-build/GameDir
```

Options: `TPM_WORK` (scratch dir, default `~/tpm-build`), `TPM_UNITY_VERSION` (default `6000.0.63f1`),
`FORCE=1`, `SKIP_BUILD=1`, `SIGDUMP=1` (writes `signatures-TPS.Game.txt` / `signatures-TPS.Core.txt`
to the scratch dir; never commit them, they are game-derived).

What it does:

1. `interopgen/` - the same steps as BepInEx's `Il2CppInteropManager`: Cpp2IL
   (`Samboy063.Cpp2IL.Core 2022.1.0-pre-release.21`) dummy assemblies, then `Il2CppInterop.Generator 1.5.3`
   with method xref scanning, into `GameDir/BepInEx/interop`. No Unity base libs, so no unstripping.
2. Builds the real BepInEx sources at `dbc82f0` (= 6.0.0-be.793) from nuget.org packages into
   `GameDir/BepInEx/core` (BepInEx.Core / Preloader.Core / Unity.IL2CPP, HarmonyX 2.10.2, Il2CppInterop 1.5.3).
3. Builds the mod projects with `-p:GameDir=...`.

Differences from the PC's generated files (compile-time references only; the PC's own files are used at runtime):
Cpp2IL is pre-release.21 rather than be.793's development.1452, and the Unity modules are not unstripped, so a
few `UnityEngine.*` members that exist on the PC may be missing here. The PC reported 182-185 interop DLLs;
this build produces 154 DLLs. Anything that compiles here should also compile on the PC. Generated
names have not been compared file by file, so confirm hooks on the PC as usual.

`sigdump/` lists every type and member of an assembly with its full signature: `dotnet sigdump.dll <dll>`.

`patchcheck.sh` (after `cloud-setup.sh` and a build): lists every Harmony patch target with its native address and how many
game methods share that code (IL2CPP identical-code folding). A shared target means the hook runs for every sharer, which
crashed live test 2 (`StaffZone.SetDisplayName` = 136 setters). Exit 1 if a shared target is not in `patchcheck/allow.txt`
(patch class + why the prefix is right for every sharer). `NOTFOUND` lines are targets whose Il2CppInterop name differs from
the original (compiler-generated lambdas): check those by hand in the dummy assembly. Run it before every PR that adds a patch.
