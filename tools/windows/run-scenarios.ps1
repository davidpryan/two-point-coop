<#
.SYNOPSIS
  Runs several PC scenarios one after the other, the ones a change affects first and coop-marathon last, and stops at the first failure.
.DESCRIPTION
  Calls run-autotest.ps1 once per scenario (copies, timeout and fail-fast come from there). No prompts or dialogs.
  -Changed picks and orders the scenarios from the git diff against origin/main with tools\scenario-map.txt (the same map as
  tools/pick-scenarios.sh). Without -Changed and -Scenarios the default order is used. coop-marathon is always moved to the end.
  A scenario that coop-suite includes runs as coop-suite. The first scenario that fails (run-autotest.ps1 exits non-zero, which
  includes a stop by -FailFastSeconds) ends the run unless -ContinueOnFail is given. A scenario whose copies are not under -Root
  (coop-three needs C, coop-four C and D) is skipped with a note.
.EXAMPLE
  .\run-scenarios.ps1 -Changed -Port 7787 -Deploy
  .\run-scenarios.ps1 -Scenarios coop-suite,coop-systems,coop-marathon -Port 7787
  .\run-scenarios.ps1 -Changed -AffectedOnly -DryRun
  .\run-scenarios.ps1 -Port 7787 -Deploy -ContinueOnFail     # the whole batch in one command
  .\run-scenarios.ps1 -Port 7787 -Deploy -ContinueOnFail -Separate # the old order: races, pairs, events, plots, systems as five boots
#>
param(
    [string[]] $Scenarios = @(),
    [switch] $Changed,
    [switch] $AffectedOnly,       # with -Changed: only the affected scenarios (and the marathon), not the rest of the default list
    [switch] $NoMarathon,
    [switch] $NoCareerPrep,       # B already has a career save: don't run career-prep before the first career scenario
    [switch] $ContinueOnFail,     # default: stop at the first failing scenario
    [switch] $Merged,             # force coop-suite2 for member picks too (-Scenarios/-Changed); the whole batch uses it by default
    [switch] $Separate,           # the whole batch without coop-suite2: races/pairs/events/plots/systems as five boots
    [string] $Copies = 'A,B',     # the test copies this run may launch (the owner's rule on this PC: A and B only); others are skipped
    [int] $Port = 7787,
    [string] $Net = '',
    [string] $Root = 'F:\tph-coop-test',
    [string] $Source = 'F:\TPH',
    [int] $FailFastSeconds = 20,
    [switch] $Deploy,             # each copy gets the build before the first scenario that uses it
    [switch] $Sound,
    [switch] $DryRun              # print the order and the commands, run nothing
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$suiteMembers = @('coop-features','coop-contest','coop-client-actions','coop-two','coop-joinedge','coop-ux','coop-lifecycle')
# the whole batch runs these as coop-suite2 (one boot instead of five, ~3 min saved; default since two clean PC trials, TEST-SPEED Round 7)
$suite2Members = @('coop-races','coop-pairs','coop-events','coop-plots','coop-systems')
# the whole PC batch, quick and broad first, the long ones (soak, random-long) just before the marathon. career-prep (B gets a
# career save of its own) is put in front of the first career scenario automatically; coop-dlc skips its DLC steps without the DLC.
$defaultOrder = @('smoke-solo','coop-suite','coop-systems','coop-events','coop-pairs','coop-random','coop-plots','coop-races',
                  'coop-gaps','coop-dlc','coop-career','coop-three','coop-four','coop-soak','coop-random-long')
$mergeSuite2 = $Merged -or (-not $Separate -and $Scenarios.Count -eq 0 -and -not $Changed)
$careerScenarios = @('coop-career','coop-career-hostfirst')
# copies and timeout per scenario
$plan = @{
    'smoke-solo'   = @{ Names = 'A';         Minutes = 20 }
    'coop-suite'   = @{ Names = 'A,B';       Minutes = 120 }
    'coop-suite2'  = @{ Names = 'A,B';       Minutes = 90 }
    'coop-systems' = @{ Names = 'A,B';       Minutes = 45 }
    'coop-three'   = @{ Names = 'A,B,C';     Minutes = 45 }
    'coop-four'    = @{ Names = 'A,B,C,D';   Minutes = 60 }
    'coop-soak'    = @{ Names = 'A,B';       Minutes = 40 }
    'coop-events'  = @{ Names = 'A,B';       Minutes = 40 }
    'coop-pairs'   = @{ Names = 'A,B';       Minutes = 40 }
    'coop-random'  = @{ Names = 'A,B';       Minutes = 60 }
    'coop-random-long' = @{ Names = 'A,B';   Minutes = 150 }
    'coop-gaps'    = @{ Names = 'A,B';       Minutes = 40 }
    'coop-plots'   = @{ Names = 'A,B';       Minutes = 25 }
    'coop-races'   = @{ Names = 'A,B';       Minutes = 20 }
    'coop-dlc'     = @{ Names = 'A,B';       Minutes = 30 }
    'career-prep'  = @{ Names = 'B';         Minutes = 10 }
    'coop-career'  = @{ Names = 'A,B';       Minutes = 50 }
    'coop-career-hostfirst' = @{ Names = 'A,B'; Minutes = 50 }
    'coop-marathon'= @{ Names = 'A,B';       Minutes = 120 }
}

function Add-Pick([System.Collections.ArrayList] $list, [string] $s) {
    if ($suiteMembers -contains $s) { $s = 'coop-suite' }
    if ($mergeSuite2 -and $suite2Members -contains $s) { $s = 'coop-suite2' }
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
# a career client needs a career save of its own (the join refuses otherwise): career-prep on B, once, before the first career scenario
if (-not $NoCareerPrep -and $order -notcontains 'career-prep') {
    $ci = -1; for ($i = 0; $i -lt $order.Count; $i++) { if ($careerScenarios -contains $order[$i]) { $ci = $i; break } }
    if ($ci -eq 0) { $order = @('career-prep') + $order }
    elseif ($ci -gt 0) { $order = @($order[0..($ci - 1)]) + @('career-prep') + @($order[$ci..($order.Count - 1)]) }
}
if (-not $NoMarathon) { $order += 'coop-marathon' }   # always last
foreach ($s in $order) { if (-not $plan.ContainsKey($s)) { Write-Host ('[run-scenarios] no copies/timeout plan for ' + $s + '; add it to $plan'); exit 2 } }
# skip a scenario whose copies are not there (the PC has A and B; coop-three needs C, coop-four C and D): a copy is there when
# <Root>\<name> holds the coop-test.flag make-test-copies.ps1 writes. Without the root at all (a -DryRun elsewhere) nothing is checked.
$allowed = @($Copies -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$kept = @()
foreach ($s in $order) {
    $notAllowed = @($plan[$s].Names -split ',' | Where-Object { $allowed -notcontains $_ })
    if ($notAllowed.Count -gt 0) { Write-Host ('[run-scenarios] ' + $s + ' skipped: needs copy ' + ($notAllowed -join ', ') + ' (not in -Copies ' + $Copies + ')'); continue }
    $kept += $s
}
$order = $kept
if (Test-Path -LiteralPath $Root) {
    $kept = @()
    foreach ($s in $order) {
        $missing = @($plan[$s].Names -split ',' | Where-Object { -not (Test-Path -LiteralPath (Join-Path (Join-Path $Root $_) 'coop-test.flag')) })
        if ($missing.Count -gt 0) { Write-Host ('[run-scenarios] ' + $s + ' skipped: needs copy ' + ($missing -join ', ') + ' (not under ' + $Root + ')'); continue }
        $kept += $s
    }
    $order = $kept
    if ($order.Count -eq 0) { Write-Host ('[run-scenarios] no scenario left to run: no test copies under ' + $Root); exit 2 }
} else { Write-Host ('[run-scenarios] ' + $Root + ' not found: copies not checked') }
Write-Host ('[run-scenarios] order: ' + ($order -join ' -> '))

$runner = Join-Path $PSScriptRoot 'run-autotest.ps1'
$deployed = @(); $failed = @(); $ran = @()
foreach ($s in $order) {
    $names = $plan[$s].Names -split ','
    $argsList = @{ Scenario = $s; Names = $names; Port = $Port; TimeoutMinutes = $plan[$s].Minutes; Root = $Root; Source = $Source; FailFastSeconds = $FailFastSeconds }
    if ($names.Count -eq 4) { $argsList['GapSeconds'] = 40 }
    if ($Net) { $argsList['Net'] = $Net }
    if ($Sound) { $argsList['Sound'] = $true }
    if ($Deploy -and @($names | Where-Object { $deployed -notcontains $_ }).Count -gt 0) { $argsList['Deploy'] = $true; $deployed += $names }
    Write-Host ('[run-scenarios] ===== ' + $s + ' (' + ($names -join ',') + ', up to ' + $plan[$s].Minutes + ' min) =====')
    if ($DryRun) { continue }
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
