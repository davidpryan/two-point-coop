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

## Fitting 3-4 copies in memory (low-memory profile)

A copy takes about 3.5 GB (measured with two copies; the three-copy run did not fit on the 32 GB PC with a fixed page file). What counts with a fixed page file is the **commit charge** (private bytes of every process, backed by RAM plus page file), not only the working set, so `run-autotest.ps1` reports both per copy and the system's lowest free commit. All of the profile is for test copies only: it lives in the copy's own `coop-test.flag` and command line, never in `F:\TPH`, and the real game's preferences are not touched (a copy has its own `localpreferences.json` under its own product-name folder).

How the game loads graphics settings [IL, build 1.30.0]: `LocalPreferences.LoadOrCreateNew()` reads `<persistentDataPath>\localpreferences.json` and calls `VideoPreferences.Apply()`. `VideoPreferences` = a quality level (`QualitySettingsIndex`, level 0 is what `--force-very-low-quality` selects) plus `Custom*` overrides (master texture limit 0-3 = full, half, quarter, eighth size textures; shadow quality and resolution; vsync; LOD bias; anisotropic filtering), switches (bloom, ambient occlusion, antialiasing, depth of field, particle quality, shadow and light fade distance, hospital lighting quality, character draw distance) and a frame cap (30-300). The game itself reads two command-line words in `LoadOrCreateNew`: `--force-very-low-quality` and `--force-vsync-off`. Resolution and fullscreen come from Unity (`-screen-width`, `-screen-height`, `-screen-fullscreen`, already passed by the scripts).

What the profile does (`-LowMemory`, on automatically with 3 or more copies, `-NoLowMemory` to switch it off):

| Part | Setting | Where |
|---|---|---|
| Quality level 0 | lowest of everything the level controls (shadows off, cheapest lighting) | mod (`src/Mod/Testing/LowMemory.cs`) sets `QualitySettingsIndex=0`; command line `--force-very-low-quality` as a second route |
| Textures | `CustomMasterTextureLimit=3` (eighth-size: top 3 mip levels dropped), `-LowTextureLimit 0..3` | mod |
| Effects | bloom, ambient occlusion, antialiasing, depth of field off; particles Low; shadow/light fade Near; hospital lighting Low; shadows Disable; anisotropic off | mod |
| Frame cap and vsync | max FPS 30 (the game's lowest allowed, `-LowFps`), vsync off | mod; `--force-vsync-off` |
| Audio | master, music, SFX, tannoy, DJ volumes 0 (saves CPU, not memory: the clips stay loaded) | mod |
| Window | 854x480 windowed instead of 1280x720 (smaller render targets) | `-screen-width/-height` |
| Threads | `-job-worker-count 2` (Unity job workers per copy; fewer thread stacks and less contention with 4 copies on one CPU) [guess: a documented Unity player option, ignored if unknown] | command line |

The mod part runs when the game loads its preferences (a Harmony postfix on `LoadOrCreateNew`); the flag lines are `lowmem=1`, `lowmem-fps=N`, `lowmem-texlimit=N` (written by the scripts, rewritten on every run so an old run never sticks). They count only in a copy whose product name starts with `TPH-Coop-Test` (`make-test-copies.ps1`); anywhere else the log says `lowmem=1 ignored`. `Mods\TwoPointCoop\probe.log` shows `[LowMemory] low-memory profile on` at startup and `[LowMemory] applied: ...` (with any setter that failed) when the preferences load. If the second line is missing, the mod loaded after the game read its preferences: the command-line words still apply quality level 0 and vsync off.

**Expected savings (estimates; nothing here could be measured)**: a copy from about 3.5 GB to about 2.3-2.9 GB (roughly 20-35 %), so 4 copies about 9-12 GB instead of 14 GB. Biggest items by guess: eighth-size textures (several hundred MB to 1 GB of texture memory and its driver shadow), shadow maps and post-processing render targets (a few hundred MB at 1280x720, a little over half of that at 854x480), fewer worker threads (tens of MB). Not reduced: meshes, animation data, the managed heap, audio clips, the save and the game's databases (the baseline of 2 GB or more is these). Read `memory.txt` of the first real run and replace these numbers.

Page file and PC settings for 4 copies: with a fixed page file, make it at least 16 GB (initial = maximum) or let Windows manage it for the test, close the browser and anything else large, and turn the Steam overlay off in Steam's settings (an overlay DLL is injected into every copy). 4 x about 3 GB is 12 GB of commit, which fits in 32 GB of RAM plus any page file; if copies still crash, the report's "lowest free commit" says whether it was the commit limit.

Before the run the script warns when free RAM or free commit (RAM + page file) is below about 2.9 GB per copy with the profile (3.5 GB without) plus 1 GB, and during the run it warns once when free commit drops below 1 GB. A cloud rehearsal of `-Scenario coop-three -Names A,B,C` (pwsh 7 on Linux, `-DryRun`, then the full script with stand-in game processes and stubbed Windows memory queries) checked the profile switches, the per-copy peaks, the sum and both warnings; it says nothing about the game's real numbers.

`-Headless` (experimental, off by default) adds `-batchmode -nographics`: no window and no GPU device, which would save the most (no texture or shadow memory on the GPU side, no driver shadow copies) [guess]. The bot only calls game code, so it might work, but the game was never run this way: it may crash on the first camera or render texture it creates. Try it with `-Names A,B` and one headless copy before relying on it; if a copy exits at startup or the bot never starts, run without it.

```powershell
cd <repo>\tools\windows
# 3 copies, low-memory profile on by itself (A host, B and C clients)
.\run-autotest.ps1 -Scenario coop-three -Names A,B,C -Deploy -Port 7787 -TimeoutMinutes 45 -GapSeconds 40
# 4 copies
.\run-autotest.ps1 -Scenario coop-four  -Names A,B,C,D -Deploy -Port 7787 -TimeoutMinutes 60 -GapSeconds 40
# by hand, same profile
.\launch-two.ps1 -Names A,B,C,D -LowMemory -GapSeconds 40
# see what it would do first
.\run-autotest.ps1 -Scenario coop-four -Names A,B,C,D -DryRun
```
The run prints `memory (working set MB / commit MB): A 2410/2890, ...` once a minute and, at the end, the per-copy peaks, their sum and the lowest free RAM and commit; the same text is in `<results>\memory.txt`.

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

## Muted test copies

`run-autotest.ps1` and `launch-two.ps1` write `mute=1` into each test copy's `coop-test.flag` unless `-Sound` is given. The mod
(src/Mod/Testing/LowMemory.cs) then sets every game volume to 0 when that copy loads its preferences. Like `lowmem=1`, it only acts
when the product name is a test copy's (`TPH-Coop-Test-*`), so a flag copied into the real install changes nothing.
