@echo off
rem Ray2RCS - Per-user uninstaller.
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0packaging\install.ps1" -Action Uninstall %*
echo.
pause
