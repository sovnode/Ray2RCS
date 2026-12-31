# Changelog

All notable changes to Ray2RCS are documented in this file.

## [1.2.2] - 2026-12-31
### Fixed
- **Floor Leveling on Leaning Scans:** When a scan map leaned by a degree or two, a piece of the ceiling or a table top could be taken for the floor, which left the tilt in and put `Z = 0` meters away from the floor. The floor is now found from the flat area at each height, after walls and ceilings show which way is up, and under the walked path (`trj.txt`) when the scan folder has one. Ramps no longer tilt the cloud.
### Changed
- When no floor is clear, the cloud keeps its own tilt and height, and the window, the command line, and the sidecar JSON (`floor_leveled`, `floor_note`) say so. `analyze` now also reports `floor_found`, `floor_note`, and `floor_area_m2`.
### Added
- `tools/test_floor.py`: checks the floor leveling on made-up rooms.

## [1.2.1] - 2026-12-13
### Fixed
- **AutoCAD `INSUNITS` Double-Scaling on `.rcs` Exports:** Standalone Autodesk `.rcs` (ADOCT v3.2) files do not carry a linear-unit field; AutoCAD always interprets `.rcs` coordinates as meters and converts them automatically into the host drawing's `INSUNITS` (e.g., multiplying by `39.37008` in `INSUNITS = 1` inch drawings). Both the built-in pure-C# engine (`--engine builtin`) and the optional Autodesk SDK engine (`--engine adsk`) now always write standard metric coordinates into `.rcs` files unless an explicit `--scale` override is supplied, preventing 39.37x over-scaling in inch drawings.
- **Sidecar JSON Parity:** `.rcs.transform.json` now records `file_units` (`"meters"` for `.rcs`), `requested_units`, and matching `units` / `scale_from_meters` / bounds so sidecar metadata always matches the coordinates stored in the file.
- **Documentation & In-App Help:** Replaced the old `INSUNITS = 1` manual scale workaround with the verified 18-case AutoCAD 2027 `INSUNITS` test matrix (`builtin` and `adsk` across `meters`, `feet`, `inches` in `INSUNITS = 1, 6, 0`).

## [1.2.0] - 2026-12-13
### Added
- **Built-In Pure-C# Standalone `.rcs` Engine:** Out-of-core ADOCT v3.2 spatial octree writer with parallel multi-core leaf indexing, adaptive dense-leaf splitting, RGB color, surface normals, and default light voxel thinning—requiring only `.NET 10 Desktop Runtime (x64)` with zero Autodesk or third-party binaries.
- **Engine Selection:** Added `--engine <auto|builtin|adsk>` CLI flag and `.RCS Conversion Engine` sidebar selector while preserving optional dynamic detection of local AutoCAD 2025–2027 / ReCap installations.
### Removed
- Removed all legacy OpenScanTools fallback binaries and GPL notices from the public repository so Ray2RCS ships purely as MIT-licensed managed `.NET 10` code.

## [1.1.0] - 2026-12-12
### Added
- Light and Dark display modes (`Ctrl+T`), standalone open-format `Save As...` exports (`.e57`, `.ply`, `.pcd`, `.las`, `.pts`, `.xyz`), automatic RGB + surface normal merging and PCA normal estimation, built-in Help Guide (`F1`), About diagnostics, and per-user portable installer.

## [1.0.0] - 2026-12-12
### Added
- Initial standalone CLI and interactive dual-canvas Plan/Elevation crop & rotation GUI with floor leveling, Manhattan wall squaring, and direct `.rcs` conversion.
