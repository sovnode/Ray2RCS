param(
    [ValidateSet('Install', 'Uninstall')]
    [string]$Action = 'Install',
    [switch]$Silent
)

$ErrorActionPreference = 'Stop'
$AppName      = 'Ray2RCS'
$AppVersion   = '1.1.0'
$Publisher    = 'Ray2RCS Contributors'
$PkgRoot      = Split-Path -Parent $PSScriptRoot
$InstallDir   = Join-Path $env:LOCALAPPDATA "Programs\$AppName"
$DataDir      = Join-Path $env:LOCALAPPDATA $AppName
$StartMenuLnk = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\$AppName.lnk"
$DesktopDir   = [Environment]::GetFolderPath('Desktop')
$DesktopLnk   = Join-Path $DesktopDir "$AppName.lnk"
$UninstRegKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$AppName"

function Test-Prerequisites {
    Write-Host "Checking runtime prerequisites..." -ForegroundColor Cyan

    # 1. Microsoft .NET 10 Desktop Runtime (x64)
    $dotnetExe = $null
    foreach ($candidate in @(
        "$env:ProgramFiles\dotnet\dotnet.exe",
        "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
    )) {
        if (Test-Path $candidate) { $dotnetExe = $candidate; break }
    }
    if (-not $dotnetExe) {
        $cmd = Get-Command dotnet.exe -ErrorAction SilentlyContinue
        if ($cmd) { $dotnetExe = $cmd.Source }
    }

    $hasDesktop10 = $false
    if ($dotnetExe) {
        $runtimes = & $dotnetExe --list-runtimes 2>$null
        if ($runtimes -match 'Microsoft\.WindowsDesktop\.App 10\.') {
            $hasDesktop10 = $true
        }
    }

    if ($hasDesktop10) {
        Write-Host "  [OK] Microsoft .NET 10 Desktop Runtime (x64) found." -ForegroundColor Green
    } else {
        Write-Host "  [MISSING] Microsoft .NET 10 Desktop Runtime (x64) was not detected." -ForegroundColor Yellow
        Write-Host "            Download '.NET Desktop Runtime 10.0 (x64)' from:" -ForegroundColor Yellow
        Write-Host "            https://dotnet.microsoft.com/download/dotnet/10.0" -ForegroundColor Yellow
    }

    # 2. Autodesk Reality Solutions SDK (AdskRcExport.dll)
    $adskDirs = @(
        $env:RAY2RCS_ADSK_DIR,
        "$env:ProgramFiles\Autodesk\AutoCAD 2027",
        "$env:ProgramFiles\Autodesk\AutoCAD 2026",
        "$env:ProgramFiles\Autodesk\AutoCAD 2025",
        "$env:ProgramFiles\Autodesk\Autodesk ReCap",
        "$env:ProgramFiles\Autodesk\Navisworks Freedom 2027",
        "$env:ProgramFiles\Autodesk\Navisworks Freedom 2026",
        "$env:ProgramFiles\Autodesk\Navisworks Freedom 2025",
        "$env:ProgramFiles\Autodesk\Navisworks Manage 2027",
        "$env:ProgramFiles\Autodesk\Navisworks Manage 2026",
        "$env:ProgramFiles\Autodesk\Navisworks Manage 2025",
        "$env:APPDATA\OpenScanTools"
    ) | Where-Object { $_ }

    $foundAdsk = $null
    foreach ($d in $adskDirs) {
        if (Test-Path (Join-Path $d 'AdskRcExport.dll')) { $foundAdsk = $d; break }
    }
    if (-not $foundAdsk -and (Test-Path "$env:ProgramFiles\Autodesk")) {
        $hit = Get-ChildItem -Path "$env:ProgramFiles\Autodesk" -Filter 'AdskRcExport.dll' -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($hit) { $foundAdsk = $hit.DirectoryName }
    }

    if ($foundAdsk) {
        Write-Host "  [OK] Autodesk RCS Engine found: $foundAdsk" -ForegroundColor Green
    } else {
        Write-Host "  [NOTE] Autodesk RCS Engine (AdskRcExport.dll) was not found yet." -ForegroundColor Yellow
        Write-Host "         To compile .rcs files on this PC, install AutoCAD 2025-2027, ReCap," -ForegroundColor Yellow
        Write-Host "         Autodesk Navisworks Freedom (free viewer), or OpenScanTools." -ForegroundColor Yellow
    }

    # 3. Visual C++ x64 Runtime
    if (Test-Path "$env:SystemRoot\System32\msvcp140.dll") {
        Write-Host "  [OK] Microsoft Visual C++ x64 Runtime (msvcp140.dll) found." -ForegroundColor Green
    } else {
        Write-Host "  [MISSING] Microsoft Visual C++ 2015-2022 Redistributable (x64) not detected." -ForegroundColor Yellow
    }
    Write-Host ""
}

function New-AppShortcut([string]$ShortcutPath, [string]$TargetDir) {
    $wsh = New-Object -ComObject WScript.Shell
    $sc = $wsh.CreateShortcut($ShortcutPath)
    $sc.TargetPath = "$env:SystemRoot\System32\wscript.exe"
    $vbsPath = Join-Path $TargetDir 'Ray2RCS GUI.vbs'
    $sc.Arguments = "//B `"$vbsPath`""
    $sc.WorkingDirectory = $TargetDir
    $sc.WindowStyle = 1
    $icoPath = Join-Path $TargetDir 'icon.ico'
    if (Test-Path $icoPath) {
        $sc.IconLocation = "$icoPath,0"
    }
    $sc.Description = 'Ray2RCS - Convert 3DMakerPro Eagle / Ray Studio point clouds directly to AutoCAD .RCS'
    $sc.Save()
}

if ($Action -eq 'Install') {
    Write-Host "============================================================" -ForegroundColor Cyan
    Write-Host " Installing $AppName v$AppVersion (Per-User, No Admin Needed)" -ForegroundColor Cyan
    Write-Host "============================================================" -ForegroundColor Cyan
    Write-Host ""

    Test-Prerequisites

    Write-Host "Copying program files to: $InstallDir"
    New-Item -ItemType Directory -Force -Path "$InstallDir\bin", "$InstallDir\packaging" | Out-Null

    Copy-Item -Path "$PkgRoot\bin\*" -Destination "$InstallDir\bin\" -Recurse -Force
    foreach ($file in @('Ray2RCS.cmd', 'Ray2RCS GUI.vbs', 'icon.ico', 'LICENSE', 'README.md', 'READ ME FIRST.txt', 'Uninstall-Ray2RCS.cmd')) {
        $src = Join-Path $PkgRoot $file
        if (Test-Path $src) {
            Copy-Item -Path $src -Destination "$InstallDir\" -Force
        }
    }
    Copy-Item -Path "$PSScriptRoot\install.ps1" -Destination "$InstallDir\packaging\install.ps1" -Force

    # Add Start Menu & Desktop shortcuts
    New-AppShortcut -ShortcutPath $StartMenuLnk -TargetDir $InstallDir
    New-AppShortcut -ShortcutPath $DesktopLnk   -TargetDir $InstallDir
    Write-Host "Created Start Menu and Desktop shortcuts ('$AppName')."

    # Register per-user Windows Installed Apps entry
    New-Item -Path $UninstRegKey -Force | Out-Null
    $uninstCmd = "`"$InstallDir\Uninstall-Ray2RCS.cmd`""
    $sizeKb = [int][math]::Ceiling(((Get-ChildItem $InstallDir -Recurse -File | Measure-Object -Property Length -Sum).Sum) / 1KB)
    Set-ItemProperty -Path $UninstRegKey -Name 'DisplayName'          -Value $AppName
    Set-ItemProperty -Path $UninstRegKey -Name 'DisplayVersion'       -Value $AppVersion
    Set-ItemProperty -Path $UninstRegKey -Name 'Publisher'            -Value $Publisher
    Set-ItemProperty -Path $UninstRegKey -Name 'InstallLocation'      -Value $InstallDir
    Set-ItemProperty -Path $UninstRegKey -Name 'DisplayIcon'          -Value (Join-Path $InstallDir 'icon.ico')
    Set-ItemProperty -Path $UninstRegKey -Name 'UninstallString'      -Value $uninstCmd
    Set-ItemProperty -Path $UninstRegKey -Name 'NoModify'             -Value 1 -Type DWord
    Set-ItemProperty -Path $UninstRegKey -Name 'NoRepair'             -Value 1 -Type DWord
    Set-ItemProperty -Path $UninstRegKey -Name 'EstimatedSize'        -Value $sizeKb -Type DWord

    Write-Host ""
    Write-Host "Done. $AppName v$AppVersion is installed." -ForegroundColor Green
    Write-Host "  Launch GUI : Start Menu or Desktop shortcut '$AppName'"
    Write-Host "  Launch CLI : `"$InstallDir\Ray2RCS.cmd`" --help"
    Write-Host "  Uninstall  : Windows Settings -> Apps -> Installed apps -> $AppName"
}
elseif ($Action -eq 'Uninstall') {
    Write-Host "Uninstalling $AppName..." -ForegroundColor Cyan

    foreach ($lnk in @($StartMenuLnk, $DesktopLnk)) {
        if (Test-Path $lnk) {
            Remove-Item $lnk -Force -ErrorAction SilentlyContinue
            Write-Host "Removed shortcut: $lnk"
        }
    }

    if (Test-Path $UninstRegKey) {
        Remove-Item $UninstRegKey -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host "Removed Windows Installed Apps entry."
    }

    if ((Test-Path $DataDir) -and (-not $Silent)) {
        $ans = Read-Host "Also delete saved user preferences in '$DataDir'? (y/N)"
        if ($ans -match '^[Yy]') {
            Remove-Item $DataDir -Recurse -Force -ErrorAction SilentlyContinue
            Write-Host "Removed user preferences folder."
        }
    }

    if (Test-Path $InstallDir) {
        # Schedule removal of InstallDir after PowerShell exits so running from inside InstallDir succeeds cleanly
        $cleanupCmd = "ping 127.0.0.1 -n 2 >nul & rmdir /s /q `"$InstallDir`""
        Start-Process -FilePath "$env:ComSpec" -ArgumentList "/c $cleanupCmd" -WindowStyle Hidden
        Write-Host "Removed program folder: $InstallDir"
    }

    Write-Host "Uninstall complete." -ForegroundColor Green
}
