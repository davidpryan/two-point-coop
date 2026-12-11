<#
.SYNOPSIS
  Put a very-low-settings localpreferences.json into each test copy's OWN LocalLow folder (never the real game's).
.DESCRIPTION
  Copies -Template to LocalLow\Two Point Studios\TPM-Coop-Test-<name>_\localpreferences.json for each copy in -Names.
  The file is MessagePack (despite .json); make the template with make-low-prefs.py from any preferences file the game
  wrote (very low preset, vsync off, 30 fps cap, effects off, render scale 0.5, muted). run-autotest.ps1 calls this before every launch.
  Refuses when a copy is not patched yet (make-test-copies.ps1): its game would still read the real save folder.
  Refuses to write anywhere but the copy's own LocalLow product folder.
.EXAMPLE
  .\set-low-prefs.ps1 -Names A,B
  .\set-low-prefs.ps1 -Template D:\tpm-coop-test\prefs-low\localpreferences.json -DryRun
#>
param(
    [string[]] $Names = @('A', 'B'),
    [string] $Root = 'D:\tpm-coop-test',
    [string] $Template = 'D:\tpm-coop-test\prefs-low\localpreferences.json',
    [string] $FileName = 'localpreferences.json',
    [switch] $DryRun
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'tpm-common.ps1')
$Root = Get-Full $Root
Assert-Names $Names
if ($FileName -notmatch '^[A-Za-z0-9_.-]+$') { Fail '-FileName must be a plain file name' }
if (-not (Test-Path -LiteralPath $Template -PathType Leaf)) { Fail ('template ' + $Template + ' not found. Make it once on the PC (see museum\AUTOTEST.md "Low settings"), or pass -Template.') }
$tplBytes = [System.IO.File]::ReadAllBytes($Template)
# The game's localpreferences.json is MessagePack despite its name (museum\scripts\mp.py): a fixarray [2, 0, {...}] starts 0x93.
if ($tplBytes.Length -lt 16 -or $tplBytes[0] -ne 0x93) { Fail ('template ' + $Template + ' does not look like the game''s MessagePack preferences file (make it with make-low-prefs.py)') }

foreach ($name in $Names) {
    $dir = Resolve-Copy $name $Root
    if (-not (Test-CopyPatched $dir $name)) { Fail ('copy ' + $name + ' is not patched (its game would use the real save folder). Run make-test-copies.ps1 first.') }
    $saveDir = Get-CopySaveDir $name
    $dst = Join-Path $saveDir $FileName
    if ($DryRun) { Say ('[dry run] ' + $name + ': would copy ' + $Template + ' -> ' + $dst); continue }
    New-SafeDir $saveDir $Root
    Copy-Private $Template $dst $Root
    Say ($name + ': low settings -> ' + $dst)
}
exit 0
