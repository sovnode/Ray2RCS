using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ray2RCS;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal struct RCStringStorage
{
    public nint Impl;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal unsafe struct RCSExporterStorage
{
    public fixed ulong Words[8]; // Actual size 32 bytes; 64 bytes reserved
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct Vec3f
{
    public float X, Y, Z;
    public Vec3f(float x, float y, float z) { X = x; Y = y; Z = z; }
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct Vec3d
{
    public double X, Y, Z;
    public Vec3d(double x, double y, double z) { X = x; Y = y; Z = z; }
    public double[] ToArray() => [X, Y, Z];
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal unsafe struct ExtendedOctreeImportPoint
{
    public double X;               // +0x00
    public double Y;               // +0x08
    public double Z;               // +0x10
    public ushort NormalCode;      // +0x18
    public ushort SegmentId;       // +0x1A
    public fixed byte Rgba[4];     // +0x1C
    public float Intensity;        // +0x20
    public byte Classification;    // +0x24
    public fixed byte Pad[3];      // +0x25..0x27 (40 bytes total)
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal struct RCSharedPtrScan
{
    public nint Ptr;
    public nint Ref;
    public nint Deleter;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
internal unsafe struct RCBoxStorage
{
    public fixed double Data[8];
}

public sealed class RcsVerificationInfo
{
    public bool Verified { get; set; }
    public ulong PointCount { get; set; }
    public bool HasRgb { get; set; }
    public bool HasNormals { get; set; }
    public Vec3d Min { get; set; }
    public Vec3d Max { get; set; }
}

internal static unsafe class AdskRcBridge
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint AddDllDirectory(string newDirectory);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint LoadLibraryExW(string lpLibFileName, nint hFile, uint dwFlags);

    private const uint LOAD_LIBRARY_SEARCH_DEFAULT_DIRS = 0x00001000;
    private const uint LOAD_LIBRARY_SEARCH_USER_DIRS = 0x00000400;

    private static readonly object Sync = new();
    private static bool _loaded;
    public static string LoadedDllDir { get; private set; } = "";

    public static delegate* unmanaged[Cdecl]<RCStringStorage*, char*, RCStringStorage*> RcStringCtorW;
    public static delegate* unmanaged[Cdecl]<RCStringStorage*, void> RcStringDtor;
    public static delegate* unmanaged[Cdecl]<Vec3f*, int> IndexForNormal;
    public static delegate* unmanaged[Cdecl]<RCBoxStorage*, Vec3d*> BoxGetMin;
    public static delegate* unmanaged[Cdecl]<RCBoxStorage*, Vec3d*> BoxGetMax;

    public static delegate* unmanaged[Cdecl]<RCSExporterStorage*, RCStringStorage*, RCSExporterStorage*> ExporterCtor;
    public static delegate* unmanaged[Cdecl]<RCSExporterStorage*, void> ExporterDtor;
    public static delegate* unmanaged[Cdecl]<RCSExporterStorage*, byte, void> SetIsTerrestrial;
    public static delegate* unmanaged[Cdecl]<RCSExporterStorage*, byte, void> SetHasRGB;
    public static delegate* unmanaged[Cdecl]<RCSExporterStorage*, byte, void> SetHasNormals;
    public static delegate* unmanaged[Cdecl]<RCSExporterStorage*, byte, void> SetHasIntensity;
    public static delegate* unmanaged[Cdecl]<RCSExporterStorage*, ulong, void> SetHasSegments;
    public static delegate* unmanaged[Cdecl]<RCSExporterStorage*, byte, void> SetHasClassification;
    public static delegate* unmanaged[Cdecl]<RCSExporterStorage*, byte, void> SetHasTimestamps;
    public static delegate* unmanaged[Cdecl]<RCSExporterStorage*, ExtendedOctreeImportPoint*, byte> WritePoint;
    public static delegate* unmanaged[Cdecl]<RCSExporterStorage*, delegate* unmanaged[Cdecl]<nint, void>, byte> WriteOutRCS;

    public static delegate* unmanaged[Cdecl]<nint, byte> GetTotalProgress;

    public static delegate* unmanaged[Cdecl]<RCSharedPtrScan*, RCStringStorage*, int*, int*, RCSharedPtrScan*> ScanLoadFile;
    public static delegate* unmanaged[Cdecl]<nint, ulong> ScanGetNumPts;
    public static delegate* unmanaged[Cdecl]<nint, byte> ScanHasColors;
    public static delegate* unmanaged[Cdecl]<nint, byte> ScanHasNormals;
    public static delegate* unmanaged[Cdecl]<nint, RCBoxStorage*, RCBoxStorage*> ScanGetBBox;

    private static Action<int>? _activeIndexProgressCallback;
    private static int _lastIndexPct = -1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnNativeIndexProgress(nint statusPtr)
    {
        if (GetTotalProgress != null && statusPtr != 0)
        {
            int pct = GetTotalProgress(statusPtr);
            if (pct != _lastIndexPct)
            {
                _lastIndexPct = pct;
                _activeIndexProgressCallback?.Invoke(pct);
            }
        }
    }

    private static string? _overrideAdskDir;
    public static void SetOverrideDirectory(string? dir)
    {
        if (!string.IsNullOrWhiteSpace(dir))
            _overrideAdskDir = dir;
    }

    public static string? FindAdskDirectory()
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(_overrideAdskDir))
            candidates.Add(_overrideAdskDir!);

        string? envDir = Environment.GetEnvironmentVariable("RAY2RCS_ADSK_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
            candidates.Add(envDir!);

        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        candidates.AddRange(
        [
            Path.Combine(pf, "Autodesk", "AutoCAD 2027"),
            Path.Combine(pf, "Autodesk", "AutoCAD 2026"),
            Path.Combine(pf, "Autodesk", "AutoCAD 2025"),
            Path.Combine(pf, "Autodesk", "Autodesk ReCap"),
            Path.Combine(pf, "Autodesk", "Navisworks Freedom 2027"),
            Path.Combine(pf, "Autodesk", "Navisworks Freedom 2026"),
            Path.Combine(pf, "Autodesk", "Navisworks Freedom 2025"),
            Path.Combine(pf, "Autodesk", "Navisworks Manage 2027"),
            Path.Combine(pf, "Autodesk", "Navisworks Manage 2026"),
            Path.Combine(pf, "Autodesk", "Navisworks Manage 2025")
        ]);

        foreach (string d in candidates)
        {
            if (Directory.Exists(d) &&
                File.Exists(Path.Combine(d, "AdskRcExport.dll")) &&
                File.Exists(Path.Combine(d, "AdskRcCommon.dll")))
            {
                return d;
            }
        }

        string adskRoot = Path.Combine(pf, "Autodesk");
        if (Directory.Exists(adskRoot))
        {
            try
            {
                foreach (string sub in Directory.GetDirectories(adskRoot))
                {
                    if (File.Exists(Path.Combine(sub, "AdskRcExport.dll")) &&
                        File.Exists(Path.Combine(sub, "AdskRcCommon.dll")))
                    {
                        return sub;
                    }
                }
            }
            catch { }
        }

        return null;
    }

    public static bool TryEnsureLoaded()
    {
        try
        {
            EnsureLoaded();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void EnsureLoaded()
    {
        lock (Sync)
        {
            if (_loaded) return;
            if (sizeof(ExtendedOctreeImportPoint) != 40)
                throw new InvalidOperationException($"ABI mismatch: ExtendedOctreeImportPoint is {sizeof(ExtendedOctreeImportPoint)} bytes (expected 40).");

            string? chosen = FindAdskDirectory();
            if (chosen == null)
                throw new DirectoryNotFoundException(
                    "Could not locate Autodesk Reality Computing SDK DLLs (AdskRcExport.dll / AdskRcCommon.dll). " +
                    "Use the built-in pure-C# .rcs engine (--engine builtin) to convert standalone without AutoCAD, " +
                    "or install Autodesk AutoCAD 2025-2027 / ReCap.");

            AddDllDirectory(chosen);
            // Only add the shared Autodesk Components directory when the chosen host does not bundle its own support libraries.
            bool hostIsSelfContained = File.Exists(Path.Combine(chosen, "xerces-ad-c_3.dll"));
            string sharedComponents = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
                "Autodesk Shared", "Components");
            if (!hostIsSelfContained && Directory.Exists(sharedComponents))
            {
                foreach (string yearDir in Directory.GetDirectories(sharedComponents))
                {
                    AddDllDirectory(yearDir);
                    foreach (string verDir in Directory.GetDirectories(yearDir))
                        AddDllDirectory(verDir);
                }
            }

            uint flags = LOAD_LIBRARY_SEARCH_DEFAULT_DIRS | LOAD_LIBRARY_SEARCH_USER_DIRS;
            nint hCommon = LoadLibraryExW(Path.Combine(chosen, "AdskRcCommon.dll"), 0, flags);
            nint hImport = LoadLibraryExW(Path.Combine(chosen, "AdskRcImport.dll"), 0, flags);
            nint hExport = LoadLibraryExW(Path.Combine(chosen, "AdskRcExport.dll"), 0, flags);
            nint hProjIO = LoadLibraryExW(Path.Combine(chosen, "AdskRcProjectIO.dll"), 0, flags);

            if (hCommon == 0 || hExport == 0)
                throw new DllNotFoundException($"Failed to load AdskRcCommon.dll or AdskRcExport.dll from '{chosen}' (Win32 error {Marshal.GetLastWin32Error()}).");

            RcStringCtorW = (delegate* unmanaged[Cdecl]<RCStringStorage*, char*, RCStringStorage*>)
                NativeLibrary.GetExport(hCommon, "??0RCString@Foundation@RealityComputing@Autodesk@@QEAA@PEB_W@Z");
            RcStringDtor = (delegate* unmanaged[Cdecl]<RCStringStorage*, void>)
                NativeLibrary.GetExport(hCommon, "??1RCString@Foundation@RealityComputing@Autodesk@@QEAA@XZ");
            IndexForNormal = (delegate* unmanaged[Cdecl]<Vec3f*, int>)
                NativeLibrary.GetExport(hCommon, "?indexForNormal@NormalUtils@Foundation@RealityComputing@Autodesk@@SAHAEBU?$RCVector3T@M@234@@Z");
            BoxGetMin = (delegate* unmanaged[Cdecl]<RCBoxStorage*, Vec3d*>)
                NativeLibrary.GetExport(hCommon, "?getMin@RCBox@Foundation@RealityComputing@Autodesk@@QEBAAEBU?$RCVector3T@N@234@XZ");
            BoxGetMax = (delegate* unmanaged[Cdecl]<RCBoxStorage*, Vec3d*>)
                NativeLibrary.GetExport(hCommon, "?getMax@RCBox@Foundation@RealityComputing@Autodesk@@QEBAAEBU?$RCVector3T@N@234@XZ");

            ExporterCtor = (delegate* unmanaged[Cdecl]<RCSExporterStorage*, RCStringStorage*, RCSExporterStorage*>)
                NativeLibrary.GetExport(hExport, "??0?$RCSExporter@UExtendedOctreeImportPoint@ImportExport@RealityComputing@Autodesk@@@ImportExport@RealityComputing@Autodesk@@QEAA@AEBVRCString@Foundation@23@@Z");
            ExporterDtor = (delegate* unmanaged[Cdecl]<RCSExporterStorage*, void>)
                NativeLibrary.GetExport(hExport, "??1?$RCSExporter@UExtendedOctreeImportPoint@ImportExport@RealityComputing@Autodesk@@@ImportExport@RealityComputing@Autodesk@@QEAA@XZ");
            SetIsTerrestrial = (delegate* unmanaged[Cdecl]<RCSExporterStorage*, byte, void>)
                NativeLibrary.GetExport(hExport, "?setIsTerrestrialScan@?$RCSExporter@UExtendedOctreeImportPoint@ImportExport@RealityComputing@Autodesk@@@ImportExport@RealityComputing@Autodesk@@QEAAX_N@Z");
            SetHasRGB = (delegate* unmanaged[Cdecl]<RCSExporterStorage*, byte, void>)
                NativeLibrary.GetExport(hExport, "?setHasRGB@?$RCSExporter@UExtendedOctreeImportPoint@ImportExport@RealityComputing@Autodesk@@@ImportExport@RealityComputing@Autodesk@@QEAAX_N@Z");
            SetHasNormals = (delegate* unmanaged[Cdecl]<RCSExporterStorage*, byte, void>)
                NativeLibrary.GetExport(hExport, "?setHasNormals@?$RCSExporter@UExtendedOctreeImportPoint@ImportExport@RealityComputing@Autodesk@@@ImportExport@RealityComputing@Autodesk@@QEAAX_N@Z");
            SetHasIntensity = (delegate* unmanaged[Cdecl]<RCSExporterStorage*, byte, void>)
                NativeLibrary.GetExport(hExport, "?setHasIntensity@?$RCSExporter@UExtendedOctreeImportPoint@ImportExport@RealityComputing@Autodesk@@@ImportExport@RealityComputing@Autodesk@@QEAAX_N@Z");
            SetHasSegments = (delegate* unmanaged[Cdecl]<RCSExporterStorage*, ulong, void>)
                NativeLibrary.GetExport(hExport, "?setHasSegments@?$RCSExporter@UExtendedOctreeImportPoint@ImportExport@RealityComputing@Autodesk@@@ImportExport@RealityComputing@Autodesk@@QEAAX_K@Z");
            SetHasClassification = (delegate* unmanaged[Cdecl]<RCSExporterStorage*, byte, void>)
                NativeLibrary.GetExport(hExport, "?setHasClassification@?$RCSExporter@UExtendedOctreeImportPoint@ImportExport@RealityComputing@Autodesk@@@ImportExport@RealityComputing@Autodesk@@QEAAX_N@Z");
            SetHasTimestamps = (delegate* unmanaged[Cdecl]<RCSExporterStorage*, byte, void>)
                NativeLibrary.GetExport(hExport, "?setHasTimestamps@?$RCSExporter@UExtendedOctreeImportPoint@ImportExport@RealityComputing@Autodesk@@@ImportExport@RealityComputing@Autodesk@@QEAAX_N@Z");
            WritePoint = (delegate* unmanaged[Cdecl]<RCSExporterStorage*, ExtendedOctreeImportPoint*, byte>)
                NativeLibrary.GetExport(hExport, "?writePoint@?$RCSExporter@UExtendedOctreeImportPoint@ImportExport@RealityComputing@Autodesk@@@ImportExport@RealityComputing@Autodesk@@QEAA_NAEBUExtendedOctreeImportPoint@234@@Z");
            WriteOutRCS = (delegate* unmanaged[Cdecl]<RCSExporterStorage*, delegate* unmanaged[Cdecl]<nint, void>, byte>)
                NativeLibrary.GetExport(hExport, "?writeOutRCS@?$RCSExporter@UExtendedOctreeImportPoint@ImportExport@RealityComputing@Autodesk@@@ImportExport@RealityComputing@Autodesk@@QEAA_NP6AXAEBURCIOStatus@Data@34@@Z@Z");

            if (hImport != 0 && NativeLibrary.TryGetExport(hImport, "?getTotalProgress@RCIOStatus@Data@RealityComputing@Autodesk@@QEBAEXZ", out nint pProg))
                GetTotalProgress = (delegate* unmanaged[Cdecl]<nint, byte>)pProg;

            if (hProjIO != 0)
            {
                if (NativeLibrary.TryGetExport(hProjIO, "?loadFile@RCScan@Data@RealityComputing@Autodesk@@SA?AV?$RCSharedPtr@VRCScan@Data@RealityComputing@Autodesk@@@Foundation@34@AEBVRCString@634@AEBW4RCFileAccess@234@AEAW4RCCode@634@@Z", out nint pLoad))
                    ScanLoadFile = (delegate* unmanaged[Cdecl]<RCSharedPtrScan*, RCStringStorage*, int*, int*, RCSharedPtrScan*>)pLoad;
                if (NativeLibrary.TryGetExport(hProjIO, "?getNumberOfPoints@RCScan@Data@RealityComputing@Autodesk@@QEBA_KXZ", out nint pNum))
                    ScanGetNumPts = (delegate* unmanaged[Cdecl]<nint, ulong>)pNum;
                if (NativeLibrary.TryGetExport(hProjIO, "?hasColors@RCScan@Data@RealityComputing@Autodesk@@QEBA_NXZ", out nint pCol))
                    ScanHasColors = (delegate* unmanaged[Cdecl]<nint, byte>)pCol;
                if (NativeLibrary.TryGetExport(hProjIO, "?hasNormals@RCScan@Data@RealityComputing@Autodesk@@QEBA_NXZ", out nint pNrm))
                    ScanHasNormals = (delegate* unmanaged[Cdecl]<nint, byte>)pNrm;
                if (NativeLibrary.TryGetExport(hProjIO, "?getBoundingBox@RCScan@Data@RealityComputing@Autodesk@@QEBA?AURCBox@Foundation@34@XZ", out nint pBox))
                    ScanGetBBox = (delegate* unmanaged[Cdecl]<nint, RCBoxStorage*, RCBoxStorage*>)pBox;
            }

            LoadedDllDir = chosen;
            _loaded = true;
        }
    }

    public static bool RunWriteOutRcs(RCSExporterStorage* exporter, Action<int>? onProgress)
    {
        _activeIndexProgressCallback = onProgress;
        _lastIndexPct = -1;
        try
        {
            delegate* unmanaged[Cdecl]<nint, void> cb = &OnNativeIndexProgress;
            return WriteOutRCS(exporter, cb) != 0;
        }
        finally
        {
            _activeIndexProgressCallback = null;
        }
    }

    public static RcsVerificationInfo VerifyRcsFile(string rcsPath, bool verbose = false)
    {
        var info = new RcsVerificationInfo();
        if (!File.Exists(rcsPath)) return info;

        Span<byte> hdr = stackalloc byte[0x200];
        long fileLen;
        using (var fs = new FileStream(rcsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            fileLen = fs.Length;
            if (fileLen < 0x1812D) return info;
            fs.ReadExactly(hdr);
        }

        // ADOCT v3.2 binary header layout (verified against AutoCAD 2027 / ReCap .rcs files):
        // +0x00..0x04: "ADOCT"
        // +0x08: uint32 major (3), +0x0C: uint32 minor (2)
        // +0x10..0x27: double translation[3]
        // +0xA0..0xB7: double localMin[3]
        // +0xB8..0xCF: double localMax[3]
        // +0xD8: ulong pointCount
        // +0xE0: byte hasRgb, +0xE1: byte hasNormals, +0xE2: byte hasIntensity
        // +0x129: uint32 sectionCount, followed by 24-byte (kind, offset, size) entries
        if (hdr[0] != (byte)'A' || hdr[1] != (byte)'D' || hdr[2] != (byte)'O' || hdr[3] != (byte)'C' || hdr[4] != (byte)'T')
            return info;

        uint secCount = BitConverter.ToUInt32(hdr[0x129..0x12D]);
        if (secCount == 0 || secCount > 8) return info;
        bool hasLeaves = false, hasPoints = false;
        for (int s = 0; s < secCount; s++)
        {
            int at = 0x12D + s * 24;
            ulong kind = BitConverter.ToUInt64(hdr[at..(at + 8)]);
            ulong off = BitConverter.ToUInt64(hdr[(at + 8)..(at + 16)]);
            ulong sz = BitConverter.ToUInt64(hdr[(at + 16)..(at + 24)]);
            if (off + sz > (ulong)fileLen) return info;
            if (kind == 2) hasLeaves = true;
            if (kind == 1) hasPoints = true;
        }
        if (!hasLeaves || !hasPoints) return info;

        uint major = BitConverter.ToUInt32(hdr[0x08..0x0C]);
        uint minor = BitConverter.ToUInt32(hdr[0x0C..0x10]);
        double tx = BitConverter.ToDouble(hdr[0x10..0x18]);
        double ty = BitConverter.ToDouble(hdr[0x18..0x20]);
        double tz = BitConverter.ToDouble(hdr[0x20..0x28]);

        double lminX = BitConverter.ToDouble(hdr[0xA0..0xA8]);
        double lminY = BitConverter.ToDouble(hdr[0xA8..0xB0]);
        double lminZ = BitConverter.ToDouble(hdr[0xB0..0xB8]);

        double lmaxX = BitConverter.ToDouble(hdr[0xB8..0xC0]);
        double lmaxY = BitConverter.ToDouble(hdr[0xC0..0xC8]);
        double lmaxZ = BitConverter.ToDouble(hdr[0xC8..0xD0]);

        info.Verified = true;
        info.PointCount = BitConverter.ToUInt64(hdr[0xD8..0xE0]);
        info.HasRgb = hdr[0xE0] != 0;
        info.HasNormals = hdr[0xE1] != 0;
        info.Min = new Vec3d(tx + lminX, ty + lminY, tz + lminZ);
        info.Max = new Vec3d(tx + lmaxX, ty + lmaxY, tz + lmaxZ);

        if (verbose)
        {
            Console.WriteLine($"[Verify] ADOCT v{major}.{minor} OK | Points={info.PointCount:N0} | RGB={info.HasRgb} | Normals={info.HasNormals}");
            Console.WriteLine($"[Verify] WCS Bounds: Min=({info.Min.X:F3}, {info.Min.Y:F3}, {info.Min.Z:F3}) Max=({info.Max.X:F3}, {info.Max.Y:F3}, {info.Max.Z:F3})");
        }
        return info;
    }
}
