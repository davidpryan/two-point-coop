# Shared helpers for the Two Point Museum test-copy scripts. Dot-source it: . (Join-Path $PSScriptRoot 'tpm-common.ps1')
# Windows PowerShell 5.1 or later. ASCII only.
# Safety rules every script follows:
#  - never write inside the real install (D:\SteamLibrary\steamapps\common\Two Point Museum) or the real save folder
#    (LocalLow\Two Point Studios\Two Point Museum);
#  - write only under the test root (D:\tpm-coop-test) or a copy's own LocalLow product folder (LocalLow\Two Point Studios\TPM-Coop-Test-*);
#  - never write through a hard link or a folder link: a file with more than one name is replaced by a private copy first;
#  - never stop a process the scripts did not start (pids.json, checked by image path and start time).
Set-StrictMode -Version 2

$script:RealInstall = 'D:\SteamLibrary\steamapps\common\Two Point Museum'
$script:DefaultRoot = 'D:\tpm-coop-test'
$script:AppId       = '2185060'
$script:CompanyName = 'Two Point Studios'
$script:ProductName = 'Two Point Museum'           # 16 bytes; Unity stores it as <int32 16><16 bytes>
$script:CopyPrefix  = 'TPM-Coop-Test-'             # + copy name, padded with '_' to 16 bytes
$script:ExeName     = 'TPM.exe'
$script:DataDir     = 'TPM_Data'
$script:RunLog      = $null                        # when set, Say also appends to this file

if (-not ([System.Management.Automation.PSTypeName]'TpmNative').Type) {
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public static class TpmNative {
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
}
'@
}

function Say([string] $Text) {
    Write-Host $Text
    if ($script:RunLog) { try { [System.IO.File]::AppendAllText($script:RunLog, $Text + "`r`n") } catch { } }
}
# Exit code 2 = refused / precondition not met (nothing tested). Test failures use exit code 1 in the callers.
function Fail([string] $Text) { Write-Host ('ERROR: ' + $Text) -ForegroundColor Red; if ($script:RunLog) { try { [System.IO.File]::AppendAllText($script:RunLog, 'ERROR: ' + $Text + "`r`n") } catch { } }; exit 2 }

function Get-Full([string] $Path) { return [System.IO.Path]::GetFullPath($Path).TrimEnd('\') }

function Test-IsUnder([string] $Path, [string] $Folder) {
    $p = (Get-Full $Path).ToLowerInvariant(); $f = (Get-Full $Folder).ToLowerInvariant()
    return ($p -eq $f) -or $p.StartsWith($f + '\')
}

function Get-LocalLow { return (Join-Path $env:USERPROFILE 'AppData\LocalLow') }
function Get-RealSaveDir { return (Join-Path (Join-Path (Get-LocalLow) $script:CompanyName) $script:ProductName) }

# The product name for a copy: 'TPM-Coop-Test-' + name, padded with '_' to 16 characters (same length as 'Two Point Museum').
function Get-CopyProductName([string] $Name) {
    if ($Name -notmatch '^[A-Za-z0-9]{1,2}$') { Fail ('copy name ' + $Name + ' must be 1 or 2 letters or digits (the product name has room for 2)') }
    return ($script:CopyPrefix + $Name).PadRight(16, '_')
}
# The copy's own LocalLow folder (saves, localpreferences.json, Player.log) once globalgamemanagers is patched.
function Get-CopySaveDir([string] $Name) { return (Join-Path (Join-Path (Get-LocalLow) $script:CompanyName) (Get-CopyProductName $Name)) }

# Refuses when any existing part of the path, from $Stop down to $Path, is a folder link (junction/symlink) or the file is one.
function Assert-NoReparse([string] $Path, [string] $Stop) {
    $p = Get-Full $Path; $s = Get-Full $Stop
    while ($true) {
        if (Test-Path -LiteralPath $p) {
            $item = Get-Item -LiteralPath $p -Force
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { Fail ('refusing: ' + $p + ' is a link (junction or symlink); it could point at the real install') }
        }
        if ($p.ToLowerInvariant() -eq $s.ToLowerInvariant()) { break }
        $parent = Split-Path -Parent $p
        if (-not $parent -or $parent -eq $p) { break }
        $p = $parent
    }
}

# Every write goes through this. Allowed: under $Root, or under LocalLow\Two Point Studios\TPM-Coop-Test-*. Never the real install or save folder.
function Assert-Writable([string] $Path, [string] $Root) {
    $full = Get-Full $Path
    if (Test-IsUnder $full $script:RealInstall) { Fail ('refusing to write inside the real install: ' + $full) }
    if (Test-IsUnder $full (Get-RealSaveDir)) { Fail ('refusing to write inside the real save folder: ' + $full) }
    if (Test-IsUnder $full $Root) { Assert-NoReparse $full $Root; return }
    $company = Join-Path (Get-LocalLow) $script:CompanyName
    if (Test-IsUnder $full $company) {
        $rest = $full.Substring((Get-Full $company).Length).TrimStart('\')
        $top = $rest.Split('\')[0]
        if ($top -match ('^' + [regex]::Escape($script:CopyPrefix) + '[A-Za-z0-9]{1,2}_*$') -and $top.Length -eq 16) {
            Assert-NoReparse $full (Join-Path $company $top); return
        }
    }
    Fail ('refusing to write outside ' + $Root + ' and the copies'' own LocalLow folders: ' + $full)
}

function Get-LinkCount([string] $Path) { return [TpmNative]::LinkCount($Path) }

# If $Path exists and has more than one name (hard link, possibly to the real install), replace it by a private copy with the same bytes.
function Set-Private([string] $Path, [string] $Root) {
    Assert-Writable $Path $Root
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $n = Get-LinkCount $Path
    if ($n -le 1) { return }
    $bytes = [System.IO.File]::ReadAllBytes($Path)
    Remove-Item -LiteralPath $Path -Force          # drops only this name; the other link (e.g. the real install) keeps its data
    [System.IO.File]::WriteAllBytes($Path, $bytes)
    if ((Get-LinkCount $Path) -ne 1) { Fail ('internal check failed: ' + $Path + ' is still linked') }
    Say ('  made private (had ' + $n + ' links): ' + $Path)
}

# Writes a file that is private to the copy: the old name is deleted first so a hard link is never written through.
function Write-PrivateBytes([string] $Path, [byte[]] $Bytes, [string] $Root) {
    Assert-Writable $Path $Root
    $dir = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $dir)) { Assert-Writable $dir $Root; New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Force }
    [System.IO.File]::WriteAllBytes($Path, $Bytes)
    if ((Get-LinkCount $Path) -ne 1) { Fail ('internal check failed: ' + $Path + ' is not a private file') }
}
function Write-PrivateText([string] $Path, [string] $Text, [string] $Root) {
    Write-PrivateBytes $Path ((New-Object System.Text.UTF8Encoding($false)).GetBytes($Text)) $Root
}
function Copy-Private([string] $From, [string] $To, [string] $Root) {
    Write-PrivateBytes $To ([System.IO.File]::ReadAllBytes($From)) $Root
}
function New-SafeDir([string] $Path, [string] $Root) {
    Assert-Writable $Path $Root
    if (-not (Test-Path -LiteralPath $Path)) { New-Item -ItemType Directory -Force -Path $Path | Out-Null }
}

# A test copy is <Root>\<name> holding TPM.exe and TPM_Data\globalgamemanagers, not a link, never the real install.
function Resolve-Copy([string] $Name, [string] $Root) {
    [void](Get-CopyProductName $Name)               # validates the name
    $dir = Get-Full (Join-Path $Root $Name)
    if (Test-IsUnder $dir $script:RealInstall) { Fail ($dir + ' is inside the real install') }
    if (-not (Test-Path -LiteralPath $dir)) { Fail ('test copy ' + $dir + ' does not exist') }
    Assert-NoReparse $dir $Root
    Assert-NoReparse (Join-Path $dir $script:DataDir) $Root
    foreach ($f in @($script:ExeName, ($script:DataDir + '\globalgamemanagers'))) {
        if (-not (Test-Path -LiteralPath (Join-Path $dir $f))) { Fail ($dir + ' is not a Two Point Museum copy: ' + $f + ' is missing') }
    }
    return $dir
}

function Assert-Names([string[]] $Names) {
    if ($Names.Count -lt 1) { Fail '-Names is empty' }
    if (@($Names | ForEach-Object { $_.ToUpperInvariant() } | Select-Object -Unique).Count -ne $Names.Count) { Fail ('-Names has a duplicate (case is ignored): ' + ($Names -join ',')) }
    foreach ($n in $Names) { [void](Get-CopyProductName $n) }
}

# Occurrences of <int32 len><utf8 text> in a byte array (offsets of the length prefix).
function Find-LengthPrefixed([byte[]] $Data, [string] $Text) {
    $t = [System.Text.Encoding]::UTF8.GetBytes($Text)
    $pattern = [byte[]]([BitConverter]::GetBytes([int]$t.Length) + $t)
    $hits = New-Object System.Collections.Generic.List[int]
    $first = $pattern[0]; $len = $pattern.Length
    $i = [Array]::IndexOf($Data, $first, 0)
    while ($i -ge 0 -and $i -le $Data.Length - $len) {
        $ok = $true
        for ($j = 1; $j -lt $len; $j++) { if ($Data[$i + $j] -ne $pattern[$j]) { $ok = $false; break } }
        if ($ok) { $hits.Add($i) }
        $i = [Array]::IndexOf($Data, $first, $i + 1)
    }
    return ,$hits.ToArray()
}

# Any 16-byte length-prefixed string that starts with the copy prefix (finds copies patched for another name).
function Find-CopyNames([byte[]] $Data) {
    $found = @()
    $pre = [System.Text.Encoding]::ASCII.GetBytes($script:CopyPrefix)
    $len16 = [BitConverter]::GetBytes([int]16)
    $i = [Array]::IndexOf($Data, $pre[0], 4)
    while ($i -ge 4 -and $i -le $Data.Length - 16) {
        $ok = ($Data[$i - 4] -eq $len16[0] -and $Data[$i - 3] -eq 0 -and $Data[$i - 2] -eq 0 -and $Data[$i - 1] -eq 0)
        if ($ok) { for ($j = 1; $j -lt $pre.Length; $j++) { if ($Data[$i + $j] -ne $pre[$j]) { $ok = $false; break } } }
        if ($ok) { $found += ('offset ' + ($i - 4) + ': ' + [System.Text.Encoding]::ASCII.GetString($Data, $i, 16)) }
        $i = [Array]::IndexOf($Data, $pre[0], $i + 1)
    }
    return ,$found
}

# Is this copy isolated? True when its globalgamemanagers carries its own product name and not 'Two Point Museum'.
function Test-CopyPatched([string] $Dir, [string] $Name) {
    $bytes = [System.IO.File]::ReadAllBytes((Join-Path $Dir ($script:DataDir + '\globalgamemanagers')))
    $own = (Find-LengthPrefixed $bytes (Get-CopyProductName $Name)).Count
    $orig = (Find-LengthPrefixed $bytes $script:ProductName).Count
    return ($own -ge 1 -and $orig -eq 0)
}

# Lines of a file another process is writing (opened with sharing, so the game is never blocked).
function Read-SharedLines([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return ,@() }
    try {
        $fs = New-Object System.IO.FileStream($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, ([System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete))
        try { $sr = New-Object System.IO.StreamReader($fs); $text = $sr.ReadToEnd() } finally { $fs.Dispose() }
        return ,@($text -split "`r?`n" | Where-Object { $_ -ne '' })
    } catch { return ,@() }
}

# The last line of a log that matches $Pattern (case-sensitive), or $null.
function Get-Last([string] $Log, [string] $Pattern) {
    # Read-SharedLines returns its array as ONE object (return ,@(...)): assign it first, never pipe or @() it directly
    $all = Read-SharedLines $Log
    $l = @($all | Where-Object { $_ -cmatch $Pattern })
    if ($l.Count -eq 0) { return $null }
    return $l[$l.Count - 1]
}

# Bytes of a file another process may still hold open.
function Read-SharedBytes([string] $Path) {
    $fs = New-Object System.IO.FileStream($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, ([System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete))
    try { $ms = New-Object System.IO.MemoryStream; $fs.CopyTo($ms); return ,$ms.ToArray() } finally { $fs.Dispose() }
}

# Game processes (TPM.exe) whose image is inside $Dir.
function Get-CopyProcesses([string] $Dir) {
    return ,@(Get-Process -Name 'TPM' -ErrorAction SilentlyContinue | Where-Object { $p = $null; try { $p = $_.Path } catch { }; $p -and (Test-IsUnder $p $Dir) })
}

# Process from a pids.json record, only if pid, image path and start time all match. Returns $null otherwise.
function Get-RecordedProcess($Record, [string] $Root) {
    $p = Get-Process -Id ([int]$Record.pid) -ErrorAction SilentlyContinue
    if (-not $p) { return $null }
    try {
        $path = $p.Path
        if (-not $path -or -not (Test-IsUnder $path $Root)) { return $null }
        if ((Get-Full $path).ToLowerInvariant() -ne (Get-Full ([string]$Record.exe)).ToLowerInvariant()) { return $null }
        # PowerShell 7's ConvertFrom-Json turns the ISO string into a DateTime; 5.1 leaves a string.
        $st = $(if ($Record.started -is [datetime]) { $Record.started } else { [datetime]::Parse([string]$Record.started, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind) })
        if ([math]::Abs(($p.StartTime.ToUniversalTime() - $st.ToUniversalTime()).TotalSeconds) -ge 2) { return $null }
        return $p
    } catch { return $null }
}
