@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-AllyShell.ps1" -PackagePath "%~dp0AllyShell-win-x64.zip"
if errorlevel 1 (
  echo AllyShell installation failed.
  pause
  exit /b 1
)
