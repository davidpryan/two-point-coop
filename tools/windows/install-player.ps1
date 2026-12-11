<#
.SYNOPSIS
  Install Unity Mod Manager (if missing) and the Two Point Co-op mod into YOUR Two Point Hospital folder, and optionally open the host port in Windows Firewall.
.DESCRIPTION
  For a normal player's install (not the test copies; those use install-umm.ps1). Windows PowerShell 5.1 or later.
  Writes only inside -GameDir (Mods\TwoPointCoop\, and for Unity Mod Manager TPH_Data\Managed\UnityModManager\, winhttp.dll,
  doorstop_config.ini). The one thing outside it is the optional firewall rule (-Firewall), which asks first and needs an
  administrator PowerShell. Nothing in the game's own files is changed, no saves are touched, nothing is deleted.
  Run it with -DryRun first to see everything it would do without doing it.

  You need:
    -GameDir  the game folder (Steam: right-click the game > Manage > Browse local files; the folder with TPH.exe).
    -ModZip   TwoPointCoop-<version>-Windows.zip from the project's releases (or a folder next to this script is searched).
    Unity Mod Manager, unless it is already installed in the game: -UmmZip <downloaded zip> or -UmmDir <unzipped folder>
    or -UmmUrl <direct https link to the zip>. Official download pages (this script never picks a download by itself):
      Nexus Mods, site mod 21: https://www.nexusmods.com/site/mods/21   (free login; the file is "UnityModManager")
      GitHub: https://github.com/newman55/unity-mod-manager
.PARAMETER GameDir   Folder containing TPH.exe.
.PARAMETER ModZip    The mod zip (default: the newest TwoPointCoop-*-Windows.zip in the current folder or next to this script).
.PARAMETER UmmZip    Unity Mod Manager zip you downloaded.
.PARAMETER UmmDir    Unity Mod Manager folder you already unzipped.
.PARAMETER UmmUrl    Direct https link to the Unity Mod Manager zip (downloaded into memory, nothing is saved outside the game folder).
.PARAMETER Port      Host port for the firewall rule (default 7777; must match port= in coop.cfg).
.PARAMETER Firewall  Also add an inbound TCP allow rule for -Port (asks for confirmation; needs an administrator PowerShell). Only the host needs this.
.PARAMETER DryRun    Say what would be done; change nothing.
.EXAMPLE
  .\install-player.ps1 -GameDir "C:\Program Files (x86)\Steam\steamapps\common\Two Point Hospital" -ModZip .\TwoPointCoop-0.10.0-Windows.zip -UmmZip .\UnityModManager.zip -DryRun
#>
param(
    [Parameter(Mandatory)] [string] $GameDir,
    [string] $ModZip = '',
    [string] $UmmZip = '',
    [string] $UmmDir = '',
    [string] $UmmUrl = '',
    [int] $Port = 7777,
    [switch] $Firewall,
    [switch] $DryRun
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Say([string] $Text) { Write-Host $Text }
function Fail([string] $Text) { Write-Host ('ERROR: ' + $Text) -ForegroundColor Red; exit 1 }
function Get-Full([string] $Path) { return [System.IO.Path]::GetFullPath($Path).TrimEnd('\') }
function Test-IsUnder([string] $Path, [string] $Folder) {
    $p = (Get-Full $Path).ToLowerInvariant(); $f = (Get-Full $Folder).ToLowerInvariant()
    return ($p -eq $f) -or $p.StartsWith($f + '\')
}

$Game = Get-Full $GameDir
if (-not (Test-Path -LiteralPath (Join-Path $Game 'TPH.exe'))) { Fail ('TPH.exe not found in ' + $Game + '. Give the game folder (Steam: Manage > Browse local files).') }
if (-not (Test-Path -LiteralPath (Join-Path $Game 'TPH_Data'))) { Fail ('TPH_Data not found in ' + $Game) }
if ($Port -lt 1 -or $Port -gt 65535) { Fail 'port must be 1-65535' }
if (Get-Process -Name 'TPH' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and (Test-IsUnder $_.Path $Game) }) { Fail 'the game is running; close it first' }

# Every write in this script goes through here: inside the game folder, and not through a link that leads out of it.
function Write-Inside([string] $Path, [byte[]] $Bytes) {
    if (-not (Test-IsUnder $Path $Game)) { Fail ('refusing to write outside the game folder: ' + $Path) }
    $dir = Split-Path -Parent $Path
    # Walk up to the game folder: any directory on the way that is a junction/symlink could lead elsewhere.
    $d = $dir
    while ($d -and (Test-IsUnder $d $Game) -and ((Get-Full $d) -ne $Game)) {
        if ((Test-Path -LiteralPath $d) -and ((Get-Item -LiteralPath $d -Force).Attributes -band [System.IO.FileAttributes]::ReparsePoint)) { Fail ('refusing to write through a link: ' + $d) }
        $d = Split-Path -Parent $d
    }
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    [System.IO.File]::WriteAllBytes($Path, $Bytes)
}

function Read-ZipEntry($Entry) {
    $s = $Entry.Open(); $ms = New-Object System.IO.MemoryStream
    try { $s.CopyTo($ms) } finally { $s.Dispose() }
    return ,$ms.ToArray()
}

# ---- the mod zip -------------------------------------------------------------------------------------------------
if (-not $ModZip) {
    $here = @((Get-Location).Path, $PSScriptRoot, (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)))
    foreach ($h in $here) {
        $hit = Get-ChildItem -LiteralPath $h -Filter 'TwoPointCoop-*-Windows.zip' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($hit) { $ModZip = $hit.FullName; break }
    }
}
if (-not $ModZip -or -not (Test-Path -LiteralPath $ModZip)) { Fail 'give -ModZip <TwoPointCoop-<version>-Windows.zip> (download it from the project releases page)' }
$modFiles = @{}          # relative path under TwoPointCoop\ -> bytes
$zip = [System.IO.Compression.ZipFile]::OpenRead((Get-Full $ModZip))
try {
    foreach ($e in $zip.Entries) {
        if ($e.FullName.EndsWith('/')) { continue }
        $n = $e.FullName.Replace('\', '/')
        if ($n.StartsWith('/') -or $n.Contains('..') -or $n.Contains(':') -or -not $n.StartsWith('TwoPointCoop/')) { Fail ('unexpected path in the mod zip, refusing: ' + $e.FullName) }
        $leaf = $n.Substring($n.LastIndexOf('/') + 1).ToLowerInvariant()
        if ($leaf -like '*.flag' -or $leaf -like '0harmony*' -or $leaf -like 'winhttp*' -or $leaf -like 'assembly-csharp*') { Fail ('the mod zip contains ' + $leaf + ', which a player package must not; refusing') }
        $modFiles[$n.Substring('TwoPointCoop/'.Length)] = Read-ZipEntry $e
    }
} finally { $zip.Dispose() }
foreach ($need in @('Info.json', 'TwoPointCoop.dll')) { if (-not $modFiles.ContainsKey($need)) { Fail ($need + ' is not in the mod zip (is it a TwoPointCoop-*-Windows.zip?)') } }
$info = [System.Text.Encoding]::UTF8.GetString($modFiles['Info.json'])
$modVersion = '?'; if ($info -match '"Version"\s*:\s*"([^"]+)"') { $modVersion = $Matches[1] }
Say ('Mod: Two Point Co-op ' + $modVersion + ' from ' + $ModZip)

# ---- Unity Mod Manager --------------------------------------------------------------------------------------------
$umm = Join-Path $Game 'TPH_Data\Managed\UnityModManager'
$proxy = Join-Path $Game 'winhttp.dll'
$ini = Join-Path $Game 'doorstop_config.ini'
$ummInstalled = (Test-Path -LiteralPath (Join-Path $umm 'UnityModManager.dll')) -and (Test-Path -LiteralPath $proxy) -and (Test-Path -LiteralPath $ini)
$ummWritten = $false
if ($ummInstalled) {
    Say 'Unity Mod Manager is already installed in this game folder; leaving it as it is.'
} else {
    if ((Test-Path -LiteralPath $proxy) -or (Test-Path -LiteralPath $ini)) {
        Fail ('winhttp.dll or doorstop_config.ini already exists in ' + $Game + ' but is not a Unity Mod Manager install. Another mod loader may be there; refusing to overwrite it.')
    }
    if (-not ($UmmZip -or $UmmDir -or $UmmUrl)) {
        Say 'Unity Mod Manager is NOT installed in this game folder, and no -UmmZip / -UmmDir / -UmmUrl was given.'
        Say '  Download it yourself (free): https://www.nexusmods.com/site/mods/21  or  https://github.com/newman55/unity-mod-manager'
        Say '  then run this script again with -UmmZip <the zip>. (Or install it with its own installer: see docs/PLAYING.md.)'
        if (-not $DryRun) { Fail 'Unity Mod Manager is needed' }
    } else {
        # Gather UMM file bytes from a zip (read in memory) or a folder.
        $ummZipObj = $null; $ummGet = $null
        if ($UmmDir) {
            $UmmDir = Get-Full $UmmDir
            $ummGet = {
                param($name, $alt)
                $c = @((Join-Path $UmmDir $name), (Join-Path $UmmDir ($alt + $name)))
                foreach ($p in $c) { if (Test-Path -LiteralPath $p) { return ,[System.IO.File]::ReadAllBytes($p) } }
                $hit = Get-ChildItem -LiteralPath $UmmDir -Recurse -Filter $name -ErrorAction SilentlyContinue | Select-Object -First 1
                if ($hit) { return ,[System.IO.File]::ReadAllBytes($hit.FullName) }
                return $null
            }
        } else {
            if ($UmmUrl) {
                if (-not $UmmUrl.StartsWith('https://')) { Fail '-UmmUrl must be an https link' }
                if ($DryRun) { Say ('[dry run] would download ' + $UmmUrl + ' into memory') }
                else { Say ('Downloading ' + $UmmUrl); $resp = Invoke-WebRequest -Uri $UmmUrl -UseBasicParsing; $ummZipObj = New-Object System.IO.Compression.ZipArchive((New-Object System.IO.MemoryStream(,[byte[]]$resp.Content))) }
            } else {
                if (-not (Test-Path -LiteralPath $UmmZip)) { Fail ('UMM zip not found: ' + $UmmZip) }
                if (-not $DryRun) { $ummZipObj = [System.IO.Compression.ZipFile]::OpenRead((Get-Full $UmmZip)) }
            }
            if ($ummZipObj) {
                $ummGet = {
                    param($name, $alt)
                    $hits = @($ummZipObj.Entries | Where-Object { -not $_.FullName.EndsWith('/') -and $_.Name -ieq $name })
                    if ($alt) { $pref = @($hits | Where-Object { $_.FullName.Replace('\', '/').ToLowerInvariant().Contains('harmony/1.2/') }); if ($pref.Count -gt 0) { $hits = $pref } }
                    if ($hits.Count -eq 0) { return $null }
                    return ,(Read-ZipEntry $hits[0])
                }
            }
        }
        if ($DryRun) {
            Say ('[dry run] would install Unity Mod Manager (Doorstop method) into ' + $umm + ', plus winhttp.dll and doorstop_config.ini in ' + $Game)
        } else {
            foreach ($f in @('UnityModManager.dll', '0Harmony.dll', 'dnlib.dll')) { if ($null -eq (& $ummGet $f '')) { Fail ($f + ' not found in the UMM download. Is it the Unity Mod Manager zip?') } }
            foreach ($f in @('0Harmony.dll', 'UnityModManager.dll', 'UnityModManager.xml', 'dnlib.dll')) {
                $b = & $ummGet $f ''; if ($null -ne $b) { Write-Inside (Join-Path $umm $f) $b }
            }
            foreach ($f in @('0Harmony12.dll', '0Harmony-1.2.dll')) {
                $b = & $ummGet $f '1.2'; if ($null -ne $b) { Write-Inside (Join-Path $umm $f) $b }
            }
            # Config.xml is per game, and UMM's download has no Two Point Hospital entry, so write it (what install-umm.ps1 writes; types checked against 1.30.0).
            $cfgXml = '<?xml version="1.0" encoding="utf-8"?>' + "`r`n" +
                '<Config xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema" Name="Two Point Hospital">' + "`r`n" +
                "  <Folder>Two Point Hospital</Folder>`r`n  <ModsDirectory>Mods</ModsDirectory>`r`n  <ModInfo>Info.json</ModInfo>`r`n  <GameExe>TPH.exe</GameExe>`r`n" +
                "  <EntryPoint>[UnityEngine.UIModule.dll]UnityEngine.Canvas.cctor:Before</EntryPoint>`r`n" +
                "  <StartingPoint>[Assembly-CSharp.dll]TH20.Bootstrapper.Awake:Before</StartingPoint>`r`n" +
                "  <UIStartingPoint>[Assembly-CSharp.dll]TH20.MainScript.Start:After</UIStartingPoint>`r`n" +
                "  <MinimalManagerVersion>0.25.0</MinimalManagerVersion>`r`n</Config>`r`n"
            Write-Inside (Join-Path $umm 'Config.xml') ([System.Text.Encoding]::UTF8.GetBytes($cfgXml))
            # TPH.exe is 64-bit; the exe type is checked rather than assumed.
            $fsx = [System.IO.File]::OpenRead((Join-Path $Game 'TPH.exe')); $head = New-Object byte[] 4096; [void]$fsx.Read($head, 0, 4096); $fsx.Close()
            $pe = [BitConverter]::ToInt32($head, 0x3C); $machine = [BitConverter]::ToUInt16($head, $pe + 4)
            if ($machine -eq 0x8664) { $loader = 'winhttp_x64.dll' } elseif ($machine -eq 0x14c) { $loader = 'winhttp_x86.dll' } else { Fail ('unknown TPH.exe machine type ' + $machine) }
            $lb = & $ummGet $loader ''
            if ($null -eq $lb) { Fail ($loader + ' not found in the UMM download') }
            Write-Inside $proxy $lb
            Write-Inside $ini ([System.Text.Encoding]::ASCII.GetBytes("[General]`r`nenabled = true`r`ntarget_assembly = " + (Join-Path $umm 'UnityModManager.dll') + "`r`n"))
            $ummWritten = $true
            Say ('Installed Unity Mod Manager (' + $loader + ') into ' + $Game)
        }
        if ($ummZipObj) { $ummZipObj.Dispose() }
    }
}

# ---- the mod ------------------------------------------------------------------------------------------------------
$modDest = Join-Path $Game 'Mods\TwoPointCoop'
foreach ($k in ($modFiles.Keys | Sort-Object)) {
    if ($DryRun) { Say ('[dry run] would write ' + (Join-Path $modDest $k.Replace('/', '\'))) }
    else { Write-Inside (Join-Path $modDest $k.Replace('/', '\')) $modFiles[$k] }
}
# The mod reads coop.cfg from the game folder (next to TPH.exe), not from its own folder. Seed it once, never overwrite a player's own.
$cfgTarget = Join-Path $Game 'coop.cfg'
if ($modFiles.ContainsKey('coop.cfg') -and -not (Test-Path -LiteralPath $cfgTarget)) {
    if ($DryRun) { Say ('[dry run] would write ' + $cfgTarget + ' (template, only if it does not exist)') } else { Write-Inside $cfgTarget $modFiles['coop.cfg'] }
}
if (-not $DryRun) { Say ('Installed Two Point Co-op ' + $modVersion + ' into ' + $modDest) }

# ---- firewall (optional, the only change outside the game folder) -----------------------------------------------
if ($Firewall) {
    $ruleName = 'Two Point Co-op (TCP ' + $Port + ')'
    Say ''
    Say ('Firewall: allow inbound TCP ' + $Port + ' so friends can join your hosted game (only the host needs this).')
    if ($DryRun) { Say ('[dry run] would ask, then run: New-NetFirewallRule -DisplayName "' + $ruleName + '" -Direction Inbound -Protocol TCP -LocalPort ' + $Port + ' -Action Allow -Profile Private') }
    else {
        $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        if (-not $admin) { Say 'Not running as administrator, so the rule was NOT added. Re-run this script in an administrator PowerShell with -Firewall, or see docs/PLAYING.md.' }
        elseif (Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue) { Say ('The rule "' + $ruleName + '" already exists.') }
        else {
            $answer = Read-Host ('Add the rule "' + $ruleName + '" (inbound TCP ' + $Port + ', Private networks only)? Type yes to confirm')
            if ($answer -eq 'yes') {
                New-NetFirewallRule -DisplayName $ruleName -Direction Inbound -Protocol TCP -LocalPort $Port -Action Allow -Profile Private | Out-Null
                Say ('Rule added. Remove it later with: Remove-NetFirewallRule -DisplayName "' + $ruleName + '"')
                Say 'Note: it covers Private networks. If Windows calls your network or VPN "Public", change that or add -Profile Public yourself.'
            } else { Say 'Not added.' }
        }
    }
}

Say ''
if ($DryRun) { Say 'Dry run finished; nothing was changed.' }
else {
    Say 'Done. Start the game from Steam; press Ctrl+F10 for the Unity Mod Manager window (the mod shows a green light), then F8 for the co-op window.'
    Say 'Everyone must use the same mod version and game version 1.30.0. Guide: docs/PLAYING.md'
}
exit 0
