<#
.SYNOPSIS
  Run a scenario in test copies that are already open and holding (their scenario ended in a "hold" step), so the game
  is not launched again. One launch can serve many test batches; only a new TpmCoop.dll needs a relaunch.
.DESCRIPTION
  1. Copies every museum\tests\scenarios\*.txt into each copy's BepInEx\scenarios (override files win over the embedded
     ones, so edited scenario text is used without a rebuild).
  2. Writes BepInEx\scenarios\queue\<stamp>-<name>.txt holding "include <name> section=<Section>" into each copy
     (written as .tmp, then renamed, so the bot never reads half a file).
  3. Waits for "QUEUE DONE <stamp>-<name>" in every copy's BepInEx\coop-autotest.log and prints that batch's FAIL lines.
  -Quit queues "quit" instead: each copy logs AUTOTEST DONE and exits, and run-autotest.ps1 (still waiting in its own
  window) then compares the baselines and collects the logs as usual.

  Typical use, two windows:
    run-autotest.ps1 -Scenario museum-hold -TimeoutMinutes 240     # boots, joins, then holds
    queue-scenario.ps1 -Scenario items                              # repeat with any scenario that has a body section
    queue-scenario.ps1 -Quit

  Exit code: 0 = every copy finished the batch with fail=0; 1 = a failure, a copy exited, or timeout; 2 = bad input.
  Touches only <Root>\<name>\BepInEx\scenarios under the test root. Never the real install or the owner's saves.
#>
param(
    [string] $Scenario = '',
    [string] $Section = 'body',
    [switch] $Quit,
    [switch] $Whole,              # allow a scenario without a "section body" (its new-sandbox/join/quit would run again)
    [string[]] $Names = @('A', 'B'),
    [string] $Root = 'D:\tpm-coop-test',
    [int] $TimeoutMinutes = 30
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'tpm-common.ps1')
$Root = Get-Full $Root
Assert-Names $Names
if (-not $Quit -and -not $Scenario) { Fail 'give -Scenario <name> or -Quit' }
if ($Scenario -and $Scenario -notmatch '^[A-Za-z0-9_-]+$') { Fail ('bad scenario name: ' + $Scenario) }
if ($Section -notmatch '^[A-Za-z0-9_-]+$') { Fail ('bad section name: ' + $Section) }

$srcDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'tests\scenarios'
if (-not $Quit) {
    $srcFile = Join-Path $srcDir ($Scenario + '.txt')
    if (-not (Test-Path -LiteralPath $srcFile)) { Fail ('no scenario ' + $srcFile) }
    $hasSection = Select-String -LiteralPath $srcFile -Pattern ('^\s*section\s+' + [regex]::Escape($Section) + '\b') -Quiet
    if (-not $hasSection -and -not $Whole) { Fail ($Scenario + ' has no "section ' + $Section + '": its setup and quit would run again inside the batch. Pass -Whole to queue it anyway.') }
}

$stamp = (Get-Date).ToString('yyyyMMdd-HHmmss') + '-' + $(if ($Quit) { 'quit' } else { $Scenario })
$text = $(if ($Quit) { "quit`n" } else { 'include ' + $Scenario + ' section=' + $Section + "`n" })

$copies = @()
foreach ($n in $Names) {
    $dir = Resolve-Copy $n $Root
    $log = Join-Path $dir 'BepInEx\coop-autotest.log'
    if (-not (Test-Path -LiteralPath $log)) { Fail ($n + ': no coop-autotest.log; start the copies with run-autotest.ps1 and a scenario ending in "hold"') }
    if (-not (Get-Last $log '\bHOLD waiting\b')) { Fail ($n + ': its log has no "HOLD waiting" line yet; wait until the copies hold') }
    if (Get-Last $log 'AUTOTEST DONE') { Fail ($n + ': its run already ended (AUTOTEST DONE)') }
    $copies += [pscustomobject]@{ Name = $n; Dir = $dir; Log = $log }
}

foreach ($c in $copies) {
    $scen = Join-Path $c.Dir 'BepInEx\scenarios'
    $queue = Join-Path $scen 'queue'
    New-SafeDir $scen $Root
    New-SafeDir $queue $Root
    foreach ($f in @(Get-ChildItem -LiteralPath $srcDir -Filter '*.txt')) { Copy-Private $f.FullName (Join-Path $scen $f.Name) $Root }
    $tmp = Join-Path $queue ($stamp + '.tmp')
    Write-PrivateText $tmp $text $Root
    Move-Item -LiteralPath $tmp -Destination (Join-Path $queue ($stamp + '.txt')) -Force
    Say ($c.Name + ': queued ' + $stamp)
}
if ($Quit) { Say 'Quit queued: run-autotest.ps1 will see AUTOTEST DONE, compare the baselines and collect the logs.'; exit 0 }

# The copies run-autotest.ps1 started (pids.json): a copy that crashed or was stopped ends the wait for it at once,
# instead of after -TimeoutMinutes (a held copy that exits never writes QUEUE DONE or AUTOTEST DONE).
$recorded = @{}
$pidFile = Join-Path $Root 'pids.json'
if (Test-Path -LiteralPath $pidFile) {
    # assign first: Windows PowerShell 5.1's ConvertFrom-Json writes a JSON array as ONE object
    $json = $null
    try { $json = Get-Content -LiteralPath $pidFile -Raw | ConvertFrom-Json } catch { Say ('NOTE: could not read ' + $pidFile + '; a copy that exits is noticed only at the timeout') }
    foreach ($r in @($json)) { if ($r -and $r.name) { $recorded[([string]$r.name).ToUpperInvariant()] = $r } }
}
$t0 = Get-Date
$deadline = $t0.AddMinutes($TimeoutMinutes)
$done = @{}
$bad = 0
while ($done.Count -lt $copies.Count) {
    foreach ($c in $copies) {
        if ($done.ContainsKey($c.Name)) { continue }
        $d = Get-Last $c.Log ('QUEUE DONE ' + [regex]::Escape($stamp) + '\b')
        if (-not $d) {
            $end = Get-Last $c.Log 'AUTOTEST DONE'
            if ($end) { $d = 'RUN ENDED: ' + $end }
        }
        if (-not $d) {
            $rec = $recorded[$c.Name.ToUpperInvariant()]
            if ($rec -and -not (Get-RecordedProcess $rec $Root)) {
                Start-Sleep -Seconds 2   # its last log lines may still be landing
                $d = Get-Last $c.Log ('QUEUE DONE ' + [regex]::Escape($stamp) + '\b')
                if (-not $d) { $d = 'RUN ENDED: copy exited (pid ' + $rec.pid + ') without QUEUE DONE' }
            }
        }
        if ($d) { $done[$c.Name] = $d; Say ($c.Name + ': ' + $d) }
    }
    if ($done.Count -ge $copies.Count) { break }
    if ((Get-Date) -gt $deadline) { Say ('TIMEOUT after ' + $TimeoutMinutes + ' minutes.'); $bad++; break }
    Start-Sleep -Seconds 2
}
Say ('Batch ' + $stamp + ' took ' + [math]::Round(((Get-Date) - $t0).TotalSeconds) + ' s')

foreach ($c in $copies) {
    $all = Read-SharedLines $c.Log
    $in = $false
    foreach ($l in $all) {
        if ($l -cmatch ('QUEUE START ' + [regex]::Escape($stamp) + '\b')) { $in = $true; continue }
        if (-not $in) { continue }
        if ($l -cmatch ('QUEUE DONE ' + [regex]::Escape($stamp) + '\b')) { break }
        if ($l -cmatch '\b(FAIL|QUEUE STOPPED)\b') { Say ($c.Name + ' ' + $l) }
    }
    $r = [string]$done[$c.Name]
    if (-not $r) { $bad++ }
    elseif ($r -like 'RUN ENDED*') { $bad++ }
    elseif ($r -match 'fail=(\d+)' -and [int]$Matches[1] -gt 0) { $bad++ }
}
if ($bad -gt 0) { Say ('Batch ' + $stamp + ': FAILED'); exit 1 }
Say ('Batch ' + $stamp + ': all copies pass')
exit 0
