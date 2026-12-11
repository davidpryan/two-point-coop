<#
.SYNOPSIS
  Stop only the test copies that run-autotest.ps1 started: the pids in D:\tpm-coop-test\pids.json, each checked by
  image path (must be the recorded TPM.exe under the test root) and start time. Any other process is never touched,
  including a reused pid, the real game, Kingmaker or Two Point Hospital copies.
.DESCRIPTION
  Removes pids.json when every recorded copy is gone. Exit code 0 when nothing recorded is left running, 1 otherwise.
#>
param(
    [string] $Root = 'D:\tpm-coop-test',
    [int] $WaitSeconds = 20
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'tpm-common.ps1')
$Root = Get-Full $Root
$pidFile = Join-Path $Root 'pids.json'
if (-not (Test-Path -LiteralPath $pidFile)) { Say 'No pids.json: nothing recorded, nothing stopped.'; exit 0 }
# assign first: Windows PowerShell 5.1's ConvertFrom-Json writes a JSON array as ONE object, so @(... | ConvertFrom-Json) would nest it
$json = Get-Content -LiteralPath $pidFile -Raw | ConvertFrom-Json
$records = @($json)
$left = 0
foreach ($r in $records) {
    $alive = Get-Process -Id ([int]$r.pid) -ErrorAction SilentlyContinue
    if (-not $alive) { Say ('copy ' + $r.name + ' pid ' + $r.pid + ': already gone'); continue }
    $p = Get-RecordedProcess $r $Root
    if (-not $p) { Say ('copy ' + $r.name + ' pid ' + $r.pid + ': now belongs to another process (' + $alive.Name + '), NOT stopping it'); continue }
    try { Stop-Process -Id $p.Id -Force } catch { Say ('copy ' + $r.name + ' pid ' + $r.pid + ': could not stop: ' + $_.Exception.Message); $left++; continue }
    $end = (Get-Date).AddSeconds($WaitSeconds)
    while (-not $p.HasExited -and (Get-Date) -lt $end) { Start-Sleep -Milliseconds 250 }
    if ($p.HasExited) { Say ('copy ' + $r.name + ' pid ' + $r.pid + ': stopped') } else { Say ('copy ' + $r.name + ' pid ' + $r.pid + ': still running after ' + $WaitSeconds + ' s'); $left++ }
}
if ($left -gt 0) { Say ('pids.json kept: ' + $left + ' recorded copy(ies) still running. Run stop-copies.ps1 again.'); exit 1 }
Assert-Writable $pidFile $Root
Remove-Item -LiteralPath $pidFile -Force
exit 0
