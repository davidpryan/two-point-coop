<#
.SYNOPSIS  Stop only the test copies that launch-two.ps1 started (by pid AND start time AND image path).
#>
param([string] $Root = 'F:\tph-coop-test', [string] $PidFile = '')
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
$Root = Get-Full $Root
$pidFile = $(if ($PidFile) { $PidFile } else { Join-Path $Root 'pids.json' })
if (-not (Test-Path -LiteralPath $pidFile)) { Say 'No pids.json: nothing recorded, nothing stopped.'; exit 0 }
$records = @(Get-Content -LiteralPath $pidFile -Raw | ConvertFrom-Json)
foreach ($r in $records) {
    $p = Get-Process -Id ([int]$r.pid) -ErrorAction SilentlyContinue
    if (-not $p) { Say ('copy ' + $r.name + ' pid ' + $r.pid + ': already gone'); continue }
    $same = $false
    # PowerShell 7's ConvertFrom-Json already turns the ISO string into a DateTime (possibly UTC); 5.1 leaves a string.
    try {
        $st = $(if ($r.started -is [datetime]) { $r.started } else { [datetime]::Parse([string]$r.started, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind) })
        $same = ([math]::Abs(($p.StartTime.ToUniversalTime() - $st.ToUniversalTime()).TotalSeconds) -lt 2) -and ($p.Path -eq $r.exe)
    } catch { }
    if (-not $same) { Say ('copy ' + $r.name + ' pid ' + $r.pid + ': pid reused by another process, NOT killing it'); continue }
    Stop-Process -Id $p.Id -Force
    Say ('copy ' + $r.name + ' pid ' + $r.pid + ': stopped')
}
Remove-Item -LiteralPath $pidFile -Force
