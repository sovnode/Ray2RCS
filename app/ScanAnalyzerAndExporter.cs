using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ray2RCS;

public struct PreviewPoint
{
    // Raw coordinates in meters + Leveled coordinates in meters (floor at Z=0, before Rz rotation)
    public float RawX, RawY, RawZ;
    public float LeveledX, LeveledY, LeveledZ;
    public byte R, G, B;
}

public sealed class ScanAnalysis
{
    public DiscoveredScan Discovery { get; set; } = new();
    public long PointCount { get; set; }
    public bool HasRgb { get; set; }
    public bool HasNormals { get; set; }
    public bool HasIntensity { get; set; }

    public double FloorTiltDeg { get; set; }
    public double ZFloorAfterLevelM { get; set; }
    public double[] LevelMatrix { get; set; } = Mat3.Identity();
    public double RawFloorZ0M { get; set; }

    public double AutoWallDeg { get; set; }
    public Vec3d RawMinM { get; set; }
    public Vec3d RawMaxM { get; set; }
    public Vec3d AlignedMinM { get; set; }
    public Vec3d AlignedMaxM { get; set; }

    [JsonIgnore]
    public PreviewPoint[] PreviewPoints { get; set; } = [];

    public double ElapsedSec { get; set; }
}

public sealed class ConvertOptions
{
    public string InputPath { get; set; } = "";
    public string OutputRcsPath { get; set; } = "";
    public string Units { get; set; } = "inches"; // inches | feet | meters
    public double? CustomScale { get; set; }
    public bool AutoLevelFloor { get; set; } = true;
    public bool AutoSquareWalls { get; set; } = true;
    public double? ExplicitWallAngleDeg { get; set; }
    public double ExtraRotationDeg { get; set; } = 0.0;
    public bool IncludeNormals { get; set; } = true;
    public string OriginMode { get; set; } = "lower-left"; // lower-left | walk-start | raw
    public string RcsEngine { get; set; } = "auto"; // auto | builtin | adsk
    public bool HasCrop { get; set; }
    public bool CropInOutputUnits { get; set; }
    // CropMin/CropMax in aligned meters (after leveling + Z rotation, before origin shift)
    public double CropMinX, CropMaxX, CropMinY, CropMaxY, CropMinZ, CropMaxZ;

    public double GetScaleFromMeters()
    {
        if (CustomScale is > 0) return CustomScale.Value;
        return Units.ToLowerInvariant() switch
        {
            "feet" or "ft" => ScanMath.FeetPerMeter,
            "mm" or "millimeters" => 1000.0,
            "meters" or "m" => 1.0,
            _ => ScanMath.InchesPerMeter
        };
    }

    public string NormalizedUnitName() => Units.ToLowerInvariant() switch
    {
        "feet" or "ft" => "feet",
        "mm" or "millimeters" => "mm",
        "meters" or "m" => "meters",
        _ => "inches"
    };
}

public sealed class ConvertResult
{
    public string Status { get; set; } = "ok";
    public string SourceFile { get; set; } = "";
    public string OutputRcs { get; set; } = "";
    public string OutputFormat { get; set; } = "rcs";
    public string SidecarJson { get; set; } = "";
    public long OutputBytes { get; set; }
    public string SdkDllDir { get; set; } = "";
    public bool RgbMergedFromSibling { get; set; }
    public string NormalsSource { get; set; } = "source";
    public string Units { get; set; } = "meters";
    public string FileUnits { get; set; } = "meters";
    public string RequestedUnits { get; set; } = "inches";
    public double ScaleFromMeters { get; set; }
    public string OriginMode { get; set; } = "lower-left";
    public bool FloorLeveled { get; set; }
    public double FloorTiltRemovedDeg { get; set; }
    public double ZFloorAfterLevelM { get; set; }
    public bool WallSquared { get; set; }
    public double WallAngleDeg { get; set; }
    public double ExtraRotationDeg { get; set; }
    public double TotalZRotationDeg { get; set; }
    public bool NormalsIncluded { get; set; }
    public bool CropApplied { get; set; }
    public long SourcePoints { get; set; }
    public long ExportedPoints { get; set; }
    public double[] OutputMin { get; set; } = [0, 0, 0];
    public double[] OutputMax { get; set; } = [0, 0, 0];
    public double[][] Rotation3x3 { get; set; } = [];
    public double[] TranslationOutputUnits { get; set; } = [0, 0, 0];
    public bool VerifiedByRcScan { get; set; }
    public ulong VerifiedPoints { get; set; }
    public bool VerifiedHasRgb { get; set; }
    public bool VerifiedHasNormals { get; set; }
    public double[] VerifiedMin { get; set; } = [0, 0, 0];
    public double[] VerifiedMax { get; set; } = [0, 0, 0];
    public double ElapsedSec { get; set; }
}

internal static class Mat3
{
    public static double[] Identity() => [1, 0, 0, 0, 1, 0, 0, 0, 1];

    public static double[] Mul(double[] a, double[] b)
    {
        double[] c = new double[9];
        for (int r = 0; r < 3; r++)
            for (int col = 0; col < 3; col++)
                c[r * 3 + col] = a[r * 3 + 0] * b[0 * 3 + col] + a[r * 3 + 1] * b[1 * 3 + col] + a[r * 3 + 2] * b[2 * 3 + col];
        return c;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d Apply(double[] m, double x, double y, double z) => new(
        m[0] * x + m[1] * y + m[2] * z,
        m[3] * x + m[4] * y + m[5] * z,
        m[6] * x + m[7] * y + m[8] * z);

    public static double[] RotZ(double deg)
    {
        double rad = deg * Math.PI / 180.0;
        double c = Math.Cos(rad), s = Math.Sin(rad);
        return [c, -s, 0, s, c, 0, 0, 0, 1];
    }

    public static double[][] ToJagged(double[] m) =>
    [
        [m[0], m[1], m[2]],
        [m[3], m[4], m[5]],
        [m[6], m[7], m[8]]
    ];
}

public static class ScanMath
{
    public const double InchesPerMeter = 39.37007874015748;
    public const double FeetPerMeter = 3.280839895013123;

    public static double[] MakeLevelMatrix(double nx, double ny, double nz)
    {
        double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (len < 1e-12) return Mat3.Identity();
        nx /= len; ny /= len; nz /= len;
        if (nz < 0) { nx = -nx; ny = -ny; nz = -nz; }
        double vx = ny, vy = -nx;
        double s2 = vx * vx + vy * vy;
        if (s2 < 1e-18) return Mat3.Identity();
        double k = (1.0 - nz) / s2;
        return
        [
            1.0 - vy * vy * k,  vx * vy * k,        vy,
            vx * vy * k,        1.0 - vx * vx * k, -vx,
           -vy,                 vx,                 1.0 - (vx * vx + vy * vy) * k
        ];
    }

    private static bool Solve3x3(double[,] a, double[] b, double[] x)
    {
        double[,] m = new double[3, 4];
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++) m[r, c] = a[r, c];
            m[r, 3] = b[r];
        }
        for (int col = 0; col < 3; col++)
        {
            int piv = col;
            for (int r = col + 1; r < 3; r++)
                if (Math.Abs(m[r, col]) > Math.Abs(m[piv, col])) piv = r;
            if (Math.Abs(m[piv, col]) < 1e-14) return false;
            if (piv != col)
                for (int c = col; c < 4; c++) (m[col, c], m[piv, c]) = (m[piv, c], m[col, c]);
            double div = m[col, col];
            for (int c = col; c < 4; c++) m[col, c] /= div;
            for (int r = 0; r < 3; r++)
            {
                if (r == col) continue;
                double f = m[r, col];
                for (int c = col; c < 4; c++) m[r, c] -= f * m[col, c];
            }
        }
        for (int i = 0; i < 3; i++) x[i] = m[i, 3];
        return true;
    }

    public static double ComputeWallAngle(List<double> xs, List<double> ys)
    {
        int n = xs.Count;
        if (n < 50) return 0.0;
        double mx = 0, my = 0;
        for (int i = 0; i < n; i++) { mx += xs[i]; my += ys[i]; }
        mx /= n; my /= n;

        double[] cx = new double[n];
        double[] cy = new double[n];
        double maxR = 1.0;
        for (int i = 0; i < n; i++)
        {
            cx[i] = xs[i] - mx;
            cy[i] = ys[i] - my;
            double r = Math.Sqrt(cx[i] * cx[i] + cy[i] * cy[i]);
            if (r > maxR) maxR = r;
        }
        maxR += 1.0;
        const double binSize = 0.05;
        int numBins = (int)Math.Ceiling(2.0 * maxR / binSize) + 2;
        uint[] hx = new uint[numBins];
        uint[] hy = new uint[numBins];
        double invBin = 1.0 / binSize;

        double Score(double deg)
        {
            double rad = deg * Math.PI / 180.0;
            double ca = Math.Cos(rad), sa = Math.Sin(rad);
            Array.Clear(hx);
            Array.Clear(hy);
            for (int i = 0; i < n; i++)
            {
                double px = ca * cx[i] + sa * cy[i];
                double py = -sa * cx[i] + ca * cy[i];
                int ix = (int)((px + maxR) * invBin);
                int iy = (int)((py + maxR) * invBin);
                if ((uint)ix < (uint)numBins) hx[ix]++;
                if ((uint)iy < (uint)numBins) hy[iy]++;
            }
            double sum = 0;
            for (int b = 0; b < numBins; b++)
            {
                double vx = hx[b], vy = hy[b];
                sum += vx * vx + vy * vy;
            }
            return sum;
        }

        double bestCoarse = 0, bestScore = -1;
        for (int i = 0; i < 180; i++)
        {
            double a = i * 0.5;
            double sc = Score(a);
            if (sc > bestScore) { bestScore = sc; bestCoarse = a; }
        }
        double bestFine = bestCoarse;
        for (int i = -25; i <= 25; i++)
        {
            double a = bestCoarse + i * 0.02;
            double sc = Score(a);
            if (sc > bestScore) { bestScore = sc; bestFine = a; }
        }
        double res = bestFine % 90.0;
        if (res < 0) res += 90.0;
        return res;
    }

    public static ScanAnalysis Analyze(string inputPath, bool preferNormals, int maxPreviewPoints = 260000)
    {
        var sw = Stopwatch.StartNew();
        DiscoveredScan disc = DiscoveredScan.Resolve(inputPath, preferNormals);
        using var reader = new CloudReader(disc.ChosenFile);

        var res = new ScanAnalysis
        {
            Discovery = disc,
            PointCount = reader.PointCount,
            HasRgb = reader.HasRgb,
            HasNormals = reader.HasNormals,
            HasIntensity = reader.HasIntensity
        };

        const int targetSamples = 550000;
        long step = Math.Max(1, reader.PointCount / targetSamples);
        var samples = new List<RawPoint>((int)(reader.PointCount / step + 16));

        Vec3d rawMin = new(1e30, 1e30, 1e30);
        Vec3d rawMax = new(-1e30, -1e30, -1e30);

        for (long i = 0; i < reader.PointCount; i += step)
        {
            if (!reader.ReadPoint(i, out RawPoint rp)) continue;
            samples.Add(rp);
            if (rp.X < rawMin.X) rawMin.X = rp.X;
            if (rp.Y < rawMin.Y) rawMin.Y = rp.Y;
            if (rp.Z < rawMin.Z) rawMin.Z = rp.Z;
            if (rp.X > rawMax.X) rawMax.X = rp.X;
            if (rp.Y > rawMax.Y) rawMax.Y = rp.Y;
            if (rp.Z > rawMax.Z) rawMax.Z = rp.Z;
        }
        if (samples.Count < 50)
            throw new InvalidDataException("Too few valid finite 3D points in scan.");

        res.RawMinM = rawMin;
        res.RawMaxM = rawMax;

        // 1. Floor histogram (2 cm bins across P0.5..P99.5)
        double[] zs = new double[samples.Count];
        for (int i = 0; i < samples.Count; i++) zs[i] = samples[i].Z;
        Array.Sort(zs);
        double zLo = zs[(int)(zs.Length * 0.005)];
        double zHi = zs[(int)(zs.Length * 0.995)];
        if (zHi - zLo < 0.05) { zLo = zs[0]; zHi = zs[^1] + 0.05; }

        int nBins = Math.Max(4, (int)Math.Ceiling((zHi - zLo) / 0.02) + 1);
        int[] zHist = new int[nBins];
        foreach (var s in samples)
        {
            int b = (int)((s.Z - zLo) / 0.02);
            if ((uint)b < (uint)nBins) zHist[b]++;
        }
        int maxLowBin = Math.Max(1, nBins / 2);
        int bestBin = 0;
        for (int b = 1; b < maxLowBin; b++)
            if (zHist[b] > zHist[bestBin]) bestBin = b;
        double floor0 = zLo + bestBin * 0.02 + 0.01;
        res.RawFloorZ0M = floor0;

        // 2. Trimmed least-squares floor plane fit within +-6 cm
        var floorPts = new List<Vec3d>(samples.Count / 4);
        foreach (var s in samples)
            if (Math.Abs(s.Z - floor0) < 0.06) floorPts.Add(new Vec3d(s.X, s.Y, s.Z));

        if (floorPts.Count >= 30)
        {
            var cur = floorPts;
            double a0 = 0, a1 = 0, a2 = floor0;
            for (int iter = 0; iter < 4 && cur.Count >= 20; iter++)
            {
                double[,] ata = new double[3, 3];
                double[] atb = new double[3];
                double cx0 = cur[0].X, cy0 = cur[0].Y;
                foreach (var p in cur)
                {
                    double dx = p.X - cx0, dy = p.Y - cy0;
                    ata[0, 0] += dx * dx; ata[0, 1] += dx * dy; ata[0, 2] += dx;
                    ata[1, 0] += dy * dx; ata[1, 1] += dy * dy; ata[1, 2] += dy;
                    ata[2, 0] += dx;      ata[2, 1] += dy;      ata[2, 2] += 1.0;
                    atb[0] += dx * p.Z;   atb[1] += dy * p.Z;   atb[2] += p.Z;
                }
                double[] sol = new double[3];
                if (!Solve3x3(ata, atb, sol)) break;
                a0 = sol[0];
                a1 = sol[1];
                a2 = sol[2] - a0 * cx0 - a1 * cy0;

                double[] resids = new double[cur.Count];
                double[] sortedR = new double[cur.Count];
                for (int i = 0; i < cur.Count; i++)
                {
                    double r = Math.Abs(a0 * cur[i].X + a1 * cur[i].Y + a2 - cur[i].Z);
                    resids[i] = r;
                    sortedR[i] = r;
                }
                Array.Sort(sortedR);
                double thresh = Math.Max(0.02, sortedR[(int)(sortedR.Length * 0.80)]);
                var next = new List<Vec3d>(cur.Count);
                for (int i = 0; i < cur.Count; i++)
                    if (resids[i] <= thresh) next.Add(cur[i]);
                if (next.Count < 20) break;
                cur = next;
            }
            double nx = -a0, ny = -a1, nz = 1.0;
            double nlen = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            res.FloorTiltDeg = Math.Acos(Math.Clamp(1.0 / nlen, -1.0, 1.0)) * 180.0 / Math.PI;
            res.LevelMatrix = MakeLevelMatrix(nx, ny, nz);
        }

        if (floorPts.Count > 0)
        {
            double[] fz = new double[floorPts.Count];
            for (int i = 0; i < floorPts.Count; i++)
                fz[i] = Mat3.Apply(res.LevelMatrix, floorPts[i].X, floorPts[i].Y, floorPts[i].Z).Z;
            Array.Sort(fz);
            double med = fz[fz.Length / 2];
            var tight = fz.Where(v => Math.Abs(v - med) < 0.05).ToArray();
            res.ZFloorAfterLevelM = tight.Length > 0 ? tight[tight.Length / 2] : med;
        }
        else
        {
            res.ZFloorAfterLevelM = floor0;
        }

        // 3. Level sampled points and find dominant wall angle
        var leveled = new Vec3d[samples.Count];
        var bandX = new List<double>(samples.Count / 2);
        var bandY = new List<double>(samples.Count / 2);

        for (int i = 0; i < samples.Count; i++)
        {
            Vec3d lp = Mat3.Apply(res.LevelMatrix, samples[i].X, samples[i].Y, samples[i].Z);
            lp.Z -= res.ZFloorAfterLevelM;
            leveled[i] = lp;
            if (lp.Z is > 2.2 and < 6.0)
            {
                bandX.Add(lp.X);
                bandY.Add(lp.Y);
            }
        }
        if (bandX.Count < 15000)
        {
            bandX.Clear(); bandY.Clear();
            foreach (var lp in leveled)
            {
                if (lp.Z is > 0.8 and < 4.0) { bandX.Add(lp.X); bandY.Add(lp.Y); }
            }
        }
        if (bandX.Count < 1000)
        {
            foreach (var lp in leveled) { bandX.Add(lp.X); bandY.Add(lp.Y); }
        }

        double alpha = ComputeWallAngle(bandX, bandY);
        double[] r0 = Mat3.RotZ(-alpha);
        double xmin0 = 1e30, xmax0 = -1e30, ymin0 = 1e30, ymax0 = -1e30;
        foreach (var lp in leveled)
        {
            Vec3d rp2 = Mat3.Apply(r0, lp.X, lp.Y, lp.Z);
            if (rp2.X < xmin0) xmin0 = rp2.X;
            if (rp2.X > xmax0) xmax0 = rp2.X;
            if (rp2.Y < ymin0) ymin0 = rp2.Y;
            if (rp2.Y > ymax0) ymax0 = rp2.Y;
        }
        if ((ymax0 - ymin0) > (xmax0 - xmin0))
            alpha += 90.0;
        res.AutoWallDeg = alpha;

        double[] rFinal = Mat3.RotZ(-res.AutoWallDeg);
        Vec3d alMin = new(1e30, 1e30, 1e30), alMax = new(-1e30, -1e30, -1e30);
        foreach (var lp in leveled)
        {
            Vec3d rp2 = Mat3.Apply(rFinal, lp.X, lp.Y, lp.Z);
            if (rp2.X < alMin.X) alMin.X = rp2.X;
            if (rp2.Y < alMin.Y) alMin.Y = rp2.Y;
            if (rp2.Z < alMin.Z) alMin.Z = rp2.Z;
            if (rp2.X > alMax.X) alMax.X = rp2.X;
            if (rp2.Y > alMax.Y) alMax.Y = rp2.Y;
            if (rp2.Z > alMax.Z) alMax.Z = rp2.Z;
        }
        res.AlignedMinM = alMin;
        res.AlignedMaxM = alMax;

        if (maxPreviewPoints > 0)
        {
            int pStep = Math.Max(1, samples.Count / maxPreviewPoints);
            var prev = new List<PreviewPoint>(samples.Count / pStep + 4);
            for (int i = 0; i < samples.Count; i += pStep)
            {
                byte pr = samples[i].R, pg = samples[i].G, pb = samples[i].B;
                if (!reader.HasRgb)
                {
                    byte v = (byte)Math.Clamp((leveled[i].Z + 0.5) / 8.0 * 210.0 + 30.0, 25.0, 245.0);
                    pr = pg = pb = v;
                }
                prev.Add(new PreviewPoint
                {
                    RawX = (float)samples[i].X,
                    RawY = (float)samples[i].Y,
                    RawZ = (float)samples[i].Z,
                    LeveledX = (float)leveled[i].X,
                    LeveledY = (float)leveled[i].Y,
                    LeveledZ = (float)leveled[i].Z,
                    R = pr, G = pg, B = pb
                });
            }
            res.PreviewPoints = prev.ToArray();
        }

        sw.Stop();
        res.ElapsedSec = sw.Elapsed.TotalSeconds;
        return res;
    }

    public static unsafe ConvertResult ConvertToRcs(
        ConvertOptions opt,
        ScanAnalysis? precomputedAnalysis = null,
        Action<string, int>? onProgress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        string outPath = Path.GetFullPath(opt.OutputRcsPath);
        ExportFormat outFmt = OpenCloudWriters.ResolveFormat(outPath);

        bool useBuiltInRcs = false;
        if (outFmt == ExportFormat.Rcs)
        {
            string eng = (opt.RcsEngine ?? "auto").Trim().ToLowerInvariant();
            if (eng is "builtin" or "built-in" or "native" or "csharp" or "standalone")
            {
                useBuiltInRcs = true;
            }
            else if (eng is "adsk" or "autodesk" or "sdk")
            {
                AdskRcBridge.EnsureLoaded();
                useBuiltInRcs = false;
            }
            else
            {
                // Auto mode: prefer installed Autodesk AutoCAD/ReCap SDK if present; otherwise use built-in pure-C# engine
                useBuiltInRcs = !AdskRcBridge.TryEnsureLoaded();
            }
        }

        ScanAnalysis ar = precomputedAnalysis ?? Analyze(opt.InputPath, opt.IncludeNormals, maxPreviewPoints: 0);
        // Ensure chosen file matches opt.IncludeNormals if precomputed analysis came from different toggle
        DiscoveredScan disc = DiscoveredScan.Resolve(opt.InputPath, opt.IncludeNormals);

        using var reader = new CloudReader(disc.ChosenFile);

        var merger = new VoxelAttributeMerger();
        merger.PrepareSources(disc, reader, opt.IncludeNormals, onProgress, ct);

        double requestedScale = opt.GetScaleFromMeters();
        string requestedUnitName = opt.NormalizedUnitName();

        // Autodesk ADOCT v3.2 (.rcs) has no linear-unit field; AutoCAD always reads standalone .rcs
        // coordinates as meters and applies INSUNITS scaling on attach (e.g., 39.37008x for INSUNITS=1).
        // Write standard metric coordinates into .rcs for both engines unless an explicit --scale is passed.
        bool rcsUsesNativeMeters = outFmt == ExportFormat.Rcs && !(opt.CustomScale is > 0);
        double scale = rcsUsesNativeMeters ? 1.0 : requestedScale;
        string unitName = rcsUsesNativeMeters
            ? "meters"
            : (opt.CustomScale is > 0 ? "custom" : requestedUnitName);

        double cMinX = opt.CropMinX, cMaxX = opt.CropMaxX;
        double cMinY = opt.CropMinY, cMaxY = opt.CropMaxY;
        double cMinZ = opt.CropMinZ, cMaxZ = opt.CropMaxZ;
        if (opt.HasCrop && opt.CropInOutputUnits)
        {
            cMinX /= requestedScale; cMaxX /= requestedScale;
            cMinY /= requestedScale; cMaxY /= requestedScale;
            cMinZ /= requestedScale; cMaxZ /= requestedScale;
        }
        if (cMinX > cMaxX) (cMinX, cMaxX) = (cMaxX, cMinX);
        if (cMinY > cMaxY) (cMinY, cMaxY) = (cMaxY, cMinY);
        if (cMinZ > cMaxZ) (cMinZ, cMaxZ) = (cMaxZ, cMinZ);

        double[] L = opt.AutoLevelFloor ? ar.LevelMatrix : Mat3.Identity();
        double zFloor = opt.AutoLevelFloor ? ar.ZFloorAfterLevelM : 0.0;

        double wallDeg = opt.ExplicitWallAngleDeg ?? (opt.AutoSquareWalls ? ar.AutoWallDeg : 0.0);
        double totalZRotDeg = -wallDeg + opt.ExtraRotationDeg;
        double[] R = Mat3.RotZ(totalZRotDeg);
        double[] M = Mat3.Mul(R, L);
        double dzAlign = -zFloor;

        double m0 = M[0], m1 = M[1], m2 = M[2];
        double m3 = M[3], m4 = M[4], m5 = M[5];
        double m6 = M[6], m7 = M[7], m8 = M[8];

        onProgress?.Invoke("Scanning bounds and crop filter", 0);

        long keptCount = 0;
        Vec3d keptMinM = new(1e30, 1e30, 1e30);
        Vec3d keptMaxM = new(-1e30, -1e30, -1e30);
        double sumAx = 0, sumAy = 0, sumAz = 0;
        bool hasCrop = opt.HasCrop;
        bool accumPca = merger.NeedsPcaNormals;

        for (long i = 0; i < reader.PointCount; i++)
        {
            if ((i & 0xFFFFF) == 0) ct.ThrowIfCancellationRequested();
            if (!reader.ReadPoint(i, out RawPoint rp)) continue;

            double ax = m0 * rp.X + m1 * rp.Y + m2 * rp.Z;
            double ay = m3 * rp.X + m4 * rp.Y + m5 * rp.Z;
            double az = m6 * rp.X + m7 * rp.Y + m8 * rp.Z + dzAlign;

            if (hasCrop && (ax < cMinX || ax > cMaxX || ay < cMinY || ay > cMaxY || az < cMinZ || az > cMaxZ))
                continue;

            keptCount++;
            sumAx += ax; sumAy += ay; sumAz += az;
            if (ax < keptMinM.X) keptMinM.X = ax;
            if (ay < keptMinM.Y) keptMinM.Y = ay;
            if (az < keptMinM.Z) keptMinM.Z = az;
            if (ax > keptMaxM.X) keptMaxM.X = ax;
            if (ay > keptMaxM.Y) keptMaxM.Y = ay;
            if (az > keptMaxM.Z) keptMaxM.Z = az;

            if (accumPca)
                merger.AccumulateAlignedPointForPca(ax, ay, az);
        }

        if (keptCount == 0)
            throw new InvalidOperationException("Zero points remain inside the selected crop bounds.");

        if (accumPca)
        {
            Vec3d interiorCenter = new(
                sumAx / keptCount,
                sumAy / keptCount,
                Math.Max(1.4, sumAz / keptCount));
            merger.SolvePcaNormals(interiorCenter, onProgress, ct);
        }

        Vec3d postShiftM = new(0, 0, 0);
        string originMode = opt.OriginMode.ToLowerInvariant();
        if (originMode == "lower-left")
        {
            postShiftM.X = -keptMinM.X;
            postShiftM.Y = -keptMinM.Y;
            postShiftM.Z = 0.0; // Keep Z = 0 locked to finished floor elevation
        }
        else if (originMode == "walk-start" && disc.HasWalkStart)
        {
            Vec3d ws = Mat3.Apply(M, disc.WalkStartRawM.X, disc.WalkStartRawM.Y, disc.WalkStartRawM.Z);
            postShiftM.X = -ws.X;
            postShiftM.Y = -ws.Y;
            postShiftM.Z = 0.0;
        }

        Vec3d minOutUnits = new(
            (keptMinM.X + postShiftM.X) * scale,
            (keptMinM.Y + postShiftM.Y) * scale,
            (keptMinM.Z + postShiftM.Z) * scale);
        Vec3d maxOutUnits = new(
            (keptMaxM.X + postShiftM.X) * scale,
            (keptMaxM.Y + postShiftM.Y) * scale,
            (keptMaxM.Z + postShiftM.Z) * scale);

        string outDir = Path.GetDirectoryName(outPath) ?? Directory.GetCurrentDirectory();
        Directory.CreateDirectory(outDir);
        if (File.Exists(outPath)) File.Delete(outPath);

        bool useNormals = opt.IncludeNormals;
        bool useIntensity = reader.HasIntensity;
        bool primaryHasRgb = reader.HasRgb;
        bool primaryHasNormals = reader.HasNormals;

        string normalsSource = !useNormals
            ? "none"
            : primaryHasNormals
                ? "source"
                : merger.HasSiblingNormals
                    ? "merged-sibling+pca"
                    : "pca-estimated";

        RcsVerificationInfo ver;

        if (outFmt == ExportFormat.Rcs && useBuiltInRcs)
        {
            using (var rcsWriter = new RcsOctreeWriter(
                outPath, minOutUnits, maxOutUnits,
                hasColor: true, hasNormals: useNormals, hasIntensity: useIntensity))
            {
                long streamed = 0;
                int lastPct = -1;

                for (long i = 0; i < reader.PointCount; i++)
                {
                    if ((i & 0x7FFFF) == 0) ct.ThrowIfCancellationRequested();
                    if (!reader.ReadPoint(i, out RawPoint rp)) continue;

                    double ax = m0 * rp.X + m1 * rp.Y + m2 * rp.Z;
                    double ay = m3 * rp.X + m4 * rp.Y + m5 * rp.Z;
                    double az = m6 * rp.X + m7 * rp.Y + m8 * rp.Z + dzAlign;

                    if (hasCrop && (ax < cMinX || ax > cMaxX || ay < cMinY || ay > cMaxY || az < cMinZ || az > cMaxZ))
                        continue;

                    merger.ResolveRgb(in rp, primaryHasRgb, az, out byte cr, out byte cg, out byte cb);
                    Vec3f nf = useNormals
                        ? merger.ResolveAlignedNormal(in rp, primaryHasNormals, M, ax, ay, az)
                        : default;

                    double px = (ax + postShiftM.X) * scale;
                    double py = (ay + postShiftM.Y) * scale;
                    double pz = (az + postShiftM.Z) * scale;

                    rcsWriter.WritePoint(px, py, pz, cr, cg, cb, nf.X, nf.Y, nf.Z, useIntensity ? rp.Intensity : (byte)0);
                    streamed++;

                    int pct = (int)(streamed * 100 / keptCount);
                    if (pct != lastPct && (pct % 2 == 0 || pct == 100))
                    {
                        lastPct = pct;
                        onProgress?.Invoke("Partitioning points into octree buckets", pct);
                    }
                }

                onProgress?.Invoke("Building spatial octree (.rcs)", 0);
                rcsWriter.Finish(onProgress, ct);
            }

            if (!File.Exists(outPath))
                throw new IOException("Built-in RCS octree writer failed to create the output .rcs file.");

            onProgress?.Invoke("Verifying output .rcs scan", 100);
            ver = AdskRcBridge.VerifyRcsFile(outPath);
            if (!ver.Verified)
                throw new IOException("Failed verification on built-in .rcs output file.");
        }
        else if (outFmt == ExportFormat.Rcs)
        {
            string localTmp = Path.Combine(outDir, "_ray2rcs_tmp_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(localTmp);
            string? prevTemp = Environment.GetEnvironmentVariable("TEMP");
            string? prevTmp = Environment.GetEnvironmentVariable("TMP");
            Environment.SetEnvironmentVariable("TEMP", localTmp);
            Environment.SetEnvironmentVariable("TMP", localTmp);

            bool writeOk = false;
            try
            {
                RCStringStorage rcOut = default;
                fixed (char* pw = outPath)
                {
                    AdskRcBridge.RcStringCtorW(&rcOut, pw);
                }

                RCSExporterStorage exporter = default;
                AdskRcBridge.ExporterCtor(&exporter, &rcOut);
                try
                {
                    AdskRcBridge.SetIsTerrestrial(&exporter, 0);
                    AdskRcBridge.SetHasRGB(&exporter, 1);
                    AdskRcBridge.SetHasNormals(&exporter, (byte)(useNormals ? 1 : 0));
                    AdskRcBridge.SetHasIntensity(&exporter, (byte)(useIntensity ? 1 : 0));
                    AdskRcBridge.SetHasSegments(&exporter, 0);
                    AdskRcBridge.SetHasClassification(&exporter, 0);
                    AdskRcBridge.SetHasTimestamps(&exporter, 0);

                    ExtendedOctreeImportPoint pt = default;
                    pt.Rgba[3] = 255;

                    long streamed = 0;
                    int lastPct = -1;

                    for (long i = 0; i < reader.PointCount; i++)
                    {
                        if ((i & 0x7FFFF) == 0) ct.ThrowIfCancellationRequested();
                        if (!reader.ReadPoint(i, out RawPoint rp)) continue;

                        double ax = m0 * rp.X + m1 * rp.Y + m2 * rp.Z;
                        double ay = m3 * rp.X + m4 * rp.Y + m5 * rp.Z;
                        double az = m6 * rp.X + m7 * rp.Y + m8 * rp.Z + dzAlign;

                        if (hasCrop && (ax < cMinX || ax > cMaxX || ay < cMinY || ay > cMaxY || az < cMinZ || az > cMaxZ))
                            continue;

                        merger.ResolveRgb(in rp, primaryHasRgb, az, out byte cr, out byte cg, out byte cb);

                        pt.X = (ax + postShiftM.X) * scale;
                        pt.Y = (ay + postShiftM.Y) * scale;
                        pt.Z = (az + postShiftM.Z) * scale;
                        pt.Rgba[0] = cr;
                        pt.Rgba[1] = cg;
                        pt.Rgba[2] = cb;
                        pt.Rgba[3] = 255;
                        pt.Intensity = useIntensity ? rp.Intensity : 0f;

                        if (useNormals)
                        {
                            Vec3f nf = merger.ResolveAlignedNormal(in rp, primaryHasNormals, M, ax, ay, az);
                            pt.NormalCode = (ushort)AdskRcBridge.IndexForNormal(&nf);
                        }
                        else
                        {
                            pt.NormalCode = 0;
                        }

                        AdskRcBridge.WritePoint(&exporter, &pt);
                        streamed++;

                        int pct = (int)(streamed * 100 / keptCount);
                        if (pct != lastPct && (pct % 2 == 0 || pct == 100))
                        {
                            lastPct = pct;
                            onProgress?.Invoke("Streaming transformed points", pct);
                        }
                    }

                    onProgress?.Invoke("Building AutoCAD spatial octree (.rcs)", 0);
                    writeOk = AdskRcBridge.RunWriteOutRcs(&exporter, pct =>
                    {
                        onProgress?.Invoke("Building AutoCAD spatial octree (.rcs)", pct);
                    });
                }
                finally
                {
                    AdskRcBridge.ExporterDtor(&exporter);
                    AdskRcBridge.RcStringDtor(&rcOut);
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("TEMP", prevTemp);
                Environment.SetEnvironmentVariable("TMP", prevTmp);
                try { if (Directory.Exists(localTmp)) Directory.Delete(localTmp, true); } catch { }
            }

            if (!writeOk || !File.Exists(outPath))
                throw new IOException("Autodesk RCSExporter failed to write the output .rcs file.");

            onProgress?.Invoke("Verifying output .rcs scan", 100);
            ver = AdskRcBridge.VerifyRcsFile(outPath);
        }
        else
        {
            string fmtLabel = OpenCloudWriters.GetShortFormatLabel(outFmt);
            onProgress?.Invoke($"Writing {fmtLabel} point cloud", 0);

            using (IOpenPointWriter writer = OpenCloudWriters.Create(
                outFmt, outPath, keptCount, useNormals, useIntensity, unitName, minOutUnits, maxOutUnits))
            {
                long streamed = 0;
                int lastPct = -1;

                for (long i = 0; i < reader.PointCount; i++)
                {
                    if ((i & 0x7FFFF) == 0) ct.ThrowIfCancellationRequested();
                    if (!reader.ReadPoint(i, out RawPoint rp)) continue;

                    double ax = m0 * rp.X + m1 * rp.Y + m2 * rp.Z;
                    double ay = m3 * rp.X + m4 * rp.Y + m5 * rp.Z;
                    double az = m6 * rp.X + m7 * rp.Y + m8 * rp.Z + dzAlign;

                    if (hasCrop && (ax < cMinX || ax > cMaxX || ay < cMinY || ay > cMaxY || az < cMinZ || az > cMaxZ))
                        continue;

                    merger.ResolveRgb(in rp, primaryHasRgb, az, out byte cr, out byte cg, out byte cb);
                    Vec3f nf = useNormals
                        ? merger.ResolveAlignedNormal(in rp, primaryHasNormals, M, ax, ay, az)
                        : default;

                    double px = (ax + postShiftM.X) * scale;
                    double py = (ay + postShiftM.Y) * scale;
                    double pz = (az + postShiftM.Z) * scale;

                    writer.WritePoint(px, py, pz, cr, cg, cb, nf.X, nf.Y, nf.Z, useIntensity ? rp.Intensity : (byte)0);
                    streamed++;

                    int pct = (int)(streamed * 100 / keptCount);
                    if (pct != lastPct && (pct % 2 == 0 || pct == 100))
                    {
                        lastPct = pct;
                        onProgress?.Invoke($"Writing {fmtLabel} point cloud", pct);
                    }
                }

                onProgress?.Invoke($"Finalizing {fmtLabel} header", 100);
                writer.Finish(minOutUnits, maxOutUnits);
            }

            ver = OpenCloudWriters.VerifyOpenFile(outFmt, outPath, keptCount, hasRgb: true, hasNormals: useNormals, minOutUnits, maxOutUnits);
            if (!ver.Verified)
                throw new IOException($"Failed verification on written {fmtLabel} output file.");
        }

        sw.Stop();

        var result = new ConvertResult
        {
            Status = "ok",
            SourceFile = disc.ChosenFile,
            OutputRcs = outPath,
            OutputFormat = outFmt.ToString().ToLowerInvariant(),
            SidecarJson = outPath + ".transform.json",
            OutputBytes = new FileInfo(outPath).Length,
            SdkDllDir = outFmt == ExportFormat.Rcs
                ? (useBuiltInRcs ? "built-in pure-C# ADOCT v3.2 engine" : AdskRcBridge.LoadedDllDir)
                : "built-in open standard writer",
            RgbMergedFromSibling = merger.HasMergedRgb,
            NormalsSource = normalsSource,
            Units = unitName,
            FileUnits = unitName,
            RequestedUnits = requestedUnitName,
            ScaleFromMeters = scale,
            OriginMode = originMode,
            FloorLeveled = opt.AutoLevelFloor,
            FloorTiltRemovedDeg = opt.AutoLevelFloor ? Math.Round(ar.FloorTiltDeg, 4) : 0.0,
            ZFloorAfterLevelM = Math.Round(zFloor, 6),
            WallSquared = opt.AutoSquareWalls || opt.ExplicitWallAngleDeg.HasValue,
            WallAngleDeg = Math.Round(wallDeg, 4),
            ExtraRotationDeg = Math.Round(opt.ExtraRotationDeg, 4),
            TotalZRotationDeg = Math.Round(totalZRotDeg, 4),
            NormalsIncluded = useNormals,
            CropApplied = hasCrop,
            SourcePoints = reader.PointCount,
            ExportedPoints = keptCount,
            OutputMin =
            [
                Math.Round((keptMinM.X + postShiftM.X) * scale, 4),
                Math.Round((keptMinM.Y + postShiftM.Y) * scale, 4),
                Math.Round((keptMinM.Z + postShiftM.Z) * scale, 4)
            ],
            OutputMax =
            [
                Math.Round((keptMaxM.X + postShiftM.X) * scale, 4),
                Math.Round((keptMaxM.Y + postShiftM.Y) * scale, 4),
                Math.Round((keptMaxM.Z + postShiftM.Z) * scale, 4)
            ],
            Rotation3x3 = Mat3.ToJagged(M),
            TranslationOutputUnits =
            [
                Math.Round(postShiftM.X * scale, 6),
                Math.Round(postShiftM.Y * scale, 6),
                Math.Round((dzAlign + postShiftM.Z) * scale, 6)
            ],
            VerifiedByRcScan = ver.Verified,
            VerifiedPoints = ver.PointCount,
            VerifiedHasRgb = ver.HasRgb,
            VerifiedHasNormals = ver.HasNormals,
            VerifiedMin = [Math.Round(ver.Min.X, 4), Math.Round(ver.Min.Y, 4), Math.Round(ver.Min.Z, 4)],
            VerifiedMax = [Math.Round(ver.Max.X, 4), Math.Round(ver.Max.Y, 4), Math.Round(ver.Max.Z, 4)],
            ElapsedSec = Math.Round(sw.Elapsed.TotalSeconds, 2)
        };

        string sidecarJson = JsonSerializer.Serialize(result, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
        });
        File.WriteAllText(result.SidecarJson, sidecarJson);
        return result;
    }
}
