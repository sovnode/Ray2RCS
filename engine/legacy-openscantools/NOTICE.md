# Legacy OpenScanTools Engine Files — Source Attribution & Compatibility Notice

## Source Reference
The 21 runtime library files in this folder are unmodified copies sourced from the legacy public open-source **OpenScanTools** repository:

- **Repository:** <https://github.com/open-scan-crew/OpenScanTools>
- **License of upstream repository:** GNU General Public License v3.0 (`GPL-3.0`)
- **Legacy reference tag:** `v_public_legacy_112_start_private`
- **Upstream path:** `ext/ReCapSDK/bin/` (20 v22 engine and support libraries, plus the matching Intel TBB runtime `tbb.dll`)

Because the legacy OpenScanTools GitHub repository does not publish a compiled Windows installer, these legacy files are included here for convenience and transparency under the assumption that they were publicly published for sharing in that legacy open-source release.

## Newer AutoCAD Engine Files Are Not Included
Newer Reality Computing engine files shipped with current **Autodesk AutoCAD** releases (v25–v27) are **not** included in this repository and must **not** be shared. When AutoCAD or ReCap is installed on your computer, Ray2RCS automatically loads the newer engine directly from your own local AutoCAD installation.

## Version Differences & Compatibility Warning
There are substantial version differences between Autodesk's latest AutoCAD releases (v27) and these legacy v22 OpenScanTools files. Compatibility issues may exist and full `.rcs` export behavior using only these legacy files is currently untested/unverified (in local testing against AutoCAD 2027, the AutoCAD engine completed and verified exports cleanly while the legacy v22 engine encountered issues at the final write stage).

- **Recommended for `.rcs` output:** Use a computer with **Autodesk AutoCAD 2025–2027** or **Autodesk ReCap** installed.
- **Standalone without AutoCAD:** Use **Save As...** to export directly to open point cloud standards (`.e57`, `.ply`, `.pcd`, `.las`, `.pts`, `.xyz`), which require no Autodesk engine at all.
