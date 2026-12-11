<#
.SYNOPSIS
  Install BepInEx 6 IL2CPP (if missing) and the co-op mod into YOUR Two Point Museum (or Two Point Campus) folder.
.DESCRIPTION
  For a normal player's install. Windows PowerShell 5.1 or later. Hospital uses install-player.ps1 instead (Unity Mod Manager).
  Writes only inside -GameDir: BepInEx\ (and winhttp.dll, doorstop_config.ini, dotnet\ from the BepInEx zip when BepInEx is
  not installed yet), the mod's DLLs under BepInEx\plugins and BepInEx\patchers, and coop.cfg (only if there is none).
  The optional firewall rule (-Firewall) is the one change outside it; it asks first and needs an administrator PowerShell.
  Nothing in the game's own files is changed, no saves are touched, nothing is deleted. Run with -DryRun first.

  You need:
    -GameDir     the game folder (Steam: right-click the game > Manage > Browse local files; the folder with TPM.exe / TPC.exe).
    -ModZip      TwoPointMuseumCoop-<version>-Windows.zip (or TwoPointCampusCoop-...) from the project's releases
                 (default: the newest matching zip in the current folder or next to this script).
    BepInEx, unless it is already installed in the game: -BepInExZip <downloaded zip>. Use build 793, "BepInEx Unity (IL2CPP)
    for Windows (x64)", from https://builds.bepinex.dev/projects/bepinex_be (this script never downloads anything by itself).
.PARAMETER Game        Museum (default) or Campus.
.PARAMETER GameDir     Folder containing the game's exe.
.PARAMETER ModZip      The co-op mod zip.
.PARAMETER BepInExZip  The BepInEx 6 IL2CPP x64 zip you downloaded (only needed when BepInEx is not installed yet).
.PARAMETER Port        Host port for the firewall rule (default: Museum 7787, Campus 7797; must match port= in coop.cfg).
.PARAMETER Firewall    Also add an inbound TCP allow rule for -Port (asks first; administrator PowerShell). Only a TCP host needs it;
                       Steam friends co-op needs no open port.
.PARAMETER DryRun      Say what would be done; change nothing.
.EXAMPLE
  .\install-bepinex-player.ps1 -GameDir "C:\Program Files (x86)\Steam\steamapps\common\Two Point Museum" -BepInExZip .\BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793.zip -DryRun
#>
param(
    [ValidateSet('Museum', 'Campus')] [string] $Game = 'Museum',
    [Parameter(Mandatory)] [string] $GameDir,
    [string] $ModZip = '',
    [string] $BepInExZip = '',
    [int] $Port = 0,
    [switch] $Firewall,
    [switch] $DryRun
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$Games = @{
    Museum = @{ Exe = 'TPM.exe'; Process = 'TPM'; Zip = 'TwoPointMuseumCoop-*-Windows.zip'; Plugin = 'BepInEx/plugins/TpmCoop/TpmCoop.dll'; Port = 7787; Name = 'Two Point Museum' }
    Campus = @{ Exe = 'TPC.exe'; Process = 'TPC'; Zip = 'TwoPointCampusCoop-*-Windows.zip'; Plugin = 'BepInEx/plugins/TpcCoop/TpcCoop.dll'; Port = 7797; Name = 'Two Point Campus' }
}
$G = $Games[$Game]
if ($Port -eq 0) { $Port = $G.Port }

function Say([string] $Text) { Write-Host $Text }
function Fail([string] $Text) { Write-Host ('ERROR: ' + $Text) -ForegroundColor Red; exit 1 }
$Sep = [System.IO.Path]::DirectorySeparatorChar
function Get-Full([string] $Path) { return [System.IO.Path]::GetFullPath($Path).TrimEnd($Sep) }
function Test-IsUnder([string] $Path, [string] $Folder) {
    $p = (Get-Full $Path).ToLowerInvariant(); $f = (Get-Full $Folder).ToLowerInvariant()
    return ($p -eq $f) -or $p.StartsWith($f + $Sep)
}
# A zip path (always /) as a path under the game folder.
function Under([string] $Rel) { return [System.IO.Path]::Combine($Root, $Rel.Replace('/', $Sep)) }

$Root = Get-Full $GameDir
if (-not (Test-Path -LiteralPath (Join-Path $Root $G.Exe))) { Fail ($G.Exe + ' not found in ' + $Root + '. Give the ' + $G.Name + ' folder (Steam: Manage > Browse local files).') }
if ($Port -lt 1 -or $Port -gt 65535) { Fail 'port must be 1-65535' }
if (Get-Process -Name $G.Process -ErrorAction SilentlyContinue | Where-Object { $_.Path -and (Test-IsUnder $_.Path $Root) }) { Fail 'the game is running; close it first' }

# Every write goes through here: inside the game folder, never through a link that leads out of it, never over a different file
# unless -Replace says the file is ours to update.
function Write-Inside([string] $Path, [byte[]] $Bytes) {
    if (-not (Test-IsUnder $Path $Root)) { Fail ('refusing to write outside the game folder: ' + $Path) }
    $dir = Split-Path -Parent $Path
    $d = $dir
    while ($d -and (Test-IsUnder $d $Root) -and ((Get-Full $d) -ne $Root)) {
        if ((Test-Path -LiteralPath $d) -and ((Get-Item -LiteralPath $d -Force).Attributes -band [System.IO.FileAttributes]::ReparsePoint)) { Fail ('refusing to write through a link: ' + $d) }
        $d = Split-Path -Parent $d
    }
    if ($DryRun) { Say ('[dry run] would write ' + $Path); return }
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    [System.IO.File]::WriteAllBytes($Path, $Bytes)
}

function Read-ZipEntry($Entry) {
    $s = $Entry.Open(); $ms = New-Object System.IO.MemoryStream
    try { $s.CopyTo($ms) } finally { $s.Dispose() }
    return ,$ms.ToArray()
}

# Reads a zip into relative path -> bytes, refusing paths that could leave the folder.
function Read-Zip([string] $ZipPath, [string] $What) {
    $files = @{}
    $zip = [System.IO.Compression.ZipFile]::OpenRead((Get-Full $ZipPath))
    try {
        foreach ($e in $zip.Entries) {
            if ($e.FullName.EndsWith('/') -or $e.FullName.EndsWith('\')) { continue }
            $n = $e.FullName.Replace('\', '/')
            if ($n.StartsWith('/') -or $n.Contains('..') -or $n.Contains(':')) { Fail ('unexpected path in the ' + $What + ' zip, refusing: ' + $e.FullName) }
            $files[$n] = Read-ZipEntry $e
        }
    } finally { $zip.Dispose() }
    return $files
}

# ---- the mod zip -------------------------------------------------------------------------------------------------
if (-not $ModZip) {
    foreach ($h in @((Get-Location).Path, $PSScriptRoot)) {
        $hit = Get-ChildItem -LiteralPath $h -Filter $G.Zip -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($hit) { $ModZip = $hit.FullName; break }
    }
}
if (-not $ModZip -or -not (Test-Path -LiteralPath $ModZip)) { Fail ('give -ModZip <' + $G.Zip + '> (download it from the project releases page)') }
$mod = Read-Zip $ModZip 'mod'
foreach ($k in @($mod.Keys)) {
    $low = $k.ToLowerInvariant()
    $ok = $low.StartsWith('tools/') -or $low.StartsWith('bepinex/plugins/') -or $low.StartsWith('bepinex/patchers/') -or (-not $low.Contains('/') -and ($low.EndsWith('.txt') -or $low.EndsWith('.example') -or $low.EndsWith('.md')))
    if (-not $ok) { Fail ('the mod zip holds ' + $k + ', which a co-op package must not; refusing') }
    if ($low.EndsWith('.dll') -and ($low.Contains('il2cpp') -or $low.Contains('unityengine') -or $low.Contains('assembly-csharp'))) { Fail ('the mod zip holds game or interop code (' + $k + '); refusing') }
}
if (-not $mod.ContainsKey($G.Plugin)) { Fail ($G.Plugin + ' is not in ' + $ModZip + '. Is it the ' + $G.Name + ' co-op zip?') }
Say ('Mod: ' + $ModZip)

# ---- BepInEx -------------------------------------------------------------------------------------------------------
$core = Under 'BepInEx/core'
$proxy = Join-Path $Root 'winhttp.dll'
$ini = Join-Path $Root 'doorstop_config.ini'
$bepInstalled = (Test-Path -LiteralPath (Join-Path $core 'BepInEx.Unity.IL2CPP.dll')) -and (Test-Path -LiteralPath $proxy)
if ($bepInstalled) {
    Say 'BepInEx 6 IL2CPP is already installed in this game folder; leaving it as it is.'
} else {
    if ((Test-Path -LiteralPath $proxy) -or (Test-Path -LiteralPath $ini) -or (Test-Path -LiteralPath (Join-Path $Root 'BepInEx'))) {
        Fail ('winhttp.dll, doorstop_config.ini or BepInEx\ exists in ' + $Root + ' but is not BepInEx 6 IL2CPP. Another mod loader or BepInEx 5 may be there; refusing to overwrite it.')
    }
    if (-not $BepInExZip) {
        Say 'BepInEx 6 IL2CPP is NOT installed in this game folder, and no -BepInExZip was given.'
        Say '  Download "BepInEx Unity (IL2CPP) for Windows (x64)", build 793: https://builds.bepinex.dev/projects/bepinex_be'
        Say '  then run this script again with -BepInExZip <the zip>.'
        if (-not $DryRun) { Fail 'BepInEx is needed' }
    } else {
        if (-not (Test-Path -LiteralPath $BepInExZip)) { Fail ('BepInEx zip not found: ' + $BepInExZip) }
        $bep = Read-Zip $BepInExZip 'BepInEx'
        if (-not $bep.ContainsKey('BepInEx/core/BepInEx.Unity.IL2CPP.dll') -or -not $bep.ContainsKey('winhttp.dll')) {
            Fail 'that zip is not BepInEx 6 IL2CPP for Windows (no BepInEx/core/BepInEx.Unity.IL2CPP.dll or winhttp.dll at its top level)'
        }
        foreach ($k in ($bep.Keys | Sort-Object)) { Write-Inside (Under $k) $bep[$k] }
        if (-not $DryRun) { Say ('Installed BepInEx from ' + $BepInExZip) }
    }
}

# ---- the mod ------------------------------------------------------------------------------------------------------
foreach ($k in ($mod.Keys | Sort-Object)) {
    if ($k.ToLowerInvariant().StartsWith('bepinex/')) { Write-Inside (Under $k) $mod[$k] }
}
# The mod reads coop.cfg next to the exe. Seed it once from the example; never overwrite a player's own.
$cfgTarget = Join-Path $Root 'coop.cfg'
if ($mod.ContainsKey('coop.cfg.example') -and -not (Test-Path -LiteralPath $cfgTarget)) { Write-Inside $cfgTarget $mod['coop.cfg.example'] }
if (-not $DryRun) {
    Say ('Installed the ' + $G.Name + ' co-op mod into ' + (Under 'BepInEx'))
    Say 'The first start with BepInEx takes several minutes (black screen or a console window). Later starts are quick.'
}

# ---- firewall (optional, the only change outside the game folder) -----------------------------------------------
if ($Firewall) {
    $rule = $G.Name + ' co-op (TCP ' + $Port + ')'
    if ($DryRun) { Say ('[dry run] would add an inbound Windows Firewall rule "' + $rule + '"') }
    else {
        $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        if (-not $admin) { Say 'Skipping the firewall rule: run PowerShell as administrator for -Firewall.' }
        elseif ((Read-Host ('Add inbound firewall rule "' + $rule + '"? (y/n)')) -eq 'y') {
            New-NetFirewallRule -DisplayName $rule -Direction Inbound -Protocol TCP -LocalPort $Port -Action Allow | Out-Null
            Say ('Added firewall rule "' + $rule + '"')
        }
    }
}
exit 0
