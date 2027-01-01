<#
.SYNOPSIS
  Run a scripted test scenario in the test copies with no human at the PC, then collect the logs.
.DESCRIPTION
  1. Writes <copy>\coop.cfg with autotest=<scenario> and the copy's name (role=solo for one copy; otherwise the FIRST name in -Names
     is the host and every other name a client, e.g. -Names A,B,C = host A, clients B and C; scenarios address one client with [client:B]).
  2. Optionally (-Deploy) copies bin\TwoPointCoop.dll and Info.json into <copy>\Mods\TwoPointCoop\.
  3. Starts the copies (same way as launch-two.ps1; pids go to <Root>\pids-<names>.json, one per set, so stop-two.ps1 -PidFile stops only this run's copies), windowed.
  4. Waits until every copy's Mods\TwoPointCoop\autotest.log has an "AUTOTEST DONE" line, or -TimeoutMinutes.
  5. Stops only the pids it started (stop-two.ps1), runs check-owner-untouched.ps1 -Compare, runs collect-results.ps1
     into <Root>\results\<timestamp>\ and prints the summary. Exit code 0 only when every copy finished with fail=0
     and the owner install/saves are unchanged.
  Low-memory profile (-LowMemory; on by default from 3 copies, -NoLowMemory turns it off): test copies only, never F:\TPH. It writes
  lowmem=1 into each copy's coop-test.flag (the mod then sets the game's lowest quality settings, see docs/TESTING.md), adds
  --force-very-low-quality --force-vsync-off -job-worker-count N to the command line, and starts a small window. While the run is going
  it samples every copy's working set and commit charge, prints a line a minute and a table with the peaks at the end
  (<results>\memory.txt).
  The game is driven by the mod's test bot (src/Mod/Bot) from code: no mouse, no keyboard. See docs/AUTOTEST.md.
  Run it from a Remote Control session on the PC. Steam must be running and signed in. Quit the real game first.
.EXAMPLE
  .\run-autotest.ps1 -Scenario smoke-solo -Deploy
  .\run-autotest.ps1 -Scenario coop-two -Names A,B -Deploy -TimeoutMinutes 30
  .\run-autotest.ps1 -Scenario coop-three -Names A,B,C -Deploy -Port 7787 -TimeoutMinutes 45
  .\run-autotest.ps1 -Scenario coop-four -Names A,B,C,D -Deploy -Port 7787 -TimeoutMinutes 60 -GapSeconds 40
#>
param(
    [string] $Scenario = 'smoke-solo',
    [string[]] $Names = @('A'),
    [string] $Root = 'F:\tph-coop-test',
    [string] $Source = 'F:\TPH',
    [int] $Port = 7777,
    [int] $TimeoutMinutes = 20,
    [int] $GapSeconds = 10,       # the client's join retries (2-30 s backoff) cover a host still loading; was 25
    [int] $ExitGraceSeconds = 30,
    [int] $FailFastSeconds = 20,   # once a copy exits without DONE or finishes with fail>0, stop the others this many seconds later (0 = wait as before)
    [int] $Width = 1280,
    [int] $Height = 720,
    [switch] $LowMemory,          # low-memory profile for the copies (default on with 3 or more copies)
    [switch] $Sound,         # keep the game's sound (test copies are muted by default: mute=1 in coop-test.flag)
    [switch] $AllowInput,    # let keyboard and gamepad reach the games during the run (default: ignored, noinput=1 in coop-test.flag)
    [string] $Net = '',      # simulated network on every copy: a profile (good-wifi, bad-link) or "latency_ms jitter_ms loss_percent [upload_KBps]"
    [switch] $NoLowMemory,        # off even with 3 or more copies
    [switch] $Headless,           # EXPERIMENTAL: also -batchmode -nographics (no window, no GPU device); untested, see docs/TESTING.md
    [int] $LowFps = 30,           # maximum FPS in the profile (the game's minimum is 30)
    [int] $LowTextureLimit = 3,   # 0 full, 1 half, 2 quarter, 3 eighth-size textures
    [int] $JobWorkers = 2,        # Unity job worker threads per copy in the profile
    [int] $MemorySampleSeconds = 10,
    [switch] $Deploy,
    [string] $BinDir = '',
    [switch] $SkipOwnerCheck,
    [string] $PidFile = '',       # default <Root>\pids-<names>.json (one per set: parallel runs on other copies are safe)
    [switch] $DryRun
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
$Root = Get-Full $Root; $Source = Get-Full $Source
if ($Scenario -notmatch '^[A-Za-z0-9_.-]+$') { Fail 'scenario name may only contain letters, digits, _ . -' }
if (-not $BinDir) { $BinDir = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'bin' }
# one pid file per set of copies, so two runs on different copies (and ports) never stop each other's games
$pidFile = $(if ($PidFile) { $PidFile } else { Join-Path $Root ('pids-' + ($Names -join '') + '.json') })
if (-not $DryRun) {
    if (Test-Path -LiteralPath $pidFile) { Fail ($pidFile + ' exists: copies may still be running. Run stop-two.ps1 first.') }
    if (-not (Get-Process -Name 'steam' -ErrorAction SilentlyContinue)) { Fail 'Steam is not running. Start Steam and sign in first.' }
    $real = Get-Process -Name 'TPH' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and -not (Test-IsUnder $_.Path $Root) }
    if ($real) { Fail 'the real game is running (F:\TPH). Quit it first: test copies and the real game must not run together.' }
}
$solo = ($Names.Count -eq 1)
$lowMem = (($LowMemory -or $Names.Count -ge 3) -and -not $NoLowMemory)
if ($lowMem) {
    if (-not $PSBoundParameters.ContainsKey('Width')) { $Width = 854 }
    if (-not $PSBoundParameters.ContainsKey('Height')) { $Height = 480 }
}
if (@($Names | ForEach-Object { $_.ToUpperInvariant() } | Select-Object -Unique).Count -ne $Names.Count) { Fail ('-Names has a duplicate: ' + ($Names -join ',')) }
if ($Names.Count -gt 4) { Fail 'at most 4 copies (host + 3 clients) are supported.' }
if (-not $DryRun -and $Names.Count -gt 1) {
    # each running copy of the game takes several GB; warn (do not stop) when the free memory looks too small
    try {
        $os = Get-CimInstance Win32_OperatingSystem
        $freeGb = [math]::Round($os.FreePhysicalMemory / 1MB, 1)
        $perCopy = $(if ($lowMem) { 2.9 } else { 3.5 })   # upper end of the low-memory estimate (docs/TESTING.md)
        $want = [math]::Round($perCopy * $Names.Count, 1)
        if ($freeGb -lt $want) { Say ('WARNING: ' + $freeGb + ' GB of memory is free; ' + $Names.Count + ' copies of the game usually want about ' + $want + ' GB' + $(if ($lowMem) { ' with the low-memory profile (estimate)' } else { '; try -LowMemory' }) + '. Close other programs if a copy crashes.') }
        # With a fixed page file the commit limit (RAM + page file) is what ran out in the first three-copy run, not free RAM.
        $commitFreeGb = [math]::Round($os.FreeVirtualMemory / 1MB, 1)
        if ($commitFreeGb -lt ($want + 1)) { Say ('WARNING: only ' + $commitFreeGb + ' GB of commit (RAM + page file) is free and ' + $Names.Count + ' copies want about ' + $want + ' GB plus 1 GB of headroom: close other programs or let Windows manage the page file (docs/TESTING.md), or run fewer copies.') }
    } catch { }
}
# The host listens on -Port: if anything else already holds it (on BIG-DIPPER the Kingmaker co-op test copies also use 7777),
# the host's bind fails and the client connects to the other program instead. Refuse early and say who holds it.
if (-not $solo -and -not $DryRun) {
    $busy = @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue)
    if ($busy.Count -gt 0) {
        $who = ($busy | ForEach-Object { $pp = Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue; if ($pp) { $pp.Name + ' (pid ' + $pp.Id + ', ' + $pp.Path + ')' } else { 'pid ' + $_.OwningProcess } } | Select-Object -Unique) -join '; '
        Fail ('port ' + $Port + ' is already in use by ' + $who + '. Pass -Port <free port>, e.g. -Port 7787.')
    }
}
$stamp = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + ($Names -join '')   # names too: two sets may start in the same second
$outDir = Join-Path (Join-Path $Root 'results') $stamp

$copies = @()
$i = 0
foreach ($name in $Names) {
    $dir = Resolve-Copy $name $Root
    $role = $(if ($solo) { 'solo' } elseif ($i -eq 0) { 'host' } else { 'client' })
    $copies += [pscustomobject]@{ Name = $name; Dir = $dir; Role = $role; Log = (Join-Path $dir 'Mods\TwoPointCoop\autotest.log') }
    $i++
}

foreach ($c in $copies) {
    $cfg = "role=$($c.Role)`r`nip=127.0.0.1`r`nport=$Port`r`nname=$($c.Name)`r`nautotest=$Scenario`r`n"
    if ($DryRun) { Say ('[dry run] ' + $c.Name + ': coop.cfg [' + ($cfg -replace "`r`n", ', ') + ']' + $(if ($lowMem) { '; coop-test.flag gets lowmem=1 lowmem-fps=' + $LowFps + ' lowmem-texlimit=' + $LowTextureLimit } else { '' })); continue }
    Write-PrivateText (Join-Path $c.Dir 'coop.cfg') $cfg $Root $Source
    # the profile is a property of the test copy's own flag file (rewritten every run, so an old run never sticks)
    Set-LowMemoryFlag $c.Dir $lowMem $LowFps $LowTextureLimit $Root $Source
    Set-MuteFlag $c.Dir (-not $Sound) $Root $Source
    Set-NetSimFlag $c.Dir $Net $Root $Source
    Set-FlagLine $c.Dir 'noinput' $(if ($AllowInput) { '' } else { '1' }) $Root $Source
    if ($Deploy) {
        $modDir = Join-Path $c.Dir 'Mods\TwoPointCoop'
        New-Item -ItemType Directory -Force -Path $modDir | Out-Null
        foreach ($f in @('TwoPointCoop.dll', 'Info.json')) {
            $src = Join-Path $BinDir $f
            if (-not (Test-Path -LiteralPath $src)) { Fail ($src + ' not found; build the mod first (tools/build-mod.sh) or pass -BinDir') }
            $dst = Join-Path $modDir $f
            Assert-Writable $dst $Root $Source
            Copy-Item -LiteralPath $src -Destination $dst -Force
        }
        Say ('deployed mod into ' + $modDir)
    }
    # the bot also truncates its log at start; removing it here makes a stale DONE impossible
    if (Test-Path -LiteralPath $c.Log) { Assert-Writable $c.Log $Root $Source; Remove-Item -LiteralPath $c.Log -Force }
}
if ($Headless) { Say 'NOTE: -Headless adds -batchmode -nographics. Untested with this game: if a copy dies at startup or the bot never starts, drop the switch (see docs/TESTING.md).' }
if ($DryRun -and $lowMem) { Say ('[dry run] low-memory profile on: window ' + $Width + 'x' + $Height + ', extra arguments ' + ((Get-LowMemoryArgs $JobWorkers) -join ' ')) }
if ($DryRun) { Say ('[dry run] would start ' + (($copies | ForEach-Object { $_.Name + '(' + $_.Role + ')' }) -join ', ') + ', wait up to ' + $TimeoutMinutes + ' min, stop pids, compare owner hashes, collect to ' + $outDir); exit 0 }

$records = @(); $procs = @{}
$k = 0
foreach ($c in $copies) {
    $gameArgs = @('-screen-fullscreen', '0', '-screen-width', "$($Width)", '-screen-height', "$($Height)", '-logFile', (Join-Path $c.Dir 'Player.log'))
    if ($lowMem) { $gameArgs += Get-LowMemoryArgs $JobWorkers }
    if ($Headless) { $gameArgs += @('-batchmode', '-nographics') }
    Say ('Starting ' + $c.Name + ' (' + $c.Role + ', autotest=' + $Scenario + ')...')
    $env:SteamAppId = $script:AppId; $env:SteamGameId = $script:AppId
    $env:COOP_LISTEN_LOOPBACK = '1'   # the host listens on 127.0.0.1 only: no firewall prompt for a copy that never hosted
    $p = Start-Process -FilePath (Join-Path $c.Dir 'TPH.exe') -ArgumentList $gameArgs -WorkingDirectory $c.Dir -PassThru
    $procs[$c.Name] = $p
    $records += [ordered]@{ name = $c.Name; pid = $p.Id; started = $p.StartTime.ToString('o'); exe = (Join-Path $c.Dir 'TPH.exe') }
    [System.IO.File]::WriteAllText($pidFile, (ConvertTo-Json -InputObject @($records) -Depth 3), (New-Object System.Text.UTF8Encoding($false)))
    $k++
    if ($k -lt $copies.Count) { Start-Sleep -Seconds $GapSeconds }
}

$deadline = (Get-Date).AddMinutes($TimeoutMinutes)
$finished = @{}
# memory: peak working set / commit per copy, and the system's commit headroom (RAM + page file) at its tightest
$peak = @{}; foreach ($c in $copies) { $peak[$c.Name] = [pscustomobject]@{ WorkingMB = 0; CommitMB = 0; Last = $null } }
$sys0 = Get-SystemMemory
$minCommitFree = $(if ($sys0) { $sys0.CommitFreeMB } else { 0 }); $minPhysFree = $(if ($sys0) { $sys0.FreePhysMB } else { 0 })
$lastMemLine = Get-Date; $lastSample = [datetime]::MinValue
if ($sys0) { Say ('Memory before the run: ' + $sys0.FreePhysMB + ' MB of ' + $sys0.TotalPhysMB + ' MB RAM free, commit limit (RAM + page file) ' + $sys0.CommitLimitMB + ' MB, ' + $sys0.CommitFreeMB + ' MB of it free.') }
$timedOut = $false; $commitWarned = $false; $failFastAt = $null; $stoppedEarly = $false
Say ('Waiting up to ' + $TimeoutMinutes + ' minutes for AUTOTEST DONE in each copy...')
while ($true) {
    foreach ($c in $copies) {
        if ($finished.ContainsKey($c.Name)) { continue }
        if (Test-Path -LiteralPath $c.Log) {
            $hit = Select-String -LiteralPath $c.Log -Pattern 'AUTOTEST DONE' -SimpleMatch -ErrorAction SilentlyContinue | Select-Object -Last 1
            if ($hit) { $finished[$c.Name] = $hit.Line; Say ($c.Name + ': ' + $hit.Line) }
        }
        if (-not $finished.ContainsKey($c.Name) -and $procs[$c.Name].HasExited) {
            # give the log a moment: the quit step writes DONE just before the game exits
            Start-Sleep -Seconds 2
            $hit = $null
            if (Test-Path -LiteralPath $c.Log) { $hit = Select-String -LiteralPath $c.Log -Pattern 'AUTOTEST DONE' -SimpleMatch -ErrorAction SilentlyContinue | Select-Object -Last 1 }
            if ($hit) { $finished[$c.Name] = $hit.Line; Say ($c.Name + ': ' + $hit.Line) }
            else { $finished[$c.Name] = 'EXITED WITHOUT DONE (exit code ' + $procs[$c.Name].ExitCode + ')'; Say ($c.Name + ': game exited before the scenario finished') }
        }
    }
    if (((Get-Date) - $lastSample).TotalSeconds -ge $MemorySampleSeconds) {
        $lastSample = Get-Date
        foreach ($c in $copies) {
            if ($procs[$c.Name].HasExited) { $peak[$c.Name].Last = $null; continue }   # the 60 s line says "gone", not its last sample
            $m = Get-ProcMemory $procs[$c.Name]
            if ($m) { $pk = $peak[$c.Name]; $pk.Last = $m; if ($m.WorkingMB -gt $pk.WorkingMB) { $pk.WorkingMB = $m.WorkingMB }; if ($m.CommitMB -gt $pk.CommitMB) { $pk.CommitMB = $m.CommitMB } }
        }
        $sm = Get-SystemMemory
        if ($sm) { if ($sm.CommitFreeMB -lt $minCommitFree) { $minCommitFree = $sm.CommitFreeMB }; if ($sm.FreePhysMB -lt $minPhysFree) { $minPhysFree = $sm.FreePhysMB } }
        # say it while it happens (once), not only in the report: a copy that dies now is most likely out of commit
        if ($sm -and $sm.CommitFreeMB -lt 1024 -and -not $commitWarned) { $commitWarned = $true; Say ('WARNING: commit nearly exhausted (' + $sm.CommitFreeMB + ' MB free of ' + $sm.CommitLimitMB + ' MB): a copy may crash; if one does, rerun with fewer copies or a larger page file') }
        if (((Get-Date) - $lastMemLine).TotalSeconds -ge 60) {
            $lastMemLine = Get-Date
            $parts = @($copies | ForEach-Object { $l = $peak[$_.Name].Last; if ($l) { $_.Name + ' ' + $l.WorkingMB + '/' + $l.CommitMB } else { $_.Name + ' gone' } })
            Say ('memory (working set MB / commit MB): ' + ($parts -join ', ') + $(if ($sm) { ' | system: ' + $sm.FreePhysMB + ' MB RAM free, ' + $sm.CommitFreeMB + ' MB commit free' } else { '' }))
        }
    }
    if ($finished.Count -ge $copies.Count) { break }
    if ((Get-Date) -gt $deadline) { $timedOut = $true; Say 'TIMEOUT: stopping the copies.'; break }
    # Fail fast: once one copy has died or failed, the others would only sit at a barrier or wait-session until their step
    # timeouts (up to 15 min). Their logs so far are kept.
    if ($FailFastSeconds -gt 0 -and -not $failFastAt) {
        foreach ($k in @($finished.Keys)) {
            $f = [string]$finished[$k]
            if ($f -like 'EXITED WITHOUT*' -or ($f -match 'fail=(\d+)' -and [int]$Matches[1] -gt 0)) {
                $failFastAt = (Get-Date).AddSeconds($FailFastSeconds); Say ($k + ' failed (' + $f + '): stopping the other copies in ' + $FailFastSeconds + ' s unless they finish'); break
            }
        }
    }
    if ($failFastAt -and (Get-Date) -gt $failFastAt) { $stoppedEarly = $true; Say 'Stopped early (fail fast).'; break }
    Start-Sleep -Seconds 1   # was 5 s between polls: a DONE line was noticed 2.5 s late on average (test speed)
}
# The quit step only starts the game's own shutdown (EOS, UMM and Unity teardown take several seconds). Give each copy
# up to -ExitGraceSeconds to exit by itself before stop-two.ps1 kills what is left, and say which ones did.
if (-not $timedOut -and -not $stoppedEarly) {
    $graceEnd = (Get-Date).AddSeconds($ExitGraceSeconds)
    while ((Get-Date) -lt $graceEnd -and @($procs.Values | Where-Object { -not $_.HasExited }).Count -gt 0) { Start-Sleep -Milliseconds 500 }
}
foreach ($c in $copies) {
    $pr = $procs[$c.Name]
    if ($pr.HasExited) { Say ($c.Name + ': exited by itself (exit code ' + $pr.ExitCode + ')') }
    else { Say ($c.Name + ': still running' + $(if ($timedOut) { '' } else { ' ' + $ExitGraceSeconds + ' s after the run' }) + '; stopping it') }
}

& (Join-Path $PSScriptRoot 'stop-two.ps1') -Root $Root -PidFile $pidFile

# memory report: one line per copy, the sum, and the system's tightest moment
$memLines = @('Memory per copy (peak while the run lasted; low-memory profile ' + $(if ($lowMem) { 'ON' } else { 'off' }) + ', window ' + $Width + 'x' + $Height + ')')
$sumW = 0; $sumC = 0
foreach ($c in $copies) { $pk = $peak[$c.Name]; $sumW += $pk.WorkingMB; $sumC += $pk.CommitMB; $memLines += ('  ' + $c.Name + ' (' + $c.Role + '): working set ' + $pk.WorkingMB + ' MB, commit ' + $pk.CommitMB + ' MB') }
$memLines += ('  sum of peaks: working set ' + $sumW + ' MB, commit ' + $sumC + ' MB (' + [math]::Round($sumC / 1024, 1) + ' GB)')
if ($sys0) { $memLines += ('  system: lowest free RAM ' + $minPhysFree + ' MB, lowest free commit ' + $minCommitFree + ' MB of a ' + $sys0.CommitLimitMB + ' MB limit' + $(if ($minCommitFree -lt 1024) { '  <-- commit nearly exhausted: copies may have crashed; raise the page file or use fewer copies' } else { '' })) }
foreach ($l in $memLines) { Say $l }

$ownerOk = $true
if (-not $SkipOwnerCheck) {
    if (Test-Path -LiteralPath (Join-Path $Root 'owner-hashes.json')) {
        & (Join-Path $PSScriptRoot 'check-owner-untouched.ps1') -Source $Source -Root $Root -Compare
        if ($LASTEXITCODE -ne 0) { $ownerOk = $false }
    } else { Say 'WARNING: no owner-hashes.json, owner check skipped (run check-owner-untouched.ps1 -Record once, with the real game closed).' }
}

& (Join-Path $PSScriptRoot 'collect-results.ps1') -Root $Root -Out $outDir -Names ($copies | ForEach-Object { $_.Name }) -Source $Source
$collectOk = ($LASTEXITCODE -eq 0)
try { [System.IO.File]::WriteAllText((Join-Path $outDir 'memory.txt'), (($memLines -join "`r`n") + "`r`n"), (New-Object System.Text.UTF8Encoding($false))) } catch { Say ('could not write memory.txt: ' + $_.Exception.Message) }
if (-not $ownerOk) { Say 'OWNER FILES CHANGED: stop and tell the owner.' }
if ($timedOut) { Say 'RESULT: TIMEOUT' }
if ($stoppedEarly) { Say ('RESULT: stopped early after a failure (-FailFastSeconds ' + $FailFastSeconds + ')') }
elseif ($ownerOk -and $collectOk) { Say 'RESULT: PASS' }
else { Say 'RESULT: FAIL' }
if ($ownerOk -and $collectOk -and -not $timedOut) { exit 0 } else { exit 1 }
