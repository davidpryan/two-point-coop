<#
.SYNOPSIS
  Isolate the existing Two Point Museum test copies (D:\tpm-coop-test\A, B) from the real game's save folder.
.DESCRIPTION
  For each copy (it must already exist; this script does not create copies):
  - TPM_Data\globalgamemanagers: made private first (if it is a hard link, it is replaced by a private copy, so the real
    install is never written through), the original is kept as TPM_Data\globalgamemanagers.orig, then every
    <int32 16>"Two Point Museum" is replaced by "TPM-Coop-Test-<name>" padded with '_' to 16 bytes (A -> TPM-Coop-Test-A_).
    Unity's persistentDataPath then becomes LocalLow\Two Point Studios\TPM-Coop-Test-A_\ (saves, localpreferences.json,
    Player.log) and the PlayerPrefs registry key HKCU\Software\Two Point Studios\TPM-Coop-Test-A_. The company name is left alone.
    Refuses unless 1 or 2 occurrences are found (prints what it found).
  - steam_appid.txt = 2185060, and no single-instance= line in TPM_Data\boot.config (both idempotent, private files).
  Never writes to the real install. Refuses while a game from the copy is running. Running it again is safe: it patches
  from the .orig backup and reports "already patched" when nothing changes.
.PARAMETER Names   Copy folder names under -Root (1-2 letters or digits). Default A,B.
.PARAMETER DryRun  Print what would happen; change nothing.
.EXAMPLE
  .\make-test-copies.ps1 -DryRun
  .\make-test-copies.ps1
#>
param(
    [string[]] $Names = @('A', 'B'),
    [string] $Root = 'D:\tpm-coop-test',
    [switch] $DryRun
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'tpm-common.ps1')
$Root = Get-Full $Root
if ((Test-IsUnder $Root $script:RealInstall) -or (Test-IsUnder $script:RealInstall $Root)) { Fail 'Root and the real install must be separate folders.' }
Assert-Names $Names

function Get-Text([byte[]] $b) { return [System.Text.Encoding]::UTF8.GetString($b) }
function Test-SameBytes([byte[]] $a, [byte[]] $b) {
    if ($a.Length -ne $b.Length) { return $false }
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash($a)) -eq [BitConverter]::ToString($sha.ComputeHash($b))) } finally { $sha.Dispose() }
}

$realGgm = Join-Path $script:RealInstall ($script:DataDir + '\globalgamemanagers')
$realHash = $null
if (Test-Path -LiteralPath $realGgm) { $realHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $realGgm).Hash }
else { Say ('NOTE: ' + $realGgm + ' not found; skipping the real-install hash check.') }

$bad = 0
foreach ($name in $Names) {
    $dir = Resolve-Copy $name $Root
    $product = Get-CopyProductName $name
    Say ''
    Say ('=== Copy ' + $name + ': ' + $dir + '  ->  product name ' + $product + ', saves in LocalLow\' + $script:CompanyName + '\' + $product)
    if ((Get-CopyProcesses $dir).Count -gt 0) { Fail ('a game from ' + $dir + ' is running. Quit it (or stop-copies.ps1 if run-autotest started it) and run again.') }

    # ---- globalgamemanagers --------------------------------------------------------------------------------------------------
    $ggm = Join-Path $dir ($script:DataDir + '\globalgamemanagers')
    $orig = $ggm + '.orig'
    $links = Get-LinkCount $ggm
    Say ('  globalgamemanagers: ' + (Get-Item -LiteralPath $ggm).Length + ' bytes, ' + $links + ' link(s)' + $(if ($links -gt 1) { ' (a hard link: it will be made private before patching)' } else { ' (private)' }))
    $cur = [System.IO.File]::ReadAllBytes($ggm)
    $curHits = Find-LengthPrefixed $cur $script:ProductName
    $curOwn = Find-LengthPrefixed $cur $product
    $others = Find-CopyNames $cur
    Say ('  found "' + $script:ProductName + '" (length 16) at ' + $curHits.Count + ' place(s)' + $(if ($curHits.Count) { ': offsets ' + ($curHits -join ', ') } else { '' }) + '; "' + $product + '" at ' + $curOwn.Count)
    foreach ($o in $others) { Say ('  copy name already present: ' + $o) }

    $source = $null; $writeOrig = $false
    if ($curHits.Count -ge 1 -and $curHits.Count -le 2) {
        $source = $cur
        if (-not (Test-Path -LiteralPath $orig)) { $writeOrig = $true }
        else {
            $o = [System.IO.File]::ReadAllBytes($orig)
            if ($o.Length -ne $cur.Length -or -not (Test-SameBytes $o $cur)) { Say '  NOTE: globalgamemanagers.orig differs from the unpatched file; it will be replaced by the current one.'; $writeOrig = $true }
        }
    } elseif ($curHits.Count -eq 0) {
        if (Test-Path -LiteralPath $orig) {
            $o = [System.IO.File]::ReadAllBytes($orig)
            $oHits = Find-LengthPrefixed $o $script:ProductName
            if ($oHits.Count -lt 1 -or $oHits.Count -gt 2) { Say ('  globalgamemanagers.orig has ' + $oHits.Count + ' occurrence(s).'); Fail ('copy ' + $name + ': cannot patch, expected 1 or 2 occurrences of the product name (in the file or its .orig backup). Nothing changed.') }
            if ($o.Length -ne $cur.Length) { Fail ('copy ' + $name + ': globalgamemanagers.orig has another size than globalgamemanagers (' + $o.Length + ' vs ' + $cur.Length + '). Restore the copy from the real install by hand, then run again. Nothing changed.') }
            $source = $o
            Say ('  patching from globalgamemanagers.orig (' + $oHits.Count + ' occurrence(s))')
        } else {
            Fail ('copy ' + $name + ': "' + $script:ProductName + '" with length prefix 16 not found and no .orig backup (game build changed, or patched by something else). Nothing changed.')
        }
    } else {
        Fail ('copy ' + $name + ': found ' + $curHits.Count + ' occurrences of the product name (offsets ' + ($curHits -join ', ') + '); expected 1 or 2. Nothing changed: check the file by hand.')
    }

    $patched = [byte[]]$source.Clone()
    $newBytes = [System.Text.Encoding]::ASCII.GetBytes($product)
    if ($newBytes.Length -ne 16) { Fail 'internal: product name is not 16 bytes' }
    $srcHits = Find-LengthPrefixed $source $script:ProductName
    foreach ($off in $srcHits) { [Array]::Copy($newBytes, 0, $patched, $off + 4, 16) }
    if ($patched.Length -ne $source.Length) { Fail 'internal: length changed' }
    $same = ($patched.Length -eq $cur.Length) -and (Test-SameBytes $patched $cur)

    if ($same) { Say ('  already patched (' + $srcHits.Count + ' place(s)); nothing to write') }
    elseif ($DryRun) {
        Say ('  [dry run] would ' + $(if ($links -gt 1) { 'make globalgamemanagers private, ' } else { '' }) + $(if ($writeOrig) { 'save the original as globalgamemanagers.orig, ' } else { '' }) + 'replace ' + $srcHits.Count + ' occurrence(s) with "' + $product + '"')
    } else {
        Set-Private $ggm $Root
        if ($writeOrig) { Write-PrivateBytes $orig $cur $Root; Say ('  saved the original as ' + $orig) }
        Write-PrivateBytes $ggm $patched $Root
        $check = [System.IO.File]::ReadAllBytes($ggm)
        if ((Find-LengthPrefixed $check $product).Count -ne $srcHits.Count -or (Find-LengthPrefixed $check $script:ProductName).Count -ne 0) { Fail ('copy ' + $name + ': the patch did not verify. Restore from ' + $orig) }
        Say ('  patched ' + $srcHits.Count + ' place(s): product name is now ' + $product)
    }

    # ---- app.info: Unity reads the company and product name for Player.log's folder from here ------------------------------------
    # (line 1 company, line 2 product). Unpatched, every copy's Player.log went to the real "Two Point Museum" LocalLow folder
    # (seen on the PC, 2026-12-10). The original is kept as app.info.orig.
    $ai = Join-Path $dir ($script:DataDir + '\app.info')
    if (-not (Test-Path -LiteralPath $ai)) { Say '  WARNING: TPM_Data\app.info is missing; Player.log may go to the real folder.' }
    else {
        $aiLines = @(([System.IO.File]::ReadAllText($ai)) -split "`n")
        if ($aiLines.Count -lt 2) { Say '  WARNING: app.info has fewer than 2 lines; left alone.' }
        elseif ($aiLines[1].Trim() -eq $product) { Say ('  app.info product = ' + $product + ' (ok)') }
        elseif ($aiLines[1].Trim() -ne $script:ProductName) { Say ('  WARNING: app.info line 2 is "' + $aiLines[1].Trim() + '", expected "' + $script:ProductName + '"; left alone.') }
        elseif ($DryRun) { Say ('  [dry run] would set app.info line 2 to ' + $product + ' (original kept as app.info.orig)') }
        else {
            $aiOrig = $ai + '.orig'
            if (-not (Test-Path -LiteralPath $aiOrig)) { Write-PrivateBytes $aiOrig ([System.IO.File]::ReadAllBytes($ai)) $Root }
            Set-Private $ai $Root
            $aiLines[1] = $product
            Write-PrivateText $ai ($aiLines -join "`n") $Root
            Say ('  app.info product set to ' + $product + ' (original kept as app.info.orig)')
        }
    }

    # ---- steam_appid.txt -----------------------------------------------------------------------------------------------------
    $appidFile = Join-Path $dir 'steam_appid.txt'
    $have = $null
    if (Test-Path -LiteralPath $appidFile) { $have = ([System.IO.File]::ReadAllText($appidFile)).Trim() }
    if ($have -eq $script:AppId -and (Get-LinkCount $appidFile) -eq 1) { Say ('  steam_appid.txt = ' + $script:AppId + ' (ok)') }
    elseif ($DryRun) { Say ('  [dry run] would write steam_appid.txt = ' + $script:AppId + ' (now: ' + $(if ($null -eq $have) { 'missing' } else { $have }) + ')') }
    else { Write-PrivateText $appidFile $script:AppId $Root; Say ('  wrote steam_appid.txt = ' + $script:AppId) }

    # ---- boot.config: no single-instance= -------------------------------------------------------------------------------------
    $boot = Join-Path $dir ($script:DataDir + '\boot.config')
    if (-not (Test-Path -LiteralPath $boot)) { Say '  WARNING: TPM_Data\boot.config is missing (unexpected); not creating it.'; $bad++ }
    else {
        $text = Get-Text ([System.IO.File]::ReadAllBytes($boot))
        $lines = $text -split "`n"
        $keep = @($lines | Where-Object { $_ -notmatch '^\s*single-instance\s*=' })
        if ($keep.Count -eq $lines.Count) { Say '  boot.config has no single-instance= line (ok)' }
        elseif ($DryRun) { Say ('  [dry run] would remove ' + ($lines.Count - $keep.Count) + ' single-instance= line(s) from boot.config') }
        else {
            Set-Private $boot $Root
            Write-PrivateText $boot ($keep -join "`n") $Root
            Say '  removed single-instance= from boot.config'
        }
    }

    Say ('  copy saves/preferences folder: ' + (Get-CopySaveDir $name))
}

if ($realHash) {
    $now = (Get-FileHash -Algorithm SHA256 -LiteralPath $realGgm).Hash
    if ($now -ne $realHash) { Fail 'THE REAL INSTALL''S globalgamemanagers CHANGED. Stop and tell the owner.' }
    Say ''
    Say 'Real install globalgamemanagers unchanged (SHA-256 compared).'
}
Say ''
if ($DryRun) { Say 'Dry run finished; nothing was changed.' }
else { Say 'Done. The copies now keep their saves and settings in their own LocalLow folders (empty until first start: expect first-run screens).' }
if ($bad -gt 0) { exit 1 }
exit 0
