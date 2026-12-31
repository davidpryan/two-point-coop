<#
.SYNOPSIS
  Queue only the scenarios that failed into test copies that are holding, so a fix can be retested without a relaunch
  and without running every scenario again.
.DESCRIPTION
  1. Reads each copy's coop-autotest.log: by default the live one (<Root>\<name>\BepInEx\coop-autotest.log, the run that is
     holding now); -From last reads the newest finished run under <Root>\results; -From <folder> reads that results folder.
  2. Names the scenario of every FAIL line by the include tag in front of its step ("museum-all: items: act ..." -> items)
     and the section by the step's line number ("STEP n (line L)"). A scenario whose latest run in a queued batch passed
     on that copy no longer counts, so calling this again after a rerun queues only what still fails.
  3. Queues each one through queue-scenario.ps1 (one batch at a time, waiting for QUEUE DONE in every copy), the
     session-ending ones last (session-life, and museum-all's finale, which includes session-life). Stops when a copy's
     run ends or a batch cannot be queued.
  Steps outside any queueable section (boot, join, quit) are listed but not queued: those need a relaunch.

  Typical use:
    run-autotest.ps1 -Scenario museum-all-hold -Names A,B -Deploy -Trace -TimeoutMinutes 240   # window 1
    rerun-failed.ps1 -List                                    # window 2: what failed, nothing queued
    rerun-failed.ps1                                          # queue those; repeat after each scenario-text fix
    queue-scenario.ps1 -Scenario museum-all -Section finale   # the session-ending part, last
    queue-scenario.ps1 -Quit
  After a plain museum-all run (copies closed): launch museum-hold, then rerun-failed.ps1 -From last.

  Exit code: 0 = nothing failed, or every queued batch passed; 1 = a batch failed or a copy's run ended; 2 = bad input.
  Reads logs only; writes only what queue-scenario.ps1 writes (the copies' BepInEx\scenarios under the test root).
#>
param(
    [string[]] $Names = @('A', 'B'),
    [string] $Root = 'D:\tpm-coop-test',
    [string] $From = '',          # '' = live logs of the held copies; 'last' = newest results folder; or a results folder
    [switch] $List,               # print the failed scenarios only, queue nothing
    [switch] $Quit,               # after the batches, queue "quit" (the copies log AUTOTEST DONE and exit)
    [int] $TimeoutMinutes = 30    # per batch (queue-scenario.ps1 -TimeoutMinutes)
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'tpm-common.ps1')
$Root = Get-Full $Root
Assert-Names $Names
$srcDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'tests\scenarios'

# ---- where the logs are ----------------------------------------------------------------------------------------------------
$logs = [ordered]@{}
if (-not $From) {
    foreach ($n in $Names) { $logs[$n] = Join-Path (Resolve-Copy $n $Root) 'BepInEx\coop-autotest.log' }
} else {
    $dir = $From
    if ($From -eq 'last') {
        $res = Join-Path $Root 'results'
        $dir = $null
        if (Test-Path -LiteralPath $res) {
            foreach ($d in @(Get-ChildItem -LiteralPath $res -Directory | Sort-Object Name -Descending)) {
                if (Test-Path -LiteralPath (Join-Path (Join-Path $d.FullName $Names[0]) 'coop-autotest.log')) { $dir = $d.FullName; break }
            }
        }
        if (-not $dir) { Fail ('no results folder under ' + $res + ' holds ' + $Names[0] + '\coop-autotest.log') }
    }
    if (-not (Test-Path -LiteralPath $dir -PathType Container)) { Fail ('no folder ' + $dir) }
    foreach ($n in $Names) { $logs[$n] = Join-Path (Join-Path $dir $n) 'coop-autotest.log' }
    Say ('Reading the logs of ' + $dir)
}

# ---- which scenario and section a step belongs to ---------------------------------------------------------------------------
$sectionCache = @{}
# The section of a scenario file that holds line L ('' = before any section line; $null = no such file).
function Get-SectionAt([string] $Scen, [int] $Line) {
    if (-not $sectionCache.ContainsKey($Scen)) {
        $f = Join-Path $srcDir ($Scen + '.txt')
        if (Test-Path -LiteralPath $f) { $sectionCache[$Scen] = [string[]]@(Get-Content -LiteralPath $f) } else { $sectionCache[$Scen] = $null }
    }
    $text = $sectionCache[$Scen]
    if ($null -eq $text) { return $null }
    $sec = ''
    for ($i = 0; $i -lt $text.Count -and $i -lt $Line - 1; $i++) {
        if ($text[$i] -match '^\s*section\s+([A-Za-z0-9_-]+)') { $sec = $Matches[1] }
    }
    return $sec
}
# "scenario|section" for a step's text and line number, or "!reason" when it cannot be queued.
function Get-Key([string] $Text, [int] $Line, [string] $Top) {
    $scen = $Top; $t = $Text
    while ($t -match '^([A-Za-z0-9_.-]+)(#\d+)?: (.*)$') {
        if (-not (Test-Path -LiteralPath (Join-Path $srcDir ($Matches[1] + '.txt')))) { break }
        $scen = $Matches[1]; $t = $Matches[3]
    }
    if (-not $scen) { return '!no scenario name' }
    if ($Line -le 0) { return ('!' + $scen + ': no line number') }
    $sec = Get-SectionAt $scen $Line
    if ($null -eq $sec) { return ('!' + $scen + ': no ' + $scen + '.txt in ' + $srcDir) }
    if ($sec -eq '' -or $sec -eq 'end') { return ('!' + $scen + ' line ' + $Line + ': boot, join or quit (needs a relaunch)') }
    if ($sec -eq 'suites') { return ('!' + $scen + ' line ' + $Line + ': a check over every suite (rerun the whole ' + $scen + ')') }
    return ($scen + '|' + $sec)
}

# ---- failed keys per copy, latest outcome wins ------------------------------------------------------------------------------
$failed = [ordered]@{}      # key -> first FAIL line (over every copy)
$skipped = [ordered]@{}     # "!reason" -> first FAIL line
foreach ($n in $logs.Keys) {
    $path = [string]$logs[$n]
    $lines = Read-SharedLines $path   # one array object: assign before use
    if ($lines.Count -eq 0) { Say ($n + ': no log at ' + $path); $skipped['!' + $n + ': no log'] = $path; continue }
    # a run that died natively has no FAIL line: without its end marker it did not pass
    if (@($lines | Where-Object { $_ -cmatch '\] (AUTOTEST DONE|HOLD waiting)' }).Count -eq 0) { $skipped['!' + $n + ': the run did not finish (crash, or still running)'] = [string]$lines[$lines.Count - 1] }
    $top = ''; $stepLine = @{}; $stepText = @{}
    $mine = [ordered]@{}            # this copy: key -> FAIL line
    $inBatch = $false; $seen = @{}; $batchFails = @{}
    foreach ($l in $lines) {
        if ($l -cmatch '\] TRACE ') { continue }
        if ($l -cmatch '\] AUTOTEST START scenario=(\S+)') { $top = $Matches[1]; continue }
        if ($l -cmatch '\] STEP (\d+) \(line (\d+)\): (.*)$') {
            $stepLine[$Matches[1]] = [int]$Matches[2]; $stepText[$Matches[1]] = $Matches[3]
            if ($inBatch) { $k = Get-Key $Matches[3] ([int]$Matches[2]) $top; if (-not $k.StartsWith('!')) { $seen[$k] = $true } }
            continue
        }
        if ($l -cmatch '\] QUEUE START ') { $inBatch = $true; $seen = @{}; $batchFails = @{}; continue }
        if ($l -cmatch '\] QUEUE DONE ') {
            # every scenario that ran in this batch and did not fail in it is fixed on this copy
            foreach ($k in @($seen.Keys)) { if (-not $batchFails.ContainsKey($k) -and $mine.Contains($k)) { $mine.Remove($k) } }
            $inBatch = $false; continue
        }
        $idx = $null; $text = $null
        if ($l -cmatch '\] FAIL (\d+) (.*)$') { $idx = $Matches[1]; $text = $Matches[2] }
        elseif ($l -cmatch '\] FAIL step (\d+) threw') { $idx = $Matches[1]; if ($stepText.ContainsKey($idx)) { $text = [string]$stepText[$idx] } }
        if ($null -eq $text) { if ($l -cmatch '\] FAIL ') { $skipped['!not a step: ' + $l] = $l }; continue }
        $ln = $(if ($stepLine.ContainsKey($idx)) { [int]$stepLine[$idx] } else { 0 })
        $k = Get-Key ($text -replace ' \[[0-9.]+ s\]( :: .*)?$', '' -replace ' :: .*$', '') $ln $top
        if ($k.StartsWith('!')) { if (-not $skipped.Contains($k)) { $skipped[$k] = $n + ' ' + $l }; continue }
        if ($inBatch) { $batchFails[$k] = $true }
        if (-not $mine.Contains($k)) { $mine[$k] = $n + ' ' + $l }
    }
    foreach ($k in $mine.Keys) { if (-not $failed.Contains($k)) { $failed[$k] = $mine[$k] } }
}

# ---- order: session-ending ones last; museum-all's finale already runs session-life ----------------------------------------
$keys = @($failed.Keys)
$ends = @($keys | Where-Object { $_ -like 'session-life|*' -or $_ -like 'level-exit*' -or $_ -like '*|finale' })
if (@($keys | Where-Object { $_ -like '*|finale' }).Count -gt 0) { $ends = @($ends | Where-Object { $_ -notlike 'session-life|*' }) }
$order = @($keys | Where-Object { $ends -notcontains $_ -and $_ -notlike 'session-life|*' }) + $ends

foreach ($k in $skipped.Keys) { Say ('not queueable (' + $k.TrimStart('!') + '): ' + $skipped[$k]) }
if ($order.Count -eq 0) { Say 'No failed scenario to queue.'; if ($skipped.Count -gt 0) { exit 1 } else { exit 0 } }
Say ('Failed scenarios, in queue order: ' + (($order | ForEach-Object { $p = $_.Split('|'); $(if ($p[1] -eq 'body') { $p[0] } else { $p[0] + ' (section ' + $p[1] + ')' }) }) -join ', '))
foreach ($k in $order) { Say ('  ' + $k + ': ' + $failed[$k]) }
if ($List) { exit 0 }

# ---- queue them, one batch at a time ---------------------------------------------------------------------------------------
$queue = Join-Path $PSScriptRoot 'queue-scenario.ps1'
$bad = 0
foreach ($k in $order) {
    $p = $k.Split('|')
    Say ('--- queue ' + $p[0] + ' section=' + $p[1])
    & $queue -Scenario $p[0] -Section $p[1] -Names $Names -Root $Root -TimeoutMinutes $TimeoutMinutes
    $code = $LASTEXITCODE
    if ($code -eq 2) { Say 'queue-scenario.ps1 refused (exit 2): stopping.'; exit 2 }
    if ($code -ne 0) { $bad++ }
    $ended = @($Names | Where-Object { Get-Last (Join-Path (Resolve-Copy $_ $Root) 'BepInEx\coop-autotest.log') 'AUTOTEST DONE' })
    if ($ended.Count -gt 0) { Say ('The run ended in ' + ($ended -join ',') + ': nothing more can be queued.'); exit 1 }
}
if ($Quit) { & $queue -Quit -Names $Names -Root $Root }
Say ($(if ($bad -gt 0) { $bad.ToString() + ' of ' + $order.Count + ' batch(es) FAILED' } else { 'All ' + $order.Count + ' rerun batch(es) pass' }))
if ($skipped.Count -gt 0) { Say ($skipped.Count.ToString() + ' failure(s) could not be rerun (listed above): not a pass') }
if ($bad -gt 0 -or $skipped.Count -gt 0) { exit 1 }
exit 0
