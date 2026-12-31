<#
.SYNOPSIS
  Start test copy A (host) then B (client), windowed, joined over TCP on 127.0.0.1.
.DESCRIPTION
  Writes <copy>\coop.cfg (key=value lines: role, ip, port, name), starts each copy with its own working folder
  (steam_appid.txt is read from the working directory) and -logFile <copy>\Player.log, then records the pids with
  process start times in <Root>\pids.json. stop-two.ps1 kills only those.
  Steam must be running and signed in (one account is enough). Test copies run as app 535930 only through the
  SecondInstance patches, which activate only because coop-test.flag exists in the copy.
#>
param(
    [string] $Root = 'F:\tph-coop-test',
    [string[]] $Names = @('A', 'B'),
    [int] $Port = 7777,
    [int] $GapSeconds = 25,
    [int] $Width = 1280,
    [int] $Height = 720,
    [switch] $LowMemory,     # test-copy low-memory profile (see run-autotest.ps1); default on with 3 or more copies
    [switch] $Sound,         # keep the game's sound (test copies are muted by default: mute=1 in coop-test.flag)
    [switch] $NoLowMemory,
    [int] $LowFps = 30,
    [int] $LowTextureLimit = 3,
    [int] $JobWorkers = 2,
    [switch] $NoCfg,
    [switch] $Solo,          # role=solo for every copy; use with -Names A for a single-copy probe run
    [switch] $DryRun
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
$Root = Get-Full $Root
$pidFile = Join-Path $Root 'pids.json'
if (Test-Path -LiteralPath $pidFile) { Fail ($pidFile + ' exists: copies may still be running. Run stop-two.ps1 first.') }
if (-not (Get-Process -Name 'steam' -ErrorAction SilentlyContinue)) { Fail 'Steam is not running. Start Steam and sign in first.' }
$real = Get-Process -Name 'TPH' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and -not (Test-IsUnder $_.Path $Root) }
if ($real) { Fail 'the real game is running (F:\TPH). Quit it first: test copies and the real game must not run together.' }

$lowMem = (($LowMemory -or $Names.Count -ge 3) -and -not $NoLowMemory)
if ($lowMem) {
    if (-not $PSBoundParameters.ContainsKey('Width')) { $Width = 854 }
    if (-not $PSBoundParameters.ContainsKey('Height')) { $Height = 480 }
}
$records = @()
$i = 0
foreach ($name in $Names) {
    $dir = Resolve-Copy $name $Root
    $role = $(if ($Solo) { 'solo' } elseif ($i -eq 0) { 'host' } else { 'client' })
    $cfg = "role=$role`r`nip=127.0.0.1`r`nport=$Port`r`nname=$name`r`n"
    $gameArgs = @('-screen-fullscreen', '0', '-screen-width', "$($Width)", '-screen-height', "$($Height)", '-logFile', (Join-Path $dir 'Player.log'))
    if ($lowMem) { $gameArgs += Get-LowMemoryArgs $JobWorkers }
    if ($DryRun) { Say ('[dry run] ' + $name + ': coop.cfg [' + ($cfg -replace "`r`n", ', ') + '] ; start ' + (Join-Path $dir 'TPH.exe') + ' ' + ($gameArgs -join ' ')); $i++; continue }
    Set-LowMemoryFlag $dir $lowMem $LowFps $LowTextureLimit $Root $script:DefaultSource
    Set-MuteFlag $dir (-not $Sound) $Root $script:DefaultSource
    if (-not $NoCfg) { Write-PrivateText (Join-Path $dir 'coop.cfg') $cfg $Root $script:DefaultSource }
    Say ('Starting ' + $name + ' (' + $role + ')...')
    $env:SteamAppId = $script:AppId; $env:SteamGameId = $script:AppId
    $p = Start-Process -FilePath (Join-Path $dir 'TPH.exe') -ArgumentList $gameArgs -WorkingDirectory $dir -PassThru
    $records += [ordered]@{ name = $name; pid = $p.Id; started = $p.StartTime.ToString('o'); exe = (Join-Path $dir 'TPH.exe') }
    [System.IO.File]::WriteAllText($pidFile, (ConvertTo-Json -InputObject @($records) -Depth 3), (New-Object System.Text.UTF8Encoding($false)))
    $i++
    if ($i -lt $Names.Count) {
        for ($s = 0; $s -lt $GapSeconds; $s++) {
            Start-Sleep -Seconds 1
            if ($p.HasExited) { Fail ('copy ' + $name + ' exited with code ' + $p.ExitCode + ' within ' + $s + 's. Read ' + (Join-Path $dir 'Player.log') + '. Not starting the next copy.') }
        }
    }
}
if (-not $DryRun) {
    Start-Sleep -Seconds 5
    foreach ($r in $records) { if (-not (Get-Process -Id $r.pid -ErrorAction SilentlyContinue)) { Say ('WARNING: copy ' + $r.name + ' (pid ' + $r.pid + ') is no longer running; see its Player.log') } }
    Say ('Started: ' + (($records | ForEach-Object { $_.name + '=' + $_.pid }) -join ', ') + '. Record in ' + $pidFile)
}
