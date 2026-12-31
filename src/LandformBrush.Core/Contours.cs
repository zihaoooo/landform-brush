namespace LandformBrush.Core;

/// <summary>A contour line at <c>Level * interval</c>.</summary>
public sealed record Contour(int Level, Vec3[] Points);

/// <summary>
/// Contours cut from the same triangles that are drawn, so they sit on the ground and stop where the ground breaks.
/// A height on a contour, give or take a rounding error, counts as above it. That keeps level ground and even slopes free
/// of stray and doubled lines.
/// </summary>
public static class Contours
{
    const float Slack = 1e-4f;                      // feet

    readonly record struct End(long Edge, int Level)
    {
        // The two node ids in an edge are nearly equal; the default hash would fold them onto each other.
        public override int GetHashCode()
        {
            ulong x = ((ulong)Edge ^ (ulong)Level << 25) * 0x9E3779B97F4A7C15UL;
            return (int)(x >> 32);
        }
    }
    [ThreadStatic] static List<Segment>? _segments;
    [ThreadStatic] static Dictionary<End, int>? _starts;
    [ThreadStatic] static HashSet<End>? _hasBefore;
    [ThreadStatic] static List<Vec3>? _points;
    [ThreadStatic] static float[]? _levels;

    readonly record struct Segment(End A, End B, Vec3 Pa, Vec3 Pb);

    /// <param name="ground">The ground.</param>
    /// <param name="region">The nodes to cover, such as one tile or the whole ground.</param>
    /// <param name="tolerance">How far a simplified line may leave the exact one, in feet.</param>
    public static List<Contour> Extract(Ground ground, NodeRect region, double tolerance = 0.01)
    {
        // Strokes call this for many tiles on every frame: working memory is kept per thread to spare the garbage collector.
        var segments = _segments ??= new();
        segments.Clear();
        const int band = 64;
        int bands = (region.J1 - region.J0 + band - 1) / band;
        if (bands < 4) Gather(ground, region, segments);
        else                                        // a whole ground: in bands, put together in the order of its rows
        {
            var parts = new List<Segment>[bands];
            Parallel.For(0, bands, n => Gather(ground, region with { J0 = region.J0 + n * band, J1 = Math.Min(region.J1, region.J0 + (n + 1) * band) }, parts[n] = new()));
            foreach (var part in parts) segments.AddRange(part);
        }
        return Join(segments, (float)tolerance);
    }

    static void Gather(Ground ground, NodeRect region, List<Segment> segments)
    {
        var h = ground.Z; var br = ground.Breaks;
        float inv = (float)(1 / ground.Interval);
        // The step between contours that each node stands on, for the row of nodes below the cells and the one above.
        int wide = region.I1 - region.I0 + 1;
        if (_levels == null || _levels.Length < 2 * wide) _levels = new float[2 * wide];
        var low = _levels.AsSpan(0, wide); var high = _levels.AsSpan(wide, wide);
        void Steps(int j, Span<float> to) { int first = j * ground.Nx + region.I0; for (int n = 0; n < to.Length; n++) to[n] = MathF.Floor((h[first + n] + Slack) * inv); }
        Steps(region.J0, high);
        for (int j = region.J0; j < region.J1; j++)
        {
            var was = low; low = high; high = was;
            Steps(j + 1, high);
            for (int i = region.I0; i < region.I1; i++)
            {
                int k = j * ground.Nx + i, n = i - region.I0;
                float step = low[n];
                if (step == low[n + 1] && step == high[n] && step == high[n + 1] && br?.IsCut(k) != true) continue;
                if (ground.IsMissing(k)) continue;
                if (br != null && br.IsCut(k))
                {
                    var t = br.Triangles(k);
                    for (int m = 0; m < t.Count; m += 3) Cut(At(t[m]), At(t[m + 1]), At(t[m + 2]));
                    continue;
                }
                var va = At(k); var vb = At(k + 1); var vc = At(k + ground.Nx + 1); var vd = At(k + ground.Nx);
                Cut(va, vb, vc); Cut(va, vc, vd);
            }
        }

        void Cut((int Id, Vec3 P) a, (int Id, Vec3 P) b, (int Id, Vec3 P) c) => Contours.Cut(segments, ground.Interval, a, b, c);

        (int Id, Vec3 P) At(int id)
        {
            if (br != null && id >= br.FirstId) return Beside(br, id);
            double nx = ground.OriginX + id % ground.Nx * ground.Cell, ny = ground.OriginY + id / ground.Nx * ground.Cell;
            if (ground.Dx != null) { nx += ground.Dx[id]; ny += ground.Dy![id]; }
            return (id, new((float)nx, (float)ny, h[id]));
        }
    }

    /// <summary>
    /// The same contours across the face of a wall or a platform. They join the ends on the ground at its foot to those at its top. On an
    /// upright face they lie on each other in plan.
    /// </summary>
    public static List<Contour> OnFaces(Ground ground, IReadOnlyList<Breaks.Face> faces, double tolerance = 0.01)
    {
        var segments = _segments ??= new();
        segments.Clear();
        if (ground.Breaks is not { } br) return new();
        foreach (var f in faces)
        {
            var a = Beside(br, f.Right0); var b = Beside(br, f.Right1); var c = Beside(br, f.Left1); var d = Beside(br, f.Left0);
            if (a.Id != b.Id && b.Id != c.Id) Cut(segments, ground.Interval, a, b, c);
            if (a.Id != d.Id && c.Id != d.Id) Cut(segments, ground.Interval, a, c, d);
        }
        return Join(segments, (float)tolerance);
    }

    static (int Id, Vec3 P) Beside(Breaks br, int id) { var (x, y) = br.Place(id); return (id, new((float)x, (float)y, (float)br.Height(id))); }

    static void Cut(List<Segment> segments, double interval, (int Id, Vec3 P) a, (int Id, Vec3 P) b, (int Id, Vec3 P) c)
    {
        float inv = (float)(1 / interval);
        float lo = Math.Min(a.P.Z, Math.Min(b.P.Z, c.P.Z)), hi = Math.Max(a.P.Z, Math.Max(b.P.Z, c.P.Z));
        int last = (int)MathF.Floor((hi + Slack) * inv);
        for (int level = (int)MathF.Floor((lo + Slack) * inv) + 1; level <= last; level++)
        {
            float z = (float)(level * interval), cut = z - Slack;
            bool ua = a.P.Z >= cut, ub = b.P.Z >= cut, uc = c.P.Z >= cut;
            if (ua == ub && ub == uc) continue;
            // Uphill stays on the left, so neighbouring segments run head to tail.
            var (one, two, three) = ub == uc ? (a, b, c) : uc == ua ? (b, c, a) : (c, a, b);
            bool up = one.P.Z >= cut;
            var p = Meet(one, two, z, level); var q = Meet(one, three, z, level);
            segments.Add(up ? new(p.Item1, q.Item1, p.Item2, q.Item2) : new(q.Item1, p.Item1, q.Item2, p.Item2));
        }
    }

    static (End, Vec3) Meet((int Id, Vec3 P) a, (int Id, Vec3 P) b, float z, int level)
    {
        if (a.Id > b.Id) (a, b) = (b, a);           // the same edge gives the same point from both sides
        float t = Math.Clamp((z - a.P.Z) / (b.P.Z - a.P.Z), 0, 1);
        return (new((long)a.Id << 32 | (uint)b.Id, level),
            new(a.P.X + t * (b.P.X - a.P.X), a.P.Y + t * (b.P.Y - a.P.Y), z));
    }

    static List<Contour> Join(List<Segment> segments, float tolerance)
    {
        var starts = _starts ??= new(); var hasBefore = _hasBefore ??= new();
        starts.Clear(); hasBefore.Clear();
        for (int k = 0; k < segments.Count; k++) { starts[segments[k].A] = k; hasBefore.Add(segments[k].B); }
        var used = new bool[segments.Count];
        var lines = new List<Contour>();
        var pts = _points ??= new();
        for (int pass = 0; pass < 2; pass++)        // open lines from their first point, then closed loops
            for (int k = 0; k < segments.Count; k++)
            {
                if (used[k] || pass == 0 && hasBefore.Contains(segments[k].A)) continue;
                pts.Clear();
                pts.Add(segments[k].Pa);
                int at = k;
                do { used[at] = true; if (segments[at].Pb != pts[^1]) pts.Add(segments[at].Pb); }
                while (starts.TryGetValue(segments[at].B, out at) && !used[at]);
                if (pts.Count > 1) lines.Add(new(segments[k].A.Level, Simplify(pts, tolerance)));
            }
        return lines;
    }

    // Douglas-Peucker, without recursion.
    static Vec3[] Simplify(List<Vec3> p, float tolerance)
    {
        if (p.Count < 3) return p.ToArray();
        var keep = new bool[p.Count];
        keep[0] = keep[^1] = true;
        var todo = new Stack<(int, int)>();
        if (p[0] == p[^1]) { int m = p.Count / 2; keep[m] = true; todo.Push((0, m)); todo.Push((m, p.Count - 1)); }
        else todo.Push((0, p.Count - 1));
        while (todo.TryPop(out var s))
        {
            var (a, b) = s;
            float dx = p[b].X - p[a].X, dy = p[b].Y - p[a].Y, len2 = dx * dx + dy * dy, worst = tolerance * tolerance;
            int at = -1;
            for (int k = a + 1; k < b; k++)
            {
                float ex = p[k].X - p[a].X, ey = p[k].Y - p[a].Y;
                float t = len2 > 0 ? Math.Clamp((ex * dx + ey * dy) / len2, 0, 1) : 0;
                ex -= t * dx; ey -= t * dy;
                float d = ex * ex + ey * ey;
                if (d > worst) { worst = d; at = k; }
            }
            if (at < 0) continue;
            keep[at] = true; todo.Push((a, at)); todo.Push((at, b));
        }
        return p.Where((_, k) => keep[k]).ToArray();
    }
}
