# Read-only snapshot of the real Two Point Museum install and save folder, to prove a test run left them untouched.
#   .\baseline.ps1 -Out D:\tpm-coop-test\owner-baseline.txt   (before)   then again to another file and diff (after)
# The first line holds the time it was made; compare from the second line on (run-autotest.ps1 does).
param([Parameter(Mandatory = $true)][string]$Out)
$real = 'D:\SteamLibrary\steamapps\common\Two Point Museum'
$save = Join-Path $env:USERPROFILE 'AppData\LocalLow\Two Point Studios\Two Point Museum'
$lines = @()
$lines += "# Baseline of real install (read-only)  generated $(Get-Date -Format o)"
$lines += "## Top folder"
Get-ChildItem $real -Force | Sort-Object Name | ForEach-Object {
  $lines += "{0}`t{1}`t{2:o}" -f $_.Name, ($(if ($_.PSIsContainer) {'<dir>'} else {$_.Length})), $_.LastWriteTimeUtc
}
$lines += "## TPM_Data top folder"
Get-ChildItem "$real\TPM_Data" -Force | Sort-Object Name | ForEach-Object {
  $lines += "{0}`t{1}`t{2:o}" -f $_.Name, ($(if ($_.PSIsContainer) {'<dir>'} else {$_.Length})), $_.LastWriteTimeUtc
}
$lines += "## Hashes"
foreach ($f in 'TPM.exe','UnityPlayer.dll','version.txt','TPM_Data\boot.config','TPM_Data\globalgamemanagers') {
  $lines += "{0}`t{1}" -f $f, (Get-FileHash "$real\$f" -Algorithm SHA256).Hash
}
$lines += "## Recursive file count / newest mtime under install"
$all = Get-ChildItem $real -Recurse -File -Force
$lines += "files=$($all.Count) bytes=$(($all | Measure-Object Length -Sum).Sum) newest=$((($all | Sort-Object LastWriteTimeUtc)[-1]).LastWriteTimeUtc.ToString('o'))"
$lines += "## Save folder: $save"
if (Test-Path $save) {
  $s = Get-ChildItem $save -Recurse -File -Force
  $lines += "exists files=$($s.Count) newest=$(if ($s) { (($s | Sort-Object LastWriteTimeUtc)[-1]).LastWriteTimeUtc.ToString('o') })"
  foreach ($f in ($s | Sort-Object FullName)) {
    $lines += "{0}`t{1}`t{2}" -f $f.FullName.Substring($save.Length + 1), $f.Length, (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
  }
} else { $lines += "does not exist" }
$reg = 'HKCU:\Software\Two Point Studios\Two Point Museum'
$lines += "## Registry (PlayerPrefs): $reg"
if (Test-Path $reg) {
  $props = (Get-ItemProperty -Path $reg).PSObject.Properties | Where-Object { $_.Name -notmatch '^PS(Path|ParentPath|ChildName|Drive|Provider)$' } | Sort-Object Name
  $text = ($props | ForEach-Object { $v = $_.Value; if ($v -is [byte[]]) { $v = [BitConverter]::ToString($v) }; $_.Name + '=' + [string]$v }) -join "`n"
  $sha = [System.Security.Cryptography.SHA256]::Create()
  $lines += "values=$(@($props).Count) sha256=$([BitConverter]::ToString($sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($text))) -replace '-','')"
} else { $lines += "does not exist" }
$lines | Set-Content -Path $Out -Encoding utf8
$lines
