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

function Get-Full([string] $Path) { return [System.IO.Path]::GetFullPath($Path).TrimEnd('\') }

function Test-IsUnder([string] $Path, [string] $Folder) {
    $p = (Get-Full $Path).ToLowerInvariant(); $f = (Get-Full $Folder).ToLowerInvariant()
    return ($p -eq $f) -or $p.StartsWith($f + '\')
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
