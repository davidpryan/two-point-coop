<#
.SYNOPSIS
  Install Unity Mod Manager (UMM) into ONE TEST COPY and drop the TwoPointCoop mod into <copy>\Mods\TwoPointCoop\.
.DESCRIPTION
  Test copies only: refuses any folder without coop-test.flag and anything outside -Root, so the real F:\TPH is never touched.
  Uses UMM's Doorstop method (the same as the Kingmaker co-op installer): files go to <copy>\TPH_Data\Managed\UnityModManager\,
  plus winhttp.dll and doorstop_config.ini in the copy's game folder. No game file is patched.
  Official sources for UMM (download it yourself, this script never fetches anything unless you give -UmmUrl):
    - Nexus Mods, site mod 21: https://www.nexusmods.com/site/mods/21  (needs a free Nexus login; the zip is "UnityModManager")
    - GitHub: https://github.com/newman55/unity-mod-manager  (Releases / the repository's zip)
  Give either -UmmZip <downloaded zip> or -UmmDir <already unzipped folder>, or -UmmUrl <direct https link to the zip>.
  The unzipped folder must contain UnityModManager.dll, 0Harmony.dll, dnlib.dll, winhttp_x64.dll (and Harmony\1.2\ files).
.PARAMETER Copy     A or B (a name under -Root) or the full path of a test copy.
.PARAMETER ModDir   Folder holding TwoPointCoop.dll and Info.json (default: <repo>\bin).
#>
param(
    [Parameter(Mandatory)] [string] $Copy,
    [string] $UmmZip = '',
    [string] $UmmDir = '',
    [string] $UmmUrl = '',
    [string] $Root = 'F:\tph-coop-test',
    [string] $Source = 'F:\TPH',
    [string] $ModDir = '',
    [switch] $DryRun
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
$Root = Get-Full $Root; $Source = Get-Full $Source
$dest = Resolve-Copy $Copy $Root
if (Test-IsUnder $dest $Source) { Fail 'refusing the real install' }
if (-not $ModDir) { $ModDir = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'bin' }
$mod = $null
foreach ($f in @('TwoPointCoop.dll', 'Info.json')) { if (-not (Test-Path -LiteralPath (Join-Path $ModDir $f))) { Fail ('missing ' + $f + ' in ' + $ModDir + ' (build the mod first, or pass -ModDir)') } }
if (Get-Process -Name 'TPH' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and (Test-IsUnder $_.Path $dest) }) { Fail 'that copy is running; run stop-two.ps1 first' }

# Find UMM files.
$work = $null
if (-not $UmmDir) {
    if (-not $UmmZip) {
        if (-not $UmmUrl) { Fail 'give -UmmZip, -UmmDir or -UmmUrl (see Get-Help .\install-umm.ps1 for the official download pages)' }
        $UmmZip = Join-Path $env:TEMP 'umm-download.zip'
        if ($DryRun) { Say ('[dry run] would download ' + $UmmUrl) } else { Say ('Downloading ' + $UmmUrl); Invoke-WebRequest -Uri $UmmUrl -OutFile $UmmZip -UseBasicParsing }
    }
    $work = Join-Path $env:TEMP ('umm-unzip-' + [guid]::NewGuid().ToString('N'))
    if (-not $DryRun) {
        Expand-Archive -LiteralPath $UmmZip -DestinationPath $work
        $UmmDir = $work
        $hit = Get-ChildItem -LiteralPath $work -Recurse -Filter 'UnityModManager.dll' | Select-Object -First 1
        if ($hit) { $UmmDir = $hit.Directory.FullName }
    }
}
if ($DryRun) { Say ('[dry run] would install UMM into ' + $dest + ' and the mod into ' + (Join-Path $dest 'Mods\TwoPointCoop')); exit 0 }
foreach ($f in @('UnityModManager.dll', '0Harmony.dll', 'dnlib.dll')) { if (-not (Test-Path -LiteralPath (Join-Path $UmmDir $f))) { Fail ($f + ' not found in ' + $UmmDir + '. Is this the Unity Mod Manager download?') } }

$umm = Join-Path $dest 'TPH_Data\Managed\UnityModManager'
$ini = Join-Path $dest 'doorstop_config.ini'; $proxy = Join-Path $dest 'winhttp.dll'
foreach ($p in @($umm, $ini, $proxy)) { Assert-Writable $p $Root $Source }
if ((Test-Path -LiteralPath $proxy) -and ((Get-LinkCount $proxy) -gt 1)) { Fail 'winhttp.dll in the copy is a link; refusing' }
New-Item -ItemType Directory -Force -Path $umm | Out-Null
foreach ($f in @('0Harmony.dll', 'UnityModManager.dll', 'UnityModManager.xml', 'dnlib.dll')) {
    $s = Join-Path $UmmDir $f
    if (Test-Path -LiteralPath $s) { Write-PrivateBytes (Join-Path $umm $f) ([System.IO.File]::ReadAllBytes($s)) $Root $Source }
}
foreach ($f in @('0Harmony12.dll', '0Harmony-1.2.dll')) {
    # official zip: Harmony\1.2\; an already-installed UMM folder (e.g. the Kingmaker bundle): next to UnityModManager.dll
    $s = Join-Path $UmmDir ('Harmony\1.2\' + $f)
    if (-not (Test-Path -LiteralPath $s)) { $s = Join-Path $UmmDir $f }
    if (Test-Path -LiteralPath $s) { Write-PrivateBytes (Join-Path $umm $f) ([System.IO.File]::ReadAllBytes($s)) $Root $Source }
}
# Config.xml is per game: a UMM download or another game's bundle carries some other game's entry, so write TPH's own.
# In Doorstop mode UMM reads the single <Config> next to UnityModManager.dll. Types checked against 1.30.0 (namespace TH20).
$cfgXml = '<?xml version="1.0" encoding="utf-8"?>' + "`r`n" +
    '<Config xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema" Name="Two Point Hospital">' + "`r`n" +
    "  <Folder>Two Point Hospital</Folder>`r`n  <ModsDirectory>Mods</ModsDirectory>`r`n  <ModInfo>Info.json</ModInfo>`r`n  <GameExe>TPH.exe</GameExe>`r`n" +
    "  <EntryPoint>[UnityEngine.UIModule.dll]UnityEngine.Canvas.cctor:Before</EntryPoint>`r`n" +
    "  <StartingPoint>[Assembly-CSharp.dll]TH20.Bootstrapper.Awake:Before</StartingPoint>`r`n" +
    "  <UIStartingPoint>[Assembly-CSharp.dll]TH20.MainScript.Start:After</UIStartingPoint>`r`n" +
    "  <MinimalManagerVersion>0.25.0</MinimalManagerVersion>`r`n</Config>`r`n"
Write-PrivateText (Join-Path $umm 'Config.xml') $cfgXml $Root $Source
# TPH.exe is 64-bit; the exe type is checked rather than assumed.
$fsx = [System.IO.File]::OpenRead((Join-Path $dest 'TPH.exe')); $head = New-Object byte[] 4096; [void]$fsx.Read($head, 0, 4096); $fsx.Close()
$pe = [BitConverter]::ToInt32($head, 0x3C); $machine = [BitConverter]::ToUInt16($head, $pe + 4)
$loader = $(if ($machine -eq 0x8664) { 'winhttp_x64.dll' } elseif ($machine -eq 0x14c) { 'winhttp_x86.dll' } else { Fail ('unknown TPH.exe machine type ' + $machine) })
$loaderPath = Join-Path $UmmDir $loader
# Kingmaker bundle layout: payload\UnityModManager\ and payload\loader\winhttp_x64.dll side by side
if (-not (Test-Path -LiteralPath $loaderPath)) { $loaderPath = Join-Path (Join-Path (Split-Path -Parent $UmmDir) 'loader') $loader }
if (-not (Test-Path -LiteralPath $loaderPath)) { Fail ($loader + ' not found in ' + $UmmDir + ' or a sibling loader\ folder') }
Write-PrivateBytes $proxy ([System.IO.File]::ReadAllBytes($loaderPath)) $Root $Source
Write-PrivateText $ini ("[General]`r`nenabled = true`r`ntarget_assembly = " + (Join-Path $umm 'UnityModManager.dll') + "`r`n") $Root $Source

$modDest = Join-Path $dest 'Mods\TwoPointCoop'
Assert-Writable $modDest $Root $Source
New-Item -ItemType Directory -Force -Path $modDest | Out-Null
foreach ($f in @('TwoPointCoop.dll', 'Info.json')) { Write-PrivateBytes (Join-Path $modDest $f) ([System.IO.File]::ReadAllBytes((Join-Path $ModDir $f))) $Root $Source }
if ($work) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
Say ('Installed UMM (' + $loader + ') and TwoPointCoop into ' + $dest)
Say 'Harmony: UMM 0.3x ships 0Harmony.dll (Harmony 2.x) in its own folder; the mod must reference that one. UNVERIFIED until the first launch: check Player.log and TPH_Data\Managed\UnityModManager\Log.txt.'
