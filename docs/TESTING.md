# Testing two copies on one PC

Goal: run two copies of Two Point Hospital at once on BIG-DIPPER (host A, client B), joined over TCP on 127.0.0.1, with one Steam account, without touching the real install (`F:\TPH`) or real saves.

Our Linux shell on the PC cannot start (hardware virtualization is off). Run the scripts either in a Claude Remote Control session or yourself in PowerShell (Windows PowerShell 5.1 is enough). All scripts are in `tools\windows\`. Every script that changes files has `-DryRun` or refuses unless the target is a test copy (folder with `coop-test.flag` under `F:\tph-coop-test`).

## What each step asks of you

| Step | You do | You approve |
|---|---|---|
| 0 | Quit the real game. Make sure Steam is running and signed in. | Nothing |
| 1 | Run `check-owner-untouched.ps1 -Record` | Reads F:\TPH and your save folder; writes `F:\tph-coop-test\owner-hashes.json` |
| 2 | Run `make-test-copies.ps1 -DryRun`, read it, then run without `-DryRun` | Creates `F:\tph-coop-test\A` and `\B` (hard links, small private files); `-Names C,D` adds more |
| 3 | Download Unity Mod Manager (below), run `install-umm.ps1` for A and B | Writes only inside the two copies |
| 4 | Build the mod (other worker's build script) so `bin\TwoPointCoop.dll` + `Info.json` exist | Nothing |
| 5 | `launch-two.ps1`, play, `stop-two.ps1` | Starts two games; stops only those pids |
| 6 | `check-owner-untouched.ps1 -Compare` | Read-only |

## Steps

```powershell
cd <repo>\tools\windows
.\check-owner-untouched.ps1 -Record
.\make-test-copies.ps1 -DryRun
.\make-test-copies.ps1                      # add -Refresh to rebuild existing copies
.\install-umm.ps1 -Copy A -UmmZip C:\path\UnityModManager.zip
.\install-umm.ps1 -Copy B -UmmZip C:\path\UnityModManager.zip
.\launch-two.ps1                            # A = host, B = client, 25 s apart
.\stop-two.ps1
.\check-owner-untouched.ps1 -Compare        # must print OK
```

Unity Mod Manager, official sources only (download yourself; the script never fetches unless you pass `-UmmUrl`):
- Nexus Mods, site mod 21: https://www.nexusmods.com/site/mods/21 (free login)
- GitHub, newman55: https://github.com/newman55/unity-mod-manager

`install-umm.ps1` uses UMM's Doorstop method inside the copy only (`winhttp.dll`, `doorstop_config.ini`, `TPH_Data\Managed\UnityModManager\`), then puts `TwoPointCoop.dll` and `Info.json` in `<copy>\Mods\TwoPointCoop\`.

## More than two copies (up to 4 players)

Each copy is independent (own product name `TPH-Coop-Test-<name>`, own save folder and registry key), so adding players is just more copies. Names are 1-4 letters or digits; the first copy given to a script is the host, the rest are clients. Each uses about 3.5 GB of memory and starts 25 s after the previous one.

```powershell
cd <repo>\tools\windows
.\make-test-copies.ps1 -Names C,D                 # adds C and D (A and B stay as they are); -DryRun first
.\install-umm.ps1 -Copy C -UmmZip C:\path\UnityModManager.zip
.\install-umm.ps1 -Copy D -UmmZip C:\path\UnityModManager.zip
.\launch-two.ps1 -Names A,B,C,D                   # by hand: A host, B/C/D clients (name= in each coop.cfg)
.\run-autotest.ps1 -Scenario coop-three -Names A,B,C -Deploy -Port 7787 -TimeoutMinutes 45
```

`stop-two.ps1` and `collect-results.ps1` already handle every recorded copy (`collect-results.ps1` takes `-Names`). `run-autotest.ps1` refuses duplicate names and more than 4 copies. Scenarios address one client with `[client:C]`, and `barrier` waits for every active client (see AUTOTEST.md).

## How isolation works

- Copies are real folders; every file is a hard link to the real one except private copies of top-level `*.ini/txt/json/cfg/log/xml`, `boot.config` and `TPH_Data\globalgamemanagers`. Anything the scripts write is checked: link count must be 1, path must be under `F:\tph-coop-test`, never under `F:\TPH`.
- `globalgamemanagers` stores the product name as a length-prefixed string ("Two Point Hospital", 18 bytes, found twice in the 1.30.0 file; the company "Two Point Studios" is left alone). Each copy gets `TPH-Coop-Test-A_` style, padded to 18 bytes, so Unity's `persistentDataPath` becomes `%USERPROFILE%\AppData\LocalLow\Two Point Studios\TPH-Coop-Test-A___\` and the PlayerPrefs registry key moves too. The game's saves are `...\Cloud\<steamAccountId>\Saves\Slot1..3`, preferences are beside them; both copies use the same Steam account id but different folders.
- `steam_appid.txt` (535930) is written in each copy and the launcher sets `SteamAppId`/`SteamGameId` and the working directory. `coop-test.flag` activates `SecondInstance` (src/Mod/Testing) which skips `QuitIfNotOnSteam`, `DeleteSteamAppIDOrQuit` and `SteamAPI.RestartAppIfNecessary`.
- `launch-two.ps1` writes `coop.cfg` (`role=host|client`, `ip=127.0.0.1`, `port=7777`, `name=A|B`) into each copy: the client connects to the host's port. Agree this format with the mod worker.
- `stop-two.ps1` kills only the recorded pids, and only if start time and image path still match.

## What the decompile says about Steam and a second instance (build 1.30.0)

- `OSManager.Initialise()` (called from `Bootstrapper`, first frame) always builds `SteamEOSOSManager`. Its constructor runs `QuitIfNotOnSteam()` then `InitialiseAPI()`.
- `QuitIfNotOnSteam`: Packsize/DllCheck, then `DeleteSteamAppIDOrQuit` (deletes `steam_appid.txt` in the working folder, quits if it cannot), then `SteamAPI.RestartAppIfNecessary(535930)`; any failure calls `Application.Quit()`. We skip all of it.
- `InitialiseAPI`: `SteamAPI.Init()`; on failure it logs "Failed to initialise Steam API..." and calls `Application.Quit()`. We cannot skip Init: the game needs it for the account id, DLC checks, EOS login and achievements.
- Without Steam initialised: `Directories` falls back to `Cloud\0` (saves still work), `DLCUtils.IsDLCInstalled` returns false (no DLC), no EOS/online. Opt-in `allow-no-steam=1` in `coop-test.flag` ignores the Quit; untested.
- With Steam: the account id for `Cloud\<id>` comes from `SteamUser.GetSteamID()`; both copies get the same id, separated by the patched product name. DLC comes from `SteamApps.BIsDlcInstalled`, so both copies see your DLC.
- Online side effects: both copies sign in to Steam, EOS and PlayFab as you and can write achievements, stats and friend data to your real online account. Treat test sessions as live; do not complete real achievements or upload scores.

## Unverified (nothing here has been run on the PC)

1. The PowerShell scripts were written on Linux; they now parse cleanly in PowerShell 7 (checked on Linux) but have not run on the PC. Run `-DryRun` first; expect small bugs.
2. That the Steam client lets a second process of app 535930 use `SteamAPI.Init()` under the same account. If B quits or logs "Failed to initialise Steam API", fallbacks: `steam_appid.txt` = `480` in B only (loses DLC; the game may still insist on ownership), a second Steam account in Sandboxie (see `docs/steam-two-accounts.md` in the Kingmaker repo), or `allow-no-steam=1`.
3. That UMM loads the mod before `Bootstrapper.Awake` runs `QuitIfNotOnSteam`. If Player.log shows the patch line after "Bootstrapper: Starting", the checks already ran; setting `SteamAppId` in the environment may make `RestartAppIfNecessary` return false anyway, but that is a guess.
4. That the Doorstop method works for TPH (Unity 2021.3 Mono) with the downloaded UMM version, and that UMM's Harmony is 2.x (the mod must reference it).
5. That patching both product-name strings in `globalgamemanagers` is right and sufficient: check `LocalLow\Two Point Studios\` after the first run for `TPH-Coop-Test-A___` and that your real folder gained nothing (`-Compare`). The registry key `HKCU\Software\Two Point Studios\TPH-Coop-Test-A___` should appear, not change the real one.
6. That EOS/PlayFab tolerate the same account in two processes.
7. Windows Defender or SmartScreen may block a `winhttp.dll` proxy; add an exclusion for `F:\tph-coop-test` only if it does.
8. The `coop.cfg` keys are our assumption until the mod's config reader exists.
9. `SecondInstance.cs` compiles against the game's managed DLLs and Harmony 2.x (mcs); it has never run in the game.
