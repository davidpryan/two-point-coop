<#
  Tests the double-click installer and uninstaller of both Windows zips against pretend Steam libraries with pretend games.
    tests/windows/install-test.ps1 -Hospital <TwoPointCoop-X-Windows.zip> -Museum <TwoPointMuseumCoop-X-Windows.zip> [-RealUmm <zip>]
  On Windows it starts the .cmd files, so it covers cmd.exe and Windows PowerShell 5.1. Elsewhere (PowerShell 7) it starts
  setup.ps1 directly. Never needs a real game, and never looks at a real Steam unless CI is set (then it writes a pretend registry entry).
#>
param([Parameter(Mandatory)] [string] $Hospital, [Parameter(Mandatory)] [string] $Museum, [string] $RealUmm = '')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression; Add-Type -AssemblyName System.IO.Compression.FileSystem
$Win = [System.IO.Path]::DirectorySeparatorChar -eq '\'
$T = Join-Path ([System.IO.Path]::GetTempPath()) ('coop install (test) ' + [guid]::NewGuid().ToString('N').Substring(0, 6))
[void](New-Item -ItemType Directory -Path $T); $T = [System.IO.Path]::GetFullPath($T)
$env:COOP_NO_PAUSE = '1'
$script:fails = 0; $script:Out = ''; $script:Code = 0
$Utf8 = New-Object System.Text.UTF8Encoding($false)

function Ok([string] $Name, [bool] $Cond) {
    if ($Cond) { Write-Host ('ok   ' + $Name) } else { Write-Host ('FAIL ' + $Name) -ForegroundColor Red; Write-Host ('     exit ' + $Code + "`n" + $Out); $script:fails++ }
}
function P([string] $Base, [string] $Rel) { return [System.IO.Path]::Combine($Base, $Rel.Replace('/', [System.IO.Path]::DirectorySeparatorChar)) }
function Put([string] $Path, $Data) {
    [void](New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path))
    if ($Data -is [byte[]]) { [System.IO.File]::WriteAllBytes($Path, $Data) } else { [System.IO.File]::WriteAllText($Path, [string]$Data, $Utf8) }
}
function Text([string] $Path) { if (Test-Path -LiteralPath $Path) { return [System.IO.File]::ReadAllText($Path) } else { return $null } }
function Has([string] $Base, [string] $Rel) { return (Test-Path -LiteralPath (P $Base $Rel)) }
function Pe([int] $Machine, [string] $Tail = '') {
    $b = New-Object byte[] 4096; $b[0] = 0x4D; $b[1] = 0x5A; $b[0x3C] = 0x80; $b[0x80] = 0x50; $b[0x81] = 0x45
    $b[0x84] = $Machine -band 0xFF; $b[0x85] = $Machine -shr 8
    $t = [System.Text.Encoding]::ASCII.GetBytes($Tail); [Array]::Copy($t, 0, $b, 0x200, $t.Length); return ,$b
}
function Make-Zip([string] $Path, $Files) {
    [void](New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path))
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path }
    $z = [System.IO.Compression.ZipFile]::Open($Path, 'Create')
    foreach ($k in $Files.Keys) { $b = $Files[$k]; if ($b -isnot [byte[]]) { $b = $Utf8.GetBytes([string]$b) }; $s = $z.CreateEntry($k).Open(); $s.Write($b, 0, $b.Length); $s.Dispose() }
    $z.Dispose()
}
# Every file under a folder with its content, to prove that nothing changed.
function Snap([string] $Dir) {
    return (@(Get-ChildItem -LiteralPath $Dir -Recurse -File -Force | Sort-Object FullName | ForEach-Object { $_.FullName + '=' + (Get-FileHash -LiteralPath $_.FullName).Hash }) -join "`n")
}
# Unpacks a zip the way Explorer does with a download (every file marked as coming from the internet), and gives it a version.
function Unpack([string] $Zip, [string] $Name, [string] $Ver) {
    $d = Join-Path $T $Name; [System.IO.Compression.ZipFile]::ExtractToDirectory($Zip, $d)
    if (Has $d 'TwoPointCoop') { $p = P $d 'TwoPointCoop'; Put (P $p 'TwoPointCoop.dll') ('mod ' + $Ver); Put (P $p 'Info.json') ('{ "Id": "TwoPointCoop", "Version": "' + $Ver + '" }') }
    else { $p = $d; Put (P $p 'BepInEx/plugins/TpmCoop/TpmCoop.dll') ('mod ' + $Ver); Put (P $p 'BepInEx/patchers/TpmCoopPreloadFix.dll') 'fix' }
    Put (P $p 'installer/version.txt') $Ver
    if ($Win) { foreach ($f in @(Get-ChildItem -LiteralPath $p -Recurse -File)) { Set-Content -LiteralPath $f.FullName -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3" } }
    return $p
}
function Quote([string] $S) { return '"' + $S + '"' }
function Run([string] $Pkg, [string] $Action, [string[]] $Answers, [string[]] $More) {
    $a = (@($More | ForEach-Object { if ($_ -like '-*') { $_ } else { Quote $_ } }) -join ' ') + ' -NoBrowser'
    if (($More -notcontains '-Downloads')) { $a += ' -Downloads ' + (Quote (Join-Path $T 'Downloads')) }
    $i = New-Object System.Diagnostics.ProcessStartInfo
    # call: without it cmd.exe reports 0 for a batch file that ends with exit /b inside a block.
    if ($Win) { $i.FileName = $env:ComSpec; $i.Arguments = '/d /s /c "call ' + (Quote (Join-Path $Pkg ($Action + ' Two Point Co-op.cmd'))) + ' ' + $a + ' 2>&1"' }
    else { $i.FileName = (Get-Process -Id $PID).Path; $i.Arguments = '-NoProfile -File ' + (Quote (P $Pkg 'installer/setup.ps1')) + ' -Action ' + $Action + ' ' + $a }
    $i.UseShellExecute = $false; $i.RedirectStandardInput = $true; $i.RedirectStandardOutput = $true; $i.WorkingDirectory = $T
    $p = [System.Diagnostics.Process]::Start($i)
    foreach ($l in $Answers) { $p.StandardInput.WriteLine($l) }
    $p.StandardInput.Close()
    $script:Out = $p.StandardOutput.ReadToEnd(); $p.WaitForExit(); $script:Code = $p.ExitCode
}
function Said([string] $Pattern) { return $Out -match $Pattern }
function New-Hospital([string] $Dir) {
    Put (P $Dir 'TPH.exe') (Pe 0x8664); Put (P $Dir 'TPH_Data/Managed/Assembly-CSharp.dll') 'game'; Put (P $Dir 'TPH_Data/Managed/UnityEngine.UIModule.dll') 'game'
}
function Link([string] $Path, [string] $Target) {
    if ($Win) { [void](New-Item -ItemType Junction -Path $Path -Target $Target) } else { [void](New-Item -ItemType SymbolicLink -Path $Path -Target $Target) }
}

try {
    # ---- the pretend computer: Steam with three libraries, the games in the last one, a test copy that must never be picked
    $Steam = Join-Path $T 'Steam'; $LibB = Join-Path $T 'Disk B'; $LibC = Join-Path $T 'Disk C & more!'; $Dl = Join-Path $T 'Downloads'
    [void](New-Item -ItemType Directory -Path $Dl)
    $vdf = "`"libraryfolders`"`n{`n"
    $n = 0; foreach ($l in @($Steam, 'Q:\Unplugged Library', $LibB, $LibC)) { $vdf += "`t`"$n`"`n`t{`n`t`t`"path`"`t`t`"" + $l.Replace('\', '\\') + "`"`n`t`t`"apps`"`n`t`t{`n`t`t`t`"535930`"`t`t`"123456`"`n`t`t}`n`t}`n"; $n++ }
    Put (P $Steam 'steamapps/libraryfolders.vdf') ($vdf + "}`n")
    [void](New-Item -ItemType Directory -Path (P $LibB 'steamapps'))
    $H = P $LibC 'steamapps/common/Two Point Hospital'; New-Hospital $H
    Put (P $LibC 'steamapps/appmanifest_535930.acf') "`"AppState`"`n{`n`t`"appid`"`t`t`"535930`"`n`t`"installdir`"`t`t`"Two Point Hospital`"`n}`n"
    $Copy = P $LibB 'steamapps/common/Two Point Hospital'; New-Hospital $Copy; Put (P $Copy 'coop-test.flag') ''
    $S = @('-SteamPath', $Steam)
    $UmmFiles = [ordered]@{ 'UnityModManagerInstaller/Harmony/2.2/0Harmony.dll' = 'old harmony'; 'UnityModManagerInstaller/UnityModManager.dll' = 'umm'; 'UnityModManagerInstaller/0Harmony.dll' = 'harmony'
        'UnityModManagerInstaller/dnlib.dll' = 'dnlib'; 'UnityModManagerInstaller/UnityModManager.xml' = 'xml'; 'UnityModManagerInstaller/Harmony/1.2/0Harmony12.dll' = 'h12'
        'UnityModManagerInstaller/winhttp_x64.dll' = (Pe 0x8664 'umm'); 'UnityModManagerInstaller/winhttp_x86.dll' = (Pe 0x14c); 'UnityModManagerInstaller/UnityModManager.exe' = 'exe' }
    $old = Unpack $Hospital 'dl old' '0.9.0'; $new = Unpack $Hospital 'dl new' '0.10.0'
    $Clean = Snap $H; $CopyClean = Snap $Copy
    $Umm = 'TPH_Data/Managed/UnityModManager'; $Mod = 'Mods/TwoPointCoop'

    Write-Host '== Hospital: the loader is missing'
    Run $old Install @() ($S + '-Yes'); Ok 'no loader zip: says where to get it' ($Code -eq 2 -and (Said 'github\.com/newman55') -and (Said 'still missing'))
    Ok 'and changes nothing' ((Snap $H) -eq $Clean)
    Run $old Install @('n') $S; Ok 'N stops' ($Code -eq 3 -and (Said 'Nothing was changed') -and (Snap $H) -eq $Clean)
    Make-Zip (P $Dl 'UnityModManager-wrong.zip') @{ 'readme.txt' = 'hello' }
    Put (P $Dl 'UnityModManager-half.zip') 'PK not finished'
    Run $old Install @('') $S; Ok 'wrong and unfinished zips: says what is wrong with each' ($Code -eq 2 -and (Said 'wrong\.zip: it does not hold UnityModManager\.dll') -and (Said 'half\.zip: the zip is damaged or its download has not finished') -and (Snap $H) -eq $Clean)
    $elsewhere = P $T 'elsewhere/umm.zip'; Make-Zip $elsewhere $UmmFiles
    Make-Zip (P $T 'elsewhere/slip.zip') @{ 'x/UnityModManager.dll' = 'a'; '../../evil.dll' = 'b' }
    Run $old Install @('', (P $T 'elsewhere/slip.zip'), 'n') $S; Ok 'a zip with paths out of the folder is refused' ($Code -eq 3 -and (Said 'unexpected path') -and (Snap $H) -eq $Clean)

    Write-Host '== Hospital: first install'
    if ($Win -and $env:CI) {
        [void](New-Item -Path 'HKCU:\Software\Valve\Steam' -Force); Set-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -Name SteamPath -Value $Steam.Replace('\', '/').ToLowerInvariant()
        Run $old Install @('n') @(); Ok 'finds Steam in the registry' ($Code -eq 3 -and (Said ([regex]::Escape('common\Two Point Hospital'))))
    }
    Make-Zip (P $Dl 'UnityModManagerInstaller (1).zip') $UmmFiles
    if ($Win) { Set-Content -LiteralPath (P $Dl 'UnityModManagerInstaller (1).zip') -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3" }
    Run $old Install @('') $S
    Ok 'installs' ($Code -eq 0 -and (Said 'Installed the co-op mod 0\.9\.0'))
    # Windows PowerShell does not print the question when its input is not a keyboard. One answer was given, and a second question would find none and stop.
    Ok 'asks exactly once' ($Code -eq 0 -and ($Win -or ([regex]::Matches($Out, 'Continue\?')).Count -eq 1))
    Ok 'found the game in the third library, not the test copy' ((Said ([regex]::Escape('Game folder: ' + $H))) -and (Snap $Copy) -eq $CopyClean)
    Ok 'mod files' ((Text (P $H "$Mod/TwoPointCoop.dll")) -eq 'mod 0.9.0' -and (Has $H "$Mod/Info.json") -and (Has $H 'coop.cfg'))
    Ok 'Unity Mod Manager, with the Harmony next to it' ((Text (P $H "$Umm/UnityModManager.dll")) -eq 'umm' -and (Text (P $H "$Umm/0Harmony.dll")) -eq 'harmony' -and (Has $H "$Umm/0Harmony12.dll") -and (Text (P $H "$Umm/Config.xml")) -match 'TH20\.Bootstrapper\.Awake:Before')
    Ok 'its starter' ([System.Text.Encoding]::ASCII.GetString([System.IO.File]::ReadAllBytes((P $H 'winhttp.dll'))).Contains('umm') -and (Text (P $H 'doorstop_config.ini')) -match 'target_assembly = .*UnityModManager\.dll')
    if ($Win) { Ok 'no installed file is marked as downloaded' (@(Get-ChildItem -LiteralPath $H -Recurse -File | Where-Object { Get-Item -LiteralPath $_.FullName -Stream Zone.Identifier -ErrorAction SilentlyContinue }).Count -eq 0) }

    Write-Host '== Hospital: update'
    Put (P $H 'coop.cfg') 'name=Ann'; Put (P $H "$Mod/probe.log") 'log'
    Run $new Install @('') $S; Ok 'says old and new version' ($Code -eq 0 -and (Said 'from 0\.9\.0 to 0\.10\.0'))
    Ok 'new mod, same settings' ((Text (P $H "$Mod/TwoPointCoop.dll")) -eq 'mod 0.10.0' -and (Text (P $H 'coop.cfg')) -eq 'name=Ann')
    Run $new Install @('') $S; Ok 'again: says so' ($Code -eq 0 -and (Said '0\.10\.0 again'))
    Run (P $H $Mod) Install @('') @(); Ok 'the installed copy of the installer works too' ($Code -eq 0 -and (Said '0\.10\.0 again'))
    Remove-Item -LiteralPath (P $H 'winhttp.dll'); Run $new Install @('') $S; Ok 'puts back a missing starter' ($Code -eq 0 -and (Said 'only partly there') -and (Has $H 'winhttp.dll'))

    Write-Host '== Hospital: the game runs'
    if ($Win) { $exe = P $H 'TPH.exe'; $keep = [System.IO.File]::ReadAllBytes($exe); Remove-Item -LiteralPath $exe; $src = Join-Path $T 'sleeper.exe'; Add-Type -TypeDefinition 'public class Sleeper { public static void Main() { System.Threading.Thread.Sleep(60000); } }' -OutputAssembly $src -OutputType ConsoleApplication; Copy-Item -LiteralPath $src -Destination $exe; $game = Start-Process -FilePath $exe -PassThru -WindowStyle Hidden }
    else { $exe = P $H 'run/TPH'; [void](New-Item -ItemType Directory (P $H 'run')); Copy-Item (Get-Command sleep).Source $exe; $game = Start-Process -FilePath $exe -ArgumentList '60' -PassThru }
    Start-Sleep 1; Ok 'the pretend game runs' (-not $game.HasExited); $before = Snap $H
    Run $old Install @('') $S; Ok 'install refuses' ($Code -eq 2 -and (Said 'is running') -and (Snap $H) -eq $before)
    Run $old Uninstall @('') $S; Ok 'uninstall refuses' ($Code -eq 2 -and (Said 'is running') -and (Snap $H) -eq $before)
    Stop-Process -InputObject $game -Force; $game.WaitForExit()
    if ($Win) { Start-Sleep 1; Put $exe $keep } else { Remove-Item -Recurse -Force (P $H 'run') }

    Write-Host '== Hospital: uninstall'
    Put (P $H 'Mods/OtherMod/Info.json') '{}'
    Run $new Uninstall @('n') $S; Ok 'N stops' ($Code -eq 3 -and (Has $H "$Mod/TwoPointCoop.dll"))
    Run $new Uninstall @('') $S; Ok 'another mod: keeps Unity Mod Manager' ($Code -eq 0 -and (Said 'other mods: OtherMod') -and -not (Has $H "$Mod/TwoPointCoop.dll") -and (Has $H 'winhttp.dll') -and (Has $H "$Umm/UnityModManager.dll"))
    Ok 'keeps settings, logs and the other mod' ((Text (P $H 'coop.cfg')) -eq 'name=Ann' -and (Has $H "$Mod/probe.log") -and (Has $H 'Mods/OtherMod/Info.json'))
    Remove-Item -Recurse -LiteralPath (P $H 'Mods/OtherMod'); Remove-Item -LiteralPath (P $H "$Mod/probe.log")
    Run $new Install @('') $S; Put (P $H "$Mod/TwoPointCoop.dll") 'updated by hand'; $before = Snap $H
    Run $new Uninstall @('') $S; Ok 'the mod was updated another way: removes nothing and says what to do' ($Code -eq 2 -and (Said 'updated in another way') -and (Snap $H) -eq $before)
    Run $new Install @('') $S; Put (P $H "$Umm/UnityModManager.xml") 'changed by someone'
    # From the installed copy, which removes itself while it runs.
    Run (P $H $Mod) Uninstall @('') @()
    Ok 'removes everything it put there' ($Code -eq 0 -and -not (Has $H 'Mods') -and -not (Has $H 'winhttp.dll') -and -not (Has $H 'doorstop_config.ini') -and -not (Has $H 'two-point-coop-installed.txt'))
    Ok 'no leftover error from cmd' (-not (Said 'batch file cannot be found|cannot find the path'))
    Ok 'except a file changed since' ((Said 'UnityModManager\.xml, which was changed') -and @(Get-ChildItem -LiteralPath (P $H $Umm)).Count -eq 1)
    Remove-Item -Recurse -LiteralPath (P $H $Umm); Remove-Item -LiteralPath (P $H 'coop.cfg'); Ok 'the game is as it was' ((Snap $H) -eq $Clean)
    Run $new Uninstall @('') $S; Ok 'nothing installed: says so' ($Code -eq 0 -and (Said 'not installed'))

    Write-Host '== Hospital: things that must not be written over or through'
    Put (P $H 'winhttp.dll') (Pe 0x8664 'other loader'); $before = Snap $H
    Run $new Install @('') $S; Ok 'a foreign winhttp.dll is refused' ($Code -eq 2 -and (Said 'Another mod loader') -and (Snap $H) -eq $before)
    Remove-Item -LiteralPath (P $H 'winhttp.dll')
    $far = Join-Path $T 'outside'; [void](New-Item -ItemType Directory -Path $far); Link (P $H 'Mods') $far
    Run $new Install @('') $S; Ok 'a linked Mods folder is refused' ($Code -eq 2 -and (Said 'through a link') -and @(Get-ChildItem -LiteralPath $far -Force).Count -eq 0)
    if ($Win) { [System.IO.Directory]::Delete((P $H 'Mods')) } else { Remove-Item -LiteralPath (P $H 'Mods') -Force }
    Ok 'before anything is written' ((Snap $H) -eq $Clean)
    Run $new Install @('') @('-GameDir', $Copy); Ok 'a test copy is refused even when named' ($Code -eq 2 -and (Said 'test copy') -and (Snap $Copy) -eq $CopyClean)

    Write-Host '== Hospital: finding the game'
    $no = Join-Path $T 'No Steam'; [void](New-Item -ItemType Directory -Path $no)
    Run $new Install @((Quote $no), (Quote (P $H 'TPH.exe')), 'n') @('-SteamPath', $no); Ok 'asks, says when it is wrong, and takes a dragged TPH.exe' ($Code -eq 3 -and (Said 'is not in') -and (Said ([regex]::Escape('Game folder: ' + $H))))
    Run $new Install @() @('-SteamPath', $no); Ok 'no answer stops' ($Code -eq 3)
    if ($Win) { $o = "`"LibraryFolders`"`n{`n`t`"1`"`t`t`"" + $LibC.Replace('\', '\\') + "`"`n}`n"; Put (P $no 'steamapps/libraryfolders.vdf') $o; Run $new Install @('n') @('-SteamPath', $no); Ok 'reads the older Steam library list' ((Said ([regex]::Escape('Game folder: ' + $H)))) }
    New-Hospital (P $Steam 'steamapps/common/Two Point Hospital')
    Run $new Install @('2', 'n') $S; Ok 'two installs: asks which' ($Code -eq 3 -and (Said 'more than one') -and (Said ([regex]::Escape('Game folder: ' + $H))))
    Remove-Item -Recurse -LiteralPath (P $Steam 'steamapps/common')

    Write-Host '== Hospital: put there by hand or by Unity Mod Manager'
    # What "Install Mod" does with this zip: every entry goes to Mods\<path in the zip>, replacing the first folder's name when updating.
    $z = [System.IO.Compression.ZipFile]::OpenRead($Hospital)
    Ok 'every file in the zip is inside TwoPointCoop/' (@($z.Entries | Where-Object { -not $_.FullName.StartsWith('TwoPointCoop/') }).Count -eq 0)
    Ok 'one Info.json, right in that folder' ((@($z.Entries | Where-Object { $_.Name -ieq 'Info.json' }).FullName -join ',') -eq 'TwoPointCoop/Info.json'); $z.Dispose()
    Copy-Item -Recurse -LiteralPath $new -Destination (P $H $Mod); Put (P $H "$Umm/UnityModManager.dll") 'umm'; Put (P $H 'winhttp.dll') (Pe 0x8664); Put (P $H 'doorstop_config.ini') "[General]`r`ntarget_assembly = TPH_Data\Managed\UnityModManager\UnityModManager.dll"
    Run $old Install @('n') $S; Ok 'sees the version and keeps the loader' ((Said 'from 0\.10\.0 to 0\.9\.0') -and (Said 'keep the mod loader'))
    Run $new Uninstall @('') $S; Ok 'uninstall removes the same files and leaves the loader' ($Code -eq 0 -and -not (Has $H 'Mods') -and (Has $H 'winhttp.dll') -and (Said 'did not add'))
    Put (P $H "$Mod/TwoPointCoop.dll") 'somebody else''s build'; Run $new Uninstall @('') $S; Ok 'uninstall leaves an unknown build alone' ($Code -eq 2 -and (Said 'by hand') -and (Has $H "$Mod/TwoPointCoop.dll"))
    Remove-Item -Recurse -LiteralPath (P $H 'Mods'); Remove-Item -Recurse -LiteralPath (P $H $Umm); Remove-Item -LiteralPath (P $H 'winhttp.dll'); Remove-Item -LiteralPath (P $H 'doorstop_config.ini')

    Write-Host '== Hospital: the script with its own parameters'
    $ps = $(if ($Win) { 'powershell.exe' } else { (Get-Process -Id $PID).Path })
    $repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot); $script1 = P $repo 'tools/windows/install-player.ps1'
    $Out = (& $ps -NoProfile -ExecutionPolicy Bypass -File $script1 -GameDir $H -ModZip $Hospital -UmmZip $elsewhere -DryRun | Out-String); $Code = $LASTEXITCODE
    Ok 'dry run lists files and writes none' ($Code -eq 0 -and (Said 'would write .*winhttp\.dll') -and (Said 'would write .*TwoPointCoop\.dll') -and (Snap $H) -eq $Clean)
    $Out = (& $ps -NoProfile -ExecutionPolicy Bypass -File $script1 -GameDir $H -ModZip $Hospital | Out-String); $Code = $LASTEXITCODE
    Ok 'needs a loader' ($Code -eq 1 -and (Snap $H) -eq $Clean)
    $dir = Join-Path $T 'umm dir'; [System.IO.Compression.ZipFile]::ExtractToDirectory($elsewhere, $dir)
    $Out = (& $ps -NoProfile -ExecutionPolicy Bypass -File $script1 -GameDir $H -ModZip $Hospital -UmmDir $dir | Out-String); $Code = $LASTEXITCODE
    Ok '-ModZip and -UmmDir' ($Code -eq 0 -and (Has $H "$Mod/TwoPointCoop.dll") -and (Text (P $H "$Umm/0Harmony.dll")) -eq 'harmony')
    Run $new Uninstall @('') $S; Remove-Item -LiteralPath (P $H 'coop.cfg'); Ok 'the uninstaller knows that install too' ($Code -eq 0 -and (Snap $H) -eq $Clean)
    if ($RealUmm) {
        Remove-Item (P $Dl '*.zip'); Copy-Item -LiteralPath $RealUmm -Destination (P $Dl 'UnityModManagerInstaller.zip')
        Run $new Install @('') $S; Ok 'the real Unity Mod Manager download' ($Code -eq 0 -and (Get-Item -LiteralPath (P $H "$Umm/UnityModManager.dll")).Length -gt 100000)
        Run $new Uninstall @('') $S; Remove-Item -LiteralPath (P $H 'coop.cfg'); Ok 'and out again' ($Code -eq 0 -and (Snap $H) -eq $Clean)
    }
    # A folder name that the loader's settings file cannot hold as it is.
    $odd = P $T ('Spiele ' + [char]0xFC + '/Two Point Hospital'); New-Hospital $odd
    Run $new Install @('') @('-GameDir', $odd, '-LoaderZip', $elsewhere); Ok 'a game folder with other letters in its name' ($Code -eq 0 -and (Text (P $odd 'doorstop_config.ini')) -match 'target_assembly = TPH_Data')

    Write-Host '== Museum'
    $M = P $LibB 'steamapps/common/Two Point Museum'; Put (P $M 'TPM.exe') (Pe 0x8664); Put (P $M 'GameAssembly.dll') 'game'
    $mold = Unpack $Museum 'museum old' '0.0.9'; $mnew = Unpack $Museum 'museum new' '0.1.0'; $MClean = Snap $M
    $Bep = [ordered]@{ 'BepInEx/core/BepInEx.Unity.IL2CPP.dll' = "bep 6.0.0-be.793+dbc82f0"; 'BepInEx/core/BepInEx.Core.dll' = 'core'; 'dotnet/coreclr.dll' = 'clr'; 'doorstop_config.ini' = "[General]`ntarget_assembly = BepInEx\core\BepInEx.Unity.IL2CPP.dll"; 'winhttp.dll' = (Pe 0x8664 'bep'); '.doorstop_version' = '4' }
    Get-ChildItem -LiteralPath $Dl | Remove-Item
    Make-Zip (P $Dl 'BepInEx_win_x64_5.4.23.2.zip') @{ 'BepInEx/core/BepInEx.dll' = '5'; 'winhttp.dll' = (Pe 0x8664) }
    $b2 = [ordered]@{}; foreach ($k in $Bep.Keys) { $b2[$k] = $Bep[$k] }; $b2['BepInEx/core/BepInEx.Unity.IL2CPP.dll'] = 'bep 6.0.0-be.780+abc'; Make-Zip (P $Dl 'BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.780.zip') $b2
    $b3 = [ordered]@{}; foreach ($k in $Bep.Keys) { $b3[$k] = $Bep[$k] }; $b3['winhttp.dll'] = (Pe 0x14c); Make-Zip (P $Dl 'BepInEx-Unity.IL2CPP-win-x86-6.0.0-be.793.zip') $b3
    Run $mold Install @('') $S; Ok 'wrong BepInEx downloads: says what is wrong with each' ($Code -eq 2 -and (Said 'different BepInEx') -and (Said 'build 780, and this mod needs build 793') -and (Said 'not the 64-bit') -and (Said 'builds\.bepinex\.dev') -and (Snap $M) -eq $MClean)
    $good = P $T 'elsewhere/BepInEx good.zip'; Make-Zip $good $Bep
    Run $mold Install @('', (Quote $good)) $S; Ok 'installs with a zip dragged into the window' ($Code -eq 0 -and (Said 'first start takes several minutes') -and (Has $M 'winhttp.dll') -and (Text (P $M 'BepInEx/plugins/TpmCoop/TpmCoop.dll')) -eq 'mod 0.0.9' -and (Has $M 'coop.cfg') -and (Has $M 'BepInEx/patchers/TpmCoopPreloadFix.dll'))
    Put (P $M 'coop.cfg') 'name=Ann'; Put (P $M 'BepInEx/interop/Game.dll') 'made at the first start'
    Run $mnew Install @('') $S; Ok 'updates' ($Code -eq 0 -and (Said 'from 0\.0\.9 to 0\.1\.0') -and (Text (P $M 'coop.cfg')) -eq 'name=Ann')
    Put (P $M 'BepInEx/plugins/Other.dll') 'other'
    Run $mnew Uninstall @('') $S; Ok 'another mod: keeps BepInEx and the fix it needs' ($Code -eq 0 -and -not (Has $M 'BepInEx/plugins/TpmCoop') -and (Has $M 'winhttp.dll') -and (Has $M 'BepInEx/patchers/TpmCoopPreloadFix.dll'))
    Remove-Item -LiteralPath (P $M 'BepInEx/plugins/Other.dll')
    Run $mnew Install @('') $S; Run $mnew Uninstall @('') $S
    Ok 'no other mod: removes BepInEx too' ($Code -eq 0 -and -not (Has $M 'winhttp.dll') -and -not (Has $M 'dotnet') -and -not (Has $M 'BepInEx/core') -and (Has $M 'BepInEx/interop/Game.dll') -and (Text (P $M 'coop.cfg')) -eq 'name=Ann')
    Run $mnew Install @('') ($S + @('-LoaderZip', $good)); Ok 'installs again over what BepInEx left' ($Code -eq 0)
    Run $mnew Uninstall @('') $S
    # Unzipped into the game folder by hand, as the old guide said, then double-clicked there.
    Copy-Item -Recurse -Force -Path (Join-Path $mnew '*') -Destination $M
    Run $M Install @('') @('-LoaderZip', $good); Ok 'started from inside the game folder' ($Code -eq 0 -and (Has $M 'winhttp.dll') -and (Text (P $M 'coop.cfg')) -eq 'name=Ann')

    if ($Win) {
        Write-Host '== cmd'
        $prev = Join-Path $T 'Temp1_TwoPointCoop.zip'; [void](New-Item -ItemType Directory -Path $prev)
        Copy-Item -LiteralPath (P $new 'Install Two Point Co-op.cmd') -Destination $prev
        Run $prev Install @() $S; Ok 'opened inside the zip: says to extract it first' ($Code -eq 4 -and (Said 'Extract All'))
        Remove-Item Env:COOP_NO_PAUSE; Run $new Install @('n', 'x') $S; Ok 'waits for a key at the end' ($Code -eq 3 -and (Said 'Press any key'))
        if ($env:CI) { Remove-Item -Path 'HKCU:\Software\Valve\Steam' }
    }
} finally {
    Remove-Item -LiteralPath $T -Recurse -Force -ErrorAction SilentlyContinue
}
if ($fails -gt 0) { Write-Host ("$fails failed") -ForegroundColor Red; exit 1 }
Write-Host 'all passed'
exit 0
