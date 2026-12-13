# Ray2RCS

**100% Standalone 3DMakerPro Eagle / Ray Studio Point Cloud (`.ply`, `.pcd`, `.las`) to AutoCAD `.rcs` Converter**

Ray2RCS converts raw LiDAR scan folders produced by **3DMakerPro Eagle** and **Ray Studio** directly into native AutoCAD / ReCap single-scan **`.rcs`** point clouds in one step—with **no Autodesk AutoCAD, Autodesk ReCap, CloudCompare, or third-party SDK installation required**.

It includes a **built-in, pure-C# open-source spatial octree `.rcs` engine** (out-of-core streaming, parallel multi-core leaf indexing, RGB color, surface normals, and default light voxel thinning—verified directly inside AutoCAD 2027), an interactive **Windows Desktop GUI** (Plan XY + Side Elevation XZ/YZ previews, interactive cropping, Dark/Light display modes), and a full-featured **Command-Line Interface (CLI)** for batch automation.

---

## Key Features

- **100% Standalone Native `.rcs` Engine (Pure C#, MIT License):** Built-in out-of-core ADOCT v3.2 spatial octree writer produces AutoCAD-ready `.rcs` point clouds with RGB color, 3D surface normals, intensity, and progressive level-of-detail indexing using only `.NET 10`—no proprietary Autodesk DLLs or external executables required.
- **Optional Dynamic Autodesk SDK Support:** If Autodesk AutoCAD 2025–2027 or Autodesk ReCap is installed on your workstation, Ray2RCS can also load your local native Autodesk Reality Computing engine dynamically (`--engine auto|builtin|adsk` or the sidebar **`.RCS Conversion Engine`** selector).
- **One-Step Ray Studio Folder Discovery:** Drop or select a Ray Studio timestamped scan folder (or any `.ply`, `.pcd`, or `.las` file). Ray2RCS automatically prefers `shading\color_normals_result.ply` (preserving pre-computed 3D surface normals and true RGB color) and falls back to `shading\all_color.pcd` or `all.pcd`.
- **Automatic Floor Leveling (`+Z` Up):** Fits the dominant horizontal floor plane via trimmed least-squares plane fitting and rotates the cloud so the floor sits flat on `Z = 0`.
- **Automatic Wall Squaring (`X` / `Y` Orthogonal Alignment):** Builds an angle histogram from vertical wall points (ignoring ceiling rafters and roof trusses) so walls align cleanly with AutoCAD's `X` and `Y` Ortho axes.
- **CAD-Ready Units & Origin:** Scales raw meter coordinates directly to **Inches** (default for US architectural/industrial drawings), **Feet**, **Millimeters**, or **Meters**, and shifts the origin to the **Lower-Left Positive Quadrant (`0, 0, 0`)** so every point has positive `X, Y, Z` coordinates.
- **Interactive Plan & Elevation Cropping:** Drag crop handles directly on the Top-Down Plan (`XY`) and Side Elevation (`XZ` / `YZ`) viewports—plus a quick **Roof / Ceiling Cut** slider—to trim exterior spillover or overhead structure so floor walls are clearly visible in AutoCAD `TOP` view.
- **Surface Normals & RGB Merged Automatically:** Transforms per-point surface normals by the exact `3x3` alignment matrix—or merges sibling normals / estimates local 3D surface normals via voxel plane-fitting when loading RGB-only clouds (`all_color.pcd` or `.las`)—combining RGB color and 3D normals into a single output file.
- **Open-Standard Point Cloud Export (`Save As`):** Defaults to native AutoCAD **`.rcs`**, and also exports directly to **ASTM E57 (`.e57`)**, **Stanford Binary PLY (`.ply`)**, **PCL Binary (`.pcd`)**, **ASPRS LAS 1.2 (`.las`)**, **PTS (`.pts`)**, and **XYZ (`.xyz`)**.
- **Dark & Light Display Modes:** Switch instantaneously between Dark mode and high-contrast Light ("drafting paper") mode via `View -> Light / Dark Display Mode` (`Ctrl+T`).
- **Built-in User Guide (`F1`):** Complete offline Help window covering Ray2RCS controls, a beginner's guide to **3DMakerPro Eagle & Ray Studio**, a beginner's guide to **Opening & Using Point Clouds in AutoCAD**, and the full CLI reference.
- **Copy CLI Command:** Configure any alignment, engine mode, and crop interactively in the GUI and select **File -> Copy CLI Command to Clipboard** to copy the exact reproducible command line for batch scripting.

---

## System Requirements

Ray2RCS runs on **64-bit Windows 10 or Windows 11** with **zero third-party NuGet packages** and **only one required runtime**:

1. **Microsoft .NET 10 Desktop Runtime (x64)** *(required)*
   - Provides `C:\Program Files\dotnet\dotnet.exe` and Windows Forms UI support.
   - Download from Microsoft: <https://dotnet.microsoft.com/download/dotnet/10.0> *(select **.NET Desktop Runtime 10.0 x64**)*.
   - **Everything works standalone:** With `.NET 10` alone (no AutoCAD, ReCap, or C++ redistributable installed), Ray2RCS converts Ray Studio scans directly into AutoCAD-compatible **`.rcs`** files as well as **`.e57`**, **`.ply`**, **`.pcd`**, **`.las`**, **`.pts`**, and **`.xyz`**.
2. **Autodesk Reality Computing Engine (`AdskRcExport.dll`)** *(optional)*
   - Not bundled and **not required**. If Autodesk AutoCAD 2025–2027 or Autodesk ReCap is installed on your machine (or pointed to via `RAY2RCS_ADSK_DIR` / `--adsk-dir`), Ray2RCS can optionally use your local Autodesk SDK in **Auto** or **Autodesk SDK** mode. Otherwise, Ray2RCS uses its built-in pure-C# `.rcs` engine automatically.

> **Tip:** Open **Help -> About Ray2RCS...** inside the app (or run `Ray2RCS.cmd --check-deps`) at any time to view live runtime diagnostics.

---

## Quick Installation (End Users)

1. Download the latest **`Ray2RCS-1.2.0-win-x64.zip`** from the **Releases** page.
2. Right-click the downloaded `.zip` file -> **Properties** -> check **Unblock** (if shown) -> **OK**.
3. Right-click the `.zip` file -> **Extract All...** into any temporary folder.
4. Open the extracted folder and double-click **`Install-Ray2RCS.cmd`**.
   - Installs per-user into `%LOCALAPPDATA%\Programs\Ray2RCS` (**no Administrator rights required**).
   - Verifies `.NET 10` and checks whether an optional local Autodesk SDK host is present.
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
3. Confirm **Target CAD Units** (`Inches` default), **CAD Origin (`0,0,0`)** (`Lower-Left Positive Quadrant` default), and **`.RCS Conversion Engine`** (`Auto` or `Built-in Open-Source Engine`).
4. Click **Convert to AutoCAD .RCS**. The compiled `.rcs` file is written and structurally verified in seconds.

### 3. Attaching the `.rcs` Point Cloud in AutoCAD
1. Open AutoCAD and verify drawing units match your export (`UNITS` -> **Inches**).
2. Type **`POINTCLOUDATTACH`** (or go to **Insert -> Point Cloud -> Attach**), change **Files of type** to **ReCap Scan (`*.rcs`)**, and select your generated `.rcs` file.
3. In the Attach Point Cloud dialog:
   - **Insertion point:** Uncheck *Specify on-screen* and set **`0, 0, 0`**.
   - **Scale:** Uncheck *Specify on-screen* and set **`1.0`**.
   - **Rotation:** Uncheck *Specify on-screen* and set **`0`**.
4. Click **OK** and run `ZOOM` -> `Extents` (`ZE`). Enable **3D Object Snap -> Point Cloud Node** (`F4`) to snap polylines and dimensions directly to LiDAR points, or select the cloud to use AutoCAD's contextual **Point Cloud -> Section Plane / Cropping / Color Stylization (RGB / Normals / Elevation)** tools.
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

# Force the built-in pure-C# standalone .rcs engine explicitly
Ray2RCS.cmd -i "C:\Scans\20260115103000" -o "C:\Projects\Floor1_East.rcs" --engine builtin

# Headless conversion with an aligned meter crop box, +90 deg rotation, and Feet units
Ray2RCS.cmd -i "C:\Scans\20260115103000" -o "C:\Projects\Floor1_Cropped.rcs" `
    --units feet --rotate-z 90 --crop-m -5.0,18.5,-4.0,12.0,-0.1,3.2

# Check runtime dependencies (.NET 10, built-in .rcs engine, optional Autodesk SDK)
Ray2RCS.cmd --check-deps
```

### CLI Options

| Flag | Description | Default |
|---|---|---|
| `--gui [path]` | Open the interactive Windows desktop GUI (optional initial folder/file) | GUI when no args |
| `-i`, `--input <path>` | Ray Studio scan folder or `.ply` / `.pcd` / `.las` file | Required in CLI |
| `-o`, `--out`, `--output <file.rcs>` | Destination AutoCAD `.rcs` path (or `.e57`/`.ply`/`.pcd`/`.las`/`.pts`/`.xyz`) | `<InputName>.rcs` |
| `--units <unit>` | `inches`, `feet`, `mm`, or `meters` | `inches` |
| `--origin <mode>` | `lower-left` (`X,Y >= 0`, `Z = 0` floor), `walk-start`, or `raw` | `lower-left` |
| `--engine <mode>` | `auto` (local Autodesk SDK if installed, else built-in C#), `builtin`, or `adsk` | `auto` |
| `--no-level` | Disable automatic floor-plane leveling | Auto-level ON |
| `--no-square` | Disable automatic Manhattan wall-angle squaring | Auto-square ON |
| `--no-normals` | Omit per-point surface normals from the `.rcs` output | Normals ON |
| `--extra-rot`, `--rotate-z <deg>` | Extra manual Z rotation in degrees after auto-squaring | `0` |
| `--crop <xmin,xmax,ymin,ymax,zmin,zmax>` | Axis-aligned crop bounds in target output units (e.g. inches) | Uncropped |
| `--crop-m <xmin,xmax,ymin,ymax,zmin,zmax>` | Axis-aligned crop bounds in leveled/squared **meters** | Uncropped |
| `--adsk-dir <folder>` | Explicit folder containing optional `AdskRcExport.dll` | Auto-detected |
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

## License & Notices

- **Ray2RCS** is 100% free and open-source software licensed under the [MIT License](LICENSE).
- **Zero Proprietary Binaries Bundled:** Ray2RCS ships only pure managed `.NET 10` assemblies built from source in this repository. Optional native Autodesk SDK libraries are never bundled or redistributed; when present on a user's machine they are loaded dynamically from the user's own Autodesk installation. AutoCAD and ReCap are registered trademarks of Autodesk, Inc. 3DMakerPro Eagle and Ray Studio are trademarks of 3DMakerPro.
