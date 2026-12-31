<#
.SYNOPSIS
  Install Unity Mod Manager (if missing) and the Two Point Co-op mod into YOUR Two Point Hospital folder, and optionally open the host port in Windows Firewall.
.DESCRIPTION
  Players normally double-click "Install Two Point Co-op.cmd" in the zip instead: it finds everything and then runs this script.
  Not for the test copies (those use install-umm.ps1). Windows PowerShell 5.1 or later. Needs install-common.ps1 next to it.
  Writes only inside -GameDir (Mods\TwoPointCoop\, and for Unity Mod Manager TPH_Data\Managed\UnityModManager\, winhttp.dll,
  doorstop_config.ini, and the list of installed files two-point-coop-installed.txt). The one thing outside it is the optional firewall rule (-Firewall), which asks first and needs an
  administrator PowerShell. Nothing in the game's own files is changed, no saves are touched, nothing is deleted.
  Run it with -DryRun first to see everything it would do without doing it.

  You need:
    -GameDir  the game folder (Steam: right-click the game > Manage > Browse local files; the folder with TPH.exe).
    -ModZip   TwoPointCoop-<version>-Windows.zip from the project's releases (or a folder next to this script is searched).
    Unity Mod Manager, unless it is already installed in the game: -UmmZip <downloaded zip> or -UmmDir <unzipped folder>
    or -UmmUrl <direct https link to the zip>. Official download pages (this script never picks a download by itself):
      Nexus Mods, site mod 21: https://www.nexusmods.com/site/mods/21   (free login; the file is "UnityModManager")
      GitHub: https://github.com/newman55/unity-mod-manager/releases   (UnityModManagerInstaller.zip)
.PARAMETER GameDir   Folder containing TPH.exe.
.PARAMETER ModZip    The mod zip (default: the newest TwoPointCoop-*-Windows.zip in the current folder or next to this script).
.PARAMETER ModDir    The unzipped TwoPointCoop folder, instead of -ModZip (default when this script runs from inside one).
.PARAMETER UmmZip    Unity Mod Manager zip you downloaded.
.PARAMETER UmmDir    Unity Mod Manager folder you already unzipped.
.PARAMETER UmmUrl    Direct https link to the Unity Mod Manager zip (downloaded into memory, nothing is saved outside the game folder).
.PARAMETER Port      Host port for the firewall rule (default 7777; must match port= in coop.cfg).
.PARAMETER Firewall  Also add inbound TCP and UDP allow rules for -Port, UDP so the game shows up under "Games on your network" (asks for confirmation; needs an administrator PowerShell). Only the host needs this.
.PARAMETER DryRun    Say what would be done; change nothing.
.EXAMPLE
  .\install-player.ps1 -GameDir "C:\Program Files (x86)\Steam\steamapps\common\Two Point Hospital" -ModZip .\TwoPointCoop-0.10.0-Windows.zip -UmmZip .\UnityModManager.zip -DryRun
#>
param(
    [Parameter(Mandatory)] [string] $GameDir,
    [string] $ModZip = '',
    [string] $ModDir = '',
    [string] $UmmZip = '',
    [string] $UmmDir = '',
    [string] $UmmUrl = '',
    [int] $Port = 7777,
    [switch] $Firewall,
    [switch] $DryRun
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'install-common.ps1')

$Game = Get-Full $GameDir; $Root = $Game
if (-not (Test-Path -LiteralPath (Join-Path $Game 'TPH.exe'))) { Fail ('TPH.exe not found in ' + $Game + '. Give the game folder (Steam: Manage > Browse local files).') }
if (-not (Test-Path -LiteralPath (Join-Path $Game 'TPH_Data'))) { Fail ('TPH_Data not found in ' + $Game) }
if ($Port -lt 1 -or $Port -gt 65535) { Fail 'port must be 1-65535' }
if (Test-Running 'TPH') { Fail 'the game is running; close it first' }
[void](Read-Record)

# ---- the mod zip -------------------------------------------------------------------------------------------------
if (-not $ModZip -and -not $ModDir) {
    $here = @((Get-Location).Path, $PSScriptRoot, (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)))
    foreach ($h in $here) {
        if (-not $h) { continue }
        $hit = Get-ChildItem -LiteralPath $h -Filter 'TwoPointCoop-*-Windows.zip' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($hit) { $ModZip = $hit.FullName; break }
    }
    if (-not $ModZip -and (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $PSScriptRoot) 'TwoPointCoop.dll'))) { $ModDir = Split-Path -Parent $PSScriptRoot }
}
$modFiles = @{}          # relative path under TwoPointCoop\ -> bytes
if ($ModDir) {
    # Only the files a package holds: this folder may be the installed one, with the player's logs in it.
    $ModDir = Get-Full $ModDir
    foreach ($n in $HospitalFiles) { $f = Join-Path $ModDir $n.Replace('/', $Sep); if (Test-Path -LiteralPath $f -PathType Leaf) { $modFiles[$n] = [System.IO.File]::ReadAllBytes($f) } }
    $from = $ModDir
} else {
    if (-not $ModZip -or -not (Test-Path -LiteralPath $ModZip)) { Fail 'give -ModZip <TwoPointCoop-<version>-Windows.zip> (download it from the project releases page)' }
    try { $all = Read-Zip $ModZip } catch { Fail ('mod zip: ' + $_.Exception.Message) }
    foreach ($n in @($all.Keys)) {
        if (-not $n.StartsWith('TwoPointCoop/')) { Fail ('unexpected path in the mod zip, refusing: ' + $n) }
        $leaf = $n.Substring($n.LastIndexOf('/') + 1).ToLowerInvariant()
        if ($leaf -like '*.flag' -or $leaf -like '0harmony*' -or $leaf -like 'winhttp*' -or $leaf -like 'assembly-csharp*') { Fail ('the mod zip contains ' + $leaf + ', which a player package must not; refusing') }
        $modFiles[$n.Substring('TwoPointCoop/'.Length)] = $all[$n]
    }
    $from = $ModZip
}
foreach ($need in @('Info.json', 'TwoPointCoop.dll')) { if (-not $modFiles.ContainsKey($need)) { Fail ($need + ' is not in the mod package (is it a TwoPointCoop-*-Windows.zip?)') } }
$info = [System.Text.Encoding]::UTF8.GetString($modFiles['Info.json'])
$modVersion = '?'; if ($info -match '"Version"\s*:\s*"([^"]+)"') { $modVersion = $Matches[1] }
Say ('Mod: Two Point Co-op ' + $modVersion + ' from ' + $from)

# ---- Unity Mod Manager --------------------------------------------------------------------------------------------
$umm = Under 'TPH_Data/Managed/UnityModManager'
$proxy = Join-Path $Game 'winhttp.dll'
$ini = Join-Path $Game 'doorstop_config.ini'
$state = Get-UmmState
Assert-NoLinks (@($modFiles.Keys | ForEach-Object { 'Mods/TwoPointCoop/' + $_ }) + @('winhttp.dll', 'doorstop_config.ini', 'TPH_Data/Managed/UnityModManager/UnityModManager.dll'))
if ($state -eq 'ok') {
    Say 'Unity Mod Manager is already installed in this game folder; leaving it as it is.'
} elseif ($state -eq 'foreign') {
    Fail ('winhttp.dll or doorstop_config.ini already exists in ' + $Game + ' but is not a Unity Mod Manager install. Another mod loader may be there; refusing to overwrite it.')
} elseif (-not ($UmmZip -or $UmmDir -or $UmmUrl)) {
    Say 'Unity Mod Manager is NOT installed in this game folder, and no -UmmZip / -UmmDir / -UmmUrl was given.'
    Say '  Download it yourself (free): https://github.com/newman55/unity-mod-manager/releases  or  https://www.nexusmods.com/site/mods/21'
    Say '  then run this script again with -UmmZip <the zip>.'
    if (-not $DryRun) { Fail 'Unity Mod Manager is needed' }
} elseif ($DryRun -and $UmmUrl -and -not $UmmZip -and -not $UmmDir) {
    if (-not $UmmUrl.StartsWith('https://')) { Fail '-UmmUrl must be an https link' }
    Say ('[dry run] would download ' + $UmmUrl + ' into memory and install Unity Mod Manager from it')
} else {
    # Gather Unity Mod Manager's files from a folder or a zip (read in memory).
    $files = @{}
    if ($UmmDir) {
        $UmmDir = Get-Full $UmmDir
        foreach ($f in @(Get-ChildItem -LiteralPath $UmmDir -Recurse -File)) {
            if (@('.dll', '.xml') -contains $f.Extension.ToLowerInvariant()) { $files[$f.FullName.Substring($UmmDir.Length + 1).Replace($Sep, '/')] = [System.IO.File]::ReadAllBytes($f.FullName) }
        }
    } elseif ($UmmZip) {
        if (-not (Test-Path -LiteralPath $UmmZip)) { Fail ('UMM zip not found: ' + $UmmZip) }
        try { $files = Read-Zip $UmmZip } catch { Fail ('Unity Mod Manager zip: ' + $_.Exception.Message) }
    } else {
        if (-not $UmmUrl.StartsWith('https://')) { Fail '-UmmUrl must be an https link' }
        Say ('Downloading ' + $UmmUrl); $resp = Invoke-WebRequest -Uri $UmmUrl -UseBasicParsing
        $z = New-Object System.IO.Compression.ZipArchive((New-Object System.IO.MemoryStream(,[byte[]]$resp.Content)))
        foreach ($e in $z.Entries) { if (-not $e.FullName.EndsWith('/')) { $files[$e.FullName.Replace('\', '/')] = Read-ZipEntry $e } }
    }
    $wrong = Test-UmmFiles $files
    if ($wrong) { Fail ('that is not the Unity Mod Manager download: ' + $wrong) }
    $base = Get-UmmBase $files
    # TPH.exe is 64-bit; the exe type is checked rather than assumed.
    $machine = Get-PeMachine (Read-Head (Join-Path $Game 'TPH.exe'))
    if ($machine -eq 0x8664) { $loader = 'winhttp_x64.dll' } elseif ($machine -eq 0x14c) { $loader = 'winhttp_x86.dll' } else { Fail ('unknown TPH.exe machine type ' + $machine) }
    if (-not $files.ContainsKey($base + $loader)) { Fail ($loader + ' not found in the UMM download') }
    foreach ($f in @('0Harmony.dll', 'UnityModManager.dll', 'UnityModManager.xml', 'dnlib.dll')) {
        if ($files.ContainsKey($base + $f)) { Write-Inside (Join-Path $umm $f) $files[$base + $f] 'loader' }
    }
    foreach ($f in @('0Harmony12.dll', '0Harmony-1.2.dll')) {
        foreach ($k in @(($base + 'Harmony/1.2/' + $f), ($base + $f))) { if ($files.ContainsKey($k)) { Write-Inside (Join-Path $umm $f) $files[$k] 'loader'; break } }
    }
    # Config.xml is per game. UMM's own list has a Two Point Hospital entry that starts mods a little later (MainScript.Start);
    # this one starts them before Bootstrapper.Awake and is what every PC test ran with (what install-umm.ps1 writes; types checked against 1.30.0).
    $cfgXml = '<?xml version="1.0" encoding="utf-8"?>' + "`r`n" +
        '<Config xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema" Name="Two Point Hospital">' + "`r`n" +
        "  <Folder>Two Point Hospital</Folder>`r`n  <ModsDirectory>Mods</ModsDirectory>`r`n  <ModInfo>Info.json</ModInfo>`r`n  <GameExe>TPH.exe</GameExe>`r`n" +
        "  <EntryPoint>[UnityEngine.UIModule.dll]UnityEngine.Canvas.cctor:Before</EntryPoint>`r`n" +
        "  <StartingPoint>[Assembly-CSharp.dll]TH20.Bootstrapper.Awake:Before</StartingPoint>`r`n" +
        "  <UIStartingPoint>[Assembly-CSharp.dll]TH20.MainScript.Start:After</UIStartingPoint>`r`n" +
        "  <MinimalManagerVersion>0.25.0</MinimalManagerVersion>`r`n</Config>`r`n"
    Write-Inside (Join-Path $umm 'Config.xml') ([System.Text.Encoding]::UTF8.GetBytes($cfgXml)) 'loader'
    # The full path, as tested; the path from the game folder (what UMM's own installer writes) when the full one has letters this file cannot hold.
    $target = Join-Path $umm 'UnityModManager.dll'
    if ($target -match '[^\x20-\x7E]') { $target = 'TPH_Data\Managed\UnityModManager\UnityModManager.dll' }
    Write-Inside $ini ([System.Text.Encoding]::ASCII.GetBytes("[General]`r`nenabled = true`r`ntarget_assembly = " + $target + "`r`n")) 'loader'
    Write-Inside $proxy $files[$base + $loader] 'loader'      # last: without it nothing of the above is ever loaded
    Save-Record
    if (-not $DryRun) { Say ('Installed Unity Mod Manager (' + $loader + ') into ' + $Game) }
}

# ---- the mod ------------------------------------------------------------------------------------------------------
$modDest = Under 'Mods/TwoPointCoop'
$RecordVersion = $modVersion
foreach ($k in ($modFiles.Keys | Sort-Object)) { Write-Inside (Under ('Mods/TwoPointCoop/' + $k)) $modFiles[$k] 'mod' }
# The mod reads coop.cfg from the game folder (next to TPH.exe), not from its own folder. Seed it once, never overwrite a player's own.
$cfgTarget = Join-Path $Game 'coop.cfg'
if ($modFiles.ContainsKey('coop.cfg') -and -not (Test-Path -LiteralPath $cfgTarget)) { Write-Inside $cfgTarget $modFiles['coop.cfg'] }
Save-Record
if (-not $DryRun) { Say ('Installed Two Point Co-op ' + $modVersion + ' into ' + $modDest) }

# ---- firewall (optional, the only change outside the game folder) -----------------------------------------------
if ($Firewall) {
    $ruleName = 'Two Point Co-op (TCP ' + $Port + ')'
    Say ''
    $udpName = 'Two Point Co-op (UDP ' + $Port + ')'
    Say ('Firewall: allow inbound TCP ' + $Port + ' so friends can join your hosted game, and UDP ' + $Port + ' so they see it under "Games on your network" (only the host needs this).')
    if ($DryRun) { Say ('[dry run] would ask, then run: New-NetFirewallRule -DisplayName "' + $ruleName + '" -Direction Inbound -Protocol TCP -LocalPort ' + $Port + ' -Action Allow -Profile Private, and the same for UDP') }
    else {
        $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        if (-not $admin) { Say 'Not running as administrator, so the rule was NOT added. Re-run this script in an administrator PowerShell with -Firewall, or see docs/PLAYING.md.' }
        elseif ((Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue) -and (Get-NetFirewallRule -DisplayName $udpName -ErrorAction SilentlyContinue)) { Say 'Both rules already exist.' }
        else {
            $answer = Read-Host ('Add the rules "' + $ruleName + '" and "' + $udpName + '" (inbound, Private networks only)? Type yes to confirm')
            if ($answer -eq 'yes') {
                foreach ($r in @(@($ruleName, 'TCP'), @($udpName, 'UDP'))) {
                    if (-not (Get-NetFirewallRule -DisplayName $r[0] -ErrorAction SilentlyContinue)) { New-NetFirewallRule -DisplayName $r[0] -Direction Inbound -Protocol $r[1] -LocalPort $Port -Action Allow -Profile Private | Out-Null }
                }
                Say ('Rules added. Remove them later with: Remove-NetFirewallRule -DisplayName "' + $ruleName + '", "' + $udpName + '"')
                Say 'Note: they cover Private networks. If Windows calls your network or VPN "Public", change that or add -Profile Public yourself.'
            } else { Say 'Not added.' }
        }
    }
}

if ($DryRun) { Say ''; Say 'Dry run finished; nothing was changed.' }
elseif (-not $PSBoundParameters.ContainsKey('ModDir')) {     # setup.ps1 has its own last words
    Say ''
    Say 'Done. Start the game from Steam; press Ctrl+F10 for the Unity Mod Manager window (the mod shows a green light), then F8 for the co-op window.'
    Say 'Everyone must use the same mod version and game version 1.30.0. Guide: docs/PLAYING.md'
}
exit 0
