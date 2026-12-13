<#
.SYNOPSIS
  Check whether the test copies (D:\tpm-coop-test\A, B) still match the real install's game build. Read only unless -Refresh.
.DESCRIPTION
  The copies are folders of hard links to the real install plus a few private files. When Steam updates the game it writes
  new files and renames them over the old names in the real install, so a copy's links keep pointing at the OLD files: the
  copy becomes a mix of the old build and whatever private files it has. This script walks the real install and, for every
  file, says whether the copy has the same file (same hard link), a private file (expected for a few config files), a
  different file (stale), or nothing (missing). It also prints the Steam build id and the key binaries side by side.

  Default: read only. Nothing is written anywhere and no game is started.

  -Refresh (only when the owner agreed): for every stale or missing game file, the copy's name is deleted and replaced by a
  new hard link to the real file. The real install's file contents are never opened for writing (a hard link only adds a
  name). The copy's patched files (globalgamemanagers, app.info) are re-linked only when the real file changed since the
  copy's .orig backup (boot.config: when the real one is newer), and their .orig is then deleted, so make-test-copies.ps1 must be run afterwards to patch them again
  (the script says so). Files that are only in the copy (BepInEx, the doorstop proxy, coop.cfg, .orig backups) are left alone.
  Refuses while a game from the copy is running.

  Exit code: 0 copies match, 1 at least one copy is stale (or was refreshed and needs make-test-copies.ps1), 2 error.
.PARAMETER Names    Copy folder names under -Root. Default A,B.
.PARAMETER Refresh  Re-link stale and missing game files (see above). Without it nothing changes.
.PARAMETER List     How many differing file names to print per copy and kind. Default 25.
.EXAMPLE
  .\check-copies.ps1
  .\check-copies.ps1 -Names A -Refresh; .\make-test-copies.ps1 -Names A
#>
param(
    [string[]] $Names = @('A', 'B'),
    [string] $Root = 'D:\tpm-coop-test',
    [switch] $Refresh,
    [int] $List = 25
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'tpm-common.ps1')
$Root = Get-Full $Root
if ((Test-IsUnder $Root $script:RealInstall) -or (Test-IsUnder $script:RealInstall $Root)) { Fail 'Root and the real install must be separate folders.' }
Assert-Names $Names
if (-not (Test-Path -LiteralPath $script:RealInstall)) { Fail ('real install not found: ' + $script:RealInstall) }

if (-not ([System.Management.Automation.PSTypeName]'TpmFileId').Type) {
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public static class TpmFileId {
    [StructLayout(LayoutKind.Sequential)]
    struct FT { public uint lo; public uint hi; }
    [StructLayout(LayoutKind.Sequential)]
    struct INFO {
        public uint attr; public FT c; public FT a; public FT w;
        public uint serial; public uint sizeHi; public uint sizeLo; public uint links; public uint idxHi; public uint idxLo;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle h, out INFO info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLink(string newName, string existing, IntPtr sec);
    // Volume serial + file index: equal for two names of the same file. Opens for reading attributes only.
    public static string Id(string path) {
        using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
            INFO i;
            if (!GetFileInformationByHandle(fs.SafeFileHandle, out i)) throw new IOException("GetFileInformationByHandle failed: " + Marshal.GetLastWin32Error());
            return i.serial.ToString("X8") + ":" + i.idxHi.ToString("X8") + i.idxLo.ToString("X8");
        }
    }
    public static void Link(string newName, string existing) {
        if (!CreateHardLink(newName, existing, IntPtr.Zero)) throw new IOException("CreateHardLink failed (" + Marshal.GetLastWin32Error() + "): " + newName);
    }
}
'@
}

# Files a copy keeps private on purpose (see make-test-copies.ps1 and docs/TESTING.md). Compared by size and date only.
function Test-ExpectedPrivate([string] $Rel) {
    $r = $Rel.ToLowerInvariant()
    if ($r -eq ($script:DataDir.ToLowerInvariant() + '\globalgamemanagers')) { return $true }
    if ($r -eq ($script:DataDir.ToLowerInvariant() + '\app.info')) { return $true }
    if ($r -eq ($script:DataDir.ToLowerInvariant() + '\boot.config')) { return $true }
    if (-not $r.Contains('\') -and $r -match '\.(ini|txt|json|cfg|log|xml)$') { return $true }
    return $false
}

function Show-Few([string] $Title, $Items) {
    $a = @($Items)
    if ($a.Count -eq 0) { return }
    Say ('  ' + $Title + ' (' + $a.Count + '):')
    foreach ($x in ($a | Select-Object -First $List)) { Say ('    ' + $x) }
    if ($a.Count -gt $List) { Say ('    ... and ' + ($a.Count - $List) + ' more') }
}

function Get-Stamp([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return 'missing' }
    $i = Get-Item -LiteralPath $Path
    $v = ''
    try { if ($i.VersionInfo -and $i.VersionInfo.FileVersion) { $v = ', v' + $i.VersionInfo.FileVersion.Trim() } } catch { }
    return ($i.Length.ToString() + ' bytes, ' + $i.LastWriteTime.ToString('yyyy-MM-dd HH:mm') + $v + ', id ' + [TpmFileId]::Id($Path))
}

# ---- Steam's record of the installed build (read only) --------------------------------------------------------------------
$acf = Join-Path (Split-Path -Parent (Split-Path -Parent $script:RealInstall)) ('appmanifest_' + $script:AppId + '.acf')
if (Test-Path -LiteralPath $acf) {
    $t = [System.IO.File]::ReadAllText($acf)
    $bid = if ($t -match '"buildid"\s+"(\d+)"') { $Matches[1] } else { '?' }
    $upd = if ($t -match '"LastUpdated"\s+"(\d+)"') { ([DateTimeOffset]::FromUnixTimeSeconds([int64]$Matches[1])).LocalDateTime.ToString('yyyy-MM-dd HH:mm') } else { '?' }
    $state = if ($t -match '"StateFlags"\s+"(\d+)"') { $Matches[1] } else { '?' }
    Say ('Steam: build ' + $bid + ', last updated ' + $upd + ', state flags ' + $state + ' (4 = fully installed)  [' + $acf + ']')
} else { Say ('NOTE: ' + $acf + ' not found; build id unknown.') }

$key = @($script:ExeName, 'GameAssembly.dll', 'UnityPlayer.dll', ($script:DataDir + '\il2cpp_data\Metadata\global-metadata.dat'), ($script:DataDir + '\globalgamemanagers'))
Say ''
Say ('Real install: ' + $script:RealInstall)
foreach ($k in $key) { Say ('  ' + $k.PadRight(48) + (Get-Stamp (Join-Path $script:RealInstall $k))) }

Say 'Reading the real install file list...'
$realFiles = @(Get-ChildItem -LiteralPath $script:RealInstall -Recurse -File -Force -ErrorAction Stop)
Say ('  ' + $realFiles.Count + ' files')
$realLen = $script:RealInstall.Length + 1

$stale = 0
foreach ($name in $Names) {
    $dir = Resolve-Copy $name $Root
    Say ''
    Say ('=== Copy ' + $name + ': ' + $dir)
    foreach ($k in $key) { Say ('  ' + $k.PadRight(48) + (Get-Stamp (Join-Path $dir $k))) }
    if ($Refresh -and (Get-CopyProcesses $dir).Count -gt 0) { Fail ('a game from ' + $dir + ' is running. Quit it first; nothing changed.') }

    $linked = 0; $privSame = 0
    $privDiff = New-Object System.Collections.Generic.List[string]
    $differ = New-Object System.Collections.Generic.List[string]
    $differRel = New-Object System.Collections.Generic.List[string]
    $copied = 0
    $missing = New-Object System.Collections.Generic.List[string]
    $relinkPatched = New-Object System.Collections.Generic.List[string]
    foreach ($f in $realFiles) {
        $rel = $f.FullName.Substring($realLen)
        $cp = Join-Path $dir $rel
        if (-not (Test-Path -LiteralPath $cp -PathType Leaf)) { $missing.Add($rel); continue }
        if ([TpmFileId]::Id($cp) -eq [TpmFileId]::Id($f.FullName)) { $linked++; continue }
        if (Test-ExpectedPrivate $rel) {
            # A patched file is compared through its .orig backup when there is one (the copy's own file is patched on purpose).
            $orig = $cp + '.orig'
            $ref = if (Test-Path -LiteralPath $orig) { $orig } else { $cp }
            $ri = Get-Item -LiteralPath $ref
            $patched = ($rel -ieq ($script:DataDir + '\globalgamemanagers')) -or ($rel -ieq ($script:DataDir + '\app.info'))
            if ($patched -and $ref -eq $orig) {
                $same = ($ri.Length -eq $f.Length) -and ((Get-FileHash -Algorithm SHA256 -LiteralPath $orig).Hash -eq (Get-FileHash -Algorithm SHA256 -LiteralPath $f.FullName).Hash)
                if ($same) { $privSame++ } else { $privDiff.Add($rel + '  (real ' + $f.Length + ' bytes ' + $f.LastWriteTime.ToString('yyyy-MM-dd HH:mm') + ', .orig ' + $ri.Length + ' bytes)'); $relinkPatched.Add($rel) }
            } elseif ($ri.LastWriteTime -lt $f.LastWriteTime.AddMinutes(-1)) {
                $privDiff.Add($rel + '  (real is newer: ' + $f.LastWriteTime.ToString('yyyy-MM-dd HH:mm') + ' vs copy ' + $ri.LastWriteTime.ToString('yyyy-MM-dd HH:mm') + ')')
                if ($patched -or ($rel -ieq ($script:DataDir + '\boot.config'))) { $relinkPatched.Add($rel) }
            } else { $privSame++ }
            continue
        }
        $ci = Get-Item -LiteralPath $cp
        # A separate file with the same size and date is a plain copy of the same build (Copy-Item keeps the date): not stale.
        if ($ci.Length -eq $f.Length -and [Math]::Abs(($ci.LastWriteTimeUtc - $f.LastWriteTimeUtc).TotalSeconds) -lt 2) { $copied++; continue }
        $differRel.Add($rel)
        $differ.Add($rel + '  (real ' + $f.Length + ' bytes ' + $f.LastWriteTime.ToString('yyyy-MM-dd HH:mm') + ', copy ' + $ci.Length + ' bytes ' + $ci.LastWriteTime.ToString('yyyy-MM-dd HH:mm') + ')')
    }
    Say ('  same file as the install: ' + $linked + '; separate copy with the same size and date: ' + $copied + '; expected private files that match: ' + $privSame)
    Show-Few 'DIFFERENT file (stale link or replaced)' $differ
    Show-Few 'MISSING in the copy' $missing
    Show-Few 'private file older than the install (check by hand; patched ones are re-linked by -Refresh)' $privDiff
    $isStale = ($differ.Count + $missing.Count + $relinkPatched.Count) -gt 0
    if (-not $isStale) { Say '  RESULT: the copy matches the installed build.'; continue }
    $stale++
    if (-not $Refresh) { Say ('  RESULT: STALE. The copy is not the installed build. To fix (owner''s go-ahead): check-copies.ps1 -Names ' + $name + ' -Refresh, then make-test-copies.ps1 -Names ' + $name); continue }

    # ---- -Refresh: replace the copy's names by new links to the real files ---------------------------------------------------
    $n = 0
    foreach ($rel in @(@($differRel) + @($missing) + @($relinkPatched))) {
        $cp = Join-Path $dir $rel
        $src = Join-Path $script:RealInstall $rel
        Assert-Writable $cp $Root
        $parent = Split-Path -Parent $cp
        if (-not (Test-Path -LiteralPath $parent)) { New-SafeDir $parent $Root }
        if (Test-Path -LiteralPath $cp) { Remove-Item -LiteralPath $cp -Force }      # drops only the copy's name
        [TpmFileId]::Link($cp, $src)
        if ([TpmFileId]::Id($cp) -ne [TpmFileId]::Id($src)) { Fail ('internal check failed: ' + $cp + ' is not linked to ' + $src) }
        $n++
    }
    foreach ($rel in $relinkPatched) {
        $orig = (Join-Path $dir $rel) + '.orig'
        if (Test-Path -LiteralPath $orig) { Assert-Writable $orig $Root; Remove-Item -LiteralPath $orig -Force }
    }
    Say ('  REFRESHED: re-linked ' + $n + ' file(s) to the installed build.')
    if ($relinkPatched.Count -gt 0) { Say ('  NEXT: run make-test-copies.ps1 -Names ' + $name + ' to patch ' + ($relinkPatched -join ', ') + ' again (until then the copy would use the real save folder: do not start it).') }
    else { Say ('  NEXT: run make-test-copies.ps1 -Names ' + $name + ' -DryRun to confirm the copy is still patched.') }
}

Say ''
if ($stale -eq 0) { Say 'All copies match the installed build.'; exit 0 }
if ($Refresh) { Say ('' + $stale + ' copy(ies) refreshed. Run make-test-copies.ps1 before starting them.') }
else { Say ('' + $stale + ' copy(ies) are stale. Nothing was changed.') }
exit 1
