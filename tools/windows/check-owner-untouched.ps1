<#
.SYNOPSIS
  Prove the owner's real install and real saves were not changed by test runs.
.DESCRIPTION
  -Record  hashes (SHA-256) the real TPH.exe, Assembly-CSharp.dll, globalgamemanagers and every file in the owner's
           real save folder (LocalLow\Two Point Studios\Two Point Hospital), and stores them in <Root>\owner-hashes.json.
  -Compare hashes again and reports any file that changed, appeared or vanished. Exit code 1 on any difference.
  Read-only: it never writes anything except owner-hashes.json under -Root.
  Run -Record only while the real game is NOT running (the game rewrites its settings on exit).
#>
param(
    [string] $Source = 'F:\TPH',
    [string] $Root = 'F:\tph-coop-test',
    [switch] $Record,
    [switch] $Compare
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
if ($Record -eq $Compare) { Fail 'give exactly one of -Record or -Compare' }
$Source = Get-Full $Source; $Root = Get-Full $Root
$saveDir = Join-Path (Join-Path (Get-LocalLow) $script:CompanyName) $script:ProductName
$store = Join-Path $Root 'owner-hashes.json'

function Get-State {
    $files = [ordered]@{}
    foreach ($f in @('TPH.exe', 'TPH_Data\Managed\Assembly-CSharp.dll', 'TPH_Data\globalgamemanagers')) {
        $p = Join-Path $Source $f
        if (Test-Path -LiteralPath $p) { $files['install:' + $f] = (Get-FileHash -Algorithm SHA256 -LiteralPath $p).Hash } else { $files['install:' + $f] = 'MISSING' }
    }
    if (Test-Path -LiteralPath $saveDir) {
        foreach ($f in (Get-ChildItem -LiteralPath $saveDir -Recurse -Force -File | Sort-Object FullName)) {
            $files['save:' + $f.FullName.Substring($saveDir.Length + 1)] = (Get-FileHash -Algorithm SHA256 -LiteralPath $f.FullName).Hash
        }
    } else { $files['save-folder'] = 'ABSENT' }
    return $files
}

if (Get-Process -Name 'TPH' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and (Test-IsUnder $_.Path $Source) }) {
    Say 'NOTE: the real game (F:\TPH) is running; its files may legitimately change. Quit it for a clean check.'
}
$now = Get-State
if ($Record) {
    New-Item -ItemType Directory -Force -Path $Root | Out-Null
    $obj = [ordered]@{ recorded = (Get-Date).ToString('s'); saveDir = $saveDir; files = $now }
    [System.IO.File]::WriteAllText($store, ($obj | ConvertTo-Json -Depth 4), (New-Object System.Text.UTF8Encoding($false)))
    Say ('Recorded ' + $now.Count + ' entries to ' + $store + ' (save folder: ' + $saveDir + ')')
    exit 0
}
if (-not (Test-Path -LiteralPath $store)) { Fail ('no record at ' + $store + '; run -Record first') }
$old = Get-Content -LiteralPath $store -Raw | ConvertFrom-Json
$oldMap = @{}; foreach ($p in $old.files.PSObject.Properties) { $oldMap[$p.Name] = [string]$p.Value }
$bad = 0
foreach ($k in $oldMap.Keys) {
    if (-not $now.Contains($k)) { Say ('REMOVED  ' + $k); $bad++ }
    elseif ($now[$k] -ne $oldMap[$k]) { Say ('CHANGED  ' + $k); $bad++ }
}
foreach ($k in $now.Keys) { if (-not $oldMap.ContainsKey($k)) { Say ('ADDED    ' + $k); $bad++ } }
if ($bad -eq 0) { Say ('OK: owner install and saves unchanged since ' + $old.recorded + ' (' + $now.Count + ' entries).') ; exit 0 }
Say ([string]$bad + ' difference(s). If you played the real game since -Record, that explains save changes; otherwise STOP and tell the owner.')
exit 1
