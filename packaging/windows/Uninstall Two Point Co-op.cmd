@echo off
rem Uninstalls Two Point Co-op. Double-click it. Everything it does is in installer\setup.ps1, next to this file.
rem The execution policy below is for this one run only; no Windows setting is changed.
setlocal DisableDelayedExpansion
title Uninstall Two Point Co-op
set "HERE=%~dp0"
set "PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
cd /d "%SystemRoot%"
if not exist "%HERE%installer\setup.ps1" goto unzip
rem One block, because uninstalling can remove this file while it runs. setup.ps1 ends with 0, 2 or 3; anything else means it did not run.
rem "exit /b" needs this file to be there still, so once it has been removed a plain "exit" ends the window.
(
  "%PS%" -NoProfile -ExecutionPolicy Bypass -File "%HERE%installer\setup.ps1" -Action Uninstall %*
  if not errorlevel 0 goto blocked
  if errorlevel 4 goto blocked
  if errorlevel 1 if not errorlevel 2 goto blocked
  echo.
  if errorlevel 3 (
    if not defined COOP_NO_PAUSE pause
    exit /b 3
  )
  if errorlevel 2 (
    if not defined COOP_NO_PAUSE pause
    if not exist "%~f0" exit 2
    exit /b 2
  )
  if not defined COOP_NO_PAUSE pause
  if not exist "%~f0" exit 0
  exit /b 0
)

:blocked
echo.
echo Windows did not let this program finish (code %ERRORLEVEL%).
echo On a work or school computer, scripts may be turned off. The guide explains how to do it by hand:
echo https://github.com/davidpryan/two-point-coop/blob/main/docs/players
echo.
if not defined COOP_NO_PAUSE pause
exit /b 1

:unzip
echo.
echo This file was opened from inside the zip, or the files next to it are missing.
echo.
echo   1. Close this window.
echo   2. Right-click the downloaded zip and choose "Extract All...".
echo   3. Open the new folder and double-click "Uninstall Two Point Co-op" there.
echo.
if not defined COOP_NO_PAUSE pause
exit /b 4
