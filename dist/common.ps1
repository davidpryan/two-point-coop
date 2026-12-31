# Shared helpers for the test-copy scripts. Dot-source it: . "$PSScriptRoot\common.ps1"
# Windows PowerShell 5.1 or later. ASCII only. Never writes outside the folders it is given.
Set-StrictMode -Version 2

$script:DefaultSource = 'F:\TPH'
$script:DefaultRoot   = 'F:\tph-coop-test'
$script:AppId         = '535930'
$script:CompanyName   = 'Two Point Studios'
$script:ProductName   = 'Two Point Hospital'
$script:BasePort      = 7777

if (-not ([System.Management.Automation.PSTypeName]'TpcNative').Type) {
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public static class TpcNative {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CreateHardLinkW(string newFile, string existingFile, IntPtr reserved);
    [StructLayout(LayoutKind.Sequential)]
    public struct FILETIME { public uint lo; public uint hi; }
    [StructLayout(LayoutKind.Sequential)]
    public struct BY_HANDLE_FILE_INFORMATION {
        public uint dwFileAttributes; public FILETIME ftCreationTime; public FILETIME ftLastAccessTime; public FILETIME ftLastWriteTime;
        public uint dwVolumeSerialNumber; public uint nFileSizeHigh; public uint nFileSizeLow; public uint nNumberOfLinks;
        public uint nFileIndexHigh; public uint nFileIndexLow;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);
    public static int LinkCount(string path) {
        using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
            BY_HANDLE_FILE_INFORMATION i;
            if (!GetFileInformationByHandle(fs.SafeFileHandle, out i)) throw new IOException("GetFileInformationByHandle failed: " + Marshal.GetLastWin32Error());
            return (int)i.nNumberOfLinks;
        }
    }
    public static int NewLink(string newFile, string existing) {
        return CreateHardLinkW(newFile, existing, IntPtr.Zero) ? 0 : Marshal.GetLastWin32Error();
    }
}
'@
}

function Say([string] $Text) { Write-Host $Text }
function Fail([string] $Text) { Write-Host ('ERROR: ' + $Text) -ForegroundColor Red; exit 1 }

function Get-Full([string] $Path) { return [System.IO.Path]::GetFullPath($Path).TrimEnd('\', '/') }

function Test-IsUnder([string] $Path, [string] $Folder) {
    $p = (Get-Full $Path).ToLowerInvariant(); $f = (Get-Full $Folder).ToLowerInvariant()
    return ($p -eq $f) -or $p.StartsWith($f + [System.IO.Path]::DirectorySeparatorChar)   # '\' on Windows; '/' lets -DryRun run in pwsh on Linux
}

# Every write goes through this: the target must be inside the test-copy root and never inside the real install.
function Assert-Writable([string] $Path, [string] $Root, [string] $Source) {
    if (Test-IsUnder $Path $Source) { Fail ('refusing to write inside the real install: ' + $Path) }
    if (-not (Test-IsUnder $Path $Root)) { Fail ('refusing to write outside the test-copy root ' + $Root + ': ' + $Path) }
}

function Get-LinkCount([string] $Path) { return [TpcNative]::LinkCount($Path) }

# Write a file that is private to the copy. Deletes any old link first, refuses links with more than one name.
function Write-PrivateBytes([string] $Path, [byte[]] $Bytes, [string] $Root, [string] $Source) {
    Assert-Writable $Path $Root $Source
    if (Test-Path -LiteralPath $Path) {
        # delete the name first so a hard link to the owner's file is never written through
        Remove-Item -LiteralPath $Path -Force
    }
    [System.IO.File]::WriteAllBytes($Path, $Bytes)
    if ((Get-LinkCount $Path) -ne 1) { Fail ('internal check failed: ' + $Path + ' is not a private file') }
}
function Write-PrivateText([string] $Path, [string] $Text, [string] $Root, [string] $Source) {
    Write-PrivateBytes $Path ((New-Object System.Text.UTF8Encoding($false)).GetBytes($Text)) $Root $Source
}

# A test copy is a folder inside the root that carries coop-test.flag. Anything else is refused.
function Resolve-Copy([string] $Copy, [string] $Root) {
    $path = $Copy
    if ($Copy -match '^[A-Za-z0-9_-]{1,8}$') { $path = Join-Path $Root $Copy }
    $path = Get-Full $path
    if (-not (Test-IsUnder $path $Root)) { Fail ($path + ' is not inside the test-copy root ' + $Root) }
    if (-not (Test-Path -LiteralPath $path)) { Fail ('test copy ' + $Copy + ' does not exist yet: run make-test-copies.ps1 -Names ' + $Copy + ' and install-umm.ps1 -Copy ' + $Copy) }
    if (-not (Test-Path -LiteralPath (Join-Path $path 'coop-test.flag'))) { Fail ($path + ' has no coop-test.flag: not a test copy made by make-test-copies.ps1') }
    return $path
}

function Get-CopyNames([string] $Root) {
    if (-not (Test-Path -LiteralPath $Root)) { return @() }
    return @(Get-ChildItem -LiteralPath $Root -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'coop-test.flag') } | Sort-Object Name | ForEach-Object { $_.Name })
}

# The product name for copy N: same length as 'Two Point Hospital' (18 chars), unique per copy.
function Get-CopyProductName([string] $Name) {
    $n = ('TPH-Coop-Test-' + $Name)
    if ($n.Length -gt 18) { Fail ('copy name ' + $Name + ' is too long (max 4 characters)') }
    return $n.PadRight(18, '_')
}

function Get-LocalLow { return (Join-Path $env:USERPROFILE 'AppData\LocalLow') }

# ---- low-memory profile (test copies only) -------------------------------------------------------------------------------------------
# Several copies of the game on one PC: see docs/TESTING.md "Fitting 3-4 copies in memory". Three parts, none of which touches F:\TPH:
#  1. coop-test.flag of the copy gets "lowmem=1" (and lowmem-fps / lowmem-texlimit): src/Mod/Testing/LowMemory.cs then sets the game's own
#     lowest quality settings when the game loads its preferences (the flag only exists in test copies).
#  2. command-line words the game itself reads (--force-very-low-quality, --force-vsync-off) and Unity's own options (small window,
#     fewer job worker threads).
#  3. a memory report per copy (working set and commit) while the run is going.
function Get-LowMemoryArgs([int] $JobWorkers = 2) {
    return @('--force-very-low-quality', '--force-vsync-off', '-job-worker-count', "$JobWorkers")
}

# Rewrites the lowmem lines of <copy>\coop-test.flag (a private file of the copy). -Off removes them. Other lines stay.
function Set-LowMemoryFlag([string] $CopyDir, [bool] $On, [int] $Fps, [int] $TexLimit, [string] $Root, [string] $Source) {
    $flag = Join-Path $CopyDir 'coop-test.flag'
    if (-not (Test-Path -LiteralPath $flag)) { Fail ($flag + ' is missing: not a test copy') }
    $keep = @(Get-Content -LiteralPath $flag | Where-Object { $_ -notmatch '^\s*lowmem' })
    if ($On) { $keep += @('lowmem=1', ('lowmem-fps=' + $Fps), ('lowmem-texlimit=' + $TexLimit)) }
    Write-PrivateText $flag (($keep -join "`r`n") + "`r`n") $Root $Source
}

# Rewrites the mute line of <copy>\coop-test.flag: "mute=1" sets every game volume to 0 in that copy (src/Mod/Testing/LowMemory.cs,
# test copies only). Test runs are muted unless -Sound is given.
function Set-MuteFlag([string] $CopyDir, [bool] $On, [string] $Root, [string] $Source) {
    $flag = Join-Path $CopyDir 'coop-test.flag'
    if (-not (Test-Path -LiteralPath $flag)) { Fail ($flag + ' is missing: not a test copy') }
    $keep = @(Get-Content -LiteralPath $flag | Where-Object { $_ -notmatch '^\s*mute\s*=' })
    if ($On) { $keep += @('mute=1') }
    Write-PrivateText $flag (($keep -join "`r`n") + "`r`n") $Root $Source
}

# Simulated network for a test copy: "netsim=<profile or numbers>" in its coop-test.flag (removed when $Spec is empty).
function Set-NetSimFlag([string] $CopyDir, [string] $Spec, [string] $Root, [string] $Source) {
    $flag = Join-Path $CopyDir 'coop-test.flag'
    if (-not (Test-Path -LiteralPath $flag)) { Fail ($flag + ' is missing: not a test copy') }
    $keep = @(Get-Content -LiteralPath $flag | Where-Object { $_ -notmatch '^\s*netsim\s*=' })
    if ($Spec) { $keep += @('netsim=' + $Spec) }
    Write-PrivateText $flag (($keep -join "`r`n") + "`r`n") $Root $Source
}

# One "key=value" line in a test copy's coop-test.flag: replaced, or removed when $Value is empty.
function Set-FlagLine([string] $CopyDir, [string] $Key, [string] $Value, [string] $Root, [string] $Source) {
    $flag = Join-Path $CopyDir 'coop-test.flag'
    if (-not (Test-Path -LiteralPath $flag)) { Fail ($flag + ' is missing: not a test copy') }
    $keep = @(Get-Content -LiteralPath $flag | Where-Object { $_ -notmatch ('^\s*' + [regex]::Escape($Key) + '\s*=') })
    if ($Value) { $keep += @($Key + '=' + $Value) }
    Write-PrivateText $flag (($keep -join "`r`n") + "`r`n") $Root $Source
}

# One memory sample of a process: working set (RAM in use) and private bytes (commit charge: what the page file must back), in MB.
function Get-ProcMemory($Proc) {
    try {
        $Proc.Refresh()
        return [pscustomobject]@{ WorkingMB = [math]::Round($Proc.WorkingSet64 / 1MB); CommitMB = [math]::Round($Proc.PrivateMemorySize64 / 1MB) }
    } catch { return $null }
}

# System totals in MB: physical free, and commit (virtual) used / limit. The commit limit is RAM + page file: with a fixed page file this is
# the number that decides how many copies fit.
function Get-SystemMemory {
    try {
        $os = Get-CimInstance Win32_OperatingSystem
        return [pscustomobject]@{
            FreePhysMB = [math]::Round($os.FreePhysicalMemory / 1KB)
            TotalPhysMB = [math]::Round($os.TotalVisibleMemorySize / 1KB)
            CommitLimitMB = [math]::Round($os.TotalVirtualMemorySize / 1KB)
            CommitFreeMB = [math]::Round($os.FreeVirtualMemory / 1KB)
        }
    } catch { return $null }
}
