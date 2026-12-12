@echo off
rem Ray2RCS - Per-user installer (no Administrator rights required). See "READ ME FIRST.txt".
setlocal
if not exist "%~dp0bin\Ray2RCS.dll" (
    echo The package is incomplete: extract the entire .zip archive first, then run Install-Ray2RCS.cmd from the extracted folder.
    echo.
    pause
    exit /b 1
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0packaging\install.ps1" -Action Install %*
if errorlevel 1 (
    echo.
    echo Installation did not complete. Please review the message above.
)
echo.
pause
