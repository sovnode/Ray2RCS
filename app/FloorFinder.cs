namespace Ray2RCS;

/// <summary>A floor in the cloud's own coordinates (metres): its upward unit normal, a point on it and its area.</summary>
public readonly record struct FloorPlane(Vec3d Normal, Vec3d Point, double AreaM2);

/// <summary>
/// Finds the floor that levels a cloud, or says that none is clear.
///
/// Scan maps often lean by a degree or two. Then no thin horizontal slice holds the floor, and a table top or a piece
/// of the ceiling can be the fullest one. So the walls, ceilings and other flat surfaces first show which way is up,
/// and the cloud is turned upright. The floor is the height with the most flat area lying on it, less the area that
/// has something beneath it: that rules out ceilings and tables. Area is counted in squares, not points, so a spot
/// scanned for a long time weighs no more. Where the scanner's walked path is known (trj.txt), only the floor under
/// that path counts.
///
/// The walls have the last word on the tilt: a plane that leans more than a quarter of a degree from them follows a
/// ramp or a yard, or bridges two floors with a step between them, and would tilt the cloud.
/// </summary>
internal static class FloorFinder
{
    private const int SamplePoints = 2_500_000;    // points looked at, spread evenly over the cloud
    private const double PatchM = 0.4;             // flat pieces of this size show which way is up
    private const int MinPatches = 60;
    private const double MaxTiltDeg = 15.0;
    private const double CellM = 0.2;              // floor area is counted in squares of this size
    private const double FlatM = 0.045;            // a wall fills the 12 cm looked at evenly: its middle half is 6 cm
    private const double NearM = 0.03;             // a square lies on a plane when it is this close to it
    private const double SlopeDeg = 0.25;          // a plane further than this from level is not the floor
    private const double LayerStepM = 0.15;        // layers are two steps thick
    private const double MinAreaM2 = 4.0;
    private const double MinShare = 0.05;          // of the whole area seen
    private const double MinShareOnPath = 0.10;    // of the area seen near the path
    private const double ReachM = 4.0;             // floor this close to the path, sideways
    private const double MinBelowM = 0.3, MaxBelowM = 3.0;  // how far under the scanner the floor can be

    /// <param name="path">Scanner positions in the cloud's coordinates; empty when not known.</param>
    /// <param name="note">Why there is no floor; empty when there is one.</param>
    public static FloorPlane? Find(CloudReader reader, IReadOnlyList<Vec3d> path, out string note)
    {
        Vec3d[] points = Sample(reader, out Vec3d origin);
        note = "";
        for (int scale = 1; scale <= 4; scale *= 2)  // a thin or noisy cloud needs larger pieces
        {
            FloorPlane? floor = Find(points, origin, path, scale, out string reason);
            if (floor != null)
            {
                note = "";
                return floor;
            }
            if (note.Length == 0) note = reason;
        }
        return null;
    }

    private static FloorPlane? Find(Vec3d[] points, Vec3d origin, IReadOnlyList<Vec3d> path, int scale, out string note)
    {
        if (UpDirection(points, scale) is not Vec3d up)
        {
            note = "too few flat walls, ceilings and floors to show which way is up";
            return null;
        }
        double[] turn = ScanMath.MakeLevelMatrix(up.X, up.Y, up.Z);
        double cell = CellM * scale;
        var columns = new Columns(points, turn, cell);
        double seen = columns.CountSeen() * cell * cell;
        List<Vec3d> steps = Decimate(path, origin, turn);

        Level? level = null;
        if (steps.Count > 0)
        {
            Columns walked = columns.UnderPath(steps, ReachM, MinBelowM, MaxBelowM, out int near);
            level = FindLevel(walked, Math.Max(MinAreaM2, MinShareOnPath * near * cell * cell));
        }
        if (level == null)
        {
            level = FindLevel(columns, Math.Max(MinAreaM2, MinShare * seen));
            if (level is not Level found || !StandsUnderTheRest(columns, found))
            {
                note = "no large level surface with the rest of the cloud above it";
                return null;
            }
            if (steps.Count > 0)
            {
                double[] heights = steps.ConvertAll(s => found.Off(s)).ToArray();
                Array.Sort(heights);
                if (heights[heights.Length / 2] is < MinBelowM or > MaxBelowM)
                {
                    note = "the lowest large level surface is not under the walked path in trj.txt";
                    return null;
                }
            }
        }

        Level floor = level.Value;
        Vec3d n = new(-floor.A, -floor.B, 1.0);
        double length = Math.Sqrt(n.X * n.X + n.Y * n.Y + 1.0);
        Vec3d normal = Turned(turn, new Vec3d(n.X / length, n.Y / length, 1.0 / length));
        if (normal.Z < Math.Cos(MaxTiltDeg * Math.PI / 180.0))
        {
            note = $"the floor leans more than {MaxTiltDeg:F0} degrees";
            return null;
        }
        Vec3d at = Turned(turn, new Vec3d(floor.X, floor.Y, floor.Z));
        note = "";
        return new FloorPlane(normal, new Vec3d(at.X + origin.X, at.Y + origin.Y, at.Z + origin.Z), floor.AreaM2);
    }

    /// <summary>A plane z = Z + A (x - X) + B (y - Y) in the upright cloud, through the middle of its squares.</summary>
    private readonly record struct Level(double A, double B, double X, double Y, double Z, double AreaM2)
    {
        public double Off(Vec3d p) => p.Z - Z - A * (p.X - X) - B * (p.Y - Y);
        public bool WithinDegrees(double degrees) =>
            Math.Sqrt(A * A + B * B) <= Math.Tan(degrees * Math.PI / 180.0);
    }

    /// <summary>Back from the upright cloud: a rotation's inverse is its transpose.</summary>
    private static Vec3d Turned(double[] m, Vec3d p) => new(
        m[0] * p.X + m[3] * p.Y + m[6] * p.Z,
        m[1] * p.X + m[4] * p.Y + m[7] * p.Z,
        m[2] * p.X + m[5] * p.Y + m[8] * p.Z);

    /// <summary>Evenly spread points, measured from the first one: far from zero the sums would lose digits.</summary>
    private static Vec3d[] Sample(CloudReader reader, out Vec3d origin)
    {
        long step = Math.Max(1, reader.PointCount / SamplePoints);
        var points = new List<Vec3d>((int)(reader.PointCount / step + 1));
        origin = default;
        for (long i = 0; i < reader.PointCount; i += step)
        {
            if (!reader.ReadPoint(i, out RawPoint p)) continue;
            if (Math.Max(Math.Abs(p.X), Math.Max(Math.Abs(p.Y), Math.Abs(p.Z))) > 2e7) continue;  // no place on Earth
            if (points.Count == 0) origin = new Vec3d(p.X, p.Y, p.Z);
            points.Add(new Vec3d(p.X - origin.X, p.Y - origin.Y, p.Z - origin.Z));
        }
        return points.ToArray();
    }

    /// <summary>One path point per 10 cm walked, in the upright cloud.</summary>
    private static List<Vec3d> Decimate(IReadOnlyList<Vec3d> path, Vec3d origin, double[] turn)
    {
        var steps = new List<Vec3d>();
        foreach (Vec3d raw in path)
        {
            Vec3d p = Mat3.Apply(turn, raw.X - origin.X, raw.Y - origin.Y, raw.Z - origin.Z);
            if (steps.Count > 0)
            {
                double dx = p.X - steps[^1].X, dy = p.Y - steps[^1].Y;
                if (dx * dx + dy * dy < 0.01) continue;
            }
            steps.Add(p);
        }
        return steps;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Which way is up
    // ------------------------------------------------------------------------------------------------------------

    private struct Moments
    {
        public int N;
        public double X, Y, Z, XX, XY, XZ, YY, YZ, ZZ;
    }

    /// <summary>Up, as upright walls and level ceilings, floors and tops show it; null if unclear.</summary>
    private static Vec3d? UpDirection(Vec3d[] points, int scale)
    {
        double size = PatchM * scale;
        var index = new Dictionary<(int, int, int), int>();
        var patches = new List<Moments>();
        foreach (Vec3d p in points)
        {
            (int, int, int) key = ((int)Math.Floor(p.X / size), (int)Math.Floor(p.Y / size), (int)Math.Floor(p.Z / size));
            if (!index.TryGetValue(key, out int at))
            {
                index[key] = at = patches.Count;
                patches.Add(default);
            }
            ref Moments m = ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(patches)[at];
            double x = p.X - (key.Item1 + 0.5) * size, y = p.Y - (key.Item2 + 0.5) * size, z = p.Z - (key.Item3 + 0.5) * size;
            m.N++;
            m.X += x; m.Y += y; m.Z += z;
            m.XX += x * x; m.XY += x * y; m.XZ += x * z;
            m.YY += y * y; m.YZ += y * z; m.ZZ += z * z;
        }

        // Thin, and wide both ways: no pipes, no edges. And well inside its box: of a surface cut off by the side of the
        // box a thin part is left that faces that side, and in a noisy cloud only such parts would pass.
        double thin = 0.012 * scale, wide = 0.07 * scale;
        var normals = new List<Vec3d>();
        foreach (Moments m in patches)
        {
            if (m.N < 40) continue;
            double n = m.N, x = m.X / n, y = m.Y / n, z = m.Z / n;
            Eigen(m.XX / n - x * x, m.XY / n - x * y, m.XZ / n - x * z, m.YY / n - y * y, m.YZ / n - y * z, m.ZZ / n - z * z,
                out double smallest, out double middle, out Vec3d normal);
            double aside = Math.Abs(x * normal.X + y * normal.Y + z * normal.Z);
            if (smallest < thin * thin && middle > wide * wide && aside < 0.35 * size) normals.Add(normal);
        }

        // Settle on the direction that walls are square to and level surfaces face, from a loose start to a tight end.
        Vec3d up = new(0, 0, 1);
        for (int round = 0; round < 24; round++)
        {
            double loose = round < 12 ? 0.1 * Math.Pow(0.1, round / 11.0) : 0.01;
            double xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
            int used = 0;
            foreach (Vec3d v in normals)
            {
                double along = v.X * up.X + v.Y * up.Y + v.Z * up.Z, square = along * along, weight;
                if (square < 0.26 * 0.26)  // a wall, within 15 degrees
                {
                    weight = 1.0 / (1.0 + square / (loose * loose));
                    weight *= weight;
                }
                else if (square > 0.966 * 0.966)  // a floor, a ceiling or a top
                {
                    weight = 1.0 / (1.0 + Math.Max(0.0, 1.0 - square) / (loose * loose));
                    weight *= -weight;
                    xx -= weight; yy -= weight; zz -= weight;
                }
                else continue;
                used++;
                xx += weight * v.X * v.X; xy += weight * v.X * v.Y; xz += weight * v.X * v.Z;
                yy += weight * v.Y * v.Y; yz += weight * v.Y * v.Z; zz += weight * v.Z * v.Z;
            }
            if (used < MinPatches) return null;
            Eigen(xx, xy, xz, yy, yz, zz, out _, out _, out up);
            if (up.Z < 0) up = new Vec3d(-up.X, -up.Y, -up.Z);
        }
        return up.Z > Math.Cos(MaxTiltDeg * Math.PI / 180.0) ? up : null;
    }

    /// <summary>The two smaller eigenvalues of a symmetric matrix and the direction of the smallest (Jacobi).</summary>
    private static void Eigen(double xx, double xy, double xz, double yy, double yz, double zz,
        out double smallest, out double middle, out Vec3d direction)
    {
        Span<double> a = [xx, xy, xz, xy, yy, yz, xz, yz, zz];
        Span<double> v = [1, 0, 0, 0, 1, 0, 0, 0, 1];
        for (int sweep = 0; sweep < 12; sweep++)
        {
            double rest = Math.Abs(a[1]) + Math.Abs(a[2]) + Math.Abs(a[5]);
            if (rest <= 1e-15 * (Math.Abs(a[0]) + Math.Abs(a[4]) + Math.Abs(a[8]))) break;
            for (int p = 0; p < 2; p++)
            {
                for (int q = p + 1; q < 3; q++)
                {
                    double off = a[p * 3 + q];
                    if (off == 0.0) continue;
                    double theta = (a[q * 4] - a[p * 4]) / (2.0 * off);
                    double t = (theta < 0 ? -1.0 : 1.0) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1.0));
                    double c = 1.0 / Math.Sqrt(t * t + 1.0), s = t * c;
                    for (int k = 0; k < 3; k++)
                    {
                        double kp = a[k * 3 + p], kq = a[k * 3 + q];
                        a[k * 3 + p] = c * kp - s * kq;
                        a[k * 3 + q] = s * kp + c * kq;
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        double pk = a[p * 3 + k], qk = a[q * 3 + k];
                        a[p * 3 + k] = c * pk - s * qk;
                        a[q * 3 + k] = s * pk + c * qk;
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        double kp = v[k * 3 + p], kq = v[k * 3 + q];
                        v[k * 3 + p] = c * kp - s * kq;
                        v[k * 3 + q] = s * kp + c * kq;
                    }
                }
            }
        }
        int low = a[4] < a[0] ? 1 : 0;
        if (a[8] < a[low * 4]) low = 2;
        smallest = a[low * 4];
        middle = Math.Min(a[(low + 1) % 3 * 4], a[(low + 2) % 3 * 4]);
        direction = new Vec3d(v[low], v[3 + low], v[6 + low]);
    }

    // ------------------------------------------------------------------------------------------------------------
    // The floor in the upright cloud
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>The upright cloud as columns of square cells, the points of each from low to high.</summary>
    private sealed class Columns
    {
        public readonly double CellSize;
        private readonly Vec3d[] _points;
        private readonly int[] _first, _end;   // the points of a column that count
        private readonly double[] _zero;       // heights in a column are measured from here

        public Columns(Vec3d[] points, double[] turn, double cell)
        {
            CellSize = cell;
            var index = new Dictionary<(int, int), int>();
            var counts = new List<int>();
            var column = new int[points.Length];
            var turned = new Vec3d[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                Vec3d p = turned[i] = Mat3.Apply(turn, points[i].X, points[i].Y, points[i].Z);
                (int, int) key = ((int)Math.Floor(p.X / cell), (int)Math.Floor(p.Y / cell));
                if (!index.TryGetValue(key, out int at))
                {
                    index[key] = at = counts.Count;
                    counts.Add(0);
                }
                column[i] = at;
                counts[at]++;
            }
            _first = new int[counts.Count];
            _end = new int[counts.Count];
            _zero = new double[counts.Count];
            for (int c = 1; c < counts.Count; c++) _first[c] = _first[c - 1] + counts[c - 1];
            Array.Copy(_first, _end, counts.Count);
            _points = new Vec3d[points.Length];
            var heights = new double[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                int at = _end[column[i]]++;
                _points[at] = turned[i];
                heights[at] = turned[i].Z;
            }
            Parallel.For(0, counts.Count, c => Array.Sort(heights, _points, _first[c], _end[c] - _first[c]));
        }

        private Columns(Columns all, int[] first, int[] end, double[] zero)
        {
            CellSize = all.CellSize;
            _points = all._points;
            (_first, _end, _zero) = (first, end, zero);
        }

        public int Count => _first.Length;

        public int CountSeen()
        {
            int seen = 0;
            for (int c = 0; c < Count; c++)
                if (_end[c] - _first[c] >= 4) seen++;
            return seen;
        }

        /// <summary>Only what lies near the path and below it, with heights measured from the nearest path point.</summary>
        public Columns UnderPath(List<Vec3d> steps, double reach, double minBelow, double maxBelow, out int near)
        {
            var blocks = new Dictionary<(int, int), List<Vec3d>>();
            foreach (Vec3d s in steps)
            {
                (int, int) key = ((int)Math.Floor(s.X / reach), (int)Math.Floor(s.Y / reach));
                if (!blocks.TryGetValue(key, out List<Vec3d>? block)) blocks[key] = block = [];
                block.Add(s);
            }
            var first = new int[Count];
            var end = new int[Count];
            var zero = new double[Count];
            int found = 0;
            Parallel.For(0, Count, c =>
            {
                Vec3d p = _points[_first[c]];
                double x = (Math.Floor(p.X / CellSize) + 0.5) * CellSize, y = (Math.Floor(p.Y / CellSize) + 0.5) * CellSize;
                int bx = (int)Math.Floor(x / reach), by = (int)Math.Floor(y / reach);
                double nearest = reach * reach;
                bool any = false;
                for (int i = bx - 1; i <= bx + 1; i++)
                {
                    for (int j = by - 1; j <= by + 1; j++)
                    {
                        if (!blocks.TryGetValue((i, j), out List<Vec3d>? block)) continue;
                        foreach (Vec3d s in block)
                        {
                            double away = (s.X - x) * (s.X - x) + (s.Y - y) * (s.Y - y);
                            if (away >= nearest) continue;
                            nearest = away;
                            zero[c] = s.Z;
                            any = true;
                        }
                    }
                }
                if (!any) return;
                if (_end[c] - _first[c] >= 4) Interlocked.Increment(ref found);
                first[c] = LowerBound(_first[c], _end[c], zero[c] - maxBelow);
                end[c] = LowerBound(first[c], _end[c], zero[c] - minBelow);
            });
            near = found;
            return new Columns(this, first, end, zero);
        }

        private int LowerBound(int low, int high, double z)
        {
            while (low < high)
            {
                int middle = (low + high) >>> 1;
                if (_points[middle].Z < z) low = middle + 1; else high = middle;
            }
            return low;
        }

        /// <summary>Points from..to are flat: their middle half is thin. The foot of a wall is not.</summary>
        private bool IsFlat(int from, int to) =>
            to - from >= 4 && _points[from + 3 * (to - from) / 4].Z - _points[from + (to - from) / 4].Z < FlatM;

        /// <summary>The bottom of the layer with the most flat squares, less the squares with points beneath it.</summary>
        public double? FloorLayer()
        {
            var flat = new Dictionary<int, int>();
            var lowest = new List<double>();
            for (int c = 0; c < Count; c++)
            {
                if (_end[c] - _first[c] < 4) continue;
                lowest.Add(_points[_first[c] + 3].Z - _zero[c]);  // four points: a stray one does not count
                int done = int.MinValue;
                for (int i = _first[c]; i < _end[c];)
                {
                    int step = (int)Math.Floor((_points[i].Z - _zero[c]) / LayerStepM);
                    for (int layer = Math.Max(step - 1, done + 1); layer <= step; layer++)
                    {
                        int from = LowerBound(_first[c], _end[c], _zero[c] + layer * LayerStepM);
                        int to = LowerBound(from, _end[c], _zero[c] + (layer + 2) * LayerStepM);
                        if (IsFlat(from, to)) flat[layer] = flat.GetValueOrDefault(layer) + 1;
                        done = layer;
                    }
                    i = Math.Max(i + 1, LowerBound(i, _end[c], _zero[c] + (step + 1) * LayerStepM));
                }
            }
            lowest.Sort();
            int best = 0;
            double? bottom = null;
            foreach ((int layer, int squares) in flat)
            {
                int beneath = lowest.BinarySearch((layer - 2) * LayerStepM);
                int score = squares - (beneath < 0 ? ~beneath : beneath);
                if (score > best || (score == best && layer * LayerStepM < bottom))
                    (best, bottom) = (score, layer * LayerStepM);
            }
            return bottom;
        }

        /// <summary>One point for every flat square between two heights: the one in the middle.</summary>
        public List<Vec3d> SquaresIn(double low, double high)
        {
            var squares = new List<Vec3d>();
            for (int c = 0; c < Count; c++)
            {
                int from = LowerBound(_first[c], _end[c], _zero[c] + low), to = LowerBound(from, _end[c], _zero[c] + high);
                if (IsFlat(from, to)) squares.Add(_points[from + (to - from) / 2]);
            }
            return squares;
        }

        /// <summary>One point for every flat square of the points this close to a plane.</summary>
        public List<Vec3d> SquaresOn(Level level, double reach)
        {
            var squares = new List<Vec3d>();
            for (int c = 0; c < Count; c++)
            {
                int from = _first[c];
                while (from < _end[c] && level.Off(_points[from]) <= -reach) from++;
                int to = from;
                while (to < _end[c] && level.Off(_points[to]) < reach) to++;
                if (IsFlat(from, to)) squares.Add(_points[from + (to - from) / 2]);
            }
            return squares;
        }

        /// <summary>Squares with something well under a plane, and with something well over it.</summary>
        public (int Under, int Over) Sides(Level level)
        {
            int under = 0, over = 0;
            for (int c = 0; c < Count; c++)
            {
                if (_end[c] - _first[c] < 4) continue;
                if (level.Off(_points[_first[c] + 3]) < -2 * LayerStepM) under++;
                if (level.Off(_points[_end[c] - 4]) > 2 * LayerStepM) over++;
            }
            return (under, over);
        }
    }

    /// <summary>A floor carries the walls: more of the cloud is over it than under it.</summary>
    private static bool StandsUnderTheRest(Columns columns, Level level)
    {
        (int under, int over) = columns.Sides(level);
        return over > under;
    }

    private static Level? FindLevel(Columns columns, double minAreaM2)
    {
        if (columns.FloorLayer() is not double bottom) return null;
        double square = columns.CellSize * columns.CellSize;
        List<Vec3d> squares = columns.SquaresIn(bottom - LayerStepM, bottom + 3 * LayerStepM);
        if (squares.Count * square < MinAreaM2) return null;

        // Planes through three squares, and level ones through one square: keep the one most squares lie on.
        var random = new Random(0);  // the same cloud always gives the same floor
        Vec3d Any() => squares[random.Next(squares.Count)];
        var planes = new List<Level>();
        for (int i = 0; i < 4000; i++)
        {
            Vec3d p = Any(), q = Any(), r = Any();
            double qx = q.X - p.X, qy = q.Y - p.Y, qz = q.Z - p.Z, rx = r.X - p.X, ry = r.Y - p.Y, rz = r.Z - p.Z;
            double nx = qy * rz - qz * ry, ny = qz * rx - qx * rz, nz = qx * ry - qy * rx;
            if (Math.Abs(nz) <= 0.5) continue;  // close together or in a line
            var plane = new Level(-nx / nz, -ny / nz, p.X, p.Y, p.Z, 0);
            if (plane.WithinDegrees(SlopeDeg)) planes.Add(plane);
        }
        for (int i = 0; i < 400; i++)
        {
            Vec3d p = Any();
            planes.Add(new Level(0, 0, p.X, p.Y, p.Z, 0));
        }
        Vec3d[] spots = squares.ToArray();
        var hits = new int[planes.Count];
        Parallel.For(0, planes.Count, i =>
        {
            Level plane = planes[i];
            int on = 0;
            foreach (ref readonly Vec3d p in spots.AsSpan())
                if (Math.Abs(plane.Off(p)) < NearM) on++;
            hits[i] = on;
        });
        Level first = planes[Array.IndexOf(hits, hits.Max())], best = first;

        // Settle it on every point near that plane, not only those of the first layer; far-off squares lose their say.
        foreach (double reach in (double[])[0.10, 0.08, 0.06, 0.06])
        {
            squares = columns.SquaresOn(best, reach);
            for (int i = 0; i < 5; i++)
            {
                if (Fit(squares, best) is not Level next) return null;
                best = next;
            }
        }
        if (!best.WithinDegrees(SlopeDeg * 1.25))  // it slid onto a slope: keep the level it started from
        {
            best = first;
            squares = columns.SquaresOn(best, 0.06);
        }
        double area = squares.Count(p => Math.Abs(best.Off(p)) < NearM) * square;
        return area < minAreaM2 ? null : best with { AreaM2 = area };
    }

    /// <summary>The plane through the squares, each weighted by how close it is to the last plane.</summary>
    private static Level? Fit(List<Vec3d> squares, Level last)
    {
        if (squares.Count < 3) return null;
        var weights = new double[squares.Count];
        double sum = 0, mx = 0, my = 0, mz = 0;
        for (int i = 0; i < weights.Length; i++)
        {
            Vec3d p = squares[i];
            double off = last.Off(p) / 0.015, w = 1.0 / (1.0 + off * off);
            weights[i] = w *= w;
            sum += w; mx += w * p.X; my += w * p.Y; mz += w * p.Z;
        }
        mx /= sum; my /= sum; mz /= sum;
        double xx = 0, xy = 0, yy = 0, xz = 0, yz = 0;
        for (int i = 0; i < weights.Length; i++)
        {
            double x = squares[i].X - mx, y = squares[i].Y - my, z = squares[i].Z - mz, w = weights[i];
            xx += w * x * x; xy += w * x * y; yy += w * y * y; xz += w * x * z; yz += w * y * z;
        }
        double det = xx * yy - xy * xy;
        if (det <= 1e-9 * (xx + yy) * (xx + yy)) return null;  // all in a line
        return new Level((xz * yy - yz * xy) / det, (yz * xx - xz * xy) / det, mx, my, mz, 0);
    }
}
