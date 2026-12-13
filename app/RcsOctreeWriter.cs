using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Ray2RCS;

/// <summary>
/// Standalone, clean-room pure-C# Autodesk ReCap Single-Scan (.rcs, ADOCT v3.2) spatial octree writer.
/// Streams arbitrarily large point clouds out-of-core with bounded memory and parallel leaf indexing,
/// with zero Autodesk SDK or external binary dependencies.
/// </summary>
internal sealed class RcsOctreeWriter : IDisposable
{
    private const int HeaderSize = 0x1812D;
    private const int SectionTableOffset = 0x129;
    private const int SectionEntrySize = 24;
    private const int LeafRecordSize = 368;
    private const int NodeRecordSize = 72;
    private const int PointRecordSize = 16;

    private const ulong SecPoints = 1;
    private const ulong SecLeaves = 2;
    private const ulong SecNodes = 3;
    private const ulong SecProperties = 11;

    private const double Quantum = 0.001;
    private const int FieldBits = 18;
    private const uint FieldMask = (1u << FieldBits) - 1;
    private const double ThinningCell = 0.0015;
    private const double LargeExtent = 262.0;
    private const int SmallLeafDepth = 4;
    private const double LargeRootUnit = 327.375;
    private const double LargeLeafEdge = 235.71;
    private const int MaxLevels = 32;
    private const int MaxLeafDepth = 21;
    private const int MaxLeafPoints = 524_286;
    private const int BatchPointsTarget = 2_000_000;
    private const int BucketPageBytes = 256 * 1024;
    private const long GlobalBufferLimitBytes = 128L * 1024 * 1024;

    private const uint WordPointBit = 1u << 27;
    private const int WordMaskShift = 19;

    private const int NormalCells = 52;
    private const int NormalFaceCodes = NormalCells * NormalCells;
    private const double NormalEncodeScale = 52.0 / 51.8;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct StagedPoint
    {
        public double X, Y, Z;
        public byte R, G, B, I;
        public ushort NormalCode;
        public ushort Pad;
    }

    private const int StagedPointSize = 32;

    private readonly struct LogSegment(long offset, int byteLength)
    {
        public readonly long Offset = offset;
        public readonly int ByteLength = byteLength;
    }

    private sealed class BucketLog : IDisposable
    {
        private readonly string _path;
        private FileStream? _writer;
        private long _writePos;
        private readonly List<byte[]> _buffers = [];
        private readonly List<int> _bufferLens = [];
        private readonly List<List<LogSegment>> _segments = [];
        private long _totalBuffered;

        public BucketLog(string path)
        {
            _path = path;
            _writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        }

        public int AddBucket()
        {
            int idx = _buffers.Count;
            _buffers.Add(new byte[4096]);
            _bufferLens.Add(0);
            _segments.Add([]);
            return idx;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Append(int bucket, ReadOnlySpan<byte> record)
        {
            byte[] buf = _buffers[bucket];
            int len = _bufferLens[bucket];
            if (len + record.Length > buf.Length)
            {
                if (buf.Length < BucketPageBytes)
                {
                    int newSize = Math.Min(BucketPageBytes, Math.Max(buf.Length * 2, len + record.Length));
                    Array.Resize(ref buf, newSize);
                    _buffers[bucket] = buf;
                }
                else
                {
                    FlushBucket(bucket);
                    buf = _buffers[bucket];
                    len = 0;
                }
            }

            record.CopyTo(buf.AsSpan(len));
            _bufferLens[bucket] = len + record.Length;
            _totalBuffered += record.Length;

            if (_bufferLens[bucket] >= BucketPageBytes)
                FlushBucket(bucket);
            else if (_totalBuffered >= GlobalBufferLimitBytes)
                FlushAll();
        }

        private void FlushBucket(int bucket)
        {
            int len = _bufferLens[bucket];
            if (len <= 0) return;
            _writer!.Write(_buffers[bucket], 0, len);
            _segments[bucket].Add(new LogSegment(_writePos, len));
            _writePos += len;
            _totalBuffered -= len;
            _bufferLens[bucket] = 0;
        }

        public void FlushAll()
        {
            for (int i = 0; i < _buffers.Count; i++)
                FlushBucket(i);
        }

        public void FinishWriting()
        {
            FlushAll();
            _writer?.Dispose();
            _writer = null;
            for (int i = 0; i < _buffers.Count; i++)
                _buffers[i] = [];
            _totalBuffered = 0;
        }

        public string FilePath => _path;

        public StagedPoint[] ReadBucket(int bucket, long pointCount)
        {
            var result = new StagedPoint[pointCount];
            Span<byte> destBytes = MemoryMarshal.AsBytes(result.AsSpan());
            int written = 0;
            using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 18);
            foreach (LogSegment seg in _segments[bucket])
            {
                fs.Position = seg.Offset;
                fs.ReadExactly(destBytes.Slice(written, seg.ByteLength));
                written += seg.ByteLength;
            }
            return result;
        }

        public void Dispose()
        {
            _writer?.Dispose();
            _writer = null;
            try { if (File.Exists(_path)) File.Delete(_path); } catch { }
        }
    }

    private sealed class OctreeNode
    {
        public double MinX, MinY, MinZ, Edge;
        public int Depth;
        public readonly int[] Children = [-1, -1, -1, -1, -1, -1, -1, -1];
        public byte R, G, B, I;
        public ushort Normal;
        public long PointCount;
        public int LeafIndex = -1;
        public BucketLog? SourceLog;
        public int BucketIndex = -1;
    }

    private sealed class BuiltLeafBlock
    {
        public byte[] Bytes = [];
        public int StoredCount;
        public uint[] InnerPerLevel = [];
        public uint[] PointsPerLevel = [];
        public double PMinX, PMinY, PMinZ, PMaxX, PMaxY, PMaxZ;
    }

    private readonly string _outputPath;
    private readonly string _workDir;
    private readonly bool _hasColor;
    private readonly bool _hasNormals;
    private readonly bool _hasIntensity;
    private readonly double _cx, _cy, _cz;
    private readonly double _halfSize;
    private readonly double _rootMinX, _rootMinY, _rootMinZ, _rootEdge;
    private readonly int _leafDepth;
    private readonly double _zMinOut, _zMaxOut;

    private readonly List<OctreeNode> _nodes = [];
    private readonly List<int> _fixedLeafNodes = [];
    private readonly BucketLog _primaryLog;
    private readonly List<BucketLog> _splitLogs = [];
    private readonly int[] _pathNodes;
    private ulong _lastPath = ulong.MaxValue;
    private int _lastBucket = -1;

    private long _inputCount;
    private float _minIntensity = float.PositiveInfinity;
    private float _maxIntensity = float.NegativeInfinity;
    private bool _anyNonZeroIntensity;
    private bool _disposed;

    public long StoredPointCount { get; private set; }

    public RcsOctreeWriter(
        string outputPath,
        Vec3d minOut,
        Vec3d maxOut,
        bool hasColor,
        bool hasNormals,
        bool hasIntensity)
    {
        if (Marshal.SizeOf<StagedPoint>() != StagedPointSize)
            throw new InvalidOperationException("Internal StagedPoint layout mismatch.");

        _outputPath = Path.GetFullPath(outputPath);
        string outDir = Path.GetDirectoryName(_outputPath) ?? Directory.GetCurrentDirectory();
        Directory.CreateDirectory(outDir);
        _workDir = Path.Combine(outDir, "_ray2rcs_oct_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_workDir);

        _hasColor = hasColor;
        _hasNormals = hasNormals;
        _hasIntensity = hasIntensity;
        _zMinOut = minOut.Z;
        _zMaxOut = maxOut.Z;

        _cx = (minOut.X + maxOut.X) * 0.5;
        _cy = (minOut.Y + maxOut.Y) * 0.5;
        _cz = (minOut.Z + maxOut.Z) * 0.5;

        double extent = Math.Max(
            (maxOut.X - minOut.X) * 0.5,
            Math.Max((maxOut.Y - minOut.Y) * 0.5, (maxOut.Z - minOut.Z) * 0.5));
        if (!double.IsFinite(extent) || extent < 0.0) extent = 0.0;

        bool small = extent + 0.01 < LargeExtent;
        if (small)
        {
            _halfSize = (extent + 0.01) * 1.44;
            _leafDepth = SmallLeafDepth;
        }
        else
        {
            double unit = LargeRootUnit;
            while (1.44 * unit < extent) unit *= 2.0;
            _halfSize = 1.44 * unit;
            _leafDepth = (int)Math.Round(Math.Log2((2.0 * _halfSize) / LargeLeafEdge));
            if (_leafDepth < 1) _leafDepth = 1;
            if (_leafDepth > MaxLeafDepth)
                throw new InvalidOperationException("Point cloud spatial extent exceeds ADOCT v3.2 octree depth limit.");
        }

        _rootMinX = -_halfSize;
        _rootMinY = -_halfSize;
        _rootMinZ = -_halfSize;
        _rootEdge = 2.0 * _halfSize;

        _nodes.Add(new OctreeNode
        {
            MinX = _rootMinX,
            MinY = _rootMinY,
            MinZ = _rootMinZ,
            Edge = _rootEdge,
            Depth = 0
        });
        _pathNodes = new int[_leafDepth + 1];
        _primaryLog = new BucketLog(Path.Combine(_workDir, "cells.log"));
    }

    /// <summary>
    /// Encodes a 3D surface normal into the 16-bit cube-face equal-angle code used by ADOCT v3.2.
    /// Matches Autodesk's NormalUtils::indexForNormal across cardinal axes, diagonals, and general directions.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort EncodeNormal(float nx, float ny, float nz)
    {
        if (!float.IsFinite(nx) || !float.IsFinite(ny) || !float.IsFinite(nz))
            return 0;

        double ax = Math.Abs((double)nx);
        double ay = Math.Abs((double)ny);
        double az = Math.Abs((double)nz);

        int axis;
        double main, firstVal, secondVal;
        if (ay >= ax && ay >= az)
        {
            axis = 1;
            main = ny;
            firstVal = nx;
            secondVal = nz;
        }
        else if (ax >= az)
        {
            axis = 0;
            main = nx;
            firstVal = ny;
            secondVal = nz;
        }
        else
        {
            axis = 2;
            main = nz;
            firstVal = nx;
            secondVal = ny;
        }

        if (main == 0.0) return 0;

        int face = 2 * axis + (main < 0.0 ? 1 : 0);
        double invAbsMain = 1.0 / Math.Abs(main);
        const double half = NormalCells * 0.5;
        const double scale = half / ((Math.PI * 0.25) * NormalEncodeScale);

        int c1 = (int)Math.Clamp(Math.Floor(half + Math.Atan(firstVal * invAbsMain) * scale), 0.0, NormalCells - 1);
        int c2 = (int)Math.Clamp(Math.Floor(half + Math.Atan(secondVal * invAbsMain) * scale), 0.0, NormalCells - 1);

        return (ushort)(face * NormalFaceCodes + c2 * NormalCells + c1);
    }

    public void WritePoint(
        double x, double y, double z,
        byte r, byte g, byte b,
        float nx, float ny, float nz,
        byte intensity)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
            return;

        byte storedI;
        if (_hasIntensity)
        {
            storedI = intensity;
            float fi = intensity / 255.0f;
            if (fi < _minIntensity) _minIntensity = fi;
            if (fi > _maxIntensity) _maxIntensity = fi;
            if (intensity != 0) _anyNonZeroIntensity = true;
        }
        else if (_zMaxOut > _zMinOut)
        {
            double frac = Math.Clamp((z - _zMinOut) / (_zMaxOut - _zMinOut), 0.0, 1.0);
            storedI = (byte)Math.Clamp((int)Math.Floor(255.0 * frac), 0, 255);
        }
        else
        {
            storedI = 255;
        }

        if (!_hasColor)
        {
            r = storedI;
            g = storedI;
            b = storedI;
        }

        ushort ncode = _hasNormals ? EncodeNormal(nx, ny, nz) : (ushort)0;
        double lx = x - _cx;
        double ly = y - _cy;
        double lz = z - _cz;

        ulong path = ComputePath(lx, ly, lz);
        if (path != _lastPath)
        {
            _pathNodes[0] = 0;
            for (int lv = 0; lv < _leafDepth; lv++)
            {
                int oct = (int)((path >> (3 * (_leafDepth - 1 - lv))) & 7UL);
                int parentIdx = _pathNodes[lv];
                OctreeNode parent = _nodes[parentIdx];
                int childIdx = parent.Children[oct];
                if (childIdx < 0)
                {
                    double half = parent.Edge * 0.5;
                    var child = new OctreeNode
                    {
                        MinX = parent.MinX + ((oct & 1) != 0 ? half : 0.0),
                        MinY = parent.MinY + ((oct & 2) != 0 ? half : 0.0),
                        MinZ = parent.MinZ + ((oct & 4) != 0 ? half : 0.0),
                        Edge = half,
                        Depth = lv + 1
                    };
                    childIdx = _nodes.Count;
                    _nodes.Add(child);
                    parent.Children[oct] = childIdx;

                    if (lv + 1 == _leafDepth)
                    {
                        child.SourceLog = _primaryLog;
                        child.BucketIndex = _primaryLog.AddBucket();
                        _fixedLeafNodes.Add(childIdx);
                    }
                }
                _pathNodes[lv + 1] = childIdx;
            }
            _lastBucket = _nodes[_pathNodes[_leafDepth]].BucketIndex;
            _lastPath = path;
        }

        for (int lv = 0; lv <= _leafDepth; lv++)
            UpdateNodeStats(_nodes[_pathNodes[lv]], r, g, b, storedI, ncode);

        StagedPoint sp = new()
        {
            X = lx,
            Y = ly,
            Z = lz,
            R = r,
            G = g,
            B = b,
            I = storedI,
            NormalCode = ncode
        };
        _primaryLog.Append(_lastBucket, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref sp, 1)));
        _inputCount++;
    }

    public void Finish(Action<string, int>? onProgress = null, CancellationToken ct = default)
    {
        if (_inputCount == 0)
            throw new InvalidOperationException("Cannot write an .rcs file with zero points.");

        _primaryLog.FinishWriting();

        string blocksPath = Path.Combine(_workDir, "blocks.bin");
        var leafRecords = new List<byte[]>();
        long totalBlocksBytes = 0;
        long totalStored = 0;
        double globMinX = double.PositiveInfinity, globMinY = double.PositiveInfinity, globMinZ = double.PositiveInfinity;
        double globMaxX = double.NegativeInfinity, globMaxY = double.NegativeInfinity, globMaxZ = double.NegativeInfinity;

        var queue = new Queue<int>(_fixedLeafNodes);
        long processedInputPts = 0;
        int lastPct = -1;

        using (var blocksFs = new FileStream(blocksPath, FileMode.Create, FileAccess.Write, FileShare.None, 4 << 20))
        {
            while (queue.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                int frontIdx = queue.Peek();
                if (_nodes[frontIdx].PointCount > MaxLeafPoints)
                {
                    queue.Dequeue();
                    List<int> splitChildren = SplitOverfullNode(frontIdx);
                    foreach (int c in splitChildren) queue.Enqueue(c);
                    continue;
                }

                var batchNodes = new List<int>();
                long batchPts = 0;
                while (queue.Count > 0)
                {
                    int ni = queue.Peek();
                    long pts = _nodes[ni].PointCount;
                    if (pts > MaxLeafPoints || (batchNodes.Count > 0 && batchPts + pts > BatchPointsTarget))
                        break;
                    queue.Dequeue();
                    batchNodes.Add(ni);
                    batchPts += pts;
                }

                // Read bucket data sequentially for this batch, then build blocks across all cores
                var batchData = new StagedPoint[batchNodes.Count][];
                for (int i = 0; i < batchNodes.Count; i++)
                {
                    OctreeNode node = _nodes[batchNodes[i]];
                    batchData[i] = node.SourceLog!.ReadBucket(node.BucketIndex, node.PointCount);
                    node.SourceLog = null;
                    node.BucketIndex = -1;
                }

                var builtBlocks = new BuiltLeafBlock[batchNodes.Count];
                Parallel.For(0, batchNodes.Count, new ParallelOptions { CancellationToken = ct }, i =>
                {
                    OctreeNode node = _nodes[batchNodes[i]];
                    builtBlocks[i] = BuildLeafBlock(node.MinX, node.MinY, node.MinZ, node.Edge, batchData[i]);
                    batchData[i] = [];
                });

                for (int i = 0; i < batchNodes.Count; i++)
                {
                    OctreeNode node = _nodes[batchNodes[i]];
                    BuiltLeafBlock blk = builtBlocks[i];
                    node.LeafIndex = leafRecords.Count;

                    blocksFs.Write(blk.Bytes, 0, blk.Bytes.Length);
                    totalBlocksBytes += blk.Bytes.Length;
                    totalStored += blk.StoredCount;

                    leafRecords.Add(EncodeLeafRecord(node, blk));

                    if (blk.PMinX < globMinX) globMinX = blk.PMinX;
                    if (blk.PMinY < globMinY) globMinY = blk.PMinY;
                    if (blk.PMinZ < globMinZ) globMinZ = blk.PMinZ;
                    if (blk.PMaxX > globMaxX) globMaxX = blk.PMaxX;
                    if (blk.PMaxY > globMaxY) globMaxY = blk.PMaxY;
                    if (blk.PMaxZ > globMaxZ) globMaxZ = blk.PMaxZ;
                }

                processedInputPts += batchPts;
                int pct = (int)Math.Clamp(processedInputPts * 92 / _inputCount, 0, 92);
                if (pct != lastPct)
                {
                    lastPct = pct;
                    onProgress?.Invoke("Building spatial octree (.rcs)", pct);
                }
            }
            blocksFs.Flush();
        }

        StoredPointCount = totalStored;

        onProgress?.Invoke("Assembling AutoCAD .rcs container", 95);

        byte[] leafSection = new byte[8 + leafRecords.Count * LeafRecordSize];
        BinaryPrimitives.WriteUInt32LittleEndian(leafSection.AsSpan(0), (uint)leafRecords.Count);
        for (int i = 0; i < leafRecords.Count; i++)
            leafRecords[i].CopyTo(leafSection, 8 + i * LeafRecordSize);

        byte[] nodeSection = BuildNodeSection();
        byte[] propsSection = BuildPropertiesSection();

        byte[] head = new byte[HeaderSize];
        Encoding.ASCII.GetBytes("ADOCT\0\0\0").CopyTo(head, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(8), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12), 2);
        WriteF64(head, 0x10, _cx); WriteF64(head, 0x18, _cy); WriteF64(head, 0x20, _cz);
        WriteF64(head, 0x40, 1.0); WriteF64(head, 0x48, 1.0); WriteF64(head, 0x50, 1.0);
        WriteF64(head, 0x58, _cx); WriteF64(head, 0x60, _cy); WriteF64(head, 0x68, _cz);
        WriteF64(head, 0x70, -_halfSize); WriteF64(head, 0x78, -_halfSize); WriteF64(head, 0x80, -_halfSize);
        WriteF64(head, 0x88, _halfSize); WriteF64(head, 0x90, _halfSize); WriteF64(head, 0x98, _halfSize);
        WriteF64(head, 0xA0, globMinX); WriteF64(head, 0xA8, globMinY); WriteF64(head, 0xB0, globMinZ);
        WriteF64(head, 0xB8, globMaxX); WriteF64(head, 0xC0, globMaxY); WriteF64(head, 0xC8, globMaxZ);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(0xD0), 11);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(0xD4), 5);
        BinaryPrimitives.WriteUInt64LittleEndian(head.AsSpan(0xD8), (ulong)_inputCount);
        head[0xE0] = (byte)(_hasColor ? 1 : 0);
        head[0xE1] = (byte)(_hasNormals ? 1 : 0);
        head[0xE2] = (byte)(_hasIntensity && _anyNonZeroIntensity ? 1 : 0);

        (ulong kind, ulong size)[] sections =
        [
            (SecLeaves, (ulong)leafSection.Length),
            (SecNodes, (ulong)nodeSection.Length),
            (SecPoints, (ulong)totalBlocksBytes),
            (SecProperties, (ulong)propsSection.Length)
        ];
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(SectionTableOffset), (uint)sections.Length);
        ulong off = HeaderSize;
        for (int i = 0; i < sections.Length; i++)
        {
            int at = SectionTableOffset + 4 + SectionEntrySize * i;
            BinaryPrimitives.WriteUInt64LittleEndian(head.AsSpan(at), sections[i].kind);
            BinaryPrimitives.WriteUInt64LittleEndian(head.AsSpan(at + 8), off);
            BinaryPrimitives.WriteUInt64LittleEndian(head.AsSpan(at + 16), sections[i].size);
            off += sections[i].size;
        }

        string guid = DeterministicGuid(head, leafSection, nodeSection, propsSection);
        Encoding.ASCII.GetBytes(guid).CopyTo(head, 0xE3);

        using (var outFs = new FileStream(_outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 8 << 20))
        {
            outFs.Write(head, 0, head.Length);
            outFs.Write(leafSection, 0, leafSection.Length);
            outFs.Write(nodeSection, 0, nodeSection.Length);
            using (var blkRead = new FileStream(blocksPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4 << 20))
            {
                blkRead.CopyTo(outFs, 4 << 20);
            }
            outFs.Write(propsSection, 0, propsSection.Length);
            outFs.Flush();
        }

        onProgress?.Invoke("Assembling AutoCAD .rcs container", 100);
    }

    private List<int> SplitOverfullNode(int nodeIdx)
    {
        OctreeNode parent = _nodes[nodeIdx];
        if (parent.Depth + 1 >= MaxLevels)
            throw new InvalidOperationException($"More than {MaxLeafPoints:N0} points fall within a single minimal voxel.");

        StagedPoint[] pts = parent.SourceLog!.ReadBucket(parent.BucketIndex, parent.PointCount);
        parent.SourceLog = null;
        parent.BucketIndex = -1;

        var splitLog = new BucketLog(Path.Combine(_workDir, $"split_{nodeIdx}.log"));
        _splitLogs.Add(splitLog);

        double half = parent.Edge * 0.5;
        var created = new List<int>(8);

        for (int i = 0; i < pts.Length; i++)
        {
            ref StagedPoint sp = ref pts[i];
            int oct = Octant(sp.X, sp.Y, sp.Z, parent.MinX, parent.MinY, parent.MinZ, half);
            int childIdx = parent.Children[oct];
            if (childIdx < 0)
            {
                var child = new OctreeNode
                {
                    MinX = parent.MinX + ((oct & 1) != 0 ? half : 0.0),
                    MinY = parent.MinY + ((oct & 2) != 0 ? half : 0.0),
                    MinZ = parent.MinZ + ((oct & 4) != 0 ? half : 0.0),
                    Edge = half,
                    Depth = parent.Depth + 1,
                    SourceLog = splitLog,
                    BucketIndex = splitLog.AddBucket()
                };
                childIdx = _nodes.Count;
                _nodes.Add(child);
                parent.Children[oct] = childIdx;
                created.Add(childIdx);
            }
            OctreeNode cn = _nodes[childIdx];
            UpdateNodeStats(cn, sp.R, sp.G, sp.B, sp.I, sp.NormalCode);
            splitLog.Append(cn.BucketIndex, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref sp, 1)));
        }

        splitLog.FinishWriting();
        return created;
    }

    private static BuiltLeafBlock BuildLeafBlock(double minX, double minY, double minZ, double edge, StagedPoint[] points)
    {
        double pMinX = double.PositiveInfinity, pMinY = double.PositiveInfinity, pMinZ = double.PositiveInfinity;
        double pMaxX = double.NegativeInfinity, pMaxY = double.NegativeInfinity, pMaxZ = double.NegativeInfinity;
        for (int i = 0; i < points.Length; i++)
        {
            ref readonly StagedPoint p = ref points[i];
            if (p.X < pMinX) pMinX = p.X; if (p.Y < pMinY) pMinY = p.Y; if (p.Z < pMinZ) pMinZ = p.Z;
            if (p.X > pMaxX) pMaxX = p.X; if (p.Y > pMaxY) pMaxY = p.Y; if (p.Z > pMaxZ) pMaxZ = p.Z;
        }

        // Default light voxel thinning (1.5..3 mm / coordinate-unit cells), matching AutoCAD ReCap behavior.
        int thinLevels = 1;
        while (edge / Math.Pow(2.0, thinLevels + 1) >= ThinningCell && thinLevels < 21)
            thinLevels++;
        double cell = edge / Math.Pow(2.0, thinLevels);
        double invCell = 1.0 / cell;

        long maxCell = (1L << thinLevels) - 1;
        var cellBest = new Dictionary<(long kx, long ky, long kz), (int idx, double dist2)>(points.Length);
        for (int i = 0; i < points.Length; i++)
        {
            ref readonly StagedPoint p = ref points[i];
            long kx = Math.Clamp((long)Math.Floor((p.X - minX) * invCell), 0L, maxCell);
            long ky = Math.Clamp((long)Math.Floor((p.Y - minY) * invCell), 0L, maxCell);
            long kz = Math.Clamp((long)Math.Floor((p.Z - minZ) * invCell), 0L, maxCell);
            double dx = p.X - (minX + (kx + 0.5) * cell);
            double dy = p.Y - (minY + (ky + 0.5) * cell);
            double dz = p.Z - (minZ + (kz + 0.5) * cell);
            double d2 = dx * dx + dy * dy + dz * dz;
            var key = (kx, ky, kz);
            if (!cellBest.TryGetValue(key, out var prev) || d2 <= prev.dist2)
                cellBest[key] = (i, d2);
        }

        int stored = cellBest.Count;
        int[] kept = new int[stored];
        if (stored == points.Length)
        {
            for (int i = 0; i < stored; i++) kept[i] = i;
        }
        else
        {
            var mortonPairs = new (ulong code, int idx)[stored];
            int k = 0;
            foreach (var kv in cellBest)
                mortonPairs[k++] = (MortonCode(kv.Key.kx, kv.Key.ky, kv.Key.kz, thinLevels), kv.Value.idx);
            Array.Sort(mortonPairs, static (a, b) => b.code.CompareTo(a.code));
            for (int i = 0; i < stored; i++) kept[i] = mortonPairs[i].idx;
        }

        // Deterministic Fisher-Yates permutation for progressive LOD subsampling
        int[] order = new int[stored];
        for (int i = 0; i < stored; i++) order[i] = i;
        if (stored > 1)
        {
            var rng = new Random(0x52435332);
            for (int i = stored - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (order[i], order[j]) = (order[j], order[i]);
            }
        }
        int[] recordOf = new int[stored];
        for (int r = 0; r < stored; r++) recordOf[order[r]] = r;

        // Inner octree BFS
        var wordsPerLevel = new List<uint[]>(16);
        var innerPerLevel = new List<uint>(16);
        var pointsPerLevel = new List<uint>(16);

        var levelCells = new List<(double mx, double my, double mz, double e, int start, int len)>(1)
        {
            (minX, minY, minZ, edge, 0, stored)
        };
        int[] members = new int[stored];
        for (int i = 0; i < stored; i++) members[i] = i;
        int[] nextMembersBuf = new int[stored];

        Span<int> counts = stackalloc int[8];
        Span<int> offsets = stackalloc int[8];
        int depth = 0;
        while (levelCells.Count > 0)
        {
            var nextCells = new List<(double mx, double my, double mz, double e, int start, int len)>(levelCells.Count * 2);
            uint[] words = new uint[levelCells.Count];
            uint innerCount = 0;
            int nextMemberPos = 0;

            for (int ci = 0; ci < levelCells.Count; ci++)
            {
                var c = levelCells[ci];
                if (c.len == 1 || depth >= MaxLevels - 1)
                {
                    int member = members[c.start];
                    words[ci] = WordPointBit | (uint)recordOf[member];
                    continue;
                }

                double half = c.e * 0.5;
                uint firstChild = (uint)nextCells.Count;
                uint mask = 0;

                // Count points per child octant in one pass
                counts.Clear();
                for (int k = 0; k < c.len; k++)
                {
                    int m = members[c.start + k];
                    ref readonly StagedPoint pt = ref points[kept[m]];
                    counts[Octant(pt.X, pt.Y, pt.Z, c.mx, c.my, c.mz, half)]++;
                }

                int cursor = nextMemberPos;
                for (int o = 0; o < 8; o++)
                {
                    offsets[o] = cursor;
                    if (counts[o] > 0)
                    {
                        mask |= (1u << o);
                        nextCells.Add((
                            c.mx + ((o & 1) != 0 ? half : 0.0),
                            c.my + ((o & 2) != 0 ? half : 0.0),
                            c.mz + ((o & 4) != 0 ? half : 0.0),
                            half, cursor, counts[o]));
                        cursor += counts[o];
                    }
                }

                for (int k = 0; k < c.len; k++)
                {
                    int m = members[c.start + k];
                    ref readonly StagedPoint pt = ref points[kept[m]];
                    int o = Octant(pt.X, pt.Y, pt.Z, c.mx, c.my, c.mz, half);
                    nextMembersBuf[offsets[o]++] = m;
                }

                nextMemberPos = cursor;
                innerCount++;
                words[ci] = (mask << WordMaskShift) | firstChild;
            }

            wordsPerLevel.Add(words);
            innerPerLevel.Add(innerCount);
            pointsPerLevel.Add((uint)words.Length - innerCount);

            levelCells = nextCells;
            (members, nextMembersBuf) = (nextMembersBuf, members);
            depth++;
        }

        int totalWords = 0;
        for (int lv = 0; lv < wordsPerLevel.Count; lv++)
            totalWords += wordsPerLevel[lv].Length;

        byte[] bytes = new byte[4 * totalWords + PointRecordSize * stored];
        int wp = 0;
        for (int lv = 0; lv < wordsPerLevel.Count; lv++)
        {
            uint[] wArr = wordsPerLevel[lv];
            for (int wi = 0; wi < wArr.Length; wi++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(wp), wArr[wi]);
                wp += 4;
            }
        }

        const double invQuantum = 1.0 / Quantum;
        for (int r = 0; r < stored; r++)
        {
            ref readonly StagedPoint pt = ref points[kept[order[r]]];
            uint fx = (uint)Math.Clamp(Math.Floor((float)((pt.X - minX) * invQuantum) + 0.5f), 0f, FieldMask);
            uint fy = (uint)Math.Clamp(Math.Floor((float)((pt.Y - minY) * invQuantum) + 0.5f), 0f, FieldMask);
            uint fz = (uint)Math.Clamp(Math.Floor((float)((pt.Z - minZ) * invQuantum) + 0.5f), 0f, FieldMask);
            ulong packed = (ulong)fx | ((ulong)fy << 18) | ((ulong)fz << 36);

            Span<byte> rec = bytes.AsSpan(wp, PointRecordSize);
            BinaryPrimitives.WriteUInt64LittleEndian(rec, packed);
            rec[8] = pt.I;
            rec[9] = pt.B;
            rec[10] = pt.G;
            rec[11] = pt.R;
            BinaryPrimitives.WriteUInt16LittleEndian(rec[12..], pt.NormalCode);
            wp += PointRecordSize;
        }

        return new BuiltLeafBlock
        {
            Bytes = bytes,
            StoredCount = stored,
            InnerPerLevel = [.. innerPerLevel],
            PointsPerLevel = [.. pointsPerLevel],
            PMinX = pMinX,
            PMinY = pMinY,
            PMinZ = pMinZ,
            PMaxX = pMaxX,
            PMaxY = pMaxY,
            PMaxZ = pMaxZ
        };
    }

    private static byte[] EncodeLeafRecord(OctreeNode node, BuiltLeafBlock blk)
    {
        byte[] lr = new byte[LeafRecordSize];
        WriteF64(lr, 0, node.MinX); WriteF64(lr, 8, node.MinY); WriteF64(lr, 16, node.MinZ);
        WriteF64(lr, 24, node.MinX + node.Edge); WriteF64(lr, 32, node.MinY + node.Edge); WriteF64(lr, 40, node.MinZ + node.Edge);
        WriteF64(lr, 48, blk.PMinX); WriteF64(lr, 56, blk.PMinY); WriteF64(lr, 64, blk.PMinZ);
        WriteF64(lr, 72, blk.PMaxX); WriteF64(lr, 80, blk.PMaxY); WriteF64(lr, 88, blk.PMaxZ);
        BinaryPrimitives.WriteUInt32LittleEndian(lr.AsSpan(96), (uint)blk.InnerPerLevel.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(lr.AsSpan(100), (uint)blk.StoredCount);
        BinaryPrimitives.WriteUInt32LittleEndian(lr.AsSpan(104), (uint)blk.Bytes.Length);
        for (int lv = 0; lv < blk.InnerPerLevel.Length; lv++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(lr.AsSpan(108 + 4 * lv), blk.InnerPerLevel[lv]);
            BinaryPrimitives.WriteUInt32LittleEndian(lr.AsSpan(236 + 4 * lv), blk.PointsPerLevel[lv]);
        }
        return lr;
    }

    private byte[] BuildNodeSection()
    {
        var levels = new List<List<int>> { new() { 0 } };
        while (true)
        {
            var next = new List<int>();
            foreach (int ni in levels[^1])
            {
                OctreeNode n = _nodes[ni];
                for (int o = 0; o < 8; o++)
                {
                    if (n.Children[o] >= 0) next.Add(n.Children[o]);
                }
            }
            if (next.Count == 0) break;
            levels.Add(next);
        }
        if (levels.Count > MaxLevels)
            throw new InvalidOperationException("Octree depth exceeded 32 levels.");

        int totalNodes = 0;
        for (int lv = 0; lv < levels.Count; lv++) totalNodes += levels[lv].Count;

        byte[] bytes = new byte[4 * MaxLevels + totalNodes * NodeRecordSize];
        for (int lv = 0; lv < levels.Count; lv++)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4 * lv), (uint)levels[lv].Count);

        int pos = 4 * MaxLevels;
        for (int lv = 0; lv < levels.Count; lv++)
        {
            int nextChildIdx = 0;
            foreach (int ni in levels[lv])
            {
                OctreeNode n = _nodes[ni];
                Span<byte> rec = bytes.AsSpan(pos, NodeRecordSize);
                rec[0] = n.R;
                rec[1] = n.G;
                rec[2] = n.B;
                rec[3] = n.I;
                BinaryPrimitives.WriteUInt16LittleEndian(rec[4..], n.Normal);
                byte mask = 0;
                int childCount = 0;
                for (int o = 0; o < 8; o++)
                {
                    if (n.Children[o] >= 0) { mask |= (byte)(1 << o); childCount++; }
                }
                rec[6] = mask;
                rec[7] = 0;
                WriteF64(rec, 8, n.MinX); WriteF64(rec, 16, n.MinY); WriteF64(rec, 24, n.MinZ);
                WriteF64(rec, 32, n.MinX + n.Edge); WriteF64(rec, 40, n.MinY + n.Edge); WriteF64(rec, 48, n.MinZ + n.Edge);
                if (mask == 0)
                {
                    BinaryPrimitives.WriteInt32LittleEndian(rec[56..], 0);
                    BinaryPrimitives.WriteInt32LittleEndian(rec[60..], n.LeafIndex);
                    BinaryPrimitives.WriteInt32LittleEndian(rec[64..], -1);
                    BinaryPrimitives.WriteInt32LittleEndian(rec[68..], 0);
                }
                else
                {
                    BinaryPrimitives.WriteInt32LittleEndian(rec[56..], 0);
                    BinaryPrimitives.WriteInt32LittleEndian(rec[60..], -1);
                    BinaryPrimitives.WriteInt32LittleEndian(rec[64..], nextChildIdx);
                    BinaryPrimitives.WriteInt32LittleEndian(rec[68..], 0);
                    nextChildIdx += childCount;
                }
                pos += NodeRecordSize;
            }
        }
        return bytes;
    }

    private byte[] BuildPropertiesSection()
    {
        float iMin = _hasIntensity && float.IsFinite(_minIntensity) ? _minIntensity : 0.0f;
        float iMax = _hasIntensity && float.IsFinite(_maxIntensity) ? _maxIntensity : 0.0f;

        using var ms = new MemoryStream(512);
        byte[] u4 = new byte[4];
        byte[] u8 = new byte[8];
        void WriteU32(uint v) { BinaryPrimitives.WriteUInt32LittleEndian(u4, v); ms.Write(u4, 0, 4); }
        void Add(uint key, byte[] val)
        {
            WriteU32(key);
            WriteU32((uint)val.Length);
            ms.Write(val, 0, val.Length);
        }

        WriteU32(11);
        Add(100, [1]);
        BinaryPrimitives.WriteSingleLittleEndian(u4, iMax); Add(101, u4);
        BinaryPrimitives.WriteSingleLittleEndian(u4, iMin); Add(102, u4);
        BinaryPrimitives.WriteSingleLittleEndian(u4, 0.0f); Add(201, u4);
        BinaryPrimitives.WriteSingleLittleEndian(u4, 0.0f); Add(202, u4);
        BinaryPrimitives.WriteDoubleLittleEndian(u8, Math.PI); Add(203, u8);
        BinaryPrimitives.WriteDoubleLittleEndian(u8, -Math.PI); Add(204, u8);
        BinaryPrimitives.WriteDoubleLittleEndian(u8, Math.PI * 0.5); Add(205, u8);
        BinaryPrimitives.WriteDoubleLittleEndian(u8, -Math.PI * 0.5); Add(206, u8);
        Add(301, [1]);
        byte[] name = new byte[256];
        name[0] = 1;
        Add(302, name);
        return ms.ToArray();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ulong ComputePath(double lx, double ly, double lz)
    {
        double mx = _rootMinX, my = _rootMinY, mz = _rootMinZ, edge = _rootEdge;
        ulong path = 0;
        for (int d = 0; d < _leafDepth; d++)
        {
            double half = edge * 0.5;
            int oct = Octant(lx, ly, lz, mx, my, mz, half);
            path = (path << 3) | (uint)oct;
            if ((oct & 1) != 0) mx += half;
            if ((oct & 2) != 0) my += half;
            if ((oct & 4) != 0) mz += half;
            edge = half;
        }
        return path;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Octant(double x, double y, double z, double mx, double my, double mz, double half)
    {
        int o = 0;
        if (x >= mx + half) o |= 1;
        if (y >= my + half) o |= 2;
        if (z >= mz + half) o |= 4;
        return o;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UpdateNodeStats(OctreeNode n, byte r, byte g, byte b, byte inten, ushort normalCode)
    {
        if (n.PointCount == 0)
        {
            n.R = r; n.G = g; n.B = b; n.I = inten;
        }
        else
        {
            n.R = (byte)((n.R + r) >> 1);
            n.G = (byte)((n.G + g) >> 1);
            n.B = (byte)((n.B + b) >> 1);
            n.I = (byte)((n.I + inten) >> 1);
        }
        n.Normal = normalCode;
        n.PointCount++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong MortonCode(long kx, long ky, long kz, int bits)
    {
        ulong code = 0;
        for (int b = 0; b < bits; b++)
        {
            code |= ((ulong)((kx >> b) & 1L)) << (3 * b);
            code |= ((ulong)((ky >> b) & 1L)) << (3 * b + 1);
            code |= ((ulong)((kz >> b) & 1L)) << (3 * b + 2);
        }
        return code;
    }

    private static string DeterministicGuid(params byte[][] parts)
    {
        UInt128 prime = new(0x0000_0000_0100_0000UL, 0x0000_0000_0000_013BUL);
        UInt128 hash = new(0x6C62_272E_07BB_0142UL, 0x62B8_2175_6295_C58DUL);
        foreach (byte[] part in parts)
        {
            for (int i = 0; i < part.Length; i++)
            {
                hash ^= part[i];
                hash *= prime;
            }
        }
        ulong hi = (ulong)(hash >> 64);
        ulong lo = (ulong)hash;
        string hex = $"{hi:x16}{lo:x16}";
        char variant = "89ab"[(int)((lo >> 60) & 3UL)];
        return $"{{{hex[..8]}_{hex[8..12]}_4{hex[13..16]}_{variant}{hex[17..20]}_{hex[20..32]}}}";
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteF64(Span<byte> dst, int off, double v) =>
        BinaryPrimitives.WriteDoubleLittleEndian(dst[off..], v);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _primaryLog.Dispose();
        foreach (BucketLog sl in _splitLogs)
            sl.Dispose();
        _splitLogs.Clear();
        try { if (Directory.Exists(_workDir)) Directory.Delete(_workDir, true); } catch { }
    }
}
