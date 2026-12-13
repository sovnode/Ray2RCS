# Ray2RCS

**Direct 3DMakerPro Eagle / Ray Studio Point Cloud (`.ply`, `.pcd`, `.las`) to AutoCAD `.rcs` Converter**

Ray2RCS converts raw LiDAR scan folders produced by **3DMakerPro Eagle** and **Ray Studio** directly into native AutoCAD / ReCap single-scan **`.rcs`** point clouds in one step—eliminating intermediate CloudCompare `.e57` and ReCap / OpenScanTools conversion stages.

It includes both an interactive **Windows Desktop GUI** (with live top-down Plan XY and Side Elevation XZ/YZ previews, interactive bounding-box cropping, and Dark / Light display modes) and a full-featured **Command-Line Interface (CLI)** for batch automation.

---

## Key Features

- **One-Step Ray Studio Folder Discovery:** Drop or select a Ray Studio timestamped scan folder (or any `.ply`, `.pcd`, or `.las` file). Ray2RCS automatically prefers `shading\color_normals_result.ply` (preserving pre-computed 3D surface normals and true RGB color) and falls back to `shading\all_color.pcd` or `all.pcd`.
- **Automatic Floor Leveling (`+Z` Up):** Fits the dominant horizontal floor plane via RANSAC and rotates the cloud so the floor sits flat on `Z = 0`.
- **Automatic Wall Squaring (`X` / `Y` Orthogonal Alignment):** Builds an angle histogram from vertical wall points in the `0.3 m – 2.2 m` height band (ignoring ceiling rafters and roof trusses) so walls align cleanly with AutoCAD's `X` and `Y` Ortho axes.
- **CAD-Ready Units & Origin:** Scales raw meter coordinates directly to **Inches** (default for US architectural/industrial drawings), **Feet**, **Millimeters**, or **Meters**, and shifts the origin to the **Lower-Left Positive Quadrant (`0, 0, 0`)** so every point has positive `X, Y, Z` coordinates.
- **Interactive Plan & Elevation Cropping:** Drag crop handles directly on the Top-Down Plan (`XY`) and Side Elevation (`XZ` / `YZ`) viewports—plus a quick **Roof / Ceiling Cut** slider—to trim exterior spillover or overhead structure so floor walls are clearly visible in AutoCAD `TOP` view.
- **Surface Normals & RGB Merged Automatically:** Transforms per-point surface normals by the exact `3x3` alignment matrix—or merges sibling normals / estimates local 3D surface normals via voxel plane-fitting when loading RGB-only clouds (`all_color.pcd` or `.las`)—combining RGB color and 3D normals into a single output file.
- **Open-Standard Point Cloud Export (`Save As`):** Defaults to native AutoCAD **`.rcs`**, and also exports directly to **ASTM E57 (`.e57`)**, **Stanford Binary PLY (`.ply`)**, **PCL Binary (`.pcd`)**, **ASPRS LAS 1.2 (`.las`)**, **PTS (`.pts`)**, and **XYZ (`.xyz`)** with zero Autodesk runtime dependencies required.
- **Dark & Light Display Modes:** Switch instantaneously between Dark mode and high-contrast Light ("drafting paper") mode via `View -> Light / Dark Display Mode` (`Ctrl+T`).
- **Built-in User Guide (`F1`):** Complete offline Help window covering Ray2RCS controls, a beginner's guide to **3DMakerPro Eagle & Ray Studio**, a beginner's guide to **Opening & Using Point Clouds in AutoCAD**, and the full CLI reference.
- **Copy CLI Command:** Configure any alignment and crop interactively in the GUI and select **File -> Copy CLI Command to Clipboard** to copy the exact reproducible command line for batch scripting.

---

## System Requirements & Runtime Dependencies

Ray2RCS runs on **64-bit Windows 10 or Windows 11** and relies on three signed runtime components already present on most CAD workstations (no third-party NuGet packages are required):

1. **Microsoft .NET 10 Desktop Runtime (x64)** *(required for all features)*
   - Provides `C:\Program Files\dotnet\dotnet.exe` and Windows Forms UI support.
   - Download from Microsoft: <https://dotnet.microsoft.com/download/dotnet/10.0> *(select **.NET Desktop Runtime 10.0 x64**)*.
   - **Standalone open-format use:** With `.NET 10` alone (no Autodesk software installed), you can preview, floor-level, wall-square, rotate, crop, merge RGB + surface normals, and export to **`.e57`**, **`.ply`**, **`.pcd`**, **`.las`**, **`.pts`**, or **`.xyz`** via **Save As...**.
2. **Autodesk Reality Computing Engine (`AdskRcExport.dll` & `AdskRcCommon.dll`)** *(required **only** for `.rcs` output)*
   - **Recommended (Modern AutoCAD Engine — NOT included):** Newer engine files from **Autodesk AutoCAD 2025, 2026, or 2027** (or **Autodesk ReCap / ReCap Pro**) are **not** shared in this repository and must be pulled automatically from your own AutoCAD installation on your computer. Ray2RCS checks your local AutoCAD installation first (verified on **Autodesk AutoCAD 2027**).
   - **Included Legacy Fallback (`engine/legacy-openscantools/`):** Because the legacy public open-source **OpenScanTools** repository (<https://github.com/open-scan-crew/OpenScanTools>, `GPL-3.0`, tag `v_public_legacy_112_start_private`) does not publish a compiled Windows installer, unmodified copies of its legacy v22 engine files (originally published in `ext/ReCapSDK/bin/` of that repository) are included in [`engine/legacy-openscantools/`](engine/legacy-openscantools/NOTICE.md) under the assumption that they were free to share when publicly released.
   - **Compatibility Note:** There are version differences between Autodesk's latest AutoCAD release (v27) and the legacy OpenScanTools files (v22). Compatibility issues may exist and full `.rcs` export using the legacy files is currently untested/unknown. If you do not have AutoCAD installed, you can always use **Save As...** to export open-standard `.e57`, `.ply`, `.pcd`, `.las`, `.pts`, or `.xyz` clouds standalone.
3. **Microsoft Visual C++ 2015–2022 Redistributable (x64)** *(required **only** for `.rcs` output)*
   - Provides `msvcp140.dll` and `vcruntime140.dll` required by the native Autodesk C++ SDK (installed automatically with AutoCAD / ReCap, or available from Microsoft).

> **Tip:** Open **Help -> About Ray2RCS...** inside the app (or run `Ray2RCS.cmd --check-deps`) at any time to see live green/amber diagnostic checks for every dependency on your computer.

---

## Quick Installation (End Users)

1. Download the latest **`Ray2RCS-1.1.0-win-x64.zip`** from the **Releases** page.
2. Right-click the downloaded `.zip` file -> **Properties** -> check **Unblock** (if shown) -> **OK**.
3. Right-click the `.zip` file -> **Extract All...** into any temporary folder.
4. Open the extracted folder and double-click **`Install-Ray2RCS.cmd`**.
   - Installs per-user into `%LOCALAPPDATA%\Programs\Ray2RCS` (**no Administrator rights required**).
   - Verifies `.NET 10` and your local Autodesk `.rcs` engine host.
   - Creates **Start Menu** and **Desktop** shortcuts (`Ray2RCS`) and registers an entry in Windows **Installed Apps** for clean 1-click uninstallation.

You can also run Ray2RCS portably without installing: simply double-click **`Ray2RCS GUI.vbs`** (for the desktop window) or run **`Ray2RCS.cmd`** from PowerShell / Command Prompt directly inside the extracted folder.

---

## Quick Start Workflow

### 1. Exporting from 3DMakerPro Eagle / Ray Studio
1. Open your raw scan project in **Ray Studio** and run colorization / shading so the `shading` subfolder is generated (`shading\color_normals_result.ply` or `shading\all_color.pcd`).
2. Locate the timestamped scan folder on disk (for example `C:\Scans\20260115103000`). You do **not** need CloudCompare, `.e57` export, or ReCap Pro.
   *(See **Help -> 3DMakerPro Eagle & Ray Studio Guide** inside the app for full details.)*

### 2. Converting & Cropping in Ray2RCS
1. Launch **Ray2RCS** and click **Folder...** (or drag and drop your Ray Studio scan folder onto the window).
2. Inspect the automatically leveled and wall-squared preview:
   - **Top-Down Plan (`XY`):** Verify that room/building walls run parallel to the horizontal (`X`) and vertical (`Y`) screen edges. Use **`-90 deg` / `+90 deg` / `180 deg`** if you want a different wall facing North (`+Y`).
   - **Crop & Ceiling Cut:** Drag the yellow crop handles on either viewport—or slide **Quick Roof / Ceiling Cut** down to ~75–85%—to slice off ceiling/roof points so interior walls are visible from above.
3. Confirm **Target CAD Units** (`Inches` default) and **CAD Origin (`0,0,0`)** (`Lower-Left Positive Quadrant` default).
4. Click **Convert to AutoCAD .RCS**. The compiled `.rcs` file is written and header-verified in seconds.

### 3. Attaching the `.rcs` Point Cloud in AutoCAD
1. Open AutoCAD and verify drawing units match your export (`UNITS` -> **Inches**).
2. Type **`POINTCLOUDATTACH`** (or go to **Insert -> Point Cloud -> Attach**), change **Files of type** to **ReCap Scan (`*.rcs`)**, and select your generated `.rcs` file.
3. In the Attach Point Cloud dialog:
   - **Insertion point:** Uncheck *Specify on-screen* and set **`0, 0, 0`**.
   - **Scale:** Uncheck *Specify on-screen* and set **`1.0`**.
   - **Rotation:** Uncheck *Specify on-screen* and set **`0`**.
4. Click **OK** and run `ZOOM` -> `Extents` (`ZE`). Enable **3D Object Snap -> Point Cloud Node** (`F4`) to snap polylines and dimensions directly to LiDAR points, or select the cloud billboard to use AutoCAD's contextual **Point Cloud -> Section Plane / Cropping / Color Stylization (RGB / Normals / Elevation)** tools.
   *(See **Help -> Using Point Clouds in AutoCAD** inside the app for complete AutoCAD tips.)*

---

## Command-Line Interface (CLI) Reference

`Ray2RCS.cmd` supports full headless conversion and GUI pre-loading from PowerShell, Command Prompt, or batch scripts:

```powershell
# Launch the desktop GUI (optionally pre-loading a scan folder or point cloud file)
Ray2RCS.cmd --gui
Ray2RCS.cmd --gui "C:\Scans\20260115103000"

# Headless one-step conversion (defaults: Inches, auto-level, auto-square, normals on, lower-left 0,0,0)
Ray2RCS.cmd --input "C:\Scans\20260115103000" --output "C:\Projects\Floor1_East.rcs"

# Headless conversion with an aligned meter crop box, +90 deg rotation, and Feet units
Ray2RCS.cmd -i "C:\Scans\20260115103000" -o "C:\Projects\Floor1_Cropped.rcs" `
    --units feet --rotate-z 90 --crop-m -5.0,18.5,-4.0,12.0,-0.1,3.2

# Check runtime dependencies (.NET 10, Autodesk AdskRc*.dll engine, VC++ runtime)
Ray2RCS.cmd --check-deps
```

### CLI Options

| Flag | Description | Default |
|---|---|---|
| `--gui [path]` | Open the interactive Windows desktop GUI (optional initial folder/file) | GUI when no args |
| `-i`, `--input <path>` | Ray Studio scan folder or `.ply` / `.pcd` / `.las` file | Required in CLI |
| `-o`, `--out`, `--output <file.rcs>` | Destination AutoCAD `.rcs` path | `<InputName>.rcs` |
| `--units <unit>` | `inches`, `feet`, `mm`, or `meters` | `inches` |
| `--origin <mode>` | `lower-left` (`X,Y >= 0`, `Z = 0` floor), `walk-start`, or `raw` | `lower-left` |
| `--no-level` | Disable automatic RANSAC floor-plane leveling | Auto-level ON |
| `--no-square` | Disable automatic Manhattan wall-angle squaring | Auto-square ON |
| `--no-normals` | Omit per-point surface normals from the `.rcs` output | Normals ON |
| `--extra-rot`, `--rotate-z <deg>` | Extra manual Z rotation in degrees after auto-squaring | `0` |
| `--crop <xmin,xmax,ymin,ymax,zmin,zmax>` | Axis-aligned crop bounds in target output units (e.g. inches) | Uncropped |
| `--crop-m <xmin,xmax,ymin,ymax,zmin,zmax>` | Axis-aligned crop bounds in leveled/squared **meters** | Uncropped |
| `--adsk-dir <folder>` | Explicit folder containing `AdskRcExport.dll` | Auto-detected |
| `--check-deps` | Print dependency diagnostic report and exit | — |
| `-h`, `--help` | Show CLI usage summary | — |

---

## Building & Packaging from Source

Requires the **.NET 10 SDK (x64)** on Windows (`dotnet --version` >= `10.0`):

```powershell
# Compile Release binaries into .\bin\
dotnet build .\app\Ray2RCS.csproj -c Release -o .\bin

# Build the redistributable portable installer folder and release .zip in .\dist\
powershell -ExecutionPolicy Bypass -File .\package.ps1
```

---

## License & Third-Party Notices

- **Ray2RCS** is licensed under the [MIT License](LICENSE).
- **Engine Attribution & Non-Redistribution Notice:** Newer Autodesk AutoCAD engine files (v25–v27) are **not** bundled or shared in this repository; Ray2RCS dynamically loads them from your own AutoCAD / ReCap installation. Legacy v22 runtime files in [`engine/legacy-openscantools/`](engine/legacy-openscantools/NOTICE.md) are unmodified copies attributed to the legacy public open-source OpenScanTools repository (<https://github.com/open-scan-crew/OpenScanTools>, `GPL-3.0`, `v_public_legacy_112_start_private`); differences exist between Autodesk's latest release and these legacy files, and compatibility issues may occur. AutoCAD and ReCap are registered trademarks of Autodesk, Inc. 3DMakerPro Eagle and Ray Studio are trademarks of 3DMakerPro.
