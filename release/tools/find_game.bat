@echo off
rem =====================================================================
rem  GhostLink - locate game folder
rem  Sets GAMEDIR and DATADIR in the CALLER scope (no setlocal here).
rem  Usage: call find_game.bat ["X:\path\to\game"]
rem =====================================================================

set "GAMEDIR=%~1"
set "DATADIR="

if not "%GAMEDIR%"=="" goto check

rem --- 1) Steam install path from registry ---
set "STEAM="
for /f "tokens=2,*" %%A in ('reg query "HKCU\Software\Valve\Steam" /v SteamPath 2^>nul ^| findstr /i "SteamPath"') do set "STEAM=%%B"
if defined STEAM set "STEAM=%STEAM:/=\%"
if defined STEAM if exist "%STEAM%\steamapps\common\Cairn\" set "GAMEDIR=%STEAM%\steamapps\common\Cairn"

rem --- 2) common library locations ---
if not defined GAMEDIR if exist "E:\gsdy\GAME13253\" set "GAMEDIR=E:\gsdy\GAME13253"
if not defined GAMEDIR for %%P in (
  "C:\Program Files (x86)\Steam\steamapps\common\Cairn"
  "C:\Program Files\Steam\steamapps\common\Cairn"
  "D:\Steam\steamapps\common\Cairn"
  "D:\SteamLibrary\steamapps\common\Cairn"
  "E:\Steam\steamapps\common\Cairn"
  "E:\SteamLibrary\steamapps\common\Cairn"
  "F:\Steam\steamapps\common\Cairn"
  "F:\SteamLibrary\steamapps\common\Cairn"
  "G:\Steam\steamapps\common\Cairn"
  "G:\SteamLibrary\steamapps\common\Cairn"
) do if exist "%%~P\" if not defined GAMEDIR set "GAMEDIR=%%~P"

:check
set "GAMEDIR=%GAMEDIR:"=%"
if "%GAMEDIR:~-1%"=="\" set "GAMEDIR=%GAMEDIR:~0,-1%"
if not exist "%GAMEDIR%\" goto ask
goto resolve

:ask
echo.
echo   Game folder not found automatically.
echo   Drag the game folder (the one that contains the .exe) into this
echo   window and press Enter.
echo.
set "GAMEDIR="
set /p "GAMEDIR=  Path: "
set "GAMEDIR=%GAMEDIR:"=%"
if "%GAMEDIR%"=="" exit /b 1
if "%GAMEDIR:~-1%"=="\" set "GAMEDIR=%GAMEDIR:~0,-1%"
if not exist "%GAMEDIR%\" (
  echo   [ERROR] folder does not exist
  exit /b 1
)

:resolve
rem --- 3) find the "<name>_Data\Managed" folder ---
set "DATADIR="
for /d %%D in ("%GAMEDIR%\*_Data") do if exist "%%D\Managed\UnityEngine.dll" set "DATADIR=%%D"
if not defined DATADIR for /d %%D in ("%GAMEDIR%\*_Data") do set "DATADIR=%%D"
exit /b 0
