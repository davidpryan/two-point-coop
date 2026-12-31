# Shared by setup.ps1, install-player.ps1 and install-bepinex-player.ps1 (dot-sourced). Windows PowerShell 5.1 or later, ASCII only.
# The script that loads it sets $Root (the game folder) before the first write.
Set-StrictMode -Version 2
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$Sep = [System.IO.Path]::DirectorySeparatorChar
$RecordName = 'two-point-coop-installed.txt'   # in the game folder: what the installer put there, for the uninstaller
$FailCode = 1
# Everything a TwoPointCoop folder from tools/package.sh holds.
$HospitalFiles = @('Info.json', 'TwoPointCoop.dll', 'coop.cfg', 'README-PLAYERS.txt', 'Install Two Point Co-op.cmd', 'Uninstall Two Point Co-op.cmd',
    'installer/setup.ps1', 'installer/install-common.ps1', 'installer/install-player.ps1', 'installer/version.txt')
if (-not (Test-Path variable:DryRun)) { $DryRun = $false }
$Record = [ordered]@{}                          # relative path (/) -> @{ Kind = 'loader' or 'mod'; Hash = SHA-256 }
$RecordVersion = ''

function Say([string] $Text) { Write-Host $Text }
function Fail([string] $Text) { Write-Host ('ERROR: ' + $Text) -ForegroundColor Red; exit $FailCode }
function Get-Full([string] $Path) { return [System.IO.Path]::GetFullPath($Path).TrimEnd($Sep) }
function Test-IsUnder([string] $Path, [string] $Folder) {
    $p = (Get-Full $Path).ToLowerInvariant(); $f = (Get-Full $Folder).ToLowerInvariant()
    return ($p -eq $f) -or $p.StartsWith($f + $Sep)
}
# A relative path (always /) as a full path under the game folder.
function Under([string] $Rel) { return [System.IO.Path]::Combine($Root, $Rel.Replace('/', $Sep)) }
function Test-BadRel([string] $Rel) { return (-not $Rel) -or $Rel.StartsWith('/') -or $Rel.Contains('..') -or $Rel.Contains(':') -or $Rel.Contains('\') }
function Get-Sha([byte[]] $Bytes) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash($Bytes))).Replace('-', '').ToLowerInvariant() } finally { $sha.Dispose() }
}
function Test-Link([string] $Path) {
    $i = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
    return ($null -ne $i) -and [bool]($i.Attributes -band [System.IO.FileAttributes]::ReparsePoint)
}
# The first link (junction or symlink) between a file and the game folder, the file itself included, or $null.
function Find-Link([string] $Path) {
    $d = $Path
    while ($d -and (Test-IsUnder $d $Root) -and ((Get-Full $d) -ne $Root)) {
        if (Test-Link $d) { return $d }
        $d = Split-Path -Parent $d
    }
    return $null
}

# Stops before the first write when any of these files (relative, /) would go through a link.
function Assert-NoLinks([string[]] $Rels) {
    foreach ($r in $Rels) { $link = Find-Link (Under $r); if ($link) { Fail ('refusing to write through a link: ' + $link) } }
}
# Every write goes through here: inside the game folder, and never through a link that leads out of it. The new file is
# complete before it takes the old one's place, so a hard link's other names keep the old content and nothing is left half-written.
function Write-Inside([string] $Path, [byte[]] $Bytes, [string] $Kind = '') {
    if (-not (Test-IsUnder $Path $Root)) { Fail ('refusing to write outside the game folder: ' + $Path) }
    $link = Find-Link $Path
    if ($link) { Fail ('refusing to write through a link: ' + $link) }
    if ($DryRun) { Say ('[dry run] would write ' + $Path); return }
    $tmp = $Path + '.coop-new'
    try {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path) | Out-Null
        [System.IO.File]::WriteAllBytes($tmp, $Bytes)
        if (Test-Path -LiteralPath $Path) { [System.IO.File]::Delete($Path) }
        [System.IO.File]::Move($tmp, $Path)
    } catch {
        $why = $_.Exception; while ($why.InnerException) { $why = $why.InnerException }
        if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }
        Save-Record
        Fail ('could not write ' + $Path + ' (' + $why.Message + '). Close the game, check that the disk is not full and that antivirus software is not blocking it, then try again.')
    }
    if ($Kind) { $Record[(Get-Full $Path).Substring($Root.Length + 1).Replace($Sep, '/')] = @{ Kind = $Kind; Hash = (Get-Sha $Bytes) } }
}

function Read-Record {
    $Record.Clear(); $script:RecordVersion = ''
    $file = Join-Path $Root $RecordName
    if (-not (Test-Path -LiteralPath $file -PathType Leaf) -or (Test-Link $file)) { return $false }
    foreach ($line in [System.IO.File]::ReadAllLines($file)) {
        $p = $line.Split("`t")
        if ($p.Length -eq 2 -and $p[0] -eq 'version') { $script:RecordVersion = $p[1] }
        if ($p.Length -eq 3 -and @('loader', 'mod') -contains $p[0] -and $p[1] -match '^[0-9a-f]{64}$' -and -not (Test-BadRel $p[2])) { $Record[$p[2]] = @{ Kind = $p[0]; Hash = $p[1] } }
    }
    return $true
}
function Save-Record {
    if ($DryRun -or $Record.Count -eq 0) { return }
    $file = Join-Path $Root $RecordName
    if (Test-Link $file) { return }
    $lines = @('# Files the Two Point Co-op installer put in this folder. Its uninstaller reads this list; please leave it here.', ('version' + "`t" + $RecordVersion))
    foreach ($k in $Record.Keys) { $lines += ($Record[$k].Kind + "`t" + $Record[$k].Hash + "`t" + $k) }
    try { [System.IO.File]::WriteAllLines($file, [string[]]$lines) } catch { Say ('Note: could not save ' + $file + ', so the uninstaller will not know about this install.') }
}

function Read-ZipEntry($Entry) {
    $s = $Entry.Open(); $ms = New-Object System.IO.MemoryStream
    try { $s.CopyTo($ms) } finally { $s.Dispose() }
    return ,$ms.ToArray()
}
# A zip as relative path (/) -> bytes. Throws in plain words when it is damaged or holds paths that could leave the folder.
function Read-Zip([string] $ZipPath) {
    $files = @{}
    try { $zip = [System.IO.Compression.ZipFile]::OpenRead((Get-Full $ZipPath)) } catch { throw 'the zip is damaged or its download has not finished' }
    try {
        foreach ($e in $zip.Entries) {
            $n = $e.FullName.Replace('\', '/')
            if ($n.EndsWith('/')) { continue }
            if (Test-BadRel $n) { throw ('unexpected path in the zip, refusing: ' + $e.FullName) }
            try { $files[$n] = Read-ZipEntry $e } catch { throw 'the zip is damaged or its download has not finished' }
        }
    } finally { $zip.Dispose() }
    return $files
}

# 0x8664 = 64-bit, 0x14c = 32-bit, 0 = not a Windows program.
function Get-PeMachine([byte[]] $Bytes) {
    if ($Bytes.Length -lt 64 -or $Bytes[0] -ne 0x4D -or $Bytes[1] -ne 0x5A) { return 0 }
    $pe = [BitConverter]::ToInt32($Bytes, 0x3C)
    if ($pe -lt 0 -or $pe + 6 -gt $Bytes.Length) { return 0 }
    return [int][BitConverter]::ToUInt16($Bytes, $pe + 4)
}
function Read-Head([string] $Path) {
    $f = New-Object System.IO.FileStream($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
    try { $b = New-Object byte[] 4096; [void]$f.Read($b, 0, 4096); return ,$b } finally { $f.Dispose() }
}
function Test-Contains([string] $Path, [string] $Text) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    return [System.Text.Encoding]::GetEncoding(28591).GetString([System.IO.File]::ReadAllBytes($Path)).Contains($Text)
}

# A game of that name running from this folder. One whose folder Windows does not tell us (started as administrator) counts too.
function Test-Running([string] $Name) {
    return [bool](Get-Process -Name $Name -ErrorAction SilentlyContinue | Where-Object { -not $_.Path -or (Test-IsUnder $_.Path $Root) })
}

# ---- what is in the game folder ----
# 'ok', 'missing' (nothing there), 'broken' (ours to repair: files of the same loader without its starter), or 'foreign' (somebody else's).
function Get-UmmState {
    $umm = Under 'TPH_Data/Managed/UnityModManager/UnityModManager.dll'
    $hasUmm = Test-Path -LiteralPath $umm
    $proxy = Test-Path -LiteralPath (Join-Path $Root 'winhttp.dll'); $ini = Join-Path $Root 'doorstop_config.ini'; $hasIni = Test-Path -LiteralPath $ini
    $iniOurs = $hasIni -and (Test-Contains $ini 'UnityModManager')
    if ($hasIni -and -not $iniOurs) { return 'foreign' }
    if ($hasUmm -and $proxy -and $hasIni) { return 'ok' }
    # Unity Mod Manager's other install method ("Assembly") changes a game file instead of using winhttp.dll.
    if ($hasUmm -and -not $proxy -and -not $hasIni -and ((Test-Contains (Under 'TPH_Data/Managed/UnityEngine.UIModule.dll') 'UnityModManager') -or (Test-Contains (Under 'TPH_Data/Managed/Assembly-CSharp.dll') 'UnityModManager'))) { return 'ok' }
    if ($proxy -and -not $iniOurs) { return 'foreign' }
    if ($hasUmm -or $proxy -or $hasIni) { return 'broken' }
    return 'missing'
}
function Get-BepInExState {
    $core = Under 'BepInEx/core'
    $il2cpp = Test-Path -LiteralPath (Join-Path $core 'BepInEx.Unity.IL2CPP.dll')
    $proxy = Test-Path -LiteralPath (Join-Path $Root 'winhttp.dll'); $ini = Join-Path $Root 'doorstop_config.ini'; $hasIni = Test-Path -LiteralPath $ini
    if ($hasIni -and -not (Test-Contains $ini 'BepInEx')) { return 'foreign' }
    if ($il2cpp) { if ($proxy) { return 'ok' } else { return 'broken' } }
    if ($proxy -or $hasIni) { return 'foreign' }
    if ((Test-Path -LiteralPath $core) -and @(Get-ChildItem -LiteralPath $core -Filter '*.dll' -Force).Count -gt 0) { return 'foreign' }
    return 'missing'
}

# ---- loader downloads: '' when the files look right, otherwise what is wrong ----
function Get-UmmBase($Files) {   # the folder inside the zip that holds UnityModManager.dll, '' or 'x/', or $null
    $hit = @($Files.Keys | Where-Object { $_ -ieq 'UnityModManager.dll' -or $_ -ilike '*/UnityModManager.dll' } | Sort-Object Length)
    if ($hit.Count -eq 0) { return $null }
    return $hit[0].Substring(0, $hit[0].Length - 'UnityModManager.dll'.Length)
}
function Test-UmmFiles($Files) {
    $base = Get-UmmBase $Files
    if ($null -eq $base) { return 'it does not hold UnityModManager.dll' }
    foreach ($f in @('0Harmony.dll', 'dnlib.dll', 'winhttp_x64.dll')) { if (-not $Files.ContainsKey($base + $f)) { return ('it does not hold ' + $f) } }
    if ((Get-PeMachine $Files[$base + 'winhttp_x64.dll']) -ne 0x8664) { return 'its winhttp_x64.dll is damaged' }
    return ''
}
function Get-BepInExBuild($Bytes) {
    $t = [System.Text.Encoding]::GetEncoding(28591).GetString($Bytes).Replace("`0", '')
    if ($t -match '6\.0\.0-be\.(\d+)') { return $Matches[1] }
    return ''
}
function Test-BepInExFiles($Files, [string] $Name, [string] $WantBuild) {
    if (-not $Files.ContainsKey('BepInEx/core/BepInEx.Unity.IL2CPP.dll')) {
        if ($Files.ContainsKey('BepInEx/core/BepInEx.dll') -or $Files.ContainsKey('BepInEx/core/BepInEx.Unity.Mono.dll')) { return 'it is a different BepInEx (this game needs the "Unity (IL2CPP) for Windows (x64)" one)' }
        return 'it is not BepInEx 6 IL2CPP'
    }
    if (-not $Files.ContainsKey('winhttp.dll')) { return 'it is not the Windows one (no winhttp.dll)' }
    if ((Get-PeMachine $Files['winhttp.dll']) -ne 0x8664) { return 'it is not the 64-bit (x64) one' }
    $build = Get-BepInExBuild $Files['BepInEx/core/BepInEx.Unity.IL2CPP.dll']
    if (-not $build -and $Name -match 'be\.(\d+)') { $build = $Matches[1] }
    if ($WantBuild -and $build -and $build -ne $WantBuild) { return ('it is build ' + $build + ', and this mod needs build ' + $WantBuild) }
    return ''
}
