using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;

namespace Ray2RCS;

public enum ExportFormat
{
    Rcs,
    E57,
    Ply,
    Pcd,
    Las,
    Pts,
    Xyz
}

internal interface IOpenPointWriter : IDisposable
{
    void WritePoint(double x, double y, double z, byte r, byte g, byte b, float nx, float ny, float nz, byte intensity);
    void Finish(Vec3d minOut, Vec3d maxOut);
}

internal static class OpenCloudWriters
{
    public const string SaveDialogFilter =
        "AutoCAD ReCap Scan (*.rcs)|*.rcs|" +
        "ASTM E57 Open Point Cloud (*.e57)|*.e57|" +
        "Stanford PLY Binary Point Cloud (*.ply)|*.ply|" +
        "Point Cloud Library Binary (*.pcd)|*.pcd|" +
        "ASPRS LAS 1.2 Open LiDAR (*.las)|*.las|" +
        "Leica / Generic PTS ASCII (*.pts)|*.pts|" +
        "XYZ RGB Normals ASCII (*.xyz)|*.xyz";

    public static ExportFormat ResolveFormat(string? path)
    {
        string ext = (Path.GetExtension(path ?? "") ?? "").ToLowerInvariant();
        return ext switch
        {
            ".e57" => ExportFormat.E57,
            ".ply" => ExportFormat.Ply,
            ".pcd" => ExportFormat.Pcd,
            ".las" => ExportFormat.Las,
            ".pts" => ExportFormat.Pts,
            ".xyz" => ExportFormat.Xyz,
            _ => ExportFormat.Rcs
        };
    }

    public static int GetFilterIndexForPath(string? path) => ResolveFormat(path) switch
    {
        ExportFormat.Rcs => 1,
        ExportFormat.E57 => 2,
        ExportFormat.Ply => 3,
        ExportFormat.Pcd => 4,
        ExportFormat.Las => 5,
        ExportFormat.Pts => 6,
        ExportFormat.Xyz => 7,
        _ => 1
    };

    public static string GetShortFormatLabel(ExportFormat fmt) => fmt switch
    {
        ExportFormat.Rcs => "AutoCAD .RCS",
        ExportFormat.E57 => "ASTM .E57",
        ExportFormat.Ply => "Binary .PLY",
        ExportFormat.Pcd => "PCL .PCD",
        ExportFormat.Las => "ASPRS .LAS",
        ExportFormat.Pts => "ASCII .PTS",
        ExportFormat.Xyz => "ASCII .XYZ",
        _ => "AutoCAD .RCS"
    };

    public static string GetConvertButtonText(string? path)
    {
        ExportFormat fmt = ResolveFormat(path);
        return fmt == ExportFormat.Rcs
            ? "Convert to AutoCAD .RCS"
            : $"Export to {GetShortFormatLabel(fmt)}";
    }

    public static IOpenPointWriter Create(
        ExportFormat fmt,
        string outputPath,
        long pointCount,
        bool includeNormals,
        bool includeIntensity,
        string unitName,
        Vec3d minOut,
        Vec3d maxOut)
    {
        return fmt switch
        {
            ExportFormat.E57 => new E57PointWriter(outputPath, pointCount, includeNormals, includeIntensity, unitName),
            ExportFormat.Ply => new PlyBinaryPointWriter(outputPath, pointCount, includeNormals, includeIntensity, unitName),
            ExportFormat.Pcd => new PcdBinaryPointWriter(outputPath, pointCount, includeNormals, includeIntensity),
            ExportFormat.Las => new LasBinaryPointWriter(outputPath, pointCount, includeNormals, minOut, maxOut),
            ExportFormat.Pts => new AsciiPointWriter(outputPath, pointCount, includeNormals, writePtsHeaderAndIntensity: true),
            ExportFormat.Xyz => new AsciiPointWriter(outputPath, pointCount, includeNormals, writePtsHeaderAndIntensity: false),
            _ => throw new ArgumentOutOfRangeException(nameof(fmt), fmt, "Use Autodesk RCSExporter for .rcs output.")
        };
    }

    public static RcsVerificationInfo VerifyOpenFile(
        ExportFormat fmt,
        string path,
        long expectedPoints,
        bool hasRgb,
        bool hasNormals,
        Vec3d minOut,
        Vec3d maxOut)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists || fi.Length < 16)
            return new RcsVerificationInfo { Verified = false };

        bool headerOk = false;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Span<byte> hdr = stackalloc byte[32];
            int n = fs.Read(hdr);
            string ascii = Encoding.ASCII.GetString(hdr[..n]);
            headerOk = fmt switch
            {
                ExportFormat.E57 => n >= 8 && ascii.StartsWith("ASTM-E57", StringComparison.Ordinal) && (fi.Length % 1024 == 0),
                ExportFormat.Ply => ascii.StartsWith("ply\n", StringComparison.Ordinal),
                ExportFormat.Pcd => ascii.StartsWith("# .PCD", StringComparison.Ordinal),
                ExportFormat.Las => n >= 4 && ascii.StartsWith("LASF", StringComparison.Ordinal),
                ExportFormat.Pts => n > 0 && char.IsDigit((char)hdr[0]),
                ExportFormat.Xyz => n > 0 && (char.IsDigit((char)hdr[0]) || hdr[0] == '-'),
                _ => false
            };
        }

        return new RcsVerificationInfo
        {
            Verified = headerOk,
            PointCount = headerOk ? (ulong)expectedPoints : 0UL,
            HasRgb = hasRgb,
            HasNormals = hasNormals,
            Min = minOut,
            Max = maxOut
        };
    }
}

/// <summary>
/// Merges sibling RGB and/or sibling/PCA-estimated 3D surface normals when the selected input cloud
/// lacks either RGB color (e.g. .las) or surface normals (e.g. all_color.pcd / .las).
/// </summary>
internal sealed class VoxelAttributeMerger
{
    private const double SiblingInvCell = 40.0; // 2.5 cm spatial hash in raw meters
    private const double PcaInvCell = 25.0;     // 4.0 cm spatial hash in aligned meters

    private Dictionary<long, uint>? _siblingRgb;
    private Dictionary<long, Vec3f>? _siblingRawNormals;

    private struct MomentCell
    {
        public int Count;
        public double Sx, Sy, Sz;
        public double Sxx, Sxy, Sxz, Syy, Syz, Szz;
    }

    private Dictionary<long, MomentCell>? _pcaMoments;
    private Dictionary<long, Vec3f>? _pcaAlignedNormals;

    public bool HasMergedRgb => _siblingRgb is { Count: > 0 };
    public bool NeedsPcaNormals { get; private set; }
    public bool HasSiblingNormals => _siblingRawNormals is { Count: > 0 };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long PackKey(int ix, int iy, int iz)
    {
        // Pack three signed 21-bit voxel coordinates into one 64-bit key
        long ux = (ix + 0x100000) & 0x1FFFFF;
        long uy = (iy + 0x100000) & 0x1FFFFF;
        long uz = (iz + 0x100000) & 0x1FFFFF;
        return (ux << 42) | (uy << 21) | uz;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long RawKey(double x, double y, double z) =>
        PackKey((int)Math.Floor(x * SiblingInvCell), (int)Math.Floor(y * SiblingInvCell), (int)Math.Floor(z * SiblingInvCell));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long PcaKey(double ax, double ay, double az) =>
        PackKey((int)Math.Floor(ax * PcaInvCell), (int)Math.Floor(ay * PcaInvCell), (int)Math.Floor(az * PcaInvCell));

    public void PrepareSources(
        DiscoveredScan disc,
        CloudReader primaryReader,
        bool wantNormals,
        Action<string, int>? onProgress,
        CancellationToken ct)
    {
        // 1. If primary cloud lacks RGB (e.g. smooth.las), pull RGB from sibling PLY or PCD if available
        if (!primaryReader.HasRgb)
        {
            string? rgbSibling = null;
            if (!string.IsNullOrEmpty(disc.PcdColorFile) && !PathEquals(disc.PcdColorFile!, primaryReader.FilePath))
                rgbSibling = disc.PcdColorFile;
            else if (!string.IsNullOrEmpty(disc.PlyNormalsFile) && !PathEquals(disc.PlyNormalsFile!, primaryReader.FilePath))
                rgbSibling = disc.PlyNormalsFile;

            if (rgbSibling != null && File.Exists(rgbSibling))
            {
                onProgress?.Invoke($"Merging RGB colors from {Path.GetFileName(rgbSibling)}", 0);
                using var sib = new CloudReader(rgbSibling);
                if (sib.HasRgb)
                {
                    var map = new Dictionary<long, uint>((int)Math.Min(sib.PointCount / 4 + 1024, 4_000_000));
                    for (long i = 0; i < sib.PointCount; i++)
                    {
                        if ((i & 0xFFFFF) == 0) ct.ThrowIfCancellationRequested();
                        if (!sib.ReadPoint(i, out RawPoint sp)) continue;
                        long k = RawKey(sp.X, sp.Y, sp.Z);
                        if (!map.ContainsKey(k))
                            map[k] = ((uint)sp.R << 16) | ((uint)sp.G << 8) | sp.B;
                    }
                    _siblingRgb = map;
                }
            }
        }

        // 2. If primary cloud lacks surface normals (e.g. all_color.pcd or smooth.las) and user wants normals:
        //    First harvest exact normals from sibling color_normals_result.ply if present, AND enable PCA fallback
        if (wantNormals && !primaryReader.HasNormals)
        {
            if (!string.IsNullOrEmpty(disc.PlyNormalsFile) &&
                !PathEquals(disc.PlyNormalsFile!, primaryReader.FilePath) &&
                File.Exists(disc.PlyNormalsFile))
            {
                onProgress?.Invoke($"Merging surface normals from {Path.GetFileName(disc.PlyNormalsFile)}", 0);
                using var sib = new CloudReader(disc.PlyNormalsFile!);
                if (sib.HasNormals)
                {
                    var nmap = new Dictionary<long, Vec3f>((int)Math.Min(sib.PointCount / 4 + 1024, 4_000_000));
                    for (long i = 0; i < sib.PointCount; i++)
                    {
                        if ((i & 0xFFFFF) == 0) ct.ThrowIfCancellationRequested();
                        if (!sib.ReadPoint(i, out RawPoint sp)) continue;
                        long k = RawKey(sp.X, sp.Y, sp.Z);
                        if (!nmap.ContainsKey(k))
                            nmap[k] = new Vec3f(sp.NX, sp.NY, sp.NZ);
                    }
                    _siblingRawNormals = nmap;
                }
            }

            NeedsPcaNormals = true;
            _pcaMoments = new Dictionary<long, MomentCell>(524_288);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AccumulateAlignedPointForPca(double ax, double ay, double az)
    {
        if (_pcaMoments == null) return;
        long k = PcaKey(ax, ay, az);
        ref MomentCell c = ref CollectionsMarshal.GetValueRefOrAddDefault(_pcaMoments, k, out _);
        c.Count++;
        c.Sx += ax; c.Sy += ay; c.Sz += az;
        c.Sxx += ax * ax; c.Sxy += ax * ay; c.Sxz += ax * az;
        c.Syy += ay * ay; c.Syz += ay * az; c.Szz += az * az;
    }

    public void SolvePcaNormals(Vec3d interiorCenterM, Action<string, int>? onProgress, CancellationToken ct)
    {
        if (_pcaMoments == null || _pcaMoments.Count == 0) return;
        onProgress?.Invoke("Estimating 3D surface normals", 50);

        var solved = new Dictionary<long, Vec3f>(_pcaMoments.Count);
        int idx = 0;
        foreach (var kv in _pcaMoments)
        {
            if ((++idx & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            long key = kv.Key;
            MomentCell acc = kv.Value;

            // Pool 3x3x3 neighbor voxels whenever cell has fewer than 12 points for smooth 12 cm patch stability
            if (acc.Count < 12)
            {
                int ix0 = (int)((key >> 42) & 0x1FFFFF) - 0x100000;
                int iy0 = (int)((key >> 21) & 0x1FFFFF) - 0x100000;
                int iz0 = (int)(key & 0x1FFFFF) - 0x100000;
                acc = default;
                for (int dz = -1; dz <= 1; dz++)
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    long nk = PackKey(ix0 + dx, iy0 + dy, iz0 + dz);
                    if (_pcaMoments.TryGetValue(nk, out MomentCell nb))
                    {
                        acc.Count += nb.Count;
                        acc.Sx += nb.Sx; acc.Sy += nb.Sy; acc.Sz += nb.Sz;
                        acc.Sxx += nb.Sxx; acc.Sxy += nb.Sxy; acc.Sxz += nb.Sxz;
                        acc.Syy += nb.Syy; acc.Syz += nb.Syz; acc.Szz += nb.Szz;
                    }
                }
            }

            Vec3f n = ComputeSmallestEigenvector(in acc, interiorCenterM);
            solved[key] = n;
        }

        _pcaAlignedNormals = solved;
        _pcaMoments = null; // Free moment accumulator before streaming pass
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ResolveRgb(in RawPoint rp, bool primaryHasRgb, double azM, out byte r, out byte g, out byte b)
    {
        if (primaryHasRgb)
        {
            r = rp.R; g = rp.G; b = rp.B;
            return;
        }
        if (_siblingRgb != null && _siblingRgb.TryGetValue(RawKey(rp.X, rp.Y, rp.Z), out uint packed))
        {
            r = (byte)((packed >> 16) & 0xFF);
            g = (byte)((packed >> 8) & 0xFF);
            b = (byte)(packed & 0xFF);
            return;
        }
        byte gray = rp.Intensity > 0
            ? rp.Intensity
            : (byte)Math.Clamp((azM + 0.5) / 8.0 * 200.0 + 35.0, 25.0, 240.0);
        r = g = b = gray;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3f ResolveAlignedNormal(in RawPoint rp, bool primaryHasNormals, double[] M, double ax, double ay, double az)
    {
        if (primaryHasNormals)
        {
            return RotateAndNormalize(rp.NX, rp.NY, rp.NZ, M);
        }
        if (_siblingRawNormals != null && _siblingRawNormals.TryGetValue(RawKey(rp.X, rp.Y, rp.Z), out Vec3f sn))
        {
            return RotateAndNormalize(sn.X, sn.Y, sn.Z, M);
        }
        if (_pcaAlignedNormals != null && _pcaAlignedNormals.TryGetValue(PcaKey(ax, ay, az), out Vec3f pn))
        {
            return pn;
        }
        return new Vec3f(0f, 0f, 1f);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vec3f RotateAndNormalize(float nx, float ny, float nz, double[] M)
    {
        double rnx = M[0] * nx + M[1] * ny + M[2] * nz;
        double rny = M[3] * nx + M[4] * ny + M[5] * nz;
        double rnz = M[6] * nx + M[7] * ny + M[8] * nz;
        double nlen = Math.Sqrt(rnx * rnx + rny * rny + rnz * rnz);
        return nlen > 1e-7
            ? new Vec3f((float)(rnx / nlen), (float)(rny / nlen), (float)(rnz / nlen))
            : new Vec3f(0f, 0f, 1f);
    }

    private static Vec3f ComputeSmallestEigenvector(in MomentCell c, Vec3d interiorCenterM)
    {
        if (c.Count < 3) return new Vec3f(0f, 0f, 1f);
        double invN = 1.0 / c.Count;
        double mx = c.Sx * invN, my = c.Sy * invN, mz = c.Sz * invN;

        double c00 = c.Sxx * invN - mx * mx;
        double c01 = c.Sxy * invN - mx * my;
        double c02 = c.Sxz * invN - mx * mz;
        double c11 = c.Syy * invN - my * my;
        double c12 = c.Syz * invN - my * mz;
        double c22 = c.Szz * invN - mz * mz;

        // Analytic smallest eigenvalue of symmetric 3x3 covariance matrix (Cardano trigonometric method)
        double p1 = c01 * c01 + c02 * c02 + c12 * c12;
        double nx, ny, nz;
        if (p1 < 1e-14)
        {
            if (c00 <= c11 && c00 <= c22) { nx = 1; ny = 0; nz = 0; }
            else if (c11 <= c22) { nx = 0; ny = 1; nz = 0; }
            else { nx = 0; ny = 0; nz = 1; }
        }
        else
        {
            double q = (c00 + c11 + c22) / 3.0;
            double b00 = c00 - q, b11 = c11 - q, b22 = c22 - q;
            double p2 = b00 * b00 + b11 * b11 + b22 * b22 + 2.0 * p1;
            double p = Math.Sqrt(p2 / 6.0);
            if (p < 1e-14) return new Vec3f(0f, 0f, 1f);

            double invP = 1.0 / p;
            double d00 = b00 * invP, d01 = c01 * invP, d02 = c02 * invP;
            double d11 = b11 * invP, d12 = c12 * invP, d22 = b22 * invP;
            double r = 0.5 * (d00 * (d11 * d22 - d12 * d12) - d01 * (d01 * d22 - d12 * d02) + d02 * (d01 * d12 - d11 * d02));
            double phi = Math.Acos(Math.Clamp(r, -1.0, 1.0)) / 3.0;
            double eigMin = q + 2.0 * p * Math.Cos(phi + 2.0 * Math.PI / 3.0);

            // Cross product of two rows of (C - eigMin * I) gives the normal eigenvector
            double r0x = c00 - eigMin, r0y = c01, r0z = c02;
            double r1x = c01, r1y = c11 - eigMin, r1z = c12;
            double r2x = c02, r2y = c12, r2z = c22 - eigMin;

            double v01x = r0y * r1z - r0z * r1y, v01y = r0z * r1x - r0x * r1z, v01z = r0x * r1y - r0y * r1x;
            double v02x = r0y * r2z - r0z * r2y, v02y = r0z * r2x - r0x * r2z, v02z = r0x * r2y - r0y * r2x;
            double v12x = r1y * r2z - r1z * r2y, v12y = r1z * r2x - r1x * r2z, v12z = r1x * r2y - r1y * r2x;

            double d01Len = v01x * v01x + v01y * v01y + v01z * v01z;
            double d02Len = v02x * v02x + v02y * v02y + v02z * v02z;
            double d12Len = v12x * v12x + v12y * v12y + v12z * v12z;

            if (d01Len >= d02Len && d01Len >= d12Len) { nx = v01x; ny = v01y; nz = v01z; }
            else if (d02Len >= d12Len) { nx = v02x; ny = v02y; nz = v02z; }
            else { nx = v12x; ny = v12y; nz = v12z; }
        }

        double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (len < 1e-10) return new Vec3f(0f, 0f, 1f);
        nx /= len; ny /= len; nz /= len;

        // Orient normal consistently: floor (+Z), ceiling (-Z), walls toward interior scan centroid
        double toCenterX = interiorCenterM.X - mx;
        double toCenterY = interiorCenterM.Y - my;
        double toCenterZ = interiorCenterM.Z - mz;
        if (nx * toCenterX + ny * toCenterY + nz * toCenterZ < 0)
        {
            nx = -nx; ny = -ny; nz = -nz;
        }
        return new Vec3f((float)nx, (float)ny, (float)nz);
    }

    private static bool PathEquals(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}

// ============================================================================
// 1. Stanford PLY Binary Little-Endian Writer (*.ply)
// ============================================================================
internal sealed class PlyBinaryPointWriter : IOpenPointWriter
{
    private readonly FileStream _fs;
    private readonly bool _normals;
    private readonly bool _intensity;
    private readonly byte[] _buf = new byte[65536];
    private int _pos;

    public PlyBinaryPointWriter(string path, long pointCount, bool normals, bool intensity, string unitName)
    {
        _normals = normals;
        _intensity = intensity;
        _fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 65536);

        var sb = new StringBuilder();
        sb.Append("ply\n");
        sb.Append("format binary_little_endian 1.0\n");
        sb.Append($"comment Exported by {AppInfo.AppName} v{AppInfo.Version} (Units: {unitName})\n");
        sb.Append($"element vertex {pointCount}\n");
        sb.Append("property double x\n");
        sb.Append("property double y\n");
        sb.Append("property double z\n");
        sb.Append("property uchar red\n");
        sb.Append("property uchar green\n");
        sb.Append("property uchar blue\n");
        if (normals)
        {
            sb.Append("property float nx\n");
            sb.Append("property float ny\n");
            sb.Append("property float nz\n");
        }
        if (intensity)
        {
            sb.Append("property float scalar_Intensity\n");
        }
        sb.Append("end_header\n");

        byte[] hdr = Encoding.ASCII.GetBytes(sb.ToString());
        _fs.Write(hdr, 0, hdr.Length);
    }

    public void WritePoint(double x, double y, double z, byte r, byte g, byte b, float nx, float ny, float nz, byte intensity)
    {
        if (_pos + 48 > _buf.Length) FlushBuf();
        Span<byte> s = _buf.AsSpan(_pos);
        BinaryPrimitives.WriteDoubleLittleEndian(s[0..8], x);
        BinaryPrimitives.WriteDoubleLittleEndian(s[8..16], y);
        BinaryPrimitives.WriteDoubleLittleEndian(s[16..24], z);
        s[24] = r;
        s[25] = g;
        s[26] = b;
        int off = 27;
        if (_normals)
        {
            BinaryPrimitives.WriteSingleLittleEndian(s[off..(off + 4)], nx);
            BinaryPrimitives.WriteSingleLittleEndian(s[(off + 4)..(off + 8)], ny);
            BinaryPrimitives.WriteSingleLittleEndian(s[(off + 8)..(off + 12)], nz);
            off += 12;
        }
        if (_intensity)
        {
            BinaryPrimitives.WriteSingleLittleEndian(s[off..(off + 4)], intensity);
            off += 4;
        }
        _pos += off;
    }

    public void Finish(Vec3d minOut, Vec3d maxOut)
    {
        FlushBuf();
        _fs.Flush();
    }

    private void FlushBuf()
    {
        if (_pos > 0)
        {
            _fs.Write(_buf, 0, _pos);
            _pos = 0;
        }
    }

    public void Dispose() => _fs.Dispose();
}

// ============================================================================
// 2. PCL Point Cloud Data Binary Writer (*.pcd, VERSION 0.7)
// ============================================================================
internal sealed class PcdBinaryPointWriter : IOpenPointWriter
{
    private readonly FileStream _fs;
    private readonly bool _normals;
    private readonly bool _intensity;
    private readonly byte[] _buf = new byte[65536];
    private int _pos;

    public PcdBinaryPointWriter(string path, long pointCount, bool normals, bool intensity)
    {
        _normals = normals;
        _intensity = intensity;
        _fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 65536);

        var fields = new List<string> { "x", "y", "z", "rgb" };
        if (normals) { fields.Add("normal_x"); fields.Add("normal_y"); fields.Add("normal_z"); }
        if (intensity) { fields.Add("intensity"); }

        string sizes = string.Join(" ", Enumerable.Repeat("4", fields.Count));
        string types = string.Join(" ", Enumerable.Repeat("F", fields.Count));
        string counts = string.Join(" ", Enumerable.Repeat("1", fields.Count));

        string hdr =
            "# .PCD v0.7 - Point Cloud Data file format\n" +
            "VERSION 0.7\n" +
            $"FIELDS {string.Join(" ", fields)}\n" +
            $"SIZE {sizes}\n" +
            $"TYPE {types}\n" +
            $"COUNT {counts}\n" +
            $"WIDTH {pointCount}\n" +
            "HEIGHT 1\n" +
            "VIEWPOINT 0 0 0 1 0 0 0\n" +
            $"POINTS {pointCount}\n" +
            "DATA binary\n";

        byte[] hb = Encoding.ASCII.GetBytes(hdr);
        _fs.Write(hb, 0, hb.Length);
    }

    public void WritePoint(double x, double y, double z, byte r, byte g, byte b, float nx, float ny, float nz, byte intensity)
    {
        if (_pos + 36 > _buf.Length) FlushBuf();
        Span<byte> s = _buf.AsSpan(_pos);
        BinaryPrimitives.WriteSingleLittleEndian(s[0..4], (float)x);
        BinaryPrimitives.WriteSingleLittleEndian(s[4..8], (float)y);
        BinaryPrimitives.WriteSingleLittleEndian(s[8..12], (float)z);
        uint packedRgb = ((uint)r << 16) | ((uint)g << 8) | b;
        BinaryPrimitives.WriteUInt32LittleEndian(s[12..16], packedRgb);
        int off = 16;
        if (_normals)
        {
            BinaryPrimitives.WriteSingleLittleEndian(s[off..(off + 4)], nx);
            BinaryPrimitives.WriteSingleLittleEndian(s[(off + 4)..(off + 8)], ny);
            BinaryPrimitives.WriteSingleLittleEndian(s[(off + 8)..(off + 12)], nz);
            off += 12;
        }
        if (_intensity)
        {
            BinaryPrimitives.WriteSingleLittleEndian(s[off..(off + 4)], intensity);
            off += 4;
        }
        _pos += off;
    }

    public void Finish(Vec3d minOut, Vec3d maxOut)
    {
        FlushBuf();
        _fs.Flush();
    }

    private void FlushBuf()
    {
        if (_pos > 0)
        {
            _fs.Write(_buf, 0, _pos);
            _pos = 0;
        }
    }

    public void Dispose() => _fs.Dispose();
}

// ============================================================================
// 3. ASPRS LAS 1.2 Open LiDAR Writer (*.las, Format 2 + Extra Bytes Normals VLR)
// ============================================================================
internal sealed class LasBinaryPointWriter : IOpenPointWriter
{
    private readonly FileStream _fs;
    private readonly bool _normals;
    private readonly double _scale;
    private readonly double _invScale;
    private readonly Vec3d _offset;
    private readonly byte[] _buf = new byte[65536];
    private int _pos;

    public LasBinaryPointWriter(string path, long pointCount, bool normals, Vec3d minOut, Vec3d maxOut)
    {
        if (pointCount > uint.MaxValue)
            throw new InvalidOperationException("LAS 1.2 supports up to 4.29 billion points; crop or export as E57/PLY.");

        _normals = normals;
        _offset = minOut;
        double maxSpan = Math.Max(1.0, Math.Max(maxOut.X - minOut.X, Math.Max(maxOut.Y - minOut.Y, maxOut.Z - minOut.Z)));
        // Choose finest clean decimal scale that fits safely inside int32
        _scale = 0.0001;
        while (maxSpan / _scale > 1.8e9) _scale *= 10.0;
        _invScale = 1.0 / _scale;

        _fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 65536);

        const ushort headerSize = 227;
        uint vlrCount = normals ? 1u : 0u;
        uint vlrBytes = normals ? (54u + 3u * 192u) : 0u;
        uint dataOffset = headerSize + vlrBytes;
        ushort recordLen = (ushort)(normals ? 38 : 26);

        byte[] hdr = new byte[headerSize];
        Span<byte> h = hdr;
        Encoding.ASCII.GetBytes("LASF").CopyTo(h[0..4]);
        WriteFixedAscii(h[26..58], "Ray2RCS");
        WriteFixedAscii(h[58..90], $"{AppInfo.AppName} {AppInfo.Version}");
        DateTime utcToday = DateTime.UtcNow.Date;
        BinaryPrimitives.WriteUInt16LittleEndian(h[90..92], (ushort)utcToday.DayOfYear);
        BinaryPrimitives.WriteUInt16LittleEndian(h[92..94], (ushort)utcToday.Year);
        BinaryPrimitives.WriteUInt16LittleEndian(h[94..96], headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(h[96..100], dataOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(h[100..104], vlrCount);
        h[24] = 1; // Version Major 1
        h[25] = 2; // Version Minor 2
        h[104] = 2; // Point Data Record Format 2 (XYZ + Intensity + 16-bit RGB)
        BinaryPrimitives.WriteUInt16LittleEndian(h[105..107], recordLen);
        uint cnt32 = (uint)pointCount;
        BinaryPrimitives.WriteUInt32LittleEndian(h[107..111], cnt32);
        BinaryPrimitives.WriteUInt32LittleEndian(h[111..115], cnt32); // Return 1 count

        BinaryPrimitives.WriteDoubleLittleEndian(h[131..139], _scale);
        BinaryPrimitives.WriteDoubleLittleEndian(h[139..147], _scale);
        BinaryPrimitives.WriteDoubleLittleEndian(h[147..155], _scale);
        BinaryPrimitives.WriteDoubleLittleEndian(h[155..163], _offset.X);
        BinaryPrimitives.WriteDoubleLittleEndian(h[163..171], _offset.Y);
        BinaryPrimitives.WriteDoubleLittleEndian(h[171..179], _offset.Z);

        BinaryPrimitives.WriteDoubleLittleEndian(h[179..187], maxOut.X);
        BinaryPrimitives.WriteDoubleLittleEndian(h[187..195], minOut.X);
        BinaryPrimitives.WriteDoubleLittleEndian(h[195..203], maxOut.Y);
        BinaryPrimitives.WriteDoubleLittleEndian(h[203..211], minOut.Y);
        BinaryPrimitives.WriteDoubleLittleEndian(h[211..219], maxOut.Z);
        BinaryPrimitives.WriteDoubleLittleEndian(h[219..227], minOut.Z);
        _fs.Write(hdr, 0, hdr.Length);

        if (normals)
        {
            // ASPRS LAS Extra Bytes VLR (User ID: "LASF_Spec", Record ID: 4, 3 x 192-byte descriptors)
            byte[] vlr = new byte[54 + 3 * 192];
            Span<byte> v = vlr;
            WriteFixedAscii(v[2..18], "LASF_Spec");
            BinaryPrimitives.WriteUInt16LittleEndian(v[18..20], 4);
            BinaryPrimitives.WriteUInt16LittleEndian(v[20..22], 3 * 192);
            WriteFixedAscii(v[22..54], "Surface Normals");

            string[] names = ["NormalX", "NormalY", "NormalZ"];
            for (int i = 0; i < 3; i++)
            {
                Span<byte> eb = v.Slice(54 + i * 192, 192);
                eb[2] = 9; // data_type = 9 (4-byte IEEE float)
                eb[3] = 0; // options = 0
                WriteFixedAscii(eb[4..36], names[i]);
                WriteFixedAscii(eb[160..192], $"Unit surface normal {names[i][^1]}");
            }
            _fs.Write(vlr, 0, vlr.Length);
        }
    }

    public void WritePoint(double x, double y, double z, byte r, byte g, byte b, float nx, float ny, float nz, byte intensity)
    {
        if (_pos + 48 > _buf.Length) FlushBuf();
        Span<byte> s = _buf.AsSpan(_pos);

        int ix = (int)Math.Round((x - _offset.X) * _invScale);
        int iy = (int)Math.Round((y - _offset.Y) * _invScale);
        int iz = (int)Math.Round((z - _offset.Z) * _invScale);

        BinaryPrimitives.WriteInt32LittleEndian(s[0..4], ix);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..8], iy);
        BinaryPrimitives.WriteInt32LittleEndian(s[8..12], iz);
        BinaryPrimitives.WriteUInt16LittleEndian(s[12..14], (ushort)(intensity * 257));
        s[14] = 0x09; // Return 1 of 1
        s[15] = 1;    // Unclassified (1)
        s[16] = 0;    // Scan Angle
        s[17] = 0;    // User Data
        BinaryPrimitives.WriteUInt16LittleEndian(s[18..20], 1); // Point Source ID
        BinaryPrimitives.WriteUInt16LittleEndian(s[20..22], (ushort)(r * 257));
        BinaryPrimitives.WriteUInt16LittleEndian(s[22..24], (ushort)(g * 257));
        BinaryPrimitives.WriteUInt16LittleEndian(s[24..26], (ushort)(b * 257));

        int off = 26;
        if (_normals)
        {
            BinaryPrimitives.WriteSingleLittleEndian(s[26..30], nx);
            BinaryPrimitives.WriteSingleLittleEndian(s[30..34], ny);
            BinaryPrimitives.WriteSingleLittleEndian(s[34..38], nz);
            off = 38;
        }
        _pos += off;
    }

    public void Finish(Vec3d minOut, Vec3d maxOut)
    {
        FlushBuf();
        _fs.Flush();
    }

    private void FlushBuf()
    {
        if (_pos > 0)
        {
            _fs.Write(_buf, 0, _pos);
            _pos = 0;
        }
    }

    private static void WriteFixedAscii(Span<byte> dst, string text)
    {
        dst.Clear();
        int n = Math.Min(dst.Length, text.Length);
        Encoding.ASCII.GetBytes(text.AsSpan(0, n), dst);
    }

    public void Dispose() => _fs.Dispose();
}

// ============================================================================
// 4. ASTM E57 Open Point Cloud Writer (*.e57, ASTM E2807 v1.0)
// ============================================================================
internal sealed class E57PointWriter : IOpenPointWriter
{
    private const int BatchCap = 1024;
    private const int LogicalPageBytes = 1020;
    private const int PhysicalPageBytes = 1024;

    private static readonly uint[] Crc32CTable = BuildCrc32CTable();

    private readonly FileStream _fs;
    private readonly long _totalPoints;
    private readonly bool _normals;
    private readonly bool _intensity;
    private readonly string _unitName;

    // Logical -> physical paged writer buffer
    private readonly byte[] _pageBuf = new byte[PhysicalPageBytes];
    private int _pagePos;
    private long _logicalWritten;

    // Column buffers for each DataPacket batch (up to 1024 records)
    private readonly double[] _bx = new double[BatchCap];
    private readonly double[] _by = new double[BatchCap];
    private readonly double[] _bz = new double[BatchCap];
    private readonly float[] _bnx = new float[BatchCap];
    private readonly float[] _bny = new float[BatchCap];
    private readonly float[] _bnz = new float[BatchCap];
    private readonly byte[] _br = new byte[BatchCap];
    private readonly byte[] _bg = new byte[BatchCap];
    private readonly byte[] _bb = new byte[BatchCap];
    private readonly float[] _bi = new float[BatchCap];
    private int _bCount;
    private readonly byte[] _packetBuf = new byte[65536];

    private long _packetsLogicalBytes;

    public E57PointWriter(string path, long pointCount, bool normals, bool intensity, string unitName)
    {
        _totalPoints = pointCount;
        _normals = normals;
        _intensity = intensity;
        _unitName = unitName;
        _fs = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 65536);

        // Reserve 48 logical bytes for E57FileHeader + 32 logical bytes for CompressedVectorSectionHeader = 80 bytes
        Span<byte> zero80 = stackalloc byte[80];
        zero80.Clear();
        WriteLogical(zero80);
    }

    public void WritePoint(double x, double y, double z, byte r, byte g, byte b, float nx, float ny, float nz, byte intensity)
    {
        int i = _bCount;
        _bx[i] = x; _by[i] = y; _bz[i] = z;
        _br[i] = r; _bg[i] = g; _bb[i] = b;
        if (_normals) { _bnx[i] = nx; _bny[i] = ny; _bnz[i] = nz; }
        if (_intensity) { _bi[i] = intensity / 255.0f; }
        if (++_bCount == BatchCap)
            FlushBatch();
    }

    private void FlushBatch()
    {
        int k = _bCount;
        if (k == 0) return;

        int channels = 6 + (_normals ? 3 : 0) + (_intensity ? 1 : 0);
        int hdrBytes = 6 + 2 * channels;
        int dataBytes = k * (24 + (_normals ? 12 : 0) + 3 + (_intensity ? 4 : 0));
        int rawLen = hdrBytes + dataBytes;
        int paddedLen = (rawLen + 3) & ~3;

        Span<byte> p = _packetBuf.AsSpan(0, paddedLen);
        p[(rawLen)..paddedLen].Clear();

        p[0] = 1; // DATA_PACKET
        p[1] = 0; // flags
        BinaryPrimitives.WriteUInt16LittleEndian(p[2..4], (ushort)(paddedLen - 1));
        BinaryPrimitives.WriteUInt16LittleEndian(p[4..6], (ushort)channels);

        int lenOff = 6;
        void PutLen(int blen)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(_packetBuf.AsSpan(lenOff, 2), (ushort)blen);
            lenOff += 2;
        }

        PutLen(8 * k); PutLen(8 * k); PutLen(8 * k); // cartesianX, Y, Z (double)
        if (_normals) { PutLen(4 * k); PutLen(4 * k); PutLen(4 * k); } // nor:normalX, Y, Z (single)
        PutLen(k); PutLen(k); PutLen(k); // colorRed, Green, Blue (uint8)
        if (_intensity) { PutLen(4 * k); } // intensity (single)

        int cur = hdrBytes;
        MemoryMarshal.AsBytes(_bx.AsSpan(0, k)).CopyTo(p.Slice(cur, 8 * k)); cur += 8 * k;
        MemoryMarshal.AsBytes(_by.AsSpan(0, k)).CopyTo(p.Slice(cur, 8 * k)); cur += 8 * k;
        MemoryMarshal.AsBytes(_bz.AsSpan(0, k)).CopyTo(p.Slice(cur, 8 * k)); cur += 8 * k;

        if (_normals)
        {
            MemoryMarshal.AsBytes(_bnx.AsSpan(0, k)).CopyTo(p.Slice(cur, 4 * k)); cur += 4 * k;
            MemoryMarshal.AsBytes(_bny.AsSpan(0, k)).CopyTo(p.Slice(cur, 4 * k)); cur += 4 * k;
            MemoryMarshal.AsBytes(_bnz.AsSpan(0, k)).CopyTo(p.Slice(cur, 4 * k)); cur += 4 * k;
        }

        _br.AsSpan(0, k).CopyTo(p.Slice(cur, k)); cur += k;
        _bg.AsSpan(0, k).CopyTo(p.Slice(cur, k)); cur += k;
        _bb.AsSpan(0, k).CopyTo(p.Slice(cur, k)); cur += k;

        if (_intensity)
        {
            MemoryMarshal.AsBytes(_bi.AsSpan(0, k)).CopyTo(p.Slice(cur, 4 * k)); cur += 4 * k;
        }

        WriteLogical(p);
        _packetsLogicalBytes += paddedLen;
        _bCount = 0;
    }

    public void Finish(Vec3d minOut, Vec3d maxOut)
    {
        FlushBatch();

        long sectionLogicalLen = 32 + _packetsLogicalBytes;
        long xmlLogicalOffset = _logicalWritten; // equals 48 + sectionLogicalLen
        long xmlPhysicalOffset = LogicalToPhysical(xmlLogicalOffset);

        string xml = BuildE57Xml(minOut, maxOut);
        byte[] xmlBytes = Encoding.UTF8.GetBytes(xml);
        long xmlLogicalLen = xmlBytes.Length;
        WriteLogical(xmlBytes);

        // Pad remainder of final 1020-byte logical page with spaces + newline so physical file ends on 1024-byte page
        if (_pagePos > 0)
        {
            int rem = LogicalPageBytes - _pagePos;
            Span<byte> pad = stackalloc byte[rem];
            pad.Fill((byte)' ');
            WriteLogical(pad);
        }

        _fs.Flush();
        long filePhysicalLen = _fs.Length;

        // Patch Page 0 (48-byte E57FileHeader + 32-byte CompressedVectorSectionHeader inside first 1020 bytes)
        _fs.Position = 0;
        byte[] page0 = new byte[PhysicalPageBytes];
        int read = _fs.Read(page0, 0, PhysicalPageBytes);
        if (read != PhysicalPageBytes)
            throw new IOException("Unexpected short E57 page 0 while finalizing header.");

        Span<byte> h = page0.AsSpan(0, 80);
        Encoding.ASCII.GetBytes("ASTM-E57").CopyTo(h[0..8]);
        BinaryPrimitives.WriteUInt32LittleEndian(h[8..12], 1u);  // major = 1
        BinaryPrimitives.WriteUInt32LittleEndian(h[12..16], 0u); // minor = 0
        BinaryPrimitives.WriteUInt64LittleEndian(h[16..24], (ulong)filePhysicalLen);
        BinaryPrimitives.WriteUInt64LittleEndian(h[24..32], (ulong)xmlPhysicalOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(h[32..40], (ulong)xmlLogicalLen);
        BinaryPrimitives.WriteUInt64LittleEndian(h[40..48], (ulong)PhysicalPageBytes);

        // CompressedVectorSectionHeader at logical/physical offset 48
        h[48..56].Clear();
        h[48] = 1; // COMPRESSED_VECTOR_SECTION
        BinaryPrimitives.WriteUInt64LittleEndian(h[56..64], (ulong)sectionLogicalLen);
        BinaryPrimitives.WriteUInt64LittleEndian(h[64..72], 80UL); // first DataPacket physical offset
        BinaryPrimitives.WriteUInt64LittleEndian(h[72..80], 0UL);  // no index packet needed

        uint crc0 = ComputeCrc32C(page0.AsSpan(0, LogicalPageBytes));
        BinaryPrimitives.WriteUInt32BigEndian(page0.AsSpan(LogicalPageBytes, 4), crc0);

        _fs.Position = 0;
        _fs.Write(page0, 0, PhysicalPageBytes);
        _fs.Flush();
    }

    private string BuildE57Xml(Vec3d minOut, Vec3d maxOut)
    {
        string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        string rootGuid = $"{{{Guid.NewGuid()}}}";
        string scanGuid = $"{{{Guid.NewGuid()}}}";

        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append("<e57Root type=\"Structure\"\n");
        sb.Append("         xmlns=\"http://www.astm.org/COMMIT/E57/2010-e57-v1.0\"");
        if (_normals)
            sb.Append("\n         xmlns:nor=\"http://www.libe57.org/E57_NOR_surface_normals.txt\"");
        sb.Append(">\n");
        sb.Append("  <formatName type=\"String\"><![CDATA[ASTM E57 3D Imaging Data File]]></formatName>\n");
        sb.Append($"  <guid type=\"String\"><![CDATA[{rootGuid}]]></guid>\n");
        sb.Append("  <versionMajor type=\"Integer\">1</versionMajor>\n");
        sb.Append("  <versionMinor type=\"Integer\">0</versionMinor>\n");
        sb.Append($"  <e57LibraryVersion type=\"String\"><![CDATA[{AppInfo.AppName}-{AppInfo.Version}]]></e57LibraryVersion>\n");
        sb.Append("  <coordinateMetadata type=\"String\"/>\n");
        sb.Append("  <data3D type=\"Vector\" allowHeterogeneousChildren=\"1\">\n");
        sb.Append("    <vectorChild type=\"Structure\">\n");
        sb.Append($"      <guid type=\"String\"><![CDATA[{scanGuid}]]></guid>\n");
        sb.Append("      <name type=\"String\"><![CDATA[Aligned Point Cloud]]></name>\n");
        sb.Append($"      <description type=\"String\"><![CDATA[Exported by {AppInfo.AppName} v{AppInfo.Version} (Units: {_unitName})]]></description>\n");
        sb.Append("      <colorLimits type=\"Structure\">\n");
        sb.Append("        <colorRedMinimum type=\"Integer\">0</colorRedMinimum>\n");
        sb.Append("        <colorRedMaximum type=\"Integer\">255</colorRedMaximum>\n");
        sb.Append("        <colorGreenMinimum type=\"Integer\">0</colorGreenMinimum>\n");
        sb.Append("        <colorGreenMaximum type=\"Integer\">255</colorGreenMaximum>\n");
        sb.Append("        <colorBlueMinimum type=\"Integer\">0</colorBlueMinimum>\n");
        sb.Append("        <colorBlueMaximum type=\"Integer\">255</colorBlueMaximum>\n");
        sb.Append("      </colorLimits>\n");
        if (_intensity)
        {
            sb.Append("      <intensityLimits type=\"Structure\">\n");
            sb.Append("        <intensityMinimum type=\"Float\" precision=\"single\">0</intensityMinimum>\n");
            sb.Append("        <intensityMaximum type=\"Float\" precision=\"single\">1</intensityMaximum>\n");
            sb.Append("      </intensityLimits>\n");
        }
        sb.Append("      <cartesianBounds type=\"Structure\">\n");
        sb.Append($"        <xMinimum type=\"Float\">{F(minOut.X)}</xMinimum>\n");
        sb.Append($"        <xMaximum type=\"Float\">{F(maxOut.X)}</xMaximum>\n");
        sb.Append($"        <yMinimum type=\"Float\">{F(minOut.Y)}</yMinimum>\n");
        sb.Append($"        <yMaximum type=\"Float\">{F(maxOut.Y)}</yMaximum>\n");
        sb.Append($"        <zMinimum type=\"Float\">{F(minOut.Z)}</zMinimum>\n");
        sb.Append($"        <zMaximum type=\"Float\">{F(maxOut.Z)}</zMaximum>\n");
        sb.Append("      </cartesianBounds>\n");
        sb.Append($"      <points type=\"CompressedVector\" fileOffset=\"48\" recordCount=\"{_totalPoints}\">\n");
        sb.Append("        <prototype type=\"Structure\">\n");
        sb.Append("          <cartesianX type=\"Float\" precision=\"double\"/>\n");
        sb.Append("          <cartesianY type=\"Float\" precision=\"double\"/>\n");
        sb.Append("          <cartesianZ type=\"Float\" precision=\"double\"/>\n");
        if (_normals)
        {
            sb.Append("          <nor:normalX type=\"Float\" precision=\"single\"/>\n");
            sb.Append("          <nor:normalY type=\"Float\" precision=\"single\"/>\n");
            sb.Append("          <nor:normalZ type=\"Float\" precision=\"single\"/>\n");
        }
        sb.Append("          <colorRed type=\"Integer\" minimum=\"0\" maximum=\"255\"/>\n");
        sb.Append("          <colorGreen type=\"Integer\" minimum=\"0\" maximum=\"255\"/>\n");
        sb.Append("          <colorBlue type=\"Integer\" minimum=\"0\" maximum=\"255\"/>\n");
        if (_intensity)
        {
            sb.Append("          <intensity type=\"Float\" precision=\"single\"/>\n");
        }
        sb.Append("        </prototype>\n");
        sb.Append("        <codecs type=\"Vector\" allowHeterogeneousChildren=\"1\">\n");
        sb.Append("        </codecs>\n");
        sb.Append("      </points>\n");
        sb.Append("    </vectorChild>\n");
        sb.Append("  </data3D>\n");
        sb.Append("  <images2D type=\"Vector\" allowHeterogeneousChildren=\"1\">\n");
        sb.Append("  </images2D>\n");
        sb.Append("</e57Root>\n");
        return sb.ToString();
    }

    private static long LogicalToPhysical(long logicalOffset) =>
        (logicalOffset / LogicalPageBytes) * PhysicalPageBytes + (logicalOffset % LogicalPageBytes);

    private void WriteLogical(ReadOnlySpan<byte> src)
    {
        int idx = 0;
        while (idx < src.Length)
        {
            int take = Math.Min(LogicalPageBytes - _pagePos, src.Length - idx);
            src.Slice(idx, take).CopyTo(_pageBuf.AsSpan(_pagePos, take));
            _pagePos += take;
            idx += take;
            _logicalWritten += take;

            if (_pagePos == LogicalPageBytes)
            {
                uint crc = ComputeCrc32C(_pageBuf.AsSpan(0, LogicalPageBytes));
                BinaryPrimitives.WriteUInt32BigEndian(_pageBuf.AsSpan(LogicalPageBytes, 4), crc);
                _fs.Write(_pageBuf, 0, PhysicalPageBytes);
                _pagePos = 0;
            }
        }
    }

    private static uint ComputeCrc32C(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        int i = 0;
        if (Sse42.IsSupported)
        {
            if (Sse42.X64.IsSupported)
            {
                ulong crc64 = crc;
                while (i + 8 <= data.Length)
                {
                    ulong v = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(i, 8));
                    crc64 = Sse42.X64.Crc32(crc64, v);
                    i += 8;
                }
                crc = (uint)crc64;
            }
            while (i < data.Length)
            {
                crc = Sse42.Crc32(crc, data[i++]);
            }
        }
        else
        {
            while (i < data.Length)
            {
                crc = (crc >> 8) ^ Crc32CTable[(byte)(crc ^ data[i++])];
            }
        }
        return crc ^ 0xFFFFFFFFu;
    }

    private static uint[] BuildCrc32CTable()
    {
        var tbl = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (c >> 1) ^ 0x82F63B78u : (c >> 1);
            tbl[i] = c;
        }
        return tbl;
    }

    public void Dispose() => _fs.Dispose();
}

// ============================================================================
// 5 & 6. Leica / Generic PTS (*.pts) and Open XYZ (*.xyz) ASCII Writers
// ============================================================================
internal sealed class AsciiPointWriter : IOpenPointWriter
{
    private readonly StreamWriter _sw;
    private readonly bool _normals;
    private readonly bool _ptsMode;
    private readonly StringBuilder _lineBuf = new(256);

    public AsciiPointWriter(string path, long pointCount, bool normals, bool writePtsHeaderAndIntensity)
    {
        _normals = normals;
        _ptsMode = writePtsHeaderAndIntensity;
        var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 262144);
        _sw = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 262144)
        {
            NewLine = "\n"
        };
        if (_ptsMode)
        {
            _sw.WriteLine(pointCount.ToString(CultureInfo.InvariantCulture));
        }
    }

    public void WritePoint(double x, double y, double z, byte r, byte g, byte b, float nx, float ny, float nz, byte intensity)
    {
        _lineBuf.Clear();
        _lineBuf.Append(x.ToString("F4", CultureInfo.InvariantCulture)).Append(' ');
        _lineBuf.Append(y.ToString("F4", CultureInfo.InvariantCulture)).Append(' ');
        _lineBuf.Append(z.ToString("F4", CultureInfo.InvariantCulture)).Append(' ');
        if (_ptsMode)
        {
            _lineBuf.Append(intensity.ToString(CultureInfo.InvariantCulture)).Append(' ');
        }
        _lineBuf.Append(r.ToString(CultureInfo.InvariantCulture)).Append(' ');
        _lineBuf.Append(g.ToString(CultureInfo.InvariantCulture)).Append(' ');
        _lineBuf.Append(b.ToString(CultureInfo.InvariantCulture));
        if (_normals)
        {
            _lineBuf.Append(' ').Append(nx.ToString("F5", CultureInfo.InvariantCulture));
            _lineBuf.Append(' ').Append(ny.ToString("F5", CultureInfo.InvariantCulture));
            _lineBuf.Append(' ').Append(nz.ToString("F5", CultureInfo.InvariantCulture));
        }
        _sw.WriteLine(_lineBuf);
    }

    public void Finish(Vec3d minOut, Vec3d maxOut) => _sw.Flush();

    public void Dispose() => _sw.Dispose();
}
