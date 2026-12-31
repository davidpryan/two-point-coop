<#
.SYNOPSIS
  Copy the logs of the test copies into one results folder and print a short summary.
.DESCRIPTION
  For each copy: Mods\TwoPointCoop\autotest.log and probe.log, Player.log, coop.cfg, and any UMM log in the copy's
  root, into <Out>\<name>\. Writes <Out>\summary.txt (the AUTOTEST DONE line, the scenario's skip count, every FAIL / SKIP line, the TIMING worst frame line and the
  count of probe.log "[coop] slow frame" lines per copy).
  Read-only on the copies; writes only under -Out (which must be inside -Root). Exit code 1 when a copy has no
  AUTOTEST DONE line or reports fail > 0.
#>
param(
    [string] $Root = 'F:\tph-coop-test',
    [string] $Out = '',
    [string[]] $Names = @(),
    [string] $Source = 'F:\TPH'
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
$Root = Get-Full $Root; $Source = Get-Full $Source
if (-not $Out) { $Out = Join-Path (Join-Path $Root 'results') (Get-Date -Format 'yyyyMMdd-HHmmss') }
$Out = Get-Full $Out
Assert-Writable $Out $Root $Source
if ($Names.Count -eq 0) { $Names = Get-CopyNames $Root }
New-Item -ItemType Directory -Force -Path $Out | Out-Null

$summary = New-Object System.Collections.Generic.List[string]
$bad = 0
foreach ($name in $Names) {
    $dir = Resolve-Copy $name $Root
    $dest = Join-Path $Out $name
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    $files = @(
        (Join-Path $dir 'Mods\TwoPointCoop\autotest.log'),
        (Join-Path $dir 'Mods\TwoPointCoop\probe.log'),
        (Join-Path $dir 'Player.log'),
        (Join-Path $dir 'coop.cfg')
    )
    foreach ($extra in @(Get-ChildItem -LiteralPath $dir -File -Filter '*.log' -ErrorAction SilentlyContinue)) { $files += $extra.FullName }
    foreach ($f in $files) {
        if (Test-Path -LiteralPath $f) { Copy-Item -LiteralPath $f -Destination (Join-Path $dest ([System.IO.Path]::GetFileName($f))) -Force }
    }
    $auto = Join-Path $dest 'autotest.log'
    $summary.Add('== copy ' + $name + ' ==')
    if (-not (Test-Path -LiteralPath $auto)) { $summary.Add('NO autotest.log (the bot never started: check coop.cfg autotest=, probe.log and Player.log)'); $bad++; continue }
    $lines = @(Get-Content -LiteralPath $auto)
    $done = @($lines | Where-Object { $_ -match 'AUTOTEST DONE' } | Select-Object -Last 1)
    if ($done.Count -eq 0) { $summary.Add('NO "AUTOTEST DONE" line: the run did not finish (timeout or crash)'); $bad++ }
    else {
        $summary.Add($done[0])
        if ($done[0] -match 'fail=(\d+)' -and [int]$Matches[1] -gt 0) { $bad++ }
    }
    # skips never make a run fail (role skips are normal), but show how many each scenario had so silently skipped checks stand out
    $scen = '?'; $start = @($lines | Where-Object { $_ -match 'AUTOTEST START scenario=(\S+)' } | Select-Object -Last 1)
    if ($start.Count -gt 0 -and $start[0] -match 'scenario=(\S+)') { $scen = $Matches[1] }
    $skips = @($lines | Where-Object { $_ -match '\] SKIP ' })
    $summary.Add('scenario ' + $scen + ' on ' + $name + ': ' + $skips.Count + ' skipped')
    foreach ($l in $lines) { if ($l -match '\] (FAIL|SKIP|ABORT) ') { $summary.Add($l) } }
    # S35-F1: the run's slowest frame by mod section (bot TIMING line) and how many "[coop] slow frame" lines probe.log has
    foreach ($l in $lines) { if ($l -match 'TIMING worst frame: ') { $summary.Add($l) } }
    $probe = Join-Path $dest 'probe.log'
    if (Test-Path -LiteralPath $probe) {
        $slow = @(Select-String -LiteralPath $probe -SimpleMatch '[coop] slow frame ')
        if ($slow.Count -gt 0) { $summary.Add('probe.log: ' + $slow.Count + ' slow frame line(s), first: ' + $slow[0].Line) }
    }
}
$text = ($summary -join "`r`n") + "`r`n"
[System.IO.File]::WriteAllText((Join-Path $Out 'summary.txt'), $text, (New-Object System.Text.UTF8Encoding($false)))
Say $text
Say ('Results in ' + $Out)
if ($bad -gt 0) { exit 1 } else { exit 0 }
