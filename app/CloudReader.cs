using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;
using System.Text;

namespace Ray2RCS;

public enum ScalarType { None, F32, F64, U8, I8, U16, I16, U32, I32 }

public enum CloudFormat { PlyBinary, PcdBinary, LasBinary }

public struct RawPoint
{
    public double X, Y, Z;
    public byte R, G, B;
    public float NX, NY, NZ;
    public byte Intensity;
}

public sealed class DiscoveredScan
{
    public string ScanRoot { get; set; } = "";
    public string ChosenFile { get; set; } = "";
    public string? PlyNormalsFile { get; set; }
    public string? PcdColorFile { get; set; }
    public string? LasFile { get; set; }
    public string? TrjFile { get; set; }
    public bool HasWalkStart { get; set; }
    public Vec3d WalkStartRawM { get; set; }

    public static DiscoveredScan Resolve(string inputPath, bool preferNormals)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
            throw new ArgumentException("Input path is empty.");
        inputPath = Path.GetFullPath(inputPath.Trim().Trim('"'));

        var res = new DiscoveredScan();

        if (File.Exists(inputPath))
        {
            res.ChosenFile = inputPath;
            string parent = Path.GetDirectoryName(inputPath) ?? "";
            string parentName = Path.GetFileName(parent);
            res.ScanRoot = parentName.Equals("shading", StringComparison.OrdinalIgnoreCase)
                ? (Path.GetDirectoryName(parent) ?? parent)
                : parent;
            ProbeSiblings(res, res.ScanRoot, parent);
            ProbeTrajectory(res, res.ScanRoot);
            return res;
        }

        if (!Directory.Exists(inputPath))
            throw new FileNotFoundException($"Input path does not exist: {inputPath}");

        string root = inputPath;
        string shading = Path.Combine(inputPath, "shading");
        if (!Directory.Exists(shading) && Path.GetFileName(inputPath).Equals("shading", StringComparison.OrdinalIgnoreCase))
        {
            shading = inputPath;
            root = Path.GetDirectoryName(inputPath) ?? inputPath;
        }
        res.ScanRoot = root;
        ProbeSiblings(res, root, shading);

        if (preferNormals && !string.IsNullOrEmpty(res.PlyNormalsFile))
            res.ChosenFile = res.PlyNormalsFile!;
        else if (!string.IsNullOrEmpty(res.PcdColorFile))
            res.ChosenFile = res.PcdColorFile!;
        else if (!string.IsNullOrEmpty(res.PlyNormalsFile))
            res.ChosenFile = res.PlyNormalsFile!;
        else if (!string.IsNullOrEmpty(res.LasFile))
            res.ChosenFile = res.LasFile!;
        else
        {
            string? any = Directory.EnumerateFiles(inputPath)
                .FirstOrDefault(f =>
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    return ext is ".ply" or ".pcd" or ".las";
                });
            if (any == null)
                throw new FileNotFoundException($"No supported Ray Studio point cloud (.ply, .pcd, .las) found in '{inputPath}'.");
            res.ChosenFile = any;
        }

        ProbeTrajectory(res, root);
        return res;
    }

    private static void ProbeSiblings(DiscoveredScan res, string root, string shading)
    {
        static string? Probe(params string[] paths) => paths.FirstOrDefault(File.Exists);

        res.PlyNormalsFile = Probe(
            Path.Combine(shading, "color_normals_result.ply"),
            Path.Combine(root, "color_normals_result.ply"));

        res.PcdColorFile = Probe(
            Path.Combine(shading, "all_color.pcd"),
            Path.Combine(root, "all_color.pcd"),
            Path.Combine(root, "recalculate_result.pcd"));

        res.LasFile = Probe(
            Path.Combine(shading, "smooth.las"),
            Path.Combine(root, "process_result.las"),
            Path.Combine(root, "smooth.las"));
    }

    private static void ProbeTrajectory(DiscoveredScan res, string root)
    {
        string[] candidates =
        [
            Path.Combine(root, "shading", "trj.txt"),
            Path.Combine(root, "trj.txt"),
            Path.Combine(root, "recalculate_trj.txt")
        ];
        string? tf = candidates.FirstOrDefault(File.Exists);
        if (tf == null) return;
        res.TrjFile = tf;
        foreach (Vec3d first in ReadPositions(tf))
        {
            res.HasWalkStart = true;
            res.WalkStartRawM = first;
            break;
        }
    }

    /// <summary>Every scanner position in trj.txt, in the cloud's coordinates; empty without that file.</summary>
    public List<Vec3d> ReadWalkPath() => TrjFile == null ? [] : ReadPositions(TrjFile).ToList();

    private static IEnumerable<Vec3d> ReadPositions(string trjFile)
    {
        foreach (string line in File.ReadLines(trjFile))
        {
            string s = line.Trim();
            if (s.Length == 0 || s[0] == '#') continue;
            string[] parts = s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 4 &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double tx) &&
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double ty) &&
                double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double tz) &&
                double.IsFinite(tx) && double.IsFinite(ty) && double.IsFinite(tz))
            {
                yield return new Vec3d(tx, ty, tz);
            }
        }
    }
}

public sealed unsafe class CloudReader : IDisposable
{
    public string FilePath { get; }
    public long FileLength { get; }
    public CloudFormat Format { get; private set; }
    public long DataOffset { get; private set; }
    public long PointCount { get; private set; }
    public int Stride { get; private set; }

    public bool HasRgb { get; private set; }
    public bool HasNormals { get; private set; }
    public bool HasIntensity { get; private set; }

    private readonly FileStream _fs;
    private readonly MemoryMappedFile _mmf;
    private readonly MemoryMappedViewAccessor _acc;
    private byte* _basePtr;

    private int _offX = -1, _offY = -1, _offZ = -1;
    private ScalarType _typeX, _typeY, _typeZ;

    private int _offR = -1, _offG = -1, _offB = -1, _offPackedRgb = -1;
    private ScalarType _typeR, _typeG, _typeB;

    private int _offNX = -1, _offNY = -1, _offNZ = -1;
    private ScalarType _typeNX, _typeNY, _typeNZ;

    private int _offIntensity = -1;
    private ScalarType _typeIntensity;

    private double _lasScaleX, _lasScaleY, _lasScaleZ;
    private double _lasOffX, _lasOffY, _lasOffZ;
    private int _lasRgbOffset = -1;
    private bool _lasRgb16Bit = true;

    public CloudReader(string path)
    {
        FilePath = Path.GetFullPath(path);
        _fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        FileLength = _fs.Length;
        if (FileLength < 32)
            throw new InvalidDataException($"Point cloud file is too small: {FilePath}");

        _mmf = MemoryMappedFile.CreateFromFile(_fs, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, false);
        _acc = _mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        byte* ptr = null;
        _acc.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
        _basePtr = ptr + _acc.PointerOffset;

        string ext = Path.GetExtension(FilePath).ToLowerInvariant();
        switch (ext)
        {
            case ".ply": ParsePlyHeader(); break;
            case ".pcd": ParsePcdHeader(); break;
            case ".las": ParseLasHeader(); break;
            default: throw new NotSupportedException($"Unsupported point cloud extension: {ext}");
        }
    }

    private static int TypeSize(ScalarType t) => t switch
    {
        ScalarType.F32 or ScalarType.U32 or ScalarType.I32 => 4,
        ScalarType.F64 => 8,
        ScalarType.U16 or ScalarType.I16 => 2,
        ScalarType.U8 or ScalarType.I8 => 1,
        _ => 0
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double ReadScalar(byte* p, ScalarType t) => t switch
    {
        ScalarType.F32 => Unsafe.ReadUnaligned<float>(p),
        ScalarType.F64 => Unsafe.ReadUnaligned<double>(p),
        ScalarType.U8 => *p,
        ScalarType.I8 => *(sbyte*)p,
        ScalarType.U16 => Unsafe.ReadUnaligned<ushort>(p),
        ScalarType.I16 => Unsafe.ReadUnaligned<short>(p),
        ScalarType.U32 => Unsafe.ReadUnaligned<uint>(p),
        ScalarType.I32 => Unsafe.ReadUnaligned<int>(p),
        _ => 0.0
    };

    private void ParsePlyHeader()
    {
        Format = CloudFormat.PlyBinary;
        int maxHdr = (int)Math.Min(FileLength, 65536);
        string hdr = Encoding.ASCII.GetString(_basePtr, maxHdr);
        int endIdx = hdr.IndexOf("end_header", StringComparison.Ordinal);
        if (endIdx < 0) throw new InvalidDataException("PLY file missing 'end_header'.");
        int nlIdx = hdr.IndexOf('\n', endIdx);
        if (nlIdx < 0) throw new InvalidDataException("PLY header missing newline after end_header.");
        DataOffset = nlIdx + 1;

        bool isBinLe = false;
        bool inVertex = false;
        int curOff = 0;

        static ScalarType ParsePlyType(string s) => s switch
        {
            "float" or "float32" => ScalarType.F32,
            "double" or "float64" => ScalarType.F64,
            "uchar" or "uint8" => ScalarType.U8,
            "char" or "int8" => ScalarType.I8,
            "ushort" or "uint16" => ScalarType.U16,
            "short" or "int16" => ScalarType.I16,
            "uint" or "uint32" => ScalarType.U32,
            "int" or "int32" => ScalarType.I32,
            _ => ScalarType.None
        };

        foreach (string rawLine in hdr[..endIdx].Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;
            string[] p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0) continue;
            if (p[0] == "format" && p.Length >= 2)
            {
                if (p[1] == "binary_little_endian") isBinLe = true;
            }
            else if (p[0] == "element" && p.Length >= 3)
            {
                if (p[1] == "vertex")
                {
                    inVertex = true;
                    PointCount = long.Parse(p[2], CultureInfo.InvariantCulture);
                    curOff = 0;
                }
                else
                {
                    inVertex = false;
                }
            }
            else if (p[0] == "property" && inVertex && p.Length >= 3)
            {
                ScalarType st = ParsePlyType(p[1]);
                int sz = TypeSize(st);
                if (st == ScalarType.None || sz == 0)
                    throw new NotSupportedException($"Unsupported PLY vertex property '{line}'.");
                string name = p[2];
                switch (name)
                {
                    case "x": _offX = curOff; _typeX = st; break;
                    case "y": _offY = curOff; _typeY = st; break;
                    case "z": _offZ = curOff; _typeZ = st; break;
                    case "red" or "r": _offR = curOff; _typeR = st; break;
                    case "green" or "g": _offG = curOff; _typeG = st; break;
                    case "blue" or "b": _offB = curOff; _typeB = st; break;
                    case "nx" or "normal_x": _offNX = curOff; _typeNX = st; break;
                    case "ny" or "normal_y": _offNY = curOff; _typeNY = st; break;
                    case "nz" or "normal_z": _offNZ = curOff; _typeNZ = st; break;
                    case "intensity" or "scalar_Intensity" or "scalar_intensity":
                        _offIntensity = curOff; _typeIntensity = st; break;
                }
                curOff += sz;
            }
        }

        if (!isBinLe) throw new NotSupportedException("Only binary_little_endian PLY files are supported.");
        Stride = curOff;
        if (_offX < 0 || _offY < 0 || _offZ < 0 || Stride <= 0 || PointCount <= 0)
            throw new InvalidDataException("PLY header missing valid x/y/z vertex properties.");
        if (DataOffset + PointCount * Stride > FileLength)
            PointCount = (FileLength - DataOffset) / Stride;

        HasRgb = _offR >= 0 && _offG >= 0 && _offB >= 0;
        HasNormals = _offNX >= 0 && _offNY >= 0 && _offNZ >= 0;
        HasIntensity = _offIntensity >= 0;
    }

    private void ParsePcdHeader()
    {
        Format = CloudFormat.PcdBinary;
        int maxHdr = (int)Math.Min(FileLength, 65536);
        string hdr = Encoding.ASCII.GetString(_basePtr, maxHdr);
        int dataIdx = hdr.IndexOf("\nDATA ", StringComparison.Ordinal);
        if (dataIdx < 0) throw new InvalidDataException("PCD file missing DATA header line.");
        dataIdx++; // skip leading \n
        int nlIdx = hdr.IndexOf('\n', dataIdx);
        if (nlIdx < 0) throw new InvalidDataException("PCD header truncated at DATA line.");
        string dataLine = hdr[dataIdx..nlIdx].Trim();
        if (dataLine != "DATA binary")
            throw new NotSupportedException($"Unsupported PCD mode '{dataLine}'; expected 'DATA binary'.");
        DataOffset = nlIdx + 1;

        string[] fields = [];
        int[] sizes = [];
        string[] types = [];
        int[] counts = [];
        long width = 0, height = 1, points = 0;

        foreach (string rawLine in hdr[..dataIdx].Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            string[] p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 2) continue;
            switch (p[0])
            {
                case "FIELDS": fields = p[1..]; break;
                case "SIZE": sizes = p[1..].Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray(); break;
                case "TYPE": types = p[1..]; break;
                case "COUNT": counts = p[1..].Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray(); break;
                case "WIDTH": width = long.Parse(p[1], CultureInfo.InvariantCulture); break;
                case "HEIGHT": height = long.Parse(p[1], CultureInfo.InvariantCulture); break;
                case "POINTS": points = long.Parse(p[1], CultureInfo.InvariantCulture); break;
            }
        }

        if (counts.Length == 0) counts = Enumerable.Repeat(1, fields.Length).ToArray();
        if (fields.Length != sizes.Length || fields.Length != types.Length || fields.Length != counts.Length)
            throw new InvalidDataException("Mismatched FIELDS/SIZE/TYPE/COUNT in PCD header.");

        PointCount = points > 0 ? points : width * height;

        static ScalarType ToType(string t, int sz) => (t, sz) switch
        {
            ("F", 4) => ScalarType.F32,
            ("F", 8) => ScalarType.F64,
            ("U", 1) => ScalarType.U8,
            ("I", 1) => ScalarType.I8,
            ("U", 2) => ScalarType.U16,
            ("I", 2) => ScalarType.I16,
            ("U", 4) => ScalarType.U32,
            ("I", 4) => ScalarType.I32,
            _ => ScalarType.None
        };

        int curOff = 0;
        for (int i = 0; i < fields.Length; i++)
        {
            ScalarType st = ToType(types[i], sizes[i]);
            if (counts[i] == 1 && st != ScalarType.None)
            {
                switch (fields[i])
                {
                    case "x": _offX = curOff; _typeX = st; break;
                    case "y": _offY = curOff; _typeY = st; break;
                    case "z": _offZ = curOff; _typeZ = st; break;
                    case "rgb" or "rgba" when sizes[i] == 4: _offPackedRgb = curOff; break;
                    case "normal_x" or "nx": _offNX = curOff; _typeNX = st; break;
                    case "normal_y" or "ny": _offNY = curOff; _typeNY = st; break;
                    case "normal_z" or "nz": _offNZ = curOff; _typeNZ = st; break;
                    case "intensity": _offIntensity = curOff; _typeIntensity = st; break;
                }
            }
            curOff += sizes[i] * counts[i];
        }

        Stride = curOff;
        if (_offX < 0 || _offY < 0 || _offZ < 0 || Stride <= 0 || PointCount <= 0)
            throw new InvalidDataException("PCD file missing valid x/y/z fields.");
        if (DataOffset + PointCount * Stride > FileLength)
            PointCount = (FileLength - DataOffset) / Stride;

        HasRgb = _offPackedRgb >= 0;
        HasNormals = _offNX >= 0 && _offNY >= 0 && _offNZ >= 0;
        HasIntensity = _offIntensity >= 0;
    }

    private void ParseLasHeader()
    {
        Format = CloudFormat.LasBinary;
        if (FileLength < 227 || _basePtr[0] != 'L' || _basePtr[1] != 'A' || _basePtr[2] != 'S' || _basePtr[3] != 'F')
            throw new InvalidDataException("Invalid LAS header signature.");

        byte verMaj = _basePtr[24];
        byte verMin = _basePtr[25];
        DataOffset = Unsafe.ReadUnaligned<uint>(_basePtr + 96);
        byte ptFmt = _basePtr[104];
        if (ptFmt >= 128)
            throw new NotSupportedException("Compressed LAZ file detected; pass uncompressed LAS, PCD, or PLY.");

        Stride = Unsafe.ReadUnaligned<ushort>(_basePtr + 105);
        PointCount = Unsafe.ReadUnaligned<uint>(_basePtr + 107);
        if (verMaj == 1 && verMin >= 4 && FileLength >= 255 && PointCount == 0)
            PointCount = (long)Unsafe.ReadUnaligned<ulong>(_basePtr + 247);

        _lasScaleX = Unsafe.ReadUnaligned<double>(_basePtr + 131);
        _lasScaleY = Unsafe.ReadUnaligned<double>(_basePtr + 139);
        _lasScaleZ = Unsafe.ReadUnaligned<double>(_basePtr + 147);
        _lasOffX = Unsafe.ReadUnaligned<double>(_basePtr + 155);
        _lasOffY = Unsafe.ReadUnaligned<double>(_basePtr + 163);
        _lasOffZ = Unsafe.ReadUnaligned<double>(_basePtr + 171);

        if (Stride < 20 || DataOffset >= FileLength)
            throw new InvalidDataException("Corrupt LAS record stride or data offset.");
        if (DataOffset + PointCount * Stride > FileLength)
            PointCount = (FileLength - DataOffset) / Stride;

        HasIntensity = true;
        if (ptFmt == 2 && Stride >= 26) _lasRgbOffset = 20;
        else if ((ptFmt == 3 || ptFmt == 5) && Stride >= 34) _lasRgbOffset = 28;
        else if ((ptFmt == 7 || ptFmt == 8) && Stride >= 36) _lasRgbOffset = 30;
        HasRgb = _lasRgbOffset >= 0;

        if (HasRgb)
        {
            ushort maxCh = 0;
            long step = Math.Max(1, PointCount / 5000);
            for (long i = 0; i < PointCount; i += step)
            {
                byte* p = _basePtr + DataOffset + i * Stride + _lasRgbOffset;
                ushort r = Unsafe.ReadUnaligned<ushort>(p);
                ushort g = Unsafe.ReadUnaligned<ushort>(p + 2);
                ushort b = Unsafe.ReadUnaligned<ushort>(p + 4);
                if (r > maxCh) maxCh = r;
                if (g > maxCh) maxCh = g;
                if (b > maxCh) maxCh = b;
            }
            _lasRgb16Bit = maxCh > 255;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ReadPoint(long idx, out RawPoint pt)
    {
        pt = default;
        byte* p = _basePtr + DataOffset + idx * Stride;

        if (Format == CloudFormat.LasBinary)
        {
            int xi = Unsafe.ReadUnaligned<int>(p);
            int yi = Unsafe.ReadUnaligned<int>(p + 4);
            int zi = Unsafe.ReadUnaligned<int>(p + 8);
            pt.X = xi * _lasScaleX + _lasOffX;
            pt.Y = yi * _lasScaleY + _lasOffY;
            pt.Z = zi * _lasScaleZ + _lasOffZ;
            if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y) || !double.IsFinite(pt.Z)) return false;

            ushort inten = Unsafe.ReadUnaligned<ushort>(p + 12);
            pt.Intensity = (byte)(inten > 255 ? (inten >> 8) : inten);
            if (HasRgb)
            {
                ushort r = Unsafe.ReadUnaligned<ushort>(p + _lasRgbOffset);
                ushort g = Unsafe.ReadUnaligned<ushort>(p + _lasRgbOffset + 2);
                ushort b = Unsafe.ReadUnaligned<ushort>(p + _lasRgbOffset + 4);
                if (_lasRgb16Bit)
                {
                    pt.R = (byte)(r >> 8);
                    pt.G = (byte)(g >> 8);
                    pt.B = (byte)(b >> 8);
                }
                else
                {
                    pt.R = (byte)r;
                    pt.G = (byte)g;
                    pt.B = (byte)b;
                }
            }
            else
            {
                pt.R = pt.G = pt.B = pt.Intensity;
            }
            pt.NZ = 1.0f;
            return true;
        }

        pt.X = ReadScalar(p + _offX, _typeX);
        pt.Y = ReadScalar(p + _offY, _typeY);
        pt.Z = ReadScalar(p + _offZ, _typeZ);
        if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y) || !double.IsFinite(pt.Z)) return false;

        if (Format == CloudFormat.PlyBinary && HasRgb)
        {
            pt.R = (byte)Math.Clamp(ReadScalar(p + _offR, _typeR), 0.0, 255.0);
            pt.G = (byte)Math.Clamp(ReadScalar(p + _offG, _typeG), 0.0, 255.0);
            pt.B = (byte)Math.Clamp(ReadScalar(p + _offB, _typeB), 0.0, 255.0);
        }
        else if (Format == CloudFormat.PcdBinary && _offPackedRgb >= 0)
        {
            uint rgb = Unsafe.ReadUnaligned<uint>(p + _offPackedRgb);
            pt.R = (byte)((rgb >> 16) & 0xFF);
            pt.G = (byte)((rgb >> 8) & 0xFF);
            pt.B = (byte)(rgb & 0xFF);
        }
        else
        {
            pt.R = pt.G = pt.B = 200;
        }

        if (HasNormals)
        {
            pt.NX = (float)ReadScalar(p + _offNX, _typeNX);
            pt.NY = (float)ReadScalar(p + _offNY, _typeNY);
            pt.NZ = (float)ReadScalar(p + _offNZ, _typeNZ);
            if (!float.IsFinite(pt.NX) || !float.IsFinite(pt.NY) || !float.IsFinite(pt.NZ))
            {
                pt.NX = pt.NY = 0f; pt.NZ = 1f;
            }
        }
        else
        {
            pt.NZ = 1f;
        }

        if (HasIntensity)
        {
            double iv = ReadScalar(p + _offIntensity, _typeIntensity);
            if (iv is >= 0.0 and <= 1.0 && _typeIntensity is ScalarType.F32 or ScalarType.F64)
                iv *= 255.0;
            pt.Intensity = (byte)Math.Clamp(iv, 0.0, 255.0);
        }

        return true;
    }

    public void Dispose()
    {
        if (_basePtr != null)
        {
            _acc.SafeMemoryMappedViewHandle.ReleasePointer();
            _basePtr = null;
        }
        _acc.Dispose();
        _mmf.Dispose();
        _fs.Dispose();
    }
}
