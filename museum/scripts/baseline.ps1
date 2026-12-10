# Read-only snapshot of the real Two Point Museum install and save folder, to prove a test run left them untouched.
#   .\baseline.ps1 -Out D:\tpm-coop-test\owner-baseline.txt   (before)   then again to another file and diff (after)
param([string]$Out)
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
} else { $lines += "does not exist" }
$lines | Set-Content -Path $Out -Encoding utf8
$lines
