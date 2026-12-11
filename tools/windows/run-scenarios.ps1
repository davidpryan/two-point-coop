<#
.SYNOPSIS
  Runs several PC scenarios one after the other, the ones a change affects first and coop-marathon last, and stops at the first failure.
.DESCRIPTION
  Calls run-autotest.ps1 once per scenario (copies, timeout and fail-fast come from there). No prompts or dialogs.
  -Changed picks and orders the scenarios from the git diff against origin/main with tools\scenario-map.txt (the same map as
  tools/pick-scenarios.sh). Without -Changed and -Scenarios the default order is used. coop-marathon is always moved to the end.
  A scenario that coop-suite includes runs as coop-suite. The first scenario that fails (run-autotest.ps1 exits non-zero, which
  includes a stop by -FailFastSeconds) ends the run unless -ContinueOnFail is given.
.EXAMPLE
  .\run-scenarios.ps1 -Changed -Port 7787 -Deploy
  .\run-scenarios.ps1 -Scenarios coop-suite,coop-systems,coop-marathon -Port 7787
  .\run-scenarios.ps1 -Changed -AffectedOnly -DryRun
#>
param(
    [string[]] $Scenarios = @(),
    [switch] $Changed,
    [switch] $AffectedOnly,       # with -Changed: only the affected scenarios (and the marathon), not the rest of the default list
    [switch] $NoMarathon,
    [switch] $ContinueOnFail,     # default: stop at the first failing scenario
    [int] $Port = 7787,
    [string] $Net = '',
    [string] $Root = 'F:\tph-coop-test',
    [string] $Source = 'F:\TPH',
    [int] $FailFastSeconds = 20,
    [switch] $Deploy,             # only for the first scenario run
    [switch] $Sound,
    [switch] $DryRun              # print the order and the commands, run nothing
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$suiteMembers = @('coop-features','coop-contest','coop-client-actions','coop-two','coop-joinedge','coop-ux','coop-lifecycle')
$defaultOrder = @('smoke-solo','coop-suite','coop-systems','coop-three','coop-four','coop-soak')
# copies and timeout per scenario
$plan = @{
    'smoke-solo'   = @{ Names = 'A';         Minutes = 20 }
    'coop-suite'   = @{ Names = 'A,B';       Minutes = 120 }
    'coop-systems' = @{ Names = 'A,B';       Minutes = 45 }
    'coop-three'   = @{ Names = 'A,B,C';     Minutes = 45 }
    'coop-four'    = @{ Names = 'A,B,C,D';   Minutes = 60 }
    'coop-soak'    = @{ Names = 'A,B';       Minutes = 40 }
    'coop-marathon'= @{ Names = 'A,B';       Minutes = 120 }
}

function Add-Pick([System.Collections.ArrayList] $list, [string] $s) {
    if ($suiteMembers -contains $s) { $s = 'coop-suite' }
    if ($s -eq 'coop-marathon') { return }
    if (-not $list.Contains($s)) { [void]$list.Add($s) }
}

$picked = New-Object System.Collections.ArrayList
if ($Scenarios.Count -gt 0) {
    foreach ($s in $Scenarios) { foreach ($p in ($s -split ',')) { if ($p) { Add-Pick $picked $p.Trim() } } }
} else {
    if ($Changed) {
        Push-Location $repo
        try {
            $base = 'origin/main'
            & git rev-parse --verify -q $base *> $null
            if ($LASTEXITCODE -ne 0) { $base = 'main' }
            $files = @(& git diff --name-only ($base + '...HEAD')) + @(& git diff --name-only HEAD) | Where-Object { $_ } | Sort-Object -Unique
        } finally { Pop-Location }
        $rules = @(Get-Content -LiteralPath (Join-Path $repo 'tools\scenario-map.txt') | Where-Object { $_ -and -not $_.StartsWith('#') })
        foreach ($f in $files) {
            foreach ($r in $rules) {
                $parts = $r -split "`t", 2
                if ($parts.Count -lt 2) { continue }
                $m = [regex]::Match($f, $parts[0])
                if (-not $m.Success) { continue }
                if ($parts[1] -eq '@1') {
                    $n = $m.Groups[1].Value
                    if (Test-Path -LiteralPath (Join-Path $repo ('tests\scenarios\' + $n + '.txt'))) { Add-Pick $picked $n }
                } else { foreach ($t in ($parts[1] -split ',')) { Add-Pick $picked $t.Trim() } }
                break   # first matching rule wins
            }
        }
        Write-Host ('[run-scenarios] ' + @($files).Count + ' changed file(s); affected: ' + $(if ($picked.Count) { $picked -join ', ' } else { '(none matched)' }))
    }
    if (-not ($Changed -and $AffectedOnly)) { foreach ($d in $defaultOrder) { Add-Pick $picked $d } }
}
$order = @($picked)
if (-not $NoMarathon) { $order += 'coop-marathon' }   # always last
foreach ($s in $order) { if (-not $plan.ContainsKey($s)) { Write-Host ('[run-scenarios] no copies/timeout plan for ' + $s + '; add it to $plan'); exit 2 } }
Write-Host ('[run-scenarios] order: ' + ($order -join ' -> '))

$runner = Join-Path $PSScriptRoot 'run-autotest.ps1'
$first = $true; $failed = @(); $ran = @()
foreach ($s in $order) {
    $names = $plan[$s].Names -split ','
    $argsList = @{ Scenario = $s; Names = $names; Port = $Port; TimeoutMinutes = $plan[$s].Minutes; Root = $Root; Source = $Source; FailFastSeconds = $FailFastSeconds }
    if ($names.Count -eq 4) { $argsList['GapSeconds'] = 40 }
    if ($Net) { $argsList['Net'] = $Net }
    if ($Sound) { $argsList['Sound'] = $true }
    if ($Deploy -and $first) { $argsList['Deploy'] = $true }
    Write-Host ('[run-scenarios] ===== ' + $s + ' (' + ($names -join ',') + ', up to ' + $plan[$s].Minutes + ' min) =====')
    if ($DryRun) { continue }
    $first = $false
    & $runner @argsList
    $code = $LASTEXITCODE
    $ran += $s
    if ($code -ne 0) {
        $failed += $s
        Write-Host ('[run-scenarios] ' + $s + ' FAILED (exit ' + $code + ')')
        if (-not $ContinueOnFail) { Write-Host ('[run-scenarios] stopping: the rest is not run (' + (($order | Where-Object { $ran -notcontains $_ }) -join ', ') + ')'); break }
    }
}
if ($DryRun) { exit 0 }
if ($failed.Count -gt 0) { Write-Host ('[run-scenarios] RESULT: FAIL (' + ($failed -join ', ') + ')'); exit 1 }
Write-Host ('[run-scenarios] RESULT: PASS (' + ($ran -join ', ') + ')'); exit 0
