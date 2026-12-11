<#
.SYNOPSIS
  Runs several Two Point Museum PC scenarios one after the other, the ones a change affects first and soak last, and stops at the first failure.
.DESCRIPTION
  Calls run-autotest.ps1 once per scenario (copies, timeout and fail-fast come from there). No prompts or dialogs.
  -Changed picks and orders the scenarios from the git diff against origin/main with museum\tools\scenario-map.txt (the same map as
  tools/pick-scenarios.sh --game museum). Without -Changed and -Scenarios the default order is used. soak is always moved to the end.
  A scenario that coop-suite or coop-systems includes runs as that suite. The first scenario that fails (run-autotest.ps1 exits non-zero, which
  includes a stop by -FailFastSeconds) ends the run unless -ContinueOnFail is given.
.EXAMPLE
  .\run-scenarios.ps1 -Changed -Port 7787 -Deploy
  .\run-scenarios.ps1 -Scenarios coop-suite,coop-systems,soak -Port 7787
  .\run-scenarios.ps1 -Changed -AffectedOnly -DryRun
#>
param(
    [string[]] $Scenarios = @(),
    [switch] $Changed,
    [switch] $AffectedOnly,       # with -Changed: only the affected scenarios (and soak), not the rest of the default list
    [switch] $NoMarathon,
    [switch] $ContinueOnFail,     # default: stop at the first failing scenario
    [int] $Port = 7787,
    [string] $Root = 'D:\tpm-coop-test',
    [int] $FailFastSeconds = 20,
    [switch] $Deploy,             # only for the first scenario run
    [switch] $Sound,
    [switch] $DryRun              # print the order and the commands, run nothing
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)   
$suiteMap = @{ 'coop-two'='coop-suite'; 'client-actions'='coop-suite'; 'staff-actions'='coop-suite'; 'conflicts'='coop-suite'; 'economy'='coop-systems'; 'staff-ops'='coop-systems'; 'items'='coop-systems'; 'plots-rooms'='coop-systems' }
$defaultOrder = @('smoke-solo','coop-suite','coop-systems','session-life','host-idle')
$lastName = 'soak'
# copies and timeout per scenario
$plan = @{
    'smoke-solo'   = @{ Names = 'A';         Minutes = 20 }
    'host-idle'    = @{ Names = 'A';         Minutes = 20; AsHost = $true }
    'coop-suite'   = @{ Names = 'A,B';       Minutes = 90 }
    'coop-systems' = @{ Names = 'A,B';       Minutes = 60 }
    'session-life' = @{ Names = 'A,B';       Minutes = 30 }
    'join-only'    = @{ Names = 'A,B';       Minutes = 30 }
    'soak'         = @{ Names = 'A,B';       Minutes = 40 }
}
}

function Add-Pick([System.Collections.ArrayList] $list, [string] $s) {
    if ($suiteMap.ContainsKey($s)) { $s = $suiteMap[$s] }
    if ($s -eq $lastName) { return }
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
        $rules = @(Get-Content -LiteralPath (Join-Path $repo 'museum\tools\scenario-map.txt') | Where-Object { $_ -and -not $_.StartsWith('#') })
        foreach ($f in $files) {
            foreach ($r in $rules) {
                $parts = $r -split "`t", 2
                if ($parts.Count -lt 2) { continue }
                $m = [regex]::Match($f, $parts[0])
                if (-not $m.Success) { continue }
                if ($parts[1] -eq '@1') {
                    $n = $m.Groups[1].Value
                    if (Test-Path -LiteralPath (Join-Path $repo ('museum\tests\scenarios\' + $n + '.txt'))) { Add-Pick $picked $n }
                } else { foreach ($t in ($parts[1] -split ',')) { Add-Pick $picked $t.Trim() } }
                break   # first matching rule wins
            }
        }
        Write-Host ('[run-scenarios] ' + @($files).Count + ' changed file(s); affected: ' + $(if ($picked.Count) { $picked -join ', ' } else { '(none matched)' }))
    }
    if (-not ($Changed -and $AffectedOnly)) { foreach ($d in $defaultOrder) { Add-Pick $picked $d } }
}
$order = @($picked)
if (-not $NoMarathon) { $order += $lastName }   # always last
foreach ($s in $order) { if (-not $plan.ContainsKey($s)) { Write-Host ('[run-scenarios] no copies/timeout plan for ' + $s + '; add it to $plan'); exit 2 } }
Write-Host ('[run-scenarios] order: ' + ($order -join ' -> '))

$runner = Join-Path $PSScriptRoot 'run-autotest.ps1'
$first = $true; $failed = @(); $ran = @()
foreach ($s in $order) {
    $names = $plan[$s].Names -split ','
    $argsList = @{ Scenario = $s; Names = $names; Port = $Port; TimeoutMinutes = $plan[$s].Minutes; Root = $Root; FailFastSeconds = $FailFastSeconds }
    if ($plan[$s].AsHost) { $argsList['AsHost'] = $true }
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
