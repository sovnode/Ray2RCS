# Ray2RCS - Builds the Release binaries and shareable portable installation package (.zip).
#   powershell -ExecutionPolicy Bypass -File package.ps1
#
# Output:
#   - bin\                                    (local Release binaries for running Ray2RCS directly)
#   - dist\Ray2RCS-<version>-win-x64\         (unzipped portable installer package)
#   - dist\Ray2RCS-<version>-win-x64.zip      (deterministic PII-free GitHub release archive)

$ErrorActionPreference = 'Stop'
$App = $PSScriptRoot

# Guard .NET CLI so it never downloads or unpacks workload MSIs onto the working drive
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
$env:DOTNET_SKIP_WORKLOAD_INTEGRITY_CHECK = 'true'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

$Csproj  = Join-Path $App 'app\Ray2RCS.csproj'
$Version = ([xml](Get-Content $Csproj -Raw)).Project.PropertyGroup.Version.Trim()
$PkgName = "Ray2RCS-$Version-win-x64"
$BinDir  = Join-Path $App 'bin'
$DistDir = Join-Path $App 'dist'
$BuildStageRoot = Join-Path $DistDir 'build'
$StageDir = Join-Path $BuildStageRoot $PkgName
$FinalFolder = Join-Path $DistDir $PkgName
$ZipPath  = Join-Path $DistDir "$PkgName.zip"

Write-Host "1. Compiling Ray2RCS v$Version (Release, deterministic, no PDB symbols)..." -ForegroundColor Cyan
if (Test-Path $BinDir) { Remove-Item "$BinDir\*" -Recurse -Force -ErrorAction SilentlyContinue }
& dotnet build $Csproj -c Release -o $BinDir --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }

# Ensure zero .pdb debug symbol files exist in bin\
Get-ChildItem -Path $BinDir -Filter '*.pdb' -Recurse -ErrorAction SilentlyContinue | Remove-Item -Force

Write-Host "2. Staging portable installation package: $FinalFolder" -ForegroundColor Cyan
if (Test-Path $BuildStageRoot) { Remove-Item $BuildStageRoot -Recurse -Force }
if (Test-Path $FinalFolder)    { Remove-Item $FinalFolder -Recurse -Force }
New-Item -ItemType Directory -Force "$StageDir\bin", "$StageDir\packaging" | Out-Null

# Copy pure managed build outputs (Ray2RCS.dll, Ray2RCS.deps.json, Ray2RCS.runtimeconfig.json)
foreach ($f in @('Ray2RCS.dll', 'Ray2RCS.deps.json', 'Ray2RCS.runtimeconfig.json')) {
    $src = Join-Path $BinDir $f
    if (-not (Test-Path $src)) { throw "Expected build output missing: $src" }
    Copy-Item $src "$StageDir\bin\" -Force
}

# Copy launchers, icon, docs, license, and installer scripts
foreach ($f in @('Ray2RCS.cmd', 'Ray2RCS GUI.vbs', 'icon.ico', 'LICENSE', 'README.md')) {
    Copy-Item (Join-Path $App $f) "$StageDir\" -Force
}
Copy-Item (Join-Path $App 'packaging\Install-Ray2RCS.cmd')   "$StageDir\Install-Ray2RCS.cmd" -Force
Copy-Item (Join-Path $App 'packaging\Uninstall-Ray2RCS.cmd') "$StageDir\Uninstall-Ray2RCS.cmd" -Force
Copy-Item (Join-Path $App 'packaging\READ ME FIRST.txt')     "$StageDir\READ ME FIRST.txt" -Force
Copy-Item (Join-Path $App 'packaging\install.ps1')           "$StageDir\packaging\install.ps1" -Force

# Copy legacy OpenScanTools fallback engine files and attribution notice (if present)
$legacySrc = Join-Path $App 'engine\legacy-openscantools'
if (Test-Path $legacySrc) {
    New-Item -ItemType Directory -Force "$StageDir\engine\legacy-openscantools" | Out-Null
    Copy-Item "$legacySrc\*" "$StageDir\engine\legacy-openscantools\" -Force
}

# Strict exclusion verification: no personal settings, overrides, PDBs, logs, shortcuts, or unsigned .exes
$forbidden = Get-ChildItem $StageDir -Recurse -File | Where-Object {
    $_.Name -match '^(install|settings|presets)\.json$|\.pdb$|\.lnk$|\.log$|\.jsonl$|\.private\.|^denylist\.txt$' -or
    $_.Extension -eq '.exe'
}
if ($forbidden) {
    throw "Forbidden file(s) detected in staged package: $($forbidden.FullName -join ', ')"
}

# Copy staged folder to dist\Ray2RCS-<version>-win-x64 for direct inspection
Copy-Item -Path $StageDir -Destination $FinalFolder -Recurse -Force

Write-Host "3. Building deterministic release archive: $ZipPath" -ForegroundColor Cyan
if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
$pyExe = $null
foreach ($cand in @(
    "$env:ProgramFiles\Python314\python.exe",
    "$env:ProgramFiles\Python313\python.exe",
    "$env:ProgramFiles\Python312\python.exe"
)) {
    if (Test-Path $cand) { $pyExe = $cand; break }
}
if (-not $pyExe) {
    $pyCmd = Get-Command python.exe -ErrorAction SilentlyContinue | Where-Object { $_.Source -notlike '*WindowsApps*' }
    if ($pyCmd) { $pyExe = $pyCmd.Source }
}
if (-not $pyExe) { throw "Python 3 was not found." }
& $pyExe -I (Join-Path $App 'tools\make_zip.py') $BuildStageRoot $ZipPath
if ($LASTEXITCODE -ne 0) { throw "make_zip.py failed" }
Remove-Item $BuildStageRoot -Recurse -Force

Write-Host "4. Running automated privacy check on staged folder and release zip..." -ForegroundColor Cyan
& $pyExe (Join-Path $App 'tools\privacy_check.py') --repo $App --dir $FinalFolder --zip $ZipPath
if ($LASTEXITCODE -ne 0) { throw "Privacy check failed on release package!" }

$kb = [math]::Round((Get-Item $ZipPath).Length / 1KB, 1)
$fileCount = (Get-ChildItem $FinalFolder -Recurse -File).Count
Write-Host ""
Write-Host "Package ready: $ZipPath ($kb KB, $fileCount files)" -ForegroundColor Green
