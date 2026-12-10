<#
.SYNOPSIS
  Create or refresh hard-linked test copies of Two Point Hospital (default A and B; -Names A,B,C,D for more) for co-op testing.
.DESCRIPTION
  - Copies are real folders under -Root (same volume as -Source, so files are hard links, not duplicates).
  - Files the game or a tool may write are private copies (never links): boot.config, *.ini, *.txt, *.json at the
    top level, plus TPH_Data\globalgamemanagers.
  - TPH_Data\globalgamemanagers is patched in each copy: the product name 'Two Point Hospital' (18 chars) becomes
    'TPH-Coop-Test-<name>' padded to 18 chars, so Unity's persistentDataPath (saves, preferences) and PlayerPrefs
    registry key become separate from the real game's. The company name is left alone.
  - Writes steam_appid.txt (535930) and coop-test.flag. The flag is what activates the SecondInstance mod patches.
  - Never writes to -Source. Refuses to write through any file with more than one link.
.PARAMETER DryRun   Print what would happen; change nothing.
.PARAMETER Refresh  Rebuild a copy that already exists (only folders holding coop-test.flag are touched).
#>
param(
    [string] $Source = 'F:\TPH',
    [string] $Root = 'F:\tph-coop-test',
    [string[]] $Names = @('A', 'B'),
    [switch] $DryRun,
    [switch] $Refresh
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')

$Source = Get-Full $Source; $Root = Get-Full $Root
# Any number of copies (A, B, C, D, ...): each gets its own product name, so its own save folder and registry key.
# Run it again with just the new names to add copies: .\make-test-copies.ps1 -Names C,D
if (@($Names | Select-Object -Unique).Count -ne $Names.Count) { Fail ('-Names has a duplicate: ' + ($Names -join ',')) }
if (@($Names | ForEach-Object { $_.ToUpperInvariant() } | Select-Object -Unique).Count -ne $Names.Count) { Fail ('-Names must differ ignoring case (Windows folders do): ' + ($Names -join ',')) }
if ((Test-IsUnder $Root $Source) -or (Test-IsUnder $Source $Root)) { Fail 'Root and Source must be separate folders.' }
if ((Split-Path -Qualifier $Root).ToUpperInvariant() -ne (Split-Path -Qualifier $Source).ToUpperInvariant()) {
    Fail ('Root (' + $Root + ') is on a different drive than Source (' + $Source + '). Hard links only work on one volume; put the copies on ' + (Split-Path -Qualifier $Source) + '.')
}
foreach ($f in @('TPH.exe', 'TPH_Data\globalgamemanagers', 'TPH_Data\Managed\Assembly-CSharp.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $Source $f))) { Fail ('not a Two Point Hospital install, missing ' + $f + ' in ' + $Source) }
}
$fs = (New-Object System.IO.DriveInfo ((Split-Path -Qualifier $Root) + '\')).DriveFormat
if ($fs -ne 'NTFS') { Fail ('the volume is ' + $fs + ', hard links need NTFS.') }

# Private files: small text/config files directly in the game folder, plus boot.config and globalgamemanagers.
function Test-Private([string] $Rel) {
    $r = $Rel.ToLowerInvariant()
    if ($r -eq 'tph_data\globalgamemanagers' -or $r -eq 'tph_data\boot.config') { return $true }
    if ($r.IndexOf('\') -lt 0 -and ($r -match '\.(ini|txt|json|cfg|log|xml)$')) { return $true }
    return $false
}

$srcFiles = @(Get-ChildItem -LiteralPath $Source -Recurse -Force -File)
$srcDirs = @(Get-ChildItem -LiteralPath $Source -Recurse -Force -Directory)
foreach ($d in $srcDirs) { if ($d.Attributes -band [IO.FileAttributes]::ReparsePoint) { Fail ('the install contains a folder link, not supported: ' + $d.FullName) } }
$privateBytes = 0; $privateCount = 0
foreach ($f in $srcFiles) { $rel = $f.FullName.Substring($Source.Length + 1); if (Test-Private $rel) { $privateBytes += $f.Length; $privateCount++ } }
$need = ($privateBytes + 64MB) * $Names.Count
$free = (New-Object System.IO.DriveInfo ((Split-Path -Qualifier $Root) + '\')).AvailableFreeSpace
Say ('Source: ' + $Source + ' (' + $srcFiles.Count + ' files, ' + $srcDirs.Count + ' folders); private copies per copy: ' + $privateCount + ' files, ' + [math]::Round($privateBytes / 1MB, 1) + ' MB')
Say ('Free space on volume: ' + [math]::Round($free / 1GB, 1) + ' GB; needed for private files: about ' + [math]::Round($need / 1MB) + ' MB')
if ($free -lt $need) { Fail ('not enough free space on ' + (Split-Path -Qualifier $Root) + ' (' + [math]::Round($free / 1MB) + ' MB free, ' + [math]::Round($need / 1MB) + ' MB needed).') }

# Can this volume make hard links at all? Probe with one throwaway file in Root.
if (-not $DryRun) {
    New-Item -ItemType Directory -Force -Path $Root | Out-Null
    $probeA = Join-Path $Root '.link-probe-a'; $probeB = Join-Path $Root '.link-probe-b'
    Remove-Item -LiteralPath $probeA, $probeB -Force -ErrorAction SilentlyContinue
    [System.IO.File]::WriteAllText($probeA, 'x')
    $e = [TpcNative]::NewLink($probeB, $probeA)
    Remove-Item -LiteralPath $probeA, $probeB -Force -ErrorAction SilentlyContinue
    if ($e -ne 0) { Fail ('hard links failed on this volume (Win32 error ' + $e + '). Check that ' + $Root + ' is on NTFS and you may create files there.') }
}

$ownerHashes = @{}
foreach ($f in @('TPH.exe', 'TPH_Data\Managed\Assembly-CSharp.dll', 'TPH_Data\globalgamemanagers')) {
    $ownerHashes[$f] = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $Source $f)).Hash
}

# Patch: length-prefixed UTF-8 string  <int32 len><bytes>  -> same length, so the file stays valid.
function Patch-ProductName([byte[]] $Data, [string] $NewName) {
    $old = [System.Text.Encoding]::UTF8.GetBytes($script:ProductName)
    $new = [System.Text.Encoding]::UTF8.GetBytes($NewName)
    if ($old.Length -ne $new.Length) { Fail 'internal: product name length differs' }
    $pattern = [BitConverter]::GetBytes([int]$old.Length) + $old
    $hits = 0
    for ($i = 0; $i -le $Data.Length - $pattern.Length; $i++) {
        if ($Data[$i] -ne $pattern[0]) { continue }
        $ok = $true
        for ($j = 1; $j -lt $pattern.Length; $j++) { if ($Data[$i + $j] -ne $pattern[$j]) { $ok = $false; break } }
        if ($ok) { [Array]::Copy($new, 0, $Data, $i + 4, $new.Length); $hits++; $i += $pattern.Length - 1 }
    }
    return $hits
}

foreach ($name in $Names) {
    if ($name -notmatch '^[A-Za-z0-9]{1,4}$') { Fail ('copy name ' + $name + ' must be 1-4 letters or digits') }
    $dest = Join-Path $Root $name
    $product = Get-CopyProductName $name
    Say ''
    Say ('=== Copy ' + $name + ' -> ' + $dest + '  (product name ' + $product + ', saves in LocalLow\' + $script:CompanyName + '\' + $product + ')')
    if (Test-Path -LiteralPath $dest) {
        if (-not (Test-Path -LiteralPath (Join-Path $dest 'coop-test.flag'))) { Fail ($dest + ' exists but is not a test copy (no coop-test.flag). Not touching it.') }
        if (-not $Refresh) { Say ('  exists; use -Refresh to rebuild it. Skipping.'); continue }
        foreach ($d in @(Get-ChildItem -LiteralPath $dest -Recurse -Force -Directory)) {
            if ($d.Attributes -band [IO.FileAttributes]::ReparsePoint) { Fail ('refusing to delete a copy that contains a folder link: ' + $d.FullName) }
        }
        if ($DryRun) { Say '  [dry run] would delete the old copy (only the copy; hard links just drop the name) and rebuild'; }
        else {
            if (Get-Process -Name 'TPH' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and (Test-IsUnder $_.Path $dest) }) { Fail ('a game from ' + $dest + ' is running; run stop-two.ps1 first.') }
            Assert-Writable $dest $Root $Source
            # Keep the copy's own log and Mods folder? No: refresh means clean. Mods are reinstalled by install-umm.ps1.
            Remove-Item -LiteralPath $dest -Recurse -Force
        }
    }
    if ($DryRun) { Say ('  [dry run] would create ' + $srcDirs.Count + ' folders, link ' + ($srcFiles.Count - $privateCount) + ' files, copy ' + $privateCount + ' private files, patch globalgamemanagers, write steam_appid.txt and coop-test.flag'); continue }

    Assert-Writable $dest $Root $Source
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    foreach ($d in $srcDirs) { New-Item -ItemType Directory -Force -Path (Join-Path $dest $d.FullName.Substring($Source.Length + 1)) | Out-Null }
    $linked = 0; $copied = 0
    foreach ($f in $srcFiles) {
        $rel = $f.FullName.Substring($Source.Length + 1)
        $to = Join-Path $dest $rel
        Assert-Writable $to $Root $Source
        if (Test-Private $rel) {
            [System.IO.File]::Copy($f.FullName, $to, $false); $copied++
            if ((Get-LinkCount $to) -ne 1) { Fail ('private copy is linked: ' + $to) }
        } else {
            $e = [TpcNative]::NewLink($to, $f.FullName)
            if ($e -ne 0) { Fail ('could not hard link ' + $rel + ' (Win32 error ' + $e + '). Run make-test-copies.ps1 -DryRun, check the disk and that no antivirus blocks it.') }
            $linked++
        }
    }
    Say ('  linked ' + $linked + ' files, copied ' + $copied + ' private files')

    # Patch the product name in the private globalgamemanagers.
    $ggm = Join-Path $dest 'TPH_Data\globalgamemanagers'
    if ((Get-LinkCount $ggm) -ne 1) { Fail 'globalgamemanagers is not private, refusing to patch' }
    $bytes = [System.IO.File]::ReadAllBytes($ggm)
    $before = $bytes.Length
    $hits = Patch-ProductName $bytes $product
    if ($hits -lt 1) { Fail 'product name string not found in globalgamemanagers (game build changed?). Nothing patched; copy left in place without isolation: DO NOT RUN IT.' }
    if ($bytes.Length -ne $before) { Fail 'internal: length changed' }
    Write-PrivateBytes $ggm $bytes $Root $Source
    Say ('  patched product name in globalgamemanagers (' + $hits + ' place(s))')

    Write-PrivateText (Join-Path $dest 'steam_appid.txt') $script:AppId $Root $Source
    Write-PrivateText (Join-Path $dest 'coop-test.flag') ('copy=' + $name + "`r`nproduct=" + $product + "`r`ncreated=" + (Get-Date).ToString('s') + "`r`n") $Root $Source
    New-Item -ItemType Directory -Force -Path (Join-Path $dest 'Mods') | Out-Null

    # Safety: the owner's files must still hash the same, and the copy's executable must be the same file as the owner's.
    foreach ($k in $ownerHashes.Keys) {
        $h = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $Source $k)).Hash
        if ($h -ne $ownerHashes[$k]) { Fail ('OWNER FILE CHANGED: ' + $k + '. Stop and tell the owner.') }
    }
}
Say ''
if ($DryRun) { Say 'Dry run finished; nothing was changed.' }
else {
    Say 'Done. Next: tools\windows\check-owner-untouched.ps1 -Record (once, before the first launch), then install-umm.ps1.'
    Say ('Copy saves will appear under ' + (Join-Path (Get-LocalLow) $script:CompanyName) + '\TPH-Coop-Test-<name>___')
}
