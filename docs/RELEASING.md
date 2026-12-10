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

## 3. Package

```
tools/package.sh hospital            # from bin/      -> dist/TwoPointCoop-<v>-Windows.zip
tools/package.sh museum <folder>     # two DLLs above -> dist/TwoPointMuseumCoop-<v>-Windows.zip
```

Each run adds a line to `dist/SHA256SUMS.txt`. `dist/` is gitignored. The Hospital zip name is the one the host's
"update your mod" message names (`src/Core/Joincheck.cs`), so keep it.

Zip layouts:

| Hospital (drop into Unity Mod Manager, or unzip into `<game>\Mods\`) | Museum (unzip into the game folder next to `TPM.exe`) |
|---|---|
| `TwoPointCoop/TwoPointCoop.dll` | `BepInEx/plugins/TpmCoop/TpmCoop.dll` |
| `TwoPointCoop/Info.json` | `BepInEx/patchers/TpmCoopPreloadFix.dll` |
| `TwoPointCoop/coop.cfg` | `coop.cfg.example` |
| `TwoPointCoop/README-PLAYERS.txt` | `README-coop.txt` |

The README and coop.cfg templates live in [packaging/](../packaging/); `@VERSION@` and `@DATE@` are filled in.

On Windows without bash (Git Bash has it), the same zip by hand: build the folder layout above and
`Compress-Archive -Path TwoPointCoop -DestinationPath TwoPointCoop-<v>-Windows.zip`.

## 4. Publish

Tag `hospital-v0.9.0` / `museum-v0.2.0`, create a GitHub release with the zip and `SHA256SUMS.txt`, and paste the
changelog entry as its notes. Link players to the guides above.
