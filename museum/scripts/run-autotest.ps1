<#
.SYNOPSIS
  Run a scripted Two Point Museum co-op scenario in the test copies with no human at the PC, then collect the logs.
.DESCRIPTION
  1. Checks: copies patched (make-test-copies.ps1), no pids.json left over, Steam running, the real game and the copies not
     running, the port free, free RAM >= 4 GB per copy and no Two Point Hospital (TPH*.exe) running (the last two: -Force overrides).
  2. Records the baseline of the real install and save folder (baseline.ps1) into the results folder.
  3. Per copy: writes coop.cfg (first name = role=host, the others role=client ip=127.0.0.1; one name = role=solo) with port,
     name=<copy>, autotest=<scenario>; -Deploy copies TpmCoop.dll and TpmCoopPreloadFix.dll into BepInEx\plugins and
     BepInEx\patchers; deletes the old BepInEx\coop-autotest.log; copies the low-settings template into the copy's own
     LocalLow folder (set-low-prefs.ps1; -NoLowPrefs skips it).
  4. Starts the copies windowed (960x540, -screen-quality Fastest), SteamAppId set, -GapSeconds apart; pids, start times and
     paths go to D:\tpm-coop-test\pids.json.
  5. Waits until every copy's BepInEx\coop-autotest.log has "AUTOTEST DONE" (or the copy exits, or -TimeoutMinutes), printing
     the last STEP/PASS/FAIL line per copy every -ProgressSeconds.
  6. Gives the copies -ExitGraceSeconds to quit by themselves, then stops only the recorded pids (stop-copies.ps1).
  7. Re-runs the baseline and compares it with the first one.
  8. Collects coop-autotest.log, LogOutput.log, coop.cfg, Player.log (+ Player-prev.log), the newest game tpm-log per copy into
     D:\tpm-coop-test\results\<timestamp>\<copy>\ and writes summary.txt (also run.txt: everything this script printed).
  Exit code: 0 = every copy logged AUTOTEST DONE with fail=0 and the baseline is unchanged; 1 = a test failed, a copy did not
  finish, or the baseline changed; 2 = refused before starting anything (nothing launched).
  Writes only under -Root (D:\tpm-coop-test) and the copies' own LocalLow folders. Never stops a process it did not start.
.EXAMPLE
  .\run-autotest.ps1 -Scenario smoke-solo -Names A -DryRun
  .\run-autotest.ps1 -Scenario smoke-solo -Names A -Deploy -Trace
  .\run-autotest.ps1 -Scenario coop-two -Names A,B -Deploy
  .\run-autotest.ps1 -Scenario museum-all -Names A,B -Deploy -Build -Trace   (build after a git pull, then deploy)
  .\run-autotest.ps1 -Scenario smoke-solo -Names A -Skip Track_StartEdit,Track_EndEdit -Trace
#>
param(
    [Parameter(Mandatory = $true)][string] $Scenario,
    [string[]] $Names = @('A', 'B'),
    [string] $Root = 'D:\tpm-coop-test',
    [int] $Port = 7787,
    [int] $TimeoutMinutes = 30,
    [int] $GapSeconds = 40,
    [int] $StartupCheckSeconds = 100,   # each copy must start writing Player.log within this long, or the run stops (0 = no check)
    [int] $ExitGraceSeconds = 30,
    [int] $FailFastSeconds = 20,   # once a copy has crashed, aborted or finished with fail>0, stop the others this many seconds later (0 = wait as before)
    [int] $ProgressSeconds = 30,
    [int] $Width = 960,
    [int] $Height = 540,
    [string] $Template = 'D:\tpm-coop-test\prefs-low\localpreferences.json',
    [switch] $NoLowPrefs,
    [switch] $Deploy,
    [switch] $Build,               # with -Deploy: dotnet build the plugin and patcher first (against the first copy's folder)
    [string] $PluginDll = '',      # default: newest TpmCoop.dll under museum\src\bin\Release
    [string] $PatcherDll = '',     # default: newest TpmCoopPreloadFix.dll under museum\hello\Patcher\bin\Release
    [string] $Skip = '',           # coop.cfg skip_patches=  (patch classes to leave out, comma list)
    [string] $Only = '',           # coop.cfg only_patches=  (apply only these, for bisecting a crash)
    [string] $Cfg = '',            # extra coop.cfg lines for every copy, ';'-separated key=value (e.g. 'guest_sync=0;staff_snap=0')
    [switch] $Trace,               # coop.cfg trace_hits=1   (log the first call of every hook)
    [switch] $NoSteam,             # coop.cfg steam=0        (the mod never touches Steam: two copies on one account)
    [switch] $AllSolo,             # every copy role=solo (no co-op): does a second game on the same Steam account upset the first?
    [switch] $AsHost,              # one copy only: role=host instead of solo (hosts with no client; scenario host-idle)
    [switch] $Sound,               # leave game audio on (default: mute=1 in coop.cfg, and the low prefs mute too)
    [switch] $Force,               # start even with little free RAM or Two Point Hospital running
    [switch] $FreshScenarios,      # delete each copy's BepInEx\scenarios\*.txt overrides first, so the DLL's own scenarios run
    [switch] $DryRun
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'tpm-common.ps1')
$Root = Get-Full $Root
if ((Test-IsUnder $Root $script:RealInstall) -or (Test-IsUnder $script:RealInstall $Root)) { Fail 'Root and the real install must be separate folders.' }
if ($Scenario -notmatch '^[A-Za-z0-9_.-]+$') { Fail 'scenario name may only contain letters, digits, _ . -' }
Assert-Names $Names
if ($Names.Count -gt 4) { Fail 'at most 4 copies (host + 3 clients)' }
if ($Port -lt 1024 -or $Port -gt 65535) { Fail '-Port must be 1024..65535' }
$pidFile = Join-Path $Root 'pids.json'
$museum = Split-Path -Parent $PSScriptRoot
$problems = 0

# In a dry run a failed check is reported and the plan still printed; otherwise it stops the script (or only warns with -Force).
function Check([bool] $Ok, [string] $Text, [bool] $Overridable) {
    if ($Ok) { return }
    if ($DryRun) { Say ('[dry run] WOULD STOP: ' + $Text + $(if ($Overridable) { ' (-Force overrides)' } else { '' })); $script:problems++; return }
    if ($Overridable -and $Force) { Say ('WARNING (-Force): ' + $Text); return }
    Fail ($Text + $(if ($Overridable) { ' Pass -Force to start anyway.' } else { '' }))
}

# ---- copies --------------------------------------------------------------------------------------------------------------------
$copies = @()
$i = 0
foreach ($name in $Names) {
    $dir = Resolve-Copy $name $Root
    $role = $(if ($AllSolo) { 'solo' } elseif ($Names.Count -eq 1) { $(if ($AsHost) { 'host' } else { 'solo' }) } elseif ($i -eq 0) { 'host' } else { 'client' })
    $copies += [pscustomobject]@{
        Name = $name; Dir = $dir; Role = $role; Exe = (Join-Path $dir $script:ExeName)
        Log = (Join-Path $dir 'BepInEx\coop-autotest.log'); SaveDir = (Get-CopySaveDir $name)
    }
    Check (Test-CopyPatched $dir $name) ('copy ' + $name + ' is not patched: it would use the real save folder. Run make-test-copies.ps1 first.') $false
    Check (Test-Path -LiteralPath (Join-Path $dir 'BepInEx\plugins')) ('copy ' + $name + ' has no BepInEx\plugins folder (BepInEx not installed?)') $false
    Check ((Get-CopyProcesses $dir).Count -eq 0) ('a game from ' + $dir + ' is already running and was not started by this run. Quit it yourself (stop-copies.ps1 only stops what pids.json lists).') $false
    $i++
}

# ---- machine checks ------------------------------------------------------------------------------------------------------------
Check (-not (Test-Path -LiteralPath $pidFile)) ($pidFile + ' exists: copies from an earlier run may still be running. Run stop-copies.ps1 first.') $false
Check ($null -ne (Get-Process -Name 'steam' -ErrorAction SilentlyContinue)) 'Steam is not running. Start Steam and sign in first.' $false
$real = @(Get-Process -Name 'TPM' -ErrorAction SilentlyContinue | Where-Object { $p = $null; try { $p = $_.Path } catch { }; -not ($p -and (Test-IsUnder $p $Root)) })
Check ($real.Count -eq 0) ('the real Two Point Museum (or a TPM.exe outside ' + $Root + ') is running (pid ' + (($real | ForEach-Object { $_.Id }) -join ', ') + '). Quit it first: it writes the real save folder and the baseline would differ.') $false
$tph = @(Get-Process -Name 'TPH*' -ErrorAction SilentlyContinue)
Check ($tph.Count -eq 0) ('Two Point Hospital is running (' + (($tph | ForEach-Object { $_.Name + ' pid ' + $_.Id }) -join ', ') + '); it needs the memory. This script will not stop it.') $true
$freeGb = $null
try { $freeGb = [math]::Round((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1MB, 1) } catch { Say 'WARNING: could not read free memory.' }
if ($null -ne $freeGb) {
    Say ('Free RAM: ' + $freeGb + ' GB (want ' + (4 * $copies.Count) + ' GB for ' + $copies.Count + ' copies)')
    Check ($freeGb -ge 4 * $copies.Count) ('only ' + $freeGb + ' GB of RAM is free; ' + $copies.Count + ' copies want at least ' + (4 * $copies.Count) + ' GB.') $true
}
if ($copies.Count -gt 1) {
    $busy = @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue)
    $who = ($busy | ForEach-Object { $pp = Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue; if ($pp) { $pp.Name + ' (pid ' + $pp.Id + ')' } else { 'pid ' + $_.OwningProcess } } | Select-Object -Unique) -join '; '
    Check ($busy.Count -eq 0) ('port ' + $Port + ' is already in use by ' + $who + '. Pass -Port <free port>.') $false
}
if (-not $NoLowPrefs) { Check (Test-Path -LiteralPath $Template -PathType Leaf) ('low-settings template ' + $Template + ' not found (pass -Template, or -NoLowPrefs to skip).') $false }

# ---- build output for -Deploy --------------------------------------------------------------------------------------------------
function Find-Newest([string] $Dir, [string] $File) {
    if (-not (Test-Path -LiteralPath $Dir)) { return $null }
    $all = @(Get-ChildItem -LiteralPath $Dir -Recurse -File -Filter $File -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeUtc -Descending)
    if ($all.Count -gt 1) { Say ('NOTE: ' + $all.Count + ' copies of ' + $File + ' under ' + $Dir + '; using the newest: ' + $all[0].FullName) }
    if ($all.Count -eq 0) { return $null }
    return $all[0].FullName
}
if ($Deploy -and $Build -and -not $DryRun -and -not $PluginDll) {
    $gameDir = Join-Path $Root $Names[0]
    Say ('build: TpmCoop against ' + $gameDir)
    & dotnet build (Join-Path $museum 'src\TpmCoop.csproj') -c Release ('-p:GameDir=' + $gameDir) -v q -nologo | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail 'dotnet build of TpmCoop failed' }
    & dotnet build (Join-Path $museum 'hello\Patcher') -c Release -v q -nologo | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail 'dotnet build of the patcher failed' }
}
if ($Deploy) {
    if (-not $PluginDll) { $PluginDll = Find-Newest (Join-Path $museum 'src\bin\Release') 'TpmCoop.dll' }
    if (-not $PatcherDll) { $PatcherDll = Find-Newest (Join-Path $museum 'hello\Patcher\bin\Release') 'TpmCoopPreloadFix.dll' }
    Check ([bool]$PluginDll -and (Test-Path -LiteralPath ([string]$PluginDll))) ('TpmCoop.dll not found under ' + (Join-Path $museum 'src\bin\Release') + '. Build: dotnet build museum\src\TpmCoop.csproj -c Release -p:GameDir=D:\tpm-coop-test\A') $false
    Check ([bool]$PatcherDll -and (Test-Path -LiteralPath ([string]$PatcherDll))) ('TpmCoopPreloadFix.dll not found under ' + (Join-Path $museum 'hello\Patcher\bin\Release') + '. Build: dotnet build museum\hello\Patcher -c Release') $false
    # A git pull leaves sources newer than the last build, and -Deploy alone copies that old build (round 18: "scenario not found").
    if ($PluginDll -and (Test-Path -LiteralPath $PluginDll)) {
        $built = (Get-Item -LiteralPath $PluginDll).LastWriteTimeUtc
        $newer = @(Get-ChildItem -LiteralPath (Join-Path $museum 'src'), (Join-Path $museum 'tests\scenarios') -Recurse -File -Include *.cs, *.txt -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and $_.LastWriteTimeUtc -gt $built })
        Check ($newer.Count -eq 0) ('TpmCoop.dll is older than ' + $newer.Count + ' source/scenario file(s) (e.g. ' + $(if ($newer.Count) { $newer[0].Name } else { '' }) + '). Add -Build, or build first.') $true
    }
    foreach ($f in @($PluginDll, $PatcherDll)) { if ($f -and (Test-Path -LiteralPath $f)) { Say ('deploy: ' + $f + '  (built ' + (Get-Item -LiteralPath $f).LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss') + ')') } }
}

# ---- plan ----------------------------------------------------------------------------------------------------------------------
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$outDir = Join-Path (Join-Path $Root 'results') $stamp
function Get-CfgText($c) {
    $t = 'role=' + $c.Role + "`r`n"
    if ($c.Role -eq 'client') { $t += "ip=127.0.0.1`r`n" }
    $t += 'port=' + $Port + "`r`n" + 'name=' + $c.Name + "`r`n" + 'autotest=' + $Scenario + "`r`n"
    $t += 'mute=' + $(if ($Sound) { '0' } else { '1' }) + "`r`n"
    if ($Skip) { $t += 'skip_patches=' + $Skip + "`r`n" }
    if ($Only) { $t += 'only_patches=' + $Only + "`r`n" }
    if ($Trace) { $t += "trace_hits=1`r`n" }
    if ($NoSteam) { $t += "steam=0`r`n" }
    foreach ($kv in @($Cfg -split ';')) {
        $kv = $kv.Trim()
        if (-not $kv) { continue }
        if ($kv -notmatch '^[a-z_]+=[A-Za-z0-9_.,-]*$') { Fail ('-Cfg entry must look like key=value: ' + $kv) }
        $t += $kv + "`r`n"
    }
    return $t
}
$gameArgs = @('-screen-width', "$Width", '-screen-height', "$Height", '-screen-fullscreen', '0', '-screen-quality', 'Fastest')
if ($DryRun) {
    foreach ($c in $copies) {
        Say ('[dry run] ' + $c.Name + ' (' + $c.Role + '): coop.cfg [' + ((Get-CfgText $c).TrimEnd() -replace "`r`n", ', ') + ']')
        if ($Deploy) { Say ('[dry run]   deploy -> ' + (Join-Path $c.Dir 'BepInEx\plugins\TpmCoop.dll') + ', ' + (Join-Path $c.Dir 'BepInEx\patchers\TpmCoopPreloadFix.dll')) }
        if (-not $NoLowPrefs) { Say ('[dry run]   low settings -> ' + (Join-Path $c.SaveDir 'localpreferences.json')) }
        Say ('[dry run]   start ' + $c.Exe + ' ' + ($gameArgs -join ' ') + '  (working dir ' + $c.Dir + ', SteamAppId=' + $script:AppId + ')')
    }
    Say ('[dry run] starts ' + $GapSeconds + ' s apart, wait up to ' + $TimeoutMinutes + ' min for AUTOTEST DONE, stop the recorded pids, compare baselines, collect to ' + $outDir)
    if ($problems -gt 0) { Say ('[dry run] ' + $problems + ' check(s) would stop a real run.'); exit 2 }
    Say '[dry run] all checks passed; nothing was changed.'
    exit 0
}

# ---- prepare -------------------------------------------------------------------------------------------------------------------
New-SafeDir $outDir $Root
$script:RunLog = Join-Path $outDir 'run.txt'
Say ('run-autotest ' + $Scenario + ' on ' + (($copies | ForEach-Object { $_.Name + '=' + $_.Role }) -join ', ') + ', port ' + $Port + ', results ' + $outDir)
$before = Join-Path $outDir 'baseline-before.txt'
Say 'Recording the baseline of the real install and save folder (read-only; takes a minute)...'
& (Join-Path $PSScriptRoot 'baseline.ps1') -Out $before | Out-Null

foreach ($c in $copies) {
    Write-PrivateText (Join-Path $c.Dir 'coop.cfg') (Get-CfgText $c) $Root
    if ($Deploy) {
        Copy-Private $PluginDll (Join-Path $c.Dir 'BepInEx\plugins\TpmCoop.dll') $Root
        New-SafeDir (Join-Path $c.Dir 'BepInEx\patchers') $Root
        Copy-Private $PatcherDll (Join-Path $c.Dir 'BepInEx\patchers\TpmCoopPreloadFix.dll') $Root
        Say ($c.Name + ': deployed TpmCoop.dll and TpmCoopPreloadFix.dll')
    }
    # LogOutput.log must survive a native crash: run O1's host lost its last 12 s of log lines (BepInEx buffers disk writes).
    $bcfg = Join-Path $c.Dir 'BepInEx\config\BepInEx.cfg'
    if (Test-Path -LiteralPath $bcfg) {
        $lines = [System.Collections.Generic.List[string]](Get-Content -LiteralPath $bcfg)
        $sec = -1; $key = -1; $end = $lines.Count
        for ($i = 0; $i -lt $lines.Count; $i++) {
            $t = $lines[$i].Trim()
            if ($t -eq '[Logging.Disk]') { $sec = $i; continue }
            if ($sec -ge 0 -and $t.StartsWith('[') -and $i -gt $sec) { $end = $i; break }
            if ($sec -ge 0 -and $t -match '^InstantFlushing\s*=') { $key = $i }
        }
        $changed = $false
        if ($key -ge 0) { if ($lines[$key].Trim() -ne 'InstantFlushing = true') { $lines[$key] = 'InstantFlushing = true'; $changed = $true } }
        elseif ($sec -ge 0) { $lines.Insert($end, 'InstantFlushing = true'); $changed = $true }
        else { $lines.Add(''); $lines.Add('[Logging.Disk]'); $lines.Add('InstantFlushing = true'); $changed = $true }
        if ($changed) { Write-PrivateText $bcfg (($lines -join "`r`n") + "`r`n") $Root; Say ($c.Name + ': BepInEx.cfg Logging.Disk InstantFlushing = true') }
    }
    # Override files in BepInEx\scenarios win over the scenarios built into the DLL, and queue-scenario.ps1 leaves copies of
    # the repo's files there: after a git pull they are stale. -FreshScenarios deletes them; otherwise name the ones that differ.
    $ovDir = Join-Path $c.Dir 'BepInEx\scenarios'
    if (Test-Path -LiteralPath $ovDir) {
        $ovFiles = @(Get-ChildItem -LiteralPath $ovDir -Filter '*.txt' -File -ErrorAction SilentlyContinue)
        if ($FreshScenarios) {
            foreach ($f in $ovFiles) { Assert-Writable $f.FullName $Root; Remove-Item -LiteralPath $f.FullName -Force }
            if ($ovFiles.Count -gt 0) { Say ($c.Name + ': removed ' + $ovFiles.Count + ' scenario override file(s) (-FreshScenarios)') }
        } else {
            $stale = @()
            foreach ($f in $ovFiles) {
                $src = Join-Path $museum ('tests\scenarios\' + $f.Name)
                if (-not (Test-Path -LiteralPath $src)) { $stale += $f.Name; continue }
                if ((Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash) { $stale += $f.Name }
            }
            if ($stale.Count -gt 0) { Say ('NOTE: ' + $c.Name + ': ' + $stale.Count + ' override file(s) in ' + $ovDir + ' differ from museum\tests\scenarios and win over the DLL (-FreshScenarios removes them): ' + ($stale -join ', ')) }
        }
    }
    # a stale DONE line from an earlier run must not count
    if (Test-Path -LiteralPath $c.Log) { Assert-Writable $c.Log $Root; Remove-Item -LiteralPath $c.Log -Force }
    if (-not $NoLowPrefs) {
        & (Join-Path $PSScriptRoot 'set-low-prefs.ps1') -Names $c.Name -Root $Root -Template $Template
        if ($LASTEXITCODE -ne 0) { Fail ('set-low-prefs.ps1 failed for ' + $c.Name) }
    }
    Say ($c.Name + ': coop.cfg role=' + $c.Role + ' autotest=' + $Scenario)
}

# ---- run -----------------------------------------------------------------------------------------------------------------------
$records = @(); $procs = @{}; $finished = @{}; $timedOut = $false; $stopped = $false; $startupBlocked = $false
# Get-Last (last log line matching a pattern) is in tpm-common.ps1 (queue-scenario.ps1 and rerun-failed.ps1 use it too)
try {
    $k = 0
    foreach ($c in $copies) {
        Say ('Starting ' + $c.Name + ' (' + $c.Role + ')...')
        $env:SteamAppId = $script:AppId; $env:SteamGameId = $script:AppId
        $env:COOP_LISTEN_LOOPBACK = '1'   # the host listens on 127.0.0.1 only: no Windows firewall prompt for a test copy (Core Transport.Listen)
        $p = Start-Process -FilePath $c.Exe -ArgumentList $gameArgs -WorkingDirectory $c.Dir -PassThru
        $null = $p.Handle   # keeps the handle so ExitCode is readable after the game exits (Windows PowerShell 5.1)
        $procs[$c.Name] = $p
        $started = $null
        try { $started = $p.StartTime.ToUniversalTime().ToString('o') } catch { Fail ('copy ' + $c.Name + ' exited at once (pid ' + $p.Id + ')') }
        $records += [ordered]@{ name = $c.Name; pid = $p.Id; started = $started; exe = $c.Exe; dir = $c.Dir; role = $c.Role }
        Write-PrivateText $pidFile (ConvertTo-Json -InputObject @($records) -Depth 3) $Root
        Say ('  pid ' + $p.Id)
        # Startup check, before the next copy starts: a copy held at a start-up dialog before Unity runs (the game's licence check
        # "The server is not reachable", live 2026-12-11 and 2026-12-13) writes no Player.log. Stop then, never start the next copy
        # and never relaunch: the run is over, and the dialog is not ours to answer.
        if ($StartupCheckSeconds -gt 0) {
            $plog = Join-Path $c.SaveDir 'Player.log'
            $okBy = (Get-Date).AddSeconds($StartupCheckSeconds); $up = $false
            while ((Get-Date) -lt $okBy) {
                if ($p.HasExited) { break }
                if (Test-Path -LiteralPath $plog) {
                    $fi = Get-Item -LiteralPath $plog
                    if ($fi.Length -gt 0 -and $fi.LastWriteTime -ge $p.StartTime) { $up = $true; break }
                }
                Start-Sleep -Seconds 2
            }
            if (-not $up) {
                $startupBlocked = $true
                Say ('STARTUP BLOCKED: ' + $c.Name + ' wrote no Player.log within ' + $StartupCheckSeconds + ' s' + $(if ($p.HasExited) { ' (it exited, code ' + $p.ExitCode + ')' } else { '' }) + '. Likely a start-up dialog before the game runs (licence check). Stopping; the remaining copies are not started and nothing is relaunched.')
                break
            }
            Say ('  ' + $c.Name + ' is up (Player.log written)')
        }
        $k++
        if ($k -lt $copies.Count) { Start-Sleep -Seconds $GapSeconds }
    }
    if ($startupBlocked) {
        # skip the wait: every copy counts as finished (blocked or never started); the finally block stops what runs
        foreach ($c in $copies) { if (-not $finished.ContainsKey($c.Name)) { $finished[$c.Name] = $(if ($procs.ContainsKey($c.Name)) { 'STARTUP BLOCKED (no Player.log)' } else { 'NOT STARTED (an earlier copy was blocked at start-up)' }) } }
    }

    $t0 = Get-Date
    $failFastAt = $null; $stoppedEarly = $startupBlocked
    $deadline = $t0.AddMinutes($TimeoutMinutes)
    $lastProgress = Get-Date
    Say ('Waiting up to ' + $TimeoutMinutes + ' minutes for AUTOTEST DONE in every copy...')
    while ($true) {
        foreach ($c in $copies) {
            if ($finished.ContainsKey($c.Name)) { continue }
            $done = Get-Last $c.Log 'AUTOTEST DONE'
            if (-not $done -and $procs[$c.Name].HasExited) {
                Start-Sleep -Seconds 2   # the quit step writes DONE just before the game exits
                $done = Get-Last $c.Log 'AUTOTEST DONE'
                if (-not $done) { $done = 'EXITED WITHOUT AUTOTEST DONE (exit code ' + $procs[$c.Name].ExitCode + ')' }
            }
            if ($done) { $finished[$c.Name] = $done; Say ($c.Name + ': ' + $done) }
        }
        if ($finished.Count -ge $copies.Count) { break }
        if ((Get-Date) -gt $deadline) { $timedOut = $true; Say ('TIMEOUT after ' + $TimeoutMinutes + ' minutes.'); break }
        # Fail fast: the other copies would only sit at a barrier or wait-session until their step timeouts (up to 10 min).
        if ($FailFastSeconds -gt 0 -and -not $failFastAt) {
            foreach ($c in $copies) {
                $why = $null
                if ($finished.ContainsKey($c.Name)) {
                    $f = [string]$finished[$c.Name]
                    if ($f -like 'EXITED WITHOUT*') { $why = $f }
                    elseif ($f -match 'fail=(\d+)' -and [int]$Matches[1] -gt 0) { $why = $f }
                } elseif (Get-Last $c.Log '\bABORT\b') { $why = 'ABORT' }
                if ($why) { $failFastAt = (Get-Date).AddSeconds($FailFastSeconds); Say ($c.Name + ' failed (' + $why + '): stopping the other copies in ' + $FailFastSeconds + ' s'); break }
            }
        }
        if ($failFastAt -and (Get-Date) -gt $failFastAt) { $stoppedEarly = $true; Say 'Stopped early (fail fast).'; break }
        if (((Get-Date) - $lastProgress).TotalSeconds -ge $ProgressSeconds) {
            $lastProgress = Get-Date
            $mins = [math]::Round(((Get-Date) - $t0).TotalMinutes, 1)
            foreach ($c in $copies) {
                $state = $(if ($finished.ContainsKey($c.Name)) { 'finished' } elseif ($procs[$c.Name].HasExited) { 'exited' } else { 'running' })
                $last = Get-Last $c.Log '\b(STEP|PASS|FAIL)\b'
                if (-not $last) { $last = $(if (Test-Path -LiteralPath $c.Log) { '(no STEP/PASS/FAIL line yet)' } else { '(no coop-autotest.log yet)' }) }
                Say ('[' + $mins + ' min] ' + $c.Name + ' ' + $state + ': ' + $last)
            }
        }
        Start-Sleep -Seconds 5
    }
    if (-not $timedOut -and -not $stoppedEarly) {
        $graceEnd = (Get-Date).AddSeconds($ExitGraceSeconds)
        while ((Get-Date) -lt $graceEnd -and @($procs.Values | Where-Object { -not $_.HasExited }).Count -gt 0) { Start-Sleep -Milliseconds 500 }
    }
    foreach ($c in $copies) {
        $pr = $procs[$c.Name]
        if ($null -eq $pr) { Say ($c.Name + ': not started'); continue }
        if ($pr.HasExited) { Say ($c.Name + ': exited by itself (exit code ' + $pr.ExitCode + ')') } else { Say ($c.Name + ': still running; stopping it') }
    }
}
finally {
    if ($records.Count -gt 0 -and -not $stopped) {
        & (Join-Path $PSScriptRoot 'stop-copies.ps1') -Root $Root
        $stopped = $true
        if ($LASTEXITCODE -ne 0) { Say 'WARNING: stop-copies.ps1 could not stop every recorded copy; run it again.' }
    }
}

# ---- after ---------------------------------------------------------------------------------------------------------------------
Start-Sleep -Seconds 3   # let the game's file handles close before the second snapshot
$after = Join-Path $outDir 'baseline-after.txt'
Say 'Re-checking the baseline...'
$baseLines = @(); $diff = @()
try {
    & (Join-Path $PSScriptRoot 'baseline.ps1') -Out $after | Out-Null
    $a = @(Get-Content -LiteralPath $before | Select-Object -Skip 1)
    $b = @(Get-Content -LiteralPath $after | Select-Object -Skip 1)
    $diff = @(Compare-Object -ReferenceObject $a -DifferenceObject $b)
    $baselineOk = ($diff.Count -eq 0)
} catch { $baselineOk = $false; $baseLines += ('Baseline: the second snapshot FAILED: ' + $_.Exception.Message) }
if ($baselineOk) { $baseLines += 'Baseline: real install and save folder UNCHANGED.' }
elseif ($diff.Count -gt 0) {
    $baseLines += ('Baseline: REAL INSTALL OR SAVE FOLDER CHANGED (' + $diff.Count + ' line(s)). Stop and tell the owner.')
    foreach ($d in $diff) { $baseLines += ('  ' + $(if ($d.SideIndicator -eq '<=') { 'before: ' } else { 'after:  ' }) + $d.InputObject) }
}
foreach ($l in $baseLines) { Say $l }

$summary = New-Object System.Collections.Generic.List[string]
$summary.Add('Scenario ' + $Scenario + ', ' + $stamp + ', copies ' + (($copies | ForEach-Object { $_.Name + '=' + $_.Role }) -join ', ') + ', port ' + $Port + $(if ($timedOut) { ', TIMEOUT after ' + $TimeoutMinutes + ' min' } elseif ($startupBlocked) { ', STARTUP BLOCKED: a copy wrote no Player.log within ' + $StartupCheckSeconds + ' s (licence or start-up dialog); nothing relaunched' } elseif ($stoppedEarly) { ', stopped early after a failure (-FailFastSeconds ' + $FailFastSeconds + ')' } else { '' }))
$bad = 0
foreach ($c in $copies) {
    $dest = Join-Path $outDir $c.Name
    New-SafeDir $dest $Root
    $files = @($c.Log, (Join-Path $c.Dir 'BepInEx\LogOutput.log'), (Join-Path $c.Dir 'coop.cfg'), (Join-Path $c.SaveDir 'Player.log'), (Join-Path $c.SaveDir 'Player-prev.log'))
    # run BB: the game's own log (SaveDir\Logs\tpm-log-*.txt) held the save/deserialise errors that LogOutput lacks
    $glogs = Join-Path $c.SaveDir 'Logs'
    if (Test-Path -LiteralPath $glogs) {
        $glog = Get-ChildItem -LiteralPath $glogs -Filter 'tpm-log-*.txt' -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($glog) { $files += $glog.FullName }
    }
    foreach ($f in $files) {
        if (Test-Path -LiteralPath $f) {
            try { Write-PrivateBytes (Join-Path $dest ([System.IO.Path]::GetFileName($f))) (Read-SharedBytes $f) $Root }
            catch { $summary.Add('could not copy ' + $f + ': ' + $_.Exception.Message) }
        }
    }
    $summary.Add('== copy ' + $c.Name + ' (' + $c.Role + ') ==')
    $log = Read-SharedLines $c.Log   # already an array; @() around it would nest it and hide fail=N (live run: fail=1 read as PASS)
    $done = @($log | Where-Object { $_ -cmatch 'AUTOTEST DONE' })
    if ($log.Count -eq 0) { $summary.Add('NO coop-autotest.log: the bot never started (check BepInEx\LogOutput.log and coop.cfg autotest=)'); $bad++ }
    elseif ($done.Count -eq 0) { $summary.Add('NO "AUTOTEST DONE" line: ' + $(if ($finished.ContainsKey($c.Name)) { $finished[$c.Name] } else { 'did not finish (timeout)' })); $bad++ }
    else {
        $last = $done[$done.Count - 1]
        $summary.Add($last)
        if ($last -match 'fail=(\d+)') { if ([int]$Matches[1] -gt 0) { $bad++ } }
        else { $summary.Add('  (no fail=N on the DONE line: counted as a failure)'); $bad++ }
    }
    foreach ($l in $log) { if ($l -cmatch '\b(FAIL|ABORT)\b' -and $l -notmatch 'AUTOTEST DONE') { $summary.Add($l) } }
}
foreach ($l in $baseLines) { $summary.Add($l) }
$ok = ($bad -eq 0) -and $baselineOk -and -not $timedOut
$summary.Add('RESULT: ' + $(if ($ok) { 'PASS' } elseif ($timedOut) { 'TIMEOUT' } else { 'FAIL' }))
$text = ($summary -join "`r`n") + "`r`n"
Write-PrivateText (Join-Path $outDir 'summary.txt') $text $Root
Say ''
Say $text
Say ('Results in ' + $outDir)
if ($ok) { exit 0 } else { exit 1 }
