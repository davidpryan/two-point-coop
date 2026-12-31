# Releasing

How to turn a build into zips players can install. Player-facing guides: [players/HOSPITAL.md](players/HOSPITAL.md),
[players/MUSEUM.md](players/MUSEUM.md), [players/TROUBLESHOOTING.md](players/TROUBLESHOOTING.md).

## 1. Version

```
tools/version.sh                       # current versions
tools/version.sh set hospital 0.9.0    # Info.json + src/Mod/Main.cs ModVersion (the join check compares this)
tools/version.sh set museum 0.2.0      # museum/src/Plugin.cs Version
```

Then add `## Hospital 0.9.0 (date)` or `## Museum 0.2.0 (date)` to [CHANGELOG.md](../CHANGELOG.md), in player words
(what changed for someone playing, not file names), and move anything from "Unreleased". `tools/version.sh --check`
(also run by CI) fails when Info.json and Main.cs disagree or the changelog entry is missing.

Any version change makes old and new copies refuse each other at join, which is what we want: tell players to update together.

## 2. Build

Both mods need the game's DLLs, so CI cannot build them.

- **Hospital** (cloud session with the game's `TPH_Data/Managed` uploaded, or any machine with Mono):
  `tools/test.sh && tools/build-mod.sh "<TPH_Data/Managed>"` -> `bin/TwoPointCoop.dll`.
  Check hooks against the game: `tools/hook-inventory/run.sh "<TPH_Data/Managed>" 1.30.0` and `tools/reflect-check/run.sh "<TPH_Data/Managed>"`.
- **Museum** (PC, a test copy with BepInEx run once):
  `dotnet build museum\hello\Patcher -c Release -p:GameDir=<copy>` and `dotnet build museum\src\TpmCoop.csproj -c Release -p:GameDir=<copy>`.
  Collect `TpmCoopPreloadFix.dll` and `TpmCoop.dll` in one folder.
- **Museum's mod loader for Mac**: CI builds it on every PR and on main (artifact `mac-museum-loader`, holds `BepInEx-Museum-macos-x64.zip`); cloud sessions can't download CI artifacts, so the current one is kept in the project files, `mac-installer/dec-31/loader`; by hand on a Mac: `tools/build-mac-bepinex.sh <new dir>`. The two Museum DLLs above are the same files on both systems.

## 3. Package

```
tools/package.sh hospital            # from bin/      -> dist/TwoPointCoop-<v>-Windows.zip
tools/build-mac-loader.sh "<Managed>" <unpacked BepInEx 5.4.23.5 macos_universal>   # after build-mod.sh -> bin/mac/
tools/package.sh mac <BepInEx_macos_universal_5.4.23.5.zip> [bin <BepInEx-Museum-macos-x64.zip> <museum dir>]   # -> dist/TwoPointCoop-<v>-Mac.zip (test: tests/mac/install-test.sh)
tools/package.sh museum <folder>     # two DLLs above -> dist/TwoPointMuseumCoop-<v>-Windows.zip
```

Each run adds a line to `dist/SHA256SUMS.txt`. `dist/` is gitignored. The Hospital zip name is the one the host's
"update your mod" message names (`src/Core/Joincheck.cs`), so keep it.

Zip layouts:

| Hospital (double-click installer; also Unity Mod Manager's Install Mod, or unzip into `<game>\Mods\`) | Museum (double-click installer; or unzip into the game folder next to `TPM.exe`) |
|---|---|
| `TwoPointCoop/TwoPointCoop.dll` | `BepInEx/plugins/TpmCoop/TpmCoop.dll` |
| `TwoPointCoop/Info.json` | `BepInEx/patchers/TpmCoopPreloadFix.dll` |
| `TwoPointCoop/coop.cfg` | `coop.cfg.example` |
| `TwoPointCoop/README-PLAYERS.txt` | `README-coop.txt` |
| `TwoPointCoop/Install Two Point Co-op.cmd`, `Uninstall Two Point Co-op.cmd` | the same two, at the top level |
| `TwoPointCoop/installer/` (`setup.ps1`, `install-common.ps1`, `install-player.ps1`, `version.txt`) | `installer/` (`setup.ps1`, `install-common.ps1`, `install-bepinex-player.ps1`, `version.txt`) |

Keep everything in the Hospital zip inside `TwoPointCoop/`: Unity Mod Manager's "Install Mod" fails to update from a zip that has files at its top level.
The `.cmd` files come from [packaging/windows](../packaging/windows/), the scripts from [tools/windows](../tools/windows/). `tests/windows/install-test.ps1`
runs both zips against pretend games (CI: "Windows installer (PowerShell 5.1)"; also runs in PowerShell 7 on Linux). A file added to a zip must also go into
`$HospitalFiles` (`install-common.ps1`) or `Files` (`install-bepinex-player.ps1`), and into CI's layout check.

The README and coop.cfg templates live in [packaging/](../packaging/); `@VERSION@` and `@DATE@` are filled in.

On Windows, run `tools/package.sh` in Git Bash.

## 4. Publish

Tag `hospital-v0.9.0` / `museum-v0.2.0`, create a GitHub release with the zip and `SHA256SUMS.txt`, and paste the
changelog entry as its notes. Link players to the guides above.

## After a game update

Steam updated the game? Before releasing, with the new `TPH_Data/Managed` (needs `bin/TwoPointCoop.dll` from `tools/build-mod.sh`):

1. `tools/fingerprint/run.sh check "<Managed>"` compares every hooked and reflected member to `hooks/fingerprints-1.30.0.txt` (signature plus a hash of the normalised IL, no game code). It lists missing, signature changed, body changed and unchanged; exit 1 if anything is missing or its signature changed. "Body changed" is a prompt to re-read that hook in a decompile.
2. `tools/fingerprint/run.sh suggest "<Managed>"` writes `bin/fingerprint/suggestions.md`: for each missing or changed method, likely new targets (renamed in the same type, moved to another type, or closest IL). It only suggests; edit the patches yourself.
3. Also run `tools/hook-inventory/run.sh` and `tools/reflect-check/run.sh`, fix the hooks, then record the new build: `tools/fingerprint/run.sh make "<Managed>" <new version>` and add the new version to `Game.TestedVersions` (`src/Mod/GameAccess.cs`) once the PC test passes.

Until then the mod refuses an unknown game version (override: `allow_untested=1` in `coop.cfg`) and the co-op window warns. `tools/fingerprint/selftest.sh` (part of `tools/test.sh`) tests the tool on two tiny compiled assemblies.
