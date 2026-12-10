# Make a BepInEx test copy of Two Point Campus. Never touches the real install or real saves.
# Not run yet: written in the cloud from the Museum steps (museum/README.md "Two copies on one PC"). Check each step on first use.
#
#   .\make-test-copy.ps1 -Source 'D:\SteamLibrary\steamapps\common\Two Point Campus' -Dest 'D:\tpc-coop-test\A'
#   then unzip BepInEx 6 IL2CPP (bleeding edge, win-x64) into the copy and run it once so BepInEx\interop is generated.
param(
  [Parameter(Mandatory = $true)][string]$Source,
  [Parameter(Mandatory = $true)][string]$Dest,
  [string]$AppId = '1649080'   # Two Point Campus on Steam (SteamDB)
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Source)) { throw "no game at $Source" }
if (Test-Path $Dest) { throw "$Dest exists; pick a new folder" }
$exe = Get-ChildItem $Source -Filter *.exe | Where-Object { $_.Name -notmatch 'UnityCrashHandler|Uninstall' } | Select-Object -First 1
if (-not $exe) { throw "no game exe in $Source" }
Write-Host "game exe: $($exe.Name)"
robocopy $Source $Dest /E /NFL /NDL /NJH /NJS | Out-Null
Set-Content -Path (Join-Path $Dest 'steam_appid.txt') -Value $AppId -Encoding ascii
$data = Get-ChildItem $Dest -Directory | Where-Object { $_.Name -like '*_Data' } | Select-Object -First 1
$boot = Join-Path $data.FullName 'boot.config'
if (Test-Path $boot) {
  $lines = Get-Content $boot | Where-Object { $_ -notmatch '^single-instance=' }
  Set-Content -Path $boot -Value $lines -Encoding ascii
  Write-Host "removed single-instance from $boot (lets two copies run at once)"
}
$meta = Join-Path $data.FullName 'il2cpp_data\Metadata\global-metadata.dat'
if (Test-Path $meta) { Write-Host "IL2CPP confirmed: $meta" } elseif (Test-Path (Join-Path $data.FullName 'Managed\Assembly-CSharp.dll')) { Write-Host "MONO build (Managed\Assembly-CSharp.dll): use the Hospital (UMM/Harmony) route instead, see campus/README.md" }
Write-Host "copy ready at $Dest. Next: BepInEx 6 IL2CPP into it, start once with Steam running, then build campus\src."
