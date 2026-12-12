@echo off
rem =====================================================================
rem  GhostLink - uninstall
rem  Removes the plugin folder, the firewall rule and optionally config.
rem =====================================================================
setlocal enabledelayedexpansion
chcp 65001>nul
set "ROOT=%~dp0"
set "PORT=47770"

echo.
echo ============================================================
echo   GhostLink uninstall
echo ============================================================
echo.

call "%ROOT%tools\find_game.bat" "%~1"
if not defined GAMEDIR goto :fail

set "PLUG=%GAMEDIR%\BepInEx\plugins\GhostLink"
if exist "%PLUG%" (
  rmdir /s /q "%PLUG%"
  echo [OK] removed: %PLUG%
) else (
  echo [SKIP] not installed: %PLUG%
)

net session >nul 2>&1
if errorlevel 1 (
  echo [INFO] not elevated, firewall rule left in place
) else (
  netsh advfirewall firewall delete rule name="GhostLink UDP %PORT%" >nul 2>&1
  echo [OK] firewall rule removed ^(if any^)
)

set "CFG=%GAMEDIR%\BepInEx\config\GhostLink\ghostlink.json"
if exist "%CFG%" (
  choice /c YN /m "Delete config file too"
  if not errorlevel 2 (
    del /q "%CFG%" >nul
    echo [OK] config deleted
  )
)

echo.
echo Done.
pause
exit /b 0

:fail
echo.
echo [FAIL] game folder not resolved.
pause
exit /b 1
