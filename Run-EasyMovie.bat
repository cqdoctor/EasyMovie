@echo off
chcp 65001 >nul
cd /d "%~dp0"
set "EXE=EasyMovie.Client\bin\Release\net10.0-windows\win-x64\publish\EasyMovie.Client.exe"
if not exist "%EXE%" (
  echo [ERROR] EXE not found: %EXE%
  echo Please run publish first.
  pause
  exit /b 1
)
echo Starting EasyMovie (built 2026-11-25)...
start "" "%EXE%"
