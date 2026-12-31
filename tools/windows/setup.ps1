<#
.SYNOPSIS
  What "Install Two Point Co-op.cmd" and "Uninstall Two Point Co-op.cmd" run: finds the game, asks once, installs, updates or removes the co-op mod.
.DESCRIPTION
  Windows PowerShell 5.1 or later. Lives in the installer folder of the Hospital and Museum zips (tools/package.sh).
  Finds the game through Steam, or asks for its folder. If the mod loader is missing it uses the zip the player downloaded,
  or opens the official download page and waits; it never downloads or bundles one. The writing is done by
  install-player.ps1 (Hospital) and install-bepinex-player.ps1 (Museum), with their rules: only inside the game folder,
  never through a link, never over another mod loader. Test copies (coop-test.flag) are always refused.
  Exit codes: 0 done, 2 stopped with a reason, 3 cancelled.
.PARAMETER Action     Install (also updates) or Uninstall.
.PARAMETER GameDir    The game folder, instead of looking for it.
.PARAMETER LoaderZip  The Unity Mod Manager or BepInEx zip, instead of looking for it.
.PARAMETER Yes        Do not ask.
.PARAMETER SteamPath  Look only in this Steam folder (tests).
.PARAMETER Downloads  The Downloads folder (tests).
.PARAMETER NoBrowser  Do not open the download page (tests).
#>
param(
    [ValidateSet('Install', 'Uninstall')] [string] $Action = 'Install',
    [string] $GameDir = '',
    [string] $LoaderZip = '',
    [switch] $Yes,
    [string] $SteamPath = '',
    [string] $Downloads = '',
    [switch] $NoBrowser
)
$ErrorActionPreference = 'Stop'

function Stop-Setup([string] $Text) { Write-Host ''; Write-Host $Text -ForegroundColor Red; exit 2 }
foreach ($f in @('install-common.ps1', 'version.txt')) {
    if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot $f))) { Stop-Setup 'Some of the installer''s files are missing. Right-click the downloaded zip, choose "Extract All...", and start again from the new folder.' }
}
. (Join-Path $PSScriptRoot 'install-common.ps1')
$FailCode = 2

$Pkg = Split-Path -Parent $PSScriptRoot
$Version = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot 'version.txt')).Trim()
$Games = @{
    Hospital = @{ Name = 'Two Point Hospital'; AppId = '535930'; Exe = 'TPH.exe'; Process = 'TPH'; Dll = 'TwoPointCoop.dll'; InGame = 'Mods/TwoPointCoop/TwoPointCoop.dll'; Script = 'install-player.ps1'
        Loader = 'Unity Mod Manager'; Zips = @('UnityModManager*.zip'); Page = 'https://github.com/newman55/unity-mod-manager/releases'
        Get = 'On that page, under the newest version, click "UnityModManagerInstaller.zip" (not "Source code").' }
    Museum = @{ Name = 'Two Point Museum'; AppId = '2185060'; Exe = 'TPM.exe'; Process = 'TPM'; Dll = 'BepInEx/plugins/TpmCoop/TpmCoop.dll'; InGame = 'BepInEx/plugins/TpmCoop/TpmCoop.dll'; Script = 'install-bepinex-player.ps1'
        Loader = 'BepInEx (build 793)'; Zips = @('BepInEx*.zip'); Page = 'https://builds.bepinex.dev/projects/bepinex_be'
        Get = 'On that page, find build #793 and click "BepInEx Unity (IL2CPP) for Windows (x64)".' }
}
$Kind = $(if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'install-player.ps1')) { 'Hospital' } else { 'Museum' })
$G = $Games[$Kind]

# ---- finding the game -----------------------------------------------------------------------------------------------
function Test-TestCopy([string] $Dir) {
    $d = Get-Full $Dir
    while ($d) { if (Test-Path -LiteralPath (Join-Path $d 'coop-test.flag')) { return $true }; $d = Split-Path -Parent $d }
    return $false
}
function Test-GameDir([string] $Dir) {
    return (Test-Path -LiteralPath (Join-Path $Dir $G.Exe) -PathType Leaf) -and ($Kind -ne 'Hospital' -or (Test-Path -LiteralPath (Join-Path $Dir 'TPH_Data')))
}
function Get-SteamFolders {
    if ($SteamPath) { return @($SteamPath) }
    $r = @()
    foreach ($k in @(@('HKCU:\Software\Valve\Steam', 'SteamPath'), @('HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'InstallPath'), @('HKLM:\SOFTWARE\Valve\Steam', 'InstallPath'))) {
        $p = Get-ItemProperty -Path $k[0] -Name $k[1] -ErrorAction SilentlyContinue
        if ($p) { $r += [string]$p.($k[1]) }
    }
    if (${env:ProgramFiles(x86)}) { $r += (Join-Path ${env:ProgramFiles(x86)} 'Steam') }
    return $r
}
function Get-Libraries {
    $seen = @{}; $r = @()
    foreach ($s in @(Get-SteamFolders)) {
        # A Steam folder or library on a drive that is not connected now: Join-Path would throw.
        if (-not $s -or -not (Test-Path -LiteralPath $s)) { continue }
        $list = @($s)
        foreach ($sub in @('steamapps', 'config')) {
            $vdf = Join-Path (Join-Path $s $sub) 'libraryfolders.vdf'
            if (-not (Test-Path -LiteralPath $vdf)) { continue }
            foreach ($line in [System.IO.File]::ReadAllLines($vdf)) {
                # Today:  "path"  "D:\\SteamLibrary"     Before 2021:  "1"  "D:\\SteamLibrary"
                if ($line -match '^\s*"(path|\d+)"\s+"(.*[\\/].*)"\s*$') { $list += $Matches[2].Replace('\\', '\') }
            }
        }
        foreach ($l in $list) {
            try { $full = Get-Full $l } catch { continue }
            $key = $full.ToLowerInvariant()
            if (-not $seen.ContainsKey($key) -and (Test-Path -LiteralPath $full)) { $seen[$key] = 1; $r += $full }
        }
    }
    return $r
}
function Find-Games {
    $r = @()
    foreach ($lib in @(Get-Libraries)) {
        $apps = Join-Path $lib 'steamapps'; $names = @()
        $acf = Join-Path $apps ('appmanifest_' + $G.AppId + '.acf')
        if (Test-Path -LiteralPath $acf) { if ([System.IO.File]::ReadAllText($acf) -match '"installdir"\s+"([^"\\/:]+)"') { $names += $Matches[1] } }
        if ($names -notcontains $G.Name) { $names += $G.Name }
        foreach ($n in $names) {
            $d = Join-Path (Join-Path $apps 'common') $n
            if ((Test-GameDir $d) -and -not (Test-TestCopy $d)) { $r += (Get-Full $d) }
        }
    }
    return $r
}
function Clean-Path([string] $Text) { return ([string]$Text).Trim().Trim('"', "'").Trim() }
function Ask-GameDir {
    Say ('In Steam: right-click ' + $G.Name + ' > Manage > Browse local files. That opens the game folder (it holds ' + $G.Exe + ').')
    for ($i = 0; $i -lt 5; $i++) {
        $a = Clean-Path (Read-Host ('Drag ' + $G.Exe + ' from there into this window and press Enter (or just Enter to stop)'))
        if (-not $a) { Say 'Stopped. Nothing was changed.'; exit 3 }
        try { $a = Get-Full $a } catch { Say 'That is not a folder.'; continue }
        if (Test-Path -LiteralPath $a -PathType Leaf) { $a = Split-Path -Parent $a }
        if (-not (Test-GameDir $a)) { Say ($G.Exe + ' is not in ' + $a + '.'); continue }
        return $a
    }
    Stop-Setup 'The game folder was not found. Nothing was changed.'
}

function Find-Root {
    if ($GameDir) {
        $d = Get-Full $GameDir
        if (-not (Test-GameDir $d)) { Stop-Setup ($G.Name + ' is not in ' + $d + ' (no ' + $G.Exe + ' there).') }
    } else {
        # Started from inside a game folder (the installed copy of this script, or a zip unpacked there): that game.
        $d = $null; $up = $Pkg
        for ($i = 0; $up -and $i -lt 4; $i++) { if (Test-GameDir $up) { $d = Get-Full $up; break }; $up = Split-Path -Parent $up }
        if (-not $d) {
            $found = @(Find-Games)
            if ($found.Count -eq 1) { $d = $found[0] }
            elseif ($found.Count -gt 1) {
                Say ('Steam has more than one ' + $G.Name + ':')
                for ($i = 0; $i -lt $found.Count; $i++) { Say ('  ' + ($i + 1) + '. ' + $found[$i]) }
                $n = 0; $a = Read-Host 'Type the number of the one you play and press Enter'
                if (-not [int]::TryParse([string]$a, [ref]$n) -or $n -lt 1 -or $n -gt $found.Count) { Say 'Stopped. Nothing was changed.'; exit 3 }
                $d = $found[$n - 1]
            } else { Say ($G.Name + ' was not found through Steam.'); $d = Ask-GameDir }
        }
    }
    if (Test-TestCopy $d) { Stop-Setup ('That is a co-op test copy (it has coop-test.flag), not a game to install into: ' + $d) }
    return $d
}
function Confirm-Go([string] $Question) {
    if ($Yes) { return }
    $a = Read-Host ($Question + ' Press Enter to go ahead, or type N and press Enter to stop')
    if ($null -eq $a -or $a.Trim() -match '^[nN]') { Say 'Stopped. Nothing was changed.'; exit 3 }
}

# ---- the mod loader's zip -------------------------------------------------------------------------------------------
function Get-DownloadsFolder {
    if ($Downloads) { return $Downloads }
    $k = Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders' -Name '{374DE290-123F-4565-9164-39C4925E467B}' -ErrorAction SilentlyContinue
    if ($k) { return [Environment]::ExpandEnvironmentVariables([string]$k.'{374DE290-123F-4565-9164-39C4925E467B}') }
    return (Join-Path ([Environment]::GetFolderPath('UserProfile')) 'Downloads')
}
# '' or what is wrong with a zip.
function Test-LoaderZip([string] $Path) {
    try { $z = Read-Zip $Path } catch { return $_.Exception.Message }
    if ($Kind -eq 'Hospital') { return (Test-UmmFiles $z) }
    return (Test-BepInExFiles $z (Split-Path -Leaf $Path) '793')
}
$Checked = @{}     # zips already looked at and turned down, so the same complaint is not repeated
function Find-LoaderZip {
    $dirs = @($Pkg, (Split-Path -Parent $Pkg), (Get-DownloadsFolder), [Environment]::GetFolderPath('Desktop'))
    $hits = @()
    foreach ($d in $dirs) {
        if (-not $d -or -not (Test-Path -LiteralPath $d)) { continue }
        foreach ($p in $G.Zips) { $hits += @(Get-ChildItem -LiteralPath $d -Filter $p -File -ErrorAction SilentlyContinue) }
    }
    foreach ($h in @($hits | Sort-Object LastWriteTime -Descending)) {
        $key = $h.FullName + '|' + $h.Length + '|' + $h.LastWriteTimeUtc.Ticks
        if ($Checked.ContainsKey($key)) { continue }
        $wrong = Test-LoaderZip $h.FullName
        if (-not $wrong) { return $h.FullName }
        $Checked[$key] = 1
        Say ('Not using ' + $h.FullName + ': ' + $wrong + '.')
    }
    return ''
}
function Wait-LoaderZip {
    Say ''
    Say ($G.Loader + ' comes from its own makers, so you download it yourself (free, once):')
    Say ('  ' + $G.Page)
    Say ('  ' + $G.Get)
    Say '  Leave it as a zip in your Downloads folder.'
    if (-not $NoBrowser) { try { Start-Process $G.Page } catch { Say 'The page did not open by itself: copy the address above into your web browser.' } }
    for ($i = 0; $i -lt 10; $i++) {
        $a = Read-Host 'Press Enter when the download has finished (or drag the zip into this window and press Enter; type N to stop)'
        if ($null -eq $a) { break }
        $a = Clean-Path $a
        if ($a -match '^[nN]$') { Say 'Stopped. Nothing was changed.'; exit 3 }
        if ($a) {
            if (-not (Test-Path -LiteralPath $a -PathType Leaf)) { Say ('There is no file ' + $a + '.'); continue }
            $wrong = Test-LoaderZip $a
            if (-not $wrong) { return $a }
            Say ('That zip cannot be used: ' + $wrong + '.'); continue
        }
        $z = Find-LoaderZip
        if ($z) { return $z }
        Say ('No new ' + $G.Loader + ' zip in your Downloads folder yet.')
    }
    Stop-Setup ($G.Loader + ' is still missing. Nothing was changed. Start this installer again once you have the zip.')
}

# ---- install and update ----------------------------------------------------------------------------------------------
function Get-OldVersion {
    $dll = Under $G.InGame
    if (-not (Test-Path -LiteralPath $dll)) { return '' }
    if ($Kind -eq 'Hospital') {
        $info = Under 'Mods/TwoPointCoop/Info.json'
        if ((Test-Path -LiteralPath $info) -and [System.IO.File]::ReadAllText($info) -match '"Version"\s*:\s*"([^"]+)"') { return $Matches[1] }
    } elseif ($RecordVersion -and $Record.Contains($G.InGame) -and $Record[$G.InGame].Hash -eq (Get-Sha ([System.IO.File]::ReadAllBytes($dll)))) { return $RecordVersion }
    return 'an unknown version'
}
function Install-Mod {
    if (-not (Test-Path -LiteralPath (Join-Path $Pkg $G.Dll.Replace('/', $Sep)))) {
        Stop-Setup ('The mod itself (' + $G.Dll + ') is missing next to this installer. Extract the whole zip again; if the file disappears, antivirus software removed it.')
    }
    $old = Get-OldVersion
    $state = $(if ($Kind -eq 'Hospital') { Get-UmmState } else { Get-BepInExState })
    if ($state -eq 'foreign') {
        Stop-Setup ('Another mod loader is already in this game folder (winhttp.dll or doorstop_config.ini is not from ' + $G.Loader + '). This installer does not replace it. Remove the other one first, then start this again. Nothing was changed.')
    }
    $zip = ''
    if ($state -ne 'ok') {
        if ($LoaderZip) {
            if (-not (Test-Path -LiteralPath $LoaderZip)) { Stop-Setup ('There is no file ' + $LoaderZip) }
            $wrong = Test-LoaderZip $LoaderZip
            if ($wrong) { Stop-Setup ('That zip cannot be used: ' + $wrong + '.') }
            $zip = $LoaderZip
        } else { $zip = Find-LoaderZip }
    }
    Say ''
    Say 'This will:'
    if ($state -eq 'ok') { Say ('  - keep the mod loader you already have (' + $G.Loader + ')') }
    else {
        if ($state -eq 'broken') { Say ('  - ' + $G.Loader + ' is only partly there (a game update or antivirus software can do that): put it back') }
        if ($zip) { Say ('  - install ' + $G.Loader + ' from ' + $zip) } else { Say ('  - open the download page of ' + $G.Loader + ', and install it once you have downloaded it') }
    }
    if (-not $old) { Say ('  - install the co-op mod ' + $Version) }
    elseif ($old -eq $Version) { Say ('  - install the co-op mod ' + $Version + ' again (you already have this version)') }
    else { Say ('  - change the co-op mod from ' + $old + ' to ' + $Version) }
    if (Test-Path -LiteralPath (Join-Path $Root 'coop.cfg')) { Say '  - keep your co-op settings (coop.cfg)' }
    Say 'Your saves and the game''s own files are not touched.'
    Say ''
    Confirm-Go 'Continue?'
    if ($state -ne 'ok' -and -not $zip) { $zip = Wait-LoaderZip }

    $a = @{ GameDir = $Root; ModDir = $Pkg }
    if ($zip) { if ($Kind -eq 'Hospital') { $a.UmmZip = $zip } else { $a.BepInExZip = $zip } }
    Say ''
    $global:LASTEXITCODE = 0
    & (Join-Path $PSScriptRoot $G.Script) @a | Out-Host
    if ($LASTEXITCODE -ne 0) { Stop-Setup 'The co-op mod was not installed. The line above says why.' }
    $dll = Under $G.InGame
    if (-not (Test-Path -LiteralPath $dll) -or (Get-Sha ([System.IO.File]::ReadAllBytes($dll))) -ne (Get-Sha ([System.IO.File]::ReadAllBytes((Join-Path $Pkg $G.Dll.Replace('/', $Sep)))))) {
        Stop-Setup ('The mod''s file disappeared right after it was written: ' + $dll + '. Antivirus software probably removed it. Allow it there, then start this again.')
    }
    Say ''
    if (-not $old) { $msg = 'Installed the co-op mod ' + $Version + '.' } elseif ($old -eq $Version) { $msg = 'Installed the co-op mod ' + $Version + ' again.' } else { $msg = 'Updated the co-op mod from ' + $old + ' to ' + $Version + '.' }
    Write-Host ('Done. ' + $msg) -ForegroundColor Green
    Say 'Start the game from Steam and press F8 (or click Co-op on the main menu).'
    if ($Kind -eq 'Museum' -and $state -ne 'ok') { Say 'The first start takes several minutes with a black screen or a console window. Let it finish.' }
    Say 'Everyone who plays together needs this same version.'
}

# ---- uninstall -------------------------------------------------------------------------------------------------------
function Get-OtherMods {
    $r = @()
    if ($Kind -eq 'Hospital') {
        $mods = Under 'Mods'
        if (Test-Path -LiteralPath $mods) { foreach ($d in @(Get-ChildItem -LiteralPath $mods -Directory -Force)) { if ($d.Name -ine 'TwoPointCoop') { $r += $d.Name } } }
    } else {
        foreach ($sub in @('BepInEx/plugins', 'BepInEx/patchers')) {
            $dir = Under $sub
            if (-not (Test-Path -LiteralPath $dir)) { continue }
            foreach ($f in @(Get-ChildItem -LiteralPath $dir -Recurse -Filter '*.dll' -Force)) { if (@('TpmCoop.dll', 'TpmCoopPreloadFix.dll') -notcontains $f.Name) { $r += $f.Name } }
        }
    }
    return $r
}
function Uninstall-Mod {
    $known = Read-Record
    if ($known) {
        $old = Get-OldVersion
    } else {
        # Installed by hand or with Unity Mod Manager: only files identical to the ones in this package are known to be the mod's.
        $old = Get-OldVersion
        $pre = $(if ($Kind -eq 'Hospital') { 'Mods/TwoPointCoop/' } else { '' })
        $own = $(if ($Kind -eq 'Hospital') { $HospitalFiles } else { @('BepInEx/plugins/TpmCoop/TpmCoop.dll', 'BepInEx/patchers/TpmCoopPreloadFix.dll') })
        foreach ($n in $own) { $f = Join-Path $Pkg $n.Replace('/', $Sep); if (Test-Path -LiteralPath $f) { $Record[$pre + $n] = @{ Kind = 'mod'; Hash = (Get-Sha ([System.IO.File]::ReadAllBytes($f))) } } }
    }
    $others = @(Get-OtherMods)
    $remove = @(); $changed = @(); $stay = @()
    $proxyOurs = $true
    foreach ($n in @('winhttp.dll', 'doorstop_config.ini')) {
        $f = Under $n
        if ($Record.Contains($n) -and (Test-Path -LiteralPath $f) -and (Get-Sha ([System.IO.File]::ReadAllBytes($f))) -ne $Record[$n].Hash) { $proxyOurs = $false }
    }
    $hasLoader = $false
    foreach ($k in @($Record.Keys)) {
        $f = Under $k
        if (-not (Test-Path -LiteralPath $f -PathType Leaf)) { continue }
        if ($Record[$k].Kind -eq 'loader') { $hasLoader = $true; if ($others.Count -gt 0 -or -not $proxyOurs) { $stay += $k; continue } }
        # BepInEx itself stops on this game without the fix, so other mods need it as well.
        if ($others.Count -gt 0 -and $k -eq 'BepInEx/patchers/TpmCoopPreloadFix.dll') { $stay += $k; continue }
        if ((Find-Link $f) -or (Get-Sha ([System.IO.File]::ReadAllBytes($f))) -ne $Record[$k].Hash) { $changed += $k } else { $remove += $k }
    }
    if ($remove.Count -eq 0) {
        if (-not $old) { Say 'The co-op mod is not installed in this game. Nothing was changed.'; exit 0 }
        Stop-Setup ('The co-op mod here (' + $old + ') was not put there by this installer, or its files were changed since, so nothing was removed. To remove it by hand, delete ' + (Split-Path -Parent (Under $G.InGame)) + '.')
    }
    # The mod itself was replaced since (by hand, or with Unity Mod Manager): removing only the rest would leave it running.
    if ($changed -contains $G.InGame) {
        Stop-Setup ('The co-op mod here (' + $old + ') was updated in another way after this installer put it there, so nothing was removed. Run "Install Two Point Co-op" once and then uninstall again, or delete ' + (Split-Path -Parent (Under $G.InGame)) + ' by hand.')
    }
    Say ''
    Say 'This will:'
    if ($old) { Say ('  - remove the co-op mod (' + $old + ')') }
    if ($stay.Count -gt 0) {
        if ($others.Count -gt 0) { Say ('  - keep ' + $G.Loader + ', because you have other mods: ' + (@($others | Select-Object -First 5) -join ', ')) } else { Say ('  - keep ' + $G.Loader + ', because it was changed after it was installed') }
    }
    elseif ($hasLoader) { Say ('  - remove ' + $G.Loader + ', which this installer added and no other mod uses') }
    else { Say '  - leave the mod loader, which this installer did not add' }
    Say '  - keep your saves and your co-op settings (coop.cfg)'
    foreach ($k in $changed) { Say ('  - keep ' + $k + ', which was changed after it was installed') }
    Say ''
    Confirm-Go 'Continue?'

    $gone = @(); $stuck = @()
    # The loader's starter goes first: if something later cannot be removed, the game still starts without it.
    foreach ($k in (@($remove | Where-Object { $_ -eq 'winhttp.dll' }) + @($remove | Where-Object { $_ -ne 'winhttp.dll' }))) {
        $f = Under $k
        try { [System.IO.File]::SetAttributes($f, [System.IO.FileAttributes]::Normal); [System.IO.File]::Delete($f); $gone += $k } catch { $stuck += $k }
    }
    # Folders that are empty now.
    $dirs = @{}
    foreach ($k in $gone) { $d = Split-Path -Parent (Under $k); while ($d -and (Test-IsUnder $d $Root) -and (Get-Full $d) -ne $Root) { $dirs[$d] = 1; $d = Split-Path -Parent $d } }
    foreach ($d in @($dirs.Keys | Sort-Object Length -Descending)) {
        try { if (-not (Test-Link $d) -and @(Get-ChildItem -LiteralPath $d -Force).Count -eq 0) { [System.IO.Directory]::Delete($d) } } catch { }
    }
    foreach ($k in ($gone + $changed)) { $Record.Remove($k) }
    foreach ($k in @($Record.Keys)) { if (-not (Test-Path -LiteralPath (Under $k))) { $Record.Remove($k) } }
    if ($known) { if ($Record.Count -gt 0) { Save-Record } elseif (-not (Test-Link (Join-Path $Root $RecordName))) { [System.IO.File]::Delete((Join-Path $Root $RecordName)) } }
    if ($stuck.Count -gt 0) { Stop-Setup ('These files could not be removed (is something using them?): ' + ($stuck -join ', ') + '. Restart the computer and start this again.') }
    Say ''
    Write-Host 'Done. The co-op mod is removed. The game starts without it now.' -ForegroundColor Green
    if ($Kind -eq 'Hospital') { $rest = @('Mods/TwoPointCoop', 'TPH_Data/Managed/UnityModManager') } else { $rest = @('BepInEx') }
    if ($stay.Count -eq 0) { foreach ($d in $rest) { if (Test-Path -LiteralPath (Under $d)) { Say ('Logs and settings made while playing are still in ' + (Under $d) + '. You can delete that folder if you do not need them.') } } }
}

# ---- go ----------------------------------------------------------------------------------------------------------------
try {
    Say ''
    Say ('Two Point Co-op ' + $Version + ' for ' + $G.Name)
    Say ''
    $Root = Find-Root
    Say ('Game folder: ' + $Root)
    if (Test-Running $G.Process) { Stop-Setup ($G.Name + ' is running. Close the game, then start this again. Nothing was changed.') }
    [void](Read-Record)
    if ($Action -eq 'Install') { Install-Mod } else { Uninstall-Mod }
    exit 0
} catch {
    Stop-Setup ('Something unexpected went wrong: ' + $_.Exception.Message + "`n" + 'Please report this with a picture of this window: https://github.com/davidpryan/two-point-coop/issues')
}
