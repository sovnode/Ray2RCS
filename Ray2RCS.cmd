@echo off
setlocal
set "APP_DLL=%~dp0bin\Ray2RCS.dll"
if not exist "%APP_DLL%" (
    echo ERROR: Could not find "%APP_DLL%". Build the project or extract the full release package first.
    exit /b 1
)

set "DOTNET_EXE="
if exist "%ProgramFiles%\dotnet\dotnet.exe" (
    set "DOTNET_EXE=%ProgramFiles%\dotnet\dotnet.exe"
) else if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" (
    set "DOTNET_EXE=%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe"
) else (
    for /f "delims=" %%I in ('where dotnet.exe 2^>nul') do (
        set "DOTNET_EXE=%%I"
        goto :found_dotnet
    )
)

:found_dotnet
if "%DOTNET_EXE%"=="" (
    echo ERROR: Microsoft .NET 10 Desktop Runtime ^(x64^) was not found.
    echo Download and install ".NET Desktop Runtime 10.0 ^(x64^)" from https://dotnet.microsoft.com/download/dotnet/10.0
    exit /b 1
)

"%DOTNET_EXE%" "%APP_DLL%" %*
exit /b %ERRORLEVEL%
