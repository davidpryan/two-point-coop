<#
.SYNOPSIS
  Install BepInEx 6 IL2CPP (if missing) and the co-op mod into YOUR Two Point Museum (or Two Point Campus) folder.
.DESCRIPTION
  Players normally double-click "Install Two Point Co-op.cmd" in the zip instead: it finds everything and then runs this script.
  Windows PowerShell 5.1 or later. Needs install-common.ps1 next to it. Hospital uses install-player.ps1 instead (Unity Mod Manager).
  Writes only inside -GameDir: BepInEx\ (and winhttp.dll, doorstop_config.ini, dotnet\ from the BepInEx zip when BepInEx is
  not installed yet), the mod's DLLs under BepInEx\plugins and BepInEx\patchers, coop.cfg (only if there
  is none), and the list of installed files two-point-coop-installed.txt.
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
.PARAMETER ModDir      The unzipped mod folder, instead of -ModZip (default when this script runs from inside one).
.PARAMETER BepInExZip  The BepInEx 6 IL2CPP x64 zip you downloaded (only needed when BepInEx is not installed yet).
.PARAMETER Port        Host port for the firewall rule (default: Museum 7787, Campus 7797; must match port= in coop.cfg).
.PARAMETER Firewall    Also add inbound TCP and UDP allow rules for -Port, UDP for "Games on your network" (asks first; administrator PowerShell). Only a TCP host needs it;
                       Steam friends co-op needs no open port.
.PARAMETER DryRun      Say what would be done; change nothing.
.EXAMPLE
  .\install-bepinex-player.ps1 -GameDir "C:\Program Files (x86)\Steam\steamapps\common\Two Point Museum" -BepInExZip .\BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793.zip -DryRun
#>
param(
    [ValidateSet('Museum', 'Campus')] [string] $Game = 'Museum',
    [Parameter(Mandatory)] [string] $GameDir,
    [string] $ModZip = '',
    [string] $ModDir = '',
    [string] $BepInExZip = '',
    [int] $Port = 0,
    [switch] $Firewall,
    [switch] $DryRun
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'install-common.ps1')

$Games = @{
    Museum = @{ Exe = 'TPM.exe'; Process = 'TPM'; Zip = 'TwoPointMuseumCoop-*-Windows.zip'; Plugin = 'BepInEx/plugins/TpmCoop/TpmCoop.dll'; Files = @('BepInEx/plugins/TpmCoop/TpmCoop.dll', 'BepInEx/patchers/TpmCoopPreloadFix.dll', 'coop.cfg.example', 'installer/version.txt'); Port = 7787; Name = 'Two Point Museum' }
    Campus = @{ Exe = 'TPC.exe'; Process = 'TPC'; Zip = 'TwoPointCampusCoop-*-Windows.zip'; Plugin = 'BepInEx/plugins/TpcCoop/TpcCoop.dll'; Files = @('BepInEx/plugins/TpcCoop/TpcCoop.dll', 'coop.cfg.example', 'installer/version.txt'); Port = 7797; Name = 'Two Point Campus' }
}
$G = $Games[$Game]
if ($Port -eq 0) { $Port = $G.Port }

$Root = Get-Full $GameDir
if (-not (Test-Path -LiteralPath (Join-Path $Root $G.Exe))) { Fail ($G.Exe + ' not found in ' + $Root + '. Give the ' + $G.Name + ' folder (Steam: Manage > Browse local files).') }
if ($Port -lt 1 -or $Port -gt 65535) { Fail 'port must be 1-65535' }
if (Test-Running $G.Process) { Fail 'the game is running; close it first' }
[void](Read-Record)

# ---- the mod zip -------------------------------------------------------------------------------------------------
if (-not $ModZip -and -not $ModDir) {
    foreach ($h in @((Get-Location).Path, $PSScriptRoot)) {
        $hit = Get-ChildItem -LiteralPath $h -Filter $G.Zip -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($hit) { $ModZip = $hit.FullName; break }
    }
    if (-not $ModZip -and (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $PSScriptRoot) $G.Plugin.Replace('/', $Sep)))) { $ModDir = Split-Path -Parent $PSScriptRoot }
}
if ($ModDir) {
    # Only the files a package holds: this folder may be the game folder itself, with other mods in it.
    $ModDir = Get-Full $ModDir; $mod = @{}; $from = $ModDir
    foreach ($n in $G.Files) { $f = Join-Path $ModDir $n.Replace('/', $Sep); if (Test-Path -LiteralPath $f -PathType Leaf) { $mod[$n] = [System.IO.File]::ReadAllBytes($f) } }
} else {
    if (-not $ModZip -or -not (Test-Path -LiteralPath $ModZip)) { Fail ('give -ModZip <' + $G.Zip + '> (download it from the project releases page)') }
    try { $mod = Read-Zip $ModZip } catch { Fail ('mod zip: ' + $_.Exception.Message) }
    $from = $ModZip
}
foreach ($k in @($mod.Keys)) {
    $low = $k.ToLowerInvariant()
    $ok = $low.StartsWith('tools/') -or $low.StartsWith('installer/') -or $low.StartsWith('bepinex/plugins/') -or $low.StartsWith('bepinex/patchers/') -or (-not $low.Contains('/') -and ($low.EndsWith('.txt') -or $low.EndsWith('.example') -or $low.EndsWith('.cmd') -or $low.EndsWith('.md')))
    if (-not $ok) { Fail ('the mod zip holds ' + $k + ', which a co-op package must not; refusing') }
    if ($low.EndsWith('.dll') -and ($low.Contains('il2cpp') -or $low.Contains('unityengine') -or $low.Contains('assembly-csharp'))) { Fail ('the mod zip holds game or interop code (' + $k + '); refusing') }
}
if (-not $mod.ContainsKey($G.Plugin)) { Fail ($G.Plugin + ' is not in ' + $from + '. Is it the ' + $G.Name + ' co-op zip?') }
Say ('Mod: ' + $from)

# ---- BepInEx -------------------------------------------------------------------------------------------------------
$state = Get-BepInExState
Assert-NoLinks (@($mod.Keys | Where-Object { $_ -ilike 'BepInEx/*' }) + @('winhttp.dll', 'doorstop_config.ini', 'BepInEx/core/BepInEx.Unity.IL2CPP.dll', 'dotnet/x'))
if ($state -eq 'ok') {
    Say 'BepInEx 6 IL2CPP is already installed in this game folder; leaving it as it is.'
} elseif ($state -eq 'foreign') {
    Fail ('winhttp.dll, doorstop_config.ini or BepInEx\core exists in ' + $Root + ' but is not BepInEx 6 IL2CPP. Another mod loader or BepInEx 5 may be there; refusing to overwrite it.')
} elseif (-not $BepInExZip) {
    Say 'BepInEx 6 IL2CPP is NOT installed in this game folder, and no -BepInExZip was given.'
    Say '  Download "BepInEx Unity (IL2CPP) for Windows (x64)", build 793: https://builds.bepinex.dev/projects/bepinex_be'
    Say '  then run this script again with -BepInExZip <the zip>.'
    if (-not $DryRun) { Fail 'BepInEx is needed' }
} else {
    if (-not (Test-Path -LiteralPath $BepInExZip)) { Fail ('BepInEx zip not found: ' + $BepInExZip) }
    try { $bep = Read-Zip $BepInExZip } catch { Fail ('BepInEx zip: ' + $_.Exception.Message) }
    $wrong = Test-BepInExFiles $bep (Split-Path -Leaf $BepInExZip) ''
    if ($wrong) { Fail ('that zip is not BepInEx 6 IL2CPP for Windows (x64): ' + $wrong) }
    # winhttp.dll last: without it nothing else is ever loaded, so an interrupted install does nothing.
    foreach ($k in (@($bep.Keys | Where-Object { $_ -ine 'winhttp.dll' } | Sort-Object) + 'winhttp.dll')) { Write-Inside (Under $k) $bep[$k] 'loader' }
    Save-Record
    if (-not $DryRun) { Say ('Installed BepInEx from ' + $BepInExZip) }
}

# ---- the mod ------------------------------------------------------------------------------------------------------
$RecordVersion = ''; if ($mod.ContainsKey('installer/version.txt')) { $RecordVersion = [System.Text.Encoding]::ASCII.GetString($mod['installer/version.txt']).Trim() }
foreach ($k in ($mod.Keys | Sort-Object)) {
    if ($k.ToLowerInvariant().StartsWith('bepinex/')) { Write-Inside (Under $k) $mod[$k] 'mod' }
}
# The mod reads coop.cfg next to the exe. Seed it once from the example; never overwrite a player's own.
$cfgTarget = Join-Path $Root 'coop.cfg'
if ($mod.ContainsKey('coop.cfg.example') -and -not (Test-Path -LiteralPath $cfgTarget)) { Write-Inside $cfgTarget $mod['coop.cfg.example'] }
Save-Record
if (-not $DryRun) {
    Say ('Installed the ' + $G.Name + ' co-op mod into ' + (Under 'BepInEx'))
    Say 'The first start with BepInEx takes several minutes (black screen or a console window). Later starts are quick.'
}

# ---- firewall (optional, the only change outside the game folder) -----------------------------------------------
if ($Firewall) {
    $rule = $G.Name + ' co-op (TCP ' + $Port + ')'; $udp = $G.Name + ' co-op (UDP ' + $Port + ')'
    if ($DryRun) { Say ('[dry run] would add the inbound Windows Firewall rules "' + $rule + '" and "' + $udp + '"') }
    else {
        $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        if (-not $admin) { Say 'Skipping the firewall rule: run PowerShell as administrator for -Firewall.' }
        elseif ((Read-Host ('Add inbound firewall rules "' + $rule + '" and "' + $udp + '"? (y/n)')) -eq 'y') {
            foreach ($r in @(@($rule, 'TCP'), @($udp, 'UDP'))) {
                if (-not (Get-NetFirewallRule -DisplayName $r[0] -ErrorAction SilentlyContinue)) { New-NetFirewallRule -DisplayName $r[0] -Direction Inbound -Protocol $r[1] -LocalPort $Port -Action Allow -Profile Private | Out-Null }
            }
            Say ('Added the firewall rules (Private networks only). Remove them later with: Remove-NetFirewallRule -DisplayName "' + $rule + '", "' + $udp + '"')
        }
    }
}
exit 0
