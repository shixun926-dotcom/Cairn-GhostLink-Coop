@echo off
rem =====================================================================
rem  GhostLink - one click install
rem  Copies the plugin into <game>\BepInEx\plugins\GhostLink\ and opens
rem  the inbound UDP port used for LAN play.
rem  Usage: double click, or drag the game folder onto this file
rem =====================================================================
setlocal enabledelayedexpansion
chcp 65001>nul
set "ROOT=%~dp0"
set "DIST=%ROOT%dist"
set "PORT=47770"

echo.
echo ============================================================
echo   GhostLink install
echo ============================================================
echo.

if not exist "%DIST%\GhostLink.Unity.dll" (
  echo [ERROR] release\dist\GhostLink.Unity.dll is missing.
  echo         Run build.bat first ^(needs .NET SDK + the game^),
  echo         or copy the two prebuilt dll files into release\dist\.
  goto :fail
)
if not exist "%DIST%\GhostLink.Core.dll" (
  echo [ERROR] release\dist\GhostLink.Core.dll is missing.
  goto :fail
)

call "%ROOT%tools\find_game.bat" "%~1"
if not defined GAMEDIR goto :fail

echo [INFO] game folder : %GAMEDIR%

if not exist "%GAMEDIR%\BepInEx\core" (
  echo.
  echo [ERROR] BepInEx is not installed in this folder.
  echo         Cairn is an IL2CPP build, so you need BepInEx 6 ^(IL2CPP, win-x64^):
  echo         extract the zip into the game folder, run the game once, re-run this.
  goto :fail
)

rem --- engine / loader match check ---
if exist "%GAMEDIR%\GameAssembly.dll" (
  if not exist "%GAMEDIR%\BepInEx\core\BepInEx.Unity.IL2CPP.dll" (
    echo.
    echo [ERROR] IL2CPP game but BepInEx 6 ^(IL2CPP^) is missing.
    echo         BepInEx 5 ^(Mono^) will NOT load on this build.
    echo         Install BepInEx-Unity.IL2CPP-win-x64, run the game once.
    goto :fail
  )
  echo [INFO] engine : IL2CPP + BepInEx 6  ^(matched^)
) else (
  if not exist "%GAMEDIR%\BepInEx\core\BepInEx.dll" (
    echo.
    echo [ERROR] Mono game but BepInEx 5 is missing.
    goto :fail
  )
  echo [INFO] engine : Mono + BepInEx 5  ^(matched^)
)

set "PLUG=%GAMEDIR%\BepInEx\plugins\GhostLink"
if not exist "%PLUG%" mkdir "%PLUG%"
copy /y "%DIST%\GhostLink.Unity.dll" "%PLUG%\" >nul
copy /y "%DIST%\GhostLink.Core.dll"  "%PLUG%\" >nul
echo [OK] plugin copied to : %PLUG%

rem --- config: only create when missing, never overwrite player edits ---
set "CFGDIR=%GAMEDIR%\BepInEx\config\GhostLink"
set "CFG=%CFGDIR%\ghostlink.json"
if exist "%CFG%" (
  echo [SKIP] config kept as is : %CFG%
) else (
  if not exist "%CFGDIR%" mkdir "%CFGDIR%"
  copy /y "%ROOT%payload\BepInEx\config\GhostLink\ghostlink.json" "%CFG%" >nul
  echo [OK] default config      : %CFG%
)

rem --- port sanity check ---
netstat -an -p UDP | findstr /c:":%PORT% " >nul 2>&1
if not errorlevel 1 (
  echo.
  echo [WARN] UDP %PORT% looks busy right now. Close the other instance
  echo        or change "port" in the config before playing.
)

rem --- firewall: inbound UDP ---
net session >nul 2>&1
if errorlevel 1 (
  echo.
  echo [INFO] Not running as administrator, firewall rule skipped.
  echo        Open an admin terminal and run once:
  echo        netsh advfirewall firewall add rule name="GhostLink UDP %PORT%" dir=in action=allow protocol=UDP localport=%PORT%
) else (
  netsh advfirewall firewall delete rule name="GhostLink UDP %PORT%" >nul 2>&1
  netsh advfirewall firewall add rule name="GhostLink UDP %PORT%" dir=in action=allow protocol=UDP localport=%PORT% >nul
  echo [OK] firewall rule added for inbound UDP %PORT%
)

echo.
echo ============================================================
echo   Done. Next:
echo     1. start Radmin VPN and join the same network
echo     2. launch the game
echo     3. in BepInEx console look for:  [GhostLink] session started
echo     4. press F7 in game to list peers
echo ============================================================
echo.
pause
exit /b 0

:fail
echo.
echo [FAIL] install aborted.
echo.
pause
exit /b 1
