using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;

namespace LandformBrush.Core;

/// <summary>A point on the top of a wall. Without a height it follows the earth behind the wall.</summary>
/// <param name="S">Feet along the line.</param>
/// <param name="Height">The elevation it was moved to, or null.</param>
/// <param name="Lean">How far the top stands back from the foot, in feet.</param>
/// <param name="Extra">Whether the user added it to the points every wall starts with. Over a corner: whether it came with the corner and was not moved since.</param>
/// <param name="Sharp">Whether the top turns sharply here or runs smoothly through. Null follows the foot: see <see cref="LandLine.IsSharp"/>.</param>
/// <param name="Corner">Whether it stands over a corner of the foot, and goes where that corner goes.</param>
public sealed record WallPoint(double S, double? Height = null, double Lean = 0, bool Extra = false, bool? Sharp = null, bool Corner = false)
{
    public bool Moved => Height != null;
}

/// <summary>
/// A line fixed into the ground. An open one is a wall wherever the ground differs in height across it. A closed one holds a
/// platform, a plane through <see cref="Level"/> at the middle of the outline.
/// </summary>
public sealed record LandLine(string Id, Plan Plan)
{
    public double Level { get; init; }
    /// <summary>Rise of the platform per foot in x and in y.</summary>
    public double RiseX { get; init; }
    public double RiseY { get; init; }

    /// <summary>The side whose edge the points shape: 1 left, -1 right, 0 while no point has been moved.</summary>
    public int Side { get; init; }
    public IReadOnlyList<WallPoint> Points { get; init; } = Array.Empty<WallPoint>();

    /// <summary>The curve before its foot was pulled, or null while it stands there. See <see cref="Foot"/>.</summary>
    public Plan? Course { get; init; }
    /// <summary>The points of the foot that were added or pulled.</summary>
    public IReadOnlyList<FootPoint> Feet { get; init; } = Array.Empty<FootPoint>();
    /// <summary>The corners, when the line was drawn with straight sides.</summary>
    public Corners? Corners { get; init; }

    public bool Closed => Plan.Closed;
    public bool Shaped => !Closed && Side != 0 && Points.Any(p => p.Moved);
    public bool Leans => Shaped && Points.Any(p => p.Moved && p.Lean != 0);

    /// <summary>
    /// Whether the top turns sharply at a point. Unless it was chosen, the top follows the foot: straight between points over straight
    /// sides, sharp over a sharp corner, rounded over a rounded one, and one smooth line over a curve.
    /// </summary>
    public bool IsSharp(WallPoint p) => Rounding(p, Corners?.Stations(Plan)) == 0;

    /// <summary>The line with a point of its top made sharp or smooth.</summary>
    public LandLine Sharpened(int point, bool sharp)
    {
        var points = Points.ToArray(); var follows = points[point] with { Sharp = null };
        points[point] = IsSharp(follows) == sharp ? follows : follows with { Sharp = sharp };
        return this with { Points = points };
    }

    // How many feet to either side of a point the top bends: 0 at a sharp one, not a number where it runs smoothly all the way to the next.
    internal double Rounding(WallPoint p, (double S, double Half)[]? corners) =>
        p.Sharp is { } chosen ? chosen ? 0 : double.NaN : corners == null ? double.NaN : p.Corner ? corners.MinBy(c => Math.Abs(c.S - p.S)).Half : 0;

    public double PlaneAt(double x, double y) { var c = Middle; return Level + RiseX * (x - c.X) + RiseY * (y - c.Y); }
    public (double X, double Y) Middle { get; } = Plan.Centroid;

    /// <summary>The slope of the platform, as rise over run.</summary>
    public double Slope => Math.Sqrt(RiseX * RiseX + RiseY * RiseY);

    /// <summary>The slope with a sign: above zero the platform rises the way given, below zero it falls that way.</summary>
    public double SlopeTowards((double X, double Y) way) => Falls(way) ? -Slope : Slope;

    bool Falls((double X, double Y) way)
    {
        double along = RiseX * way.X + RiseY * way.Y, across = way.X * RiseY - way.Y * RiseX;
        return Math.Abs(along) > 1e-6 * Math.Abs(across) ? along < 0 : across < 0;        // tilted straight across it, one side counts as up
    }

    /// <summary>
    /// The platform at an exact slope, turned about its middle. It stays on the line it is tilted along, and a level one takes the way given.
    /// Above zero it rises that way, and below zero it falls that way, so a slope and its negative are the same ramp in opposite directions.
    /// </summary>
    public LandLine Sloped(double slope, (double X, double Y) way)
    {
        int turn = Falls(way) ? -1 : 1;
        var (x, y) = Slope < 0.0005 ? way : (turn * RiseX, turn * RiseY);
        double size = Math.Sqrt(x * x + y * y);
        return size == 0 ? this : this with { RiseX = slope * x / size, RiseY = slope * y / size };
    }

    /// <summary>The platform with one end raised, turning about the opposite end.</summary>
    public LandLine Tilt((double X, double Y) end, (double X, double Y) opposite, double by)
    {
        double dx = end.X - opposite.X, dy = end.Y - opposite.Y, l2 = dx * dx + dy * dy;
        double at = PlaneAt(opposite.X, opposite.Y), rx = RiseX + by * dx / l2, ry = RiseY + by * dy / l2;
        var c = Middle;
        return this with { RiseX = rx, RiseY = ry, Level = at + rx * (c.X - opposite.X) + ry * (c.Y - opposite.Y) };
    }
}

/// <summary>
/// The lines of one ground. The soft ground underneath is never changed by them: platforms and shaped walls are set into
/// <see cref="Ground.Z"/>, the ground as seen, so a line can be adjusted or taken away at any time.
/// </summary>
public sealed class Lines
{
    /// <summary>How far behind a shaped wall the earth may be drawn along, in feet.</summary>
    const double Reach = 60;
    const int Fine = 1024, Coarse = 79;       // 80 samples fill whole vectors

    readonly Ground _g;
    LandLine[] _all = Array.Empty<LandLine>();
    readonly ConcurrentDictionary<Plan, Lazy<Around>> _around = new();
    readonly Dictionary<Plan, int[]> _inside = new();
    List<(double S, int Id)>[] _left = Array.Empty<List<(double, int)>>(), _right = Array.Empty<List<(double, int)>>();
    Breaks.Face[][] _faces = Array.Empty<Breaks.Face[]>();

    public Lines(Ground ground) => _g = ground;

    public IReadOnlyList<LandLine> All => _all;
    public LandLine? Find(string? id) => _all.FirstOrDefault(l => l.Id == id);
    /// <summary>The wall faces of a line, in order along it.</summary>
    public IReadOnlyList<Breaks.Face> FacesOf(LandLine line) { int k = Index(line); return k < 0 || k >= _faces.Length ? Array.Empty<Breaks.Face>() : _faces[k]; }

    int Index(LandLine line) => Array.FindIndex(_all, l => l.Id == line.Id);

    // ---- making lines ----

    /// <summary>Why a curve cannot be fixed into this ground, or null when it can. The line it is going to replace does not stand in its way.</summary>
    public string? Problem(Plan plan, string? replaces = null)
    {
        var (x0, y0, x1, y1) = plan.Box;
        if (plan.Length < 4 * _g.Cell || plan.Closed && Inside(plan).Length < 9) return "This curve is too small for the ground.";
        if (x1 < _g.OriginX || y1 < _g.OriginY || x0 > _g.OriginX + _g.Width || y0 > _g.OriginY + _g.Depth) return "This curve lies outside the ground.";
        if (plan.Crosses()) return "This curve crosses itself. Line needs a curve without loops.";
        if (_all.Any(l => l.Id != replaces && plan.Crosses(l.Plan, 2 * _g.Cell))) return "This curve touches or crosses a line that is already set. Leave a small gap between them.";
        return null;
    }

    /// <summary>A line on the ground as it is. A closed one starts level, at the average height of the ground inside it.</summary>
    public LandLine Make(string id, Plan plan, Corners? corners = null)
    {
        if (plan.Closed) return new(id, plan) { Level = Inside(plan).Average(k => (double)_g.Z[k]), Corners = corners };
        return new(id, plan) { Corners = corners, Points = Starts(plan, corners).ToArray() };
    }

    // The points every top starts with. Over straight sides one stands at every corner, and others along the sides that have room.
    static IEnumerable<WallPoint> Starts(Plan plan, Corners? corners)
    {
        if (corners is not { Points.Count: > 2 }) return new[] { 0.08, 0.29, 0.5, 0.71, 0.92 }.Select(t => new WallPoint(t * plan.Length));
        var at = corners.Stations(plan); var points = new List<WallPoint>();
        for (int k = 1; k < at.Length; k++)
        {
            double from = at[k - 1].S, side = at[k].S - from; bool first = k == 1, last = k == at.Length - 1, room = side > 0.2 * plan.Length;
            var shares = side < 0.06 * plan.Length ? Array.Empty<double>() : first && room ? new[] { 0.16, 0.58 } : last && room ? new[] { 0.42, 0.84 } : new[] { 0.5 };
            points.AddRange(shares.Select(t => new WallPoint(from + t * side)));
            if (!last) points.Add(new(at[k].S, Corner: true));
        }
        return points;
    }

    /// <summary>A point for the top of a wall that keeps it as it stands there. Between points that follow the earth it follows the earth too.</summary>
    public WallPoint Standing(LandLine line, double s)
    {
        if (line.Points.LastOrDefault(p => p.S < s)?.Moved != true && line.Points.FirstOrDefault(p => p.S > s)?.Moved != true) return new(s, Extra: true);
        return new(s, Top(line, s).Z, line.Leans ? new Run(line, p => p.Lean, _ => 0).At(s) : 0, true);
    }

    /// <summary>Distances along a wall that show its lines truly: evenly spaced ones, its corners and its points.</summary>
    public static double[] Marks(LandLine line, int n = 100) => Enumerable.Range(0, n + 1).Select(k => line.Plan.Length * k / n)
        .Concat(line.Points.Select(p => p.S)).Concat(line.Corners?.Stations(line.Plan).Select(c => c.S) ?? Array.Empty<double>()).Select(s => Math.Clamp(s, 0, line.Plan.Length)).Distinct().Order().ToArray();

    /// <summary>The side that stands higher, or on even ground the side uphill: 1 left, -1 right.</summary>
    public int HighSide(LandLine line)
    {
        if (line.Side != 0) return line.Side;
        double step = 0, hill = 0;
        for (int k = 1; k < 20; k++)
        {
            double s = line.Plan.Length * k / 20;
            step += Edge(line, 1, s) - Edge(line, -1, s);
            var (x, y) = line.Plan.At(s); var (nx, ny) = line.Plan.Normal(s);
            hill += _g.HeightAt(x + 8 * nx, y + 8 * ny) - _g.HeightAt(x - 8 * nx, y - 8 * ny);
        }
        return (Math.Abs(step) > 2 ? step : hill) >= 0 ? 1 : -1;
    }

    /// <summary>A wall with one point moved, or let go when <paramref name="height"/> is null.</summary>
    public LandLine Move(LandLine line, int point, double? height, double lean)
    {
        int side = HighSide(line);
        var points = line.Points.ToArray();
        points[point] = points[point] with { Height = height, Lean = height == null ? 0 : lean, Extra = points[point].Extra && !points[point].Corner };
        var made = line with { Points = points, Side = points.Any(p => p.Moved) ? side : 0 };
        double stood = line.Points[point].Lean;     // a point never loses the lean it has, as when only its height changes
        if (!made.Leans || points[point].Lean <= stood || !Folds(made)) return made;
        // The top may not fold over itself: find the furthest lean at which it still runs the same way as the foot.
        double least = stood, most = points[point].Lean;
        for (int k = 0; k < 9; k++)
        {
            double half = (least + most) / 2;
            points[point] = points[point] with { Lean = half };
            if (Folds(made with { Points = points.ToArray() })) most = half; else least = half;
        }
        points[point] = points[point] with { Lean = least };
        return made with { Points = points.ToArray() };
    }

    /// <summary>The same wall on another curve. Its points keep their share of the length, or of the side between two corners, and lean less where the new curve is too tight.</summary>
    public static LandLine Refit(LandLine line, Plan plan)
    {
        var made = Core.Foot.Topped(line with { Plan = plan, Points = Core.Foot.Along(line, plan) });
        for (int k = 0; k < 40 && made.Leans && Folds(made); k++) made = made with { Points = made.Points.Select(p => p with { Lean = p.Lean * 0.85 }).ToArray() };
        return made;
    }

    /// <summary>Where the foot of a wall can be pulled in plan, in feet along it: its ends, and between the points that every top starts with.</summary>
    public static double[] FootStations(Plan plan) => FootShares.Select(t => t * plan.Length).ToArray();
    internal static readonly double[] FootShares = { 0, 0.185, 0.395, 0.605, 0.815, 1 };

    static bool Folds(LandLine line)
    {
        Func<double, double> lean = new Run(line, p => p.Lean, _ => 0).At;
        const int n = 400;
        (double X, double Y) a = default, b = default;
        var further = new (double X, double Y)[n + 1];
        for (int k = 0; k <= n; k++)
        {
            double s = line.Plan.Length * k / n;
            var p = line.Plan.At(s); var m = line.Plan.Normal(s);
            double l = lean(s) * line.Side;
            var q = (X: p.X + l * m.X, Y: p.Y + l * m.Y);
            if (k > 0)
            {
                double dx = p.X - a.X, dy = p.Y - a.Y;
                if ((q.X - b.X) * dx + (q.Y - b.Y) * dy < 0.25 * (dx * dx + dy * dy)) return true;
            }
            (a, b) = (p, q);
            further[k] = (p.X + l / 0.75 * m.X, p.Y + l / 0.75 * m.Y);
        }
        return new Plan(further).Crosses();         // two parts that lean towards each other keep a quarter of the room between them
    }

    // ---- changing the ground ----

    /// <summary>Replaces the lines, and returns the nodes that have to be drawn again.</summary>
    public List<NodeRect> Set(IReadOnlyList<LandLine> lines)
    {
        var old = _all;
        var changed = old.Except(lines).Concat(lines.Except(old)).ToArray();
        if (changed.Length == 0) return new();
        _all = lines.ToArray();
        if (!old.Select(l => l.Plan).SequenceEqual(_all.Select(l => l.Plan))) Cut();
        foreach (var gone in _around.Keys.Where(p => _all.All(l => l.Plan != p)).ToList()) _around.TryRemove(gone, out _);

        bool set = _all.Any(l => l.Closed || l.Shaped);
        if (set && ReferenceEquals(_g.Z, _g.H)) _g.Z = (float[])_g.H.Clone();
        if (!set) _g.Z = _g.H;
        bool leans = _all.Any(l => l.Leans);
        if (!leans) _g.Dx = _g.Dy = null;
        else if (_g.Dx == null) { _g.Dx = new float[_g.H.Length]; _g.Dy = new float[_g.H.Length]; }
        if (_g.Breaks is { } br)
        {
            if (!leans) br.Dx = br.Dy = null;
            else if (br.Dx == null) { br.Dx = new float[br.Vertices.Count]; br.Dy = new float[br.Vertices.Count]; }
            Array.Fill(br.Fixed, float.NaN);
        }
        var dirty = changed.Select(Footprint).Where(r => !r.IsEmpty).ToList();
        var all = dirty.Aggregate(NodeRect.Empty, (a, b) => a.Union(b));
        var done = Settle(all);
        // A wall moved without cutting is one area; lines far apart are drawn as separate ones.
        return done == all ? dirty : new() { done };
    }

    void Cut()
    {
        _g.Breaks = _all.Length == 0 ? null : new Breaks(_g, _all.Select(l => l.Plan.Points));
        _g.Hard = null;
        _left = _all.Select(_ => new List<(double, int)>()).ToArray(); _right = _all.Select(_ => new List<(double, int)>()).ToArray();
        _faces = Array.Empty<Breaks.Face[]>();
        if (_g.Breaks is not { } br) return;
        for (int k = 0; k < br.Vertices.Count; k++)
        {
            var (c, side, s) = br.Where(br.FirstId + k);
            if (c < 0) continue;
            if (side >= 0) _left[c].Add((s, br.FirstId + k));
            if (side <= 0) _right[c].Add((s, br.FirstId + k));
        }
        foreach (var l in _left.Concat(_right)) l.Sort();
        var faces = _all.Select(_ => new List<(double S, Breaks.Face F)>()).ToArray();
        foreach (var f in br.Faces) { var a = br.Where(f.Left0); var b = br.Where(f.Left1); faces[a.Curve].Add(((a.S + b.S) / 2, f)); }
        _faces = faces.Select(l => l.OrderBy(q => q.S).Select(q => q.F).ToArray()).ToArray();
        if (!_all.Any(l => l.Closed)) return;
        _g.Hard = new bool[_g.H.Length];
        foreach (var l in _all.Where(l => l.Closed)) foreach (int k in Inside(l.Plan)) _g.Hard[k] = true;
    }

    /// <summary>Sets the platforms and walls into the ground again after the soft ground changed, and returns all nodes that moved.</summary>
    public NodeRect Settle(NodeRect dirty)
    {
        if (dirty.IsEmpty || ReferenceEquals(_g.Z, _g.H)) return dirty;
        // A shaped wall is set as a whole, and so is any other one that its earth reaches.
        var walls = new List<LandLine>();
        for (bool more = true; more;)
        {
            more = false;
            foreach (var l in _all)
                if (l.Shaped && !walls.Contains(l) && Touch(Footprint(l), dirty)) { walls.Add(l); dirty = dirty.Union(Footprint(l)); more = true; }
        }
        int n = dirty.I1 - dirty.I0 + 1;
        Parallel.For(dirty.J0, dirty.J1 + 1, j =>
        {
            int k = j * _g.Nx + dirty.I0;
            Array.Copy(_g.H, k, _g.Z, k, n);
            if (_g.Dx != null) { Array.Clear(_g.Dx, k, n); Array.Clear(_g.Dy!, k, n); }
        });
        var shapes = walls.Select(w => (w, Shape(w))).ToArray();
        foreach (var (w, shape) in shapes) DrawAlong(w, shape);
        foreach (var l in _all)
            if (l.Closed && Touch(Footprint(l), dirty))
                foreach (int k in Inside(l.Plan))
                {
                    _g.Z[k] = (float)l.PlaneAt(_g.OriginX + k % _g.Nx * _g.Cell, _g.OriginY + k / _g.Nx * _g.Cell);
                    if (_g.Dx != null) _g.Dx[k] = _g.Dy![k] = 0;
                }
        if (_g.Dx != null)                          // the corners of the grid tell its size when it is read back
            foreach (int k in new[] { 0, _g.Nx - 1, _g.Nx * (_g.Ny - 1), _g.Nx * _g.Ny - 1 }) _g.Dx[k] = _g.Dy![k] = 0;
        if (_g.Breaks is { Dx: not null } br)
            for (int k = 0; k < br.Dx.Length; k++)
            {
                br.Dx[k] = br.Dy![k] = 0;
                if (br.Where(br.FirstId + k).Side == 0) continue;
                br.Dx[k] = (float)br.Height(br.FirstId + k, _g.Dx!); br.Dy[k] = (float)br.Height(br.FirstId + k, _g.Dy!);
            }
        foreach (var l in _all) if (l.Closed || l.Shaped) SetVertices(l, shapes.FirstOrDefault(s => s.w == l).Item2);
        return dirty;
    }

    void SetVertices(LandLine line, WallShape? shape = null)
    {
        int c = Index(line); var br = _g.Breaks!;
        if (line.Closed)
        {
            foreach (var (_, id) in _left[c]) { var (x, y) = br.Position(id); br.Fixed[id - br.FirstId] = (float)line.PlaneAt(x, y); if (br.Dx != null) br.Dx[id - br.FirstId] = br.Dy![id - br.FirstId] = 0; }
            return;
        }
        if (!line.Shaped) return;
        shape ??= Shape(line);
        foreach (var (s, id) in line.Side > 0 ? _left[c] : _right[c])
        {
            if (br.Where(id).Side == 0) continue;
            br.Fixed[id - br.FirstId] = (float)shape.Top(s);
            if (br.Dx == null) continue;
            var m = line.Plan.Normal(s); double l = shape.Lean(s) * line.Side;
            br.Dx[id - br.FirstId] = (float)(l * m.X); br.Dy![id - br.FirstId] = (float)(l * m.Y);
        }
    }

    NodeRect Footprint(LandLine l)
    {
        var (x0, y0, x1, y1) = l.Plan.Box;
        double more = (l.Shaped ? Reach : 0) + 3 * _g.Cell;
        return new(Math.Max(0, (int)((x0 - more - _g.OriginX) / _g.Cell)), Math.Max(0, (int)((y0 - more - _g.OriginY) / _g.Cell)),
            Math.Min(_g.Nx - 1, (int)Math.Ceiling((x1 + more - _g.OriginX) / _g.Cell)), Math.Min(_g.Ny - 1, (int)Math.Ceiling((y1 + more - _g.OriginY) / _g.Cell)));
    }
    static bool Touch(NodeRect a, NodeRect b) => a.I0 <= b.I1 && b.I0 <= a.I1 && a.J0 <= b.J1 && b.J0 <= a.J1;

    int[] Inside(Plan plan)
    {
        if (_inside.TryGetValue(plan, out var known)) return known;
        var found = new List<int>();
        var p = plan.Points;
        var (_, y0, _, y1) = plan.Box;
        // The cut keeps a hair away from grid lines, to the upper right. Reading from a hair to the lower left agrees with it.
        double hair = 2e-4 * _g.Cell;
        for (int j = Math.Max(0, (int)((y0 - _g.OriginY) / _g.Cell)); j <= Math.Min(_g.Ny - 1, (int)Math.Ceiling((y1 - _g.OriginY) / _g.Cell)); j++)
        {
            double y = _g.OriginY + j * _g.Cell - hair;
            var at = new List<double>();
            for (int k = 1; k < p.Count; k++)
                if (p[k].Y > y != p[k - 1].Y > y) at.Add((p[k - 1].X - p[k].X) * (y - p[k].Y) / (p[k - 1].Y - p[k].Y) + p[k].X);
            at.Sort();
            for (int m = 0; m + 1 < at.Count; m += 2)
                for (int i = Math.Max(0, (int)Math.Ceiling((at[m] + hair - _g.OriginX) / _g.Cell)); i < _g.Nx && _g.OriginX + i * _g.Cell - hair < at[m + 1]; i++) found.Add(j * _g.Nx + i);
        }
        if (_inside.Count > 50) _inside.Clear();
        return _inside[plan] = found.ToArray();
    }

    // ---- shaped walls ----

    /// <summary>Height of the soft ground at one side of a line, as it is or as shown.</summary>
    internal double Edge(LandLine line, int side, double s, bool soft = false)
    {
        int c = Index(line);
        var l = c < 0 || c >= _left.Length ? null : side > 0 ? _left[c] : _right[c];
        if (l == null || l.Count == 0) { var (x, y) = line.Plan.At(s); return _g.HeightAt(x, y, soft ? _g.H : _g.Z); }
        int k = l.BinarySearch((s, 0));
        if (k < 0) k = ~k;
        double Of(int n) => soft ? _g.Breaks!.Height(l[n].Id, _g.H) : _g.Breaks!.Height(l[n].Id);
        if (k == 0) return Of(0);
        if (k >= l.Count) return Of(l.Count - 1);
        double d = l[k].S - l[k - 1].S, t = d > 1e-9 ? (s - l[k - 1].S) / d : 0;
        return Of(k - 1) + t * (Of(k) - Of(k - 1));
    }

    /// <summary>The top of the wall at a distance along it, where it is drawn.</summary>
    public (double X, double Y, double Z) Top(LandLine line, double s)
    {
        double left = Edge(line, 1, s), right = Edge(line, -1, s);
        int side = line.Side != 0 ? line.Side : left >= right ? 1 : -1;
        var (x, y) = line.Plan.At(s); var m = line.Plan.Normal(s);
        double lean = line.Leans ? new Run(line, p => p.Lean, _ => 0).At(s) * side : 0;
        return (x + lean * m.X, y + lean * m.Y, side > 0 ? left : right);
    }

    /// <summary>The foot of the wall, on the side the points do not shape.</summary>
    public (double X, double Y, double Z) Foot(LandLine line, double s)
    {
        double left = Edge(line, 1, s), right = Edge(line, -1, s);
        var (x, y) = line.Plan.At(s);
        return (x, y, line.Side != 0 ? (line.Side > 0 ? right : left) : Math.Min(left, right));
    }

    sealed record WallShape(double[] Tops, double[] Over, double[] Leans, double Length)
    {
        static double Read(double[] a, double s, double length)
        {
            double u = Math.Clamp(s / length, 0, 1) * (a.Length - 1); int k = Math.Min((int)u, a.Length - 2);
            return a[k] + (u - k) * (a[k + 1] - a[k]);
        }
        public double Top(double s) => Read(Tops, s, Length);
        /// <summary>How far the top stands over the soft ground behind it.</summary>
        public double Above(double s) => Read(Over, s, Length);
        public double Lean(double s) => Read(Leans, s, Length);
    }

    // Between two moved points the top is one clean curve or a straight line. Towards a free point and the open ends it eases into the
    // earth, evenly where it is straight.
    WallShape Shape(LandLine line)
    {
        double length = line.Plan.Length;
        double Earth(double s) => Edge(line, line.Side, s, soft: true);
        var top = new Run(line, p => p.Height ?? Earth(p.S), Earth);
        var hold = new Run(line, p => p.Moved ? 1 : 0, _ => 0);
        var over = new Run(line, p => p.Height - Earth(p.S) ?? 0, _ => 0);
        var lean = new Run(line, p => p.Lean, _ => 0);
        var shape = new WallShape(new double[Fine], new double[Fine], new double[Fine], length);
        Parallel.For(0, Fine, k =>
        {
            double s = length * k / (Fine - 1), w = Math.Clamp(hold.At(s), 0, 1), earth = Earth(s);
            shape.Over[k] = w < 1 && over.Straight(s) ? over.At(s) : w * (top.At(s) - earth); shape.Tops[k] = earth + shape.Over[k];
            shape.Leans[k] = lean.At(s);
        });
        return shape;
    }

    // A line through a value at every point and at both ends, without overshooting between them. Between two points that are not smooth it
    // is straight, but for the feet that a rounded corner bends.
    sealed class Run
    {
        readonly int _n;
        readonly double[] _x, _y, _m, _round;

        public Run(LandLine line, Func<WallPoint, double> value, Func<double, double> end)
        {
            var points = line.Points.OrderBy(p => p.S).ToArray(); var corners = line.Corners?.Stations(line.Plan);
            _n = points.Length + 2;
            (_x, _y, _m, _round) = (new double[_n], new double[_n], new double[_n], new double[_n]);
            _x[^1] = line.Plan.Length; _y[0] = end(0); _y[^1] = end(_x[^1]);
            for (int k = 0; k < points.Length; k++) (_x[k + 1], _y[k + 1], _round[k + 1]) = (points[k].S, value(points[k]), line.Rounding(points[k], corners));
            _round[0] = points.Length == 0 || double.IsNaN(_round[1]) ? double.NaN : 0; _round[^1] = points.Length == 0 || double.IsNaN(_round[^2]) ? double.NaN : 0;
            for (int k = 1; k < _n - 1; k++)
            {
                double a = Rise(k - 1), b = Rise(k), ha = _x[k] - _x[k - 1], hb = _x[k + 1] - _x[k];
                if (a * b > 0) { double u = 2 * hb + ha, v = hb + 2 * ha; _m[k] = (u + v) / (u / a + v / b); }
            }
        }

        double Rise(int k) => (_y[k + 1] - _y[k]) / Math.Max(1e-6, _x[k + 1] - _x[k]);
        int Stretch(double s) { int k = 0; while (k < _n - 2 && s > _x[k + 1]) k++; return k; }
        bool Straight(int k) => !double.IsNaN(_round[k]) && !double.IsNaN(_round[k + 1]);
        public bool Straight(double s) => Straight(Stretch(s));

        public double At(double s)
        {
            int k = Stretch(s);
            double h = Math.Max(1e-6, _x[k + 1] - _x[k]), d = Math.Clamp(s - _x[k], 0, h);
            if (Straight(k))
            {
                double r0 = Math.Min(_round[k], h / 3), r1 = Math.Min(_round[k + 1], h / 3), m0 = _m[k], m1 = _m[k + 1], e = h - d;
                double slope = (_y[k + 1] - _y[k] - (r0 * m0 + r1 * m1) / 2) / (h - (r0 + r1) / 2);
                return d < r0 ? _y[k] + m0 * d + (slope - m0) * d * d / (2 * r0)
                    : e < r1 ? _y[k + 1] - m1 * e - (slope - m1) * e * e / (2 * r1)
                    : _y[k] + r0 * (m0 + slope) / 2 + slope * (d - r0);
            }
            double from = _round[k] == 0 ? Rise(k) : _m[k], to = _round[k + 1] == 0 ? Rise(k) : _m[k + 1], t = d / h, r = 1 - t;
            return r * r * ((1 + 2 * t) * _y[k] + t * h * from) + t * t * ((1 + 2 * r) * _y[k + 1] - r * h * to);
        }
    }

    /// <summary>Nodes near a line: how far, how far along, on which side (+ left, - right), fading to 0 past an open end.</summary>
    internal sealed record Around(int[] Node, float[] Distance, float[] S, float[] Side);

    internal Around NodesAround(Plan plan) => _around.GetOrAdd(plan, p => new(() => Measure(p))).Value;

    /// <summary>Measures the ground around a wall in the background, so that the first drag of a point does not wait for it.</summary>
    public void Prepare(LandLine line) { if (!line.Closed) Task.Run(() => NodesAround(line.Plan)); }

    Around Measure(Plan plan)
    {
        plan.Nearest(0, 0);
        var (x0, y0, x1, y1) = plan.Box;
        int i0 = Math.Max(0, (int)((x0 - Reach - _g.OriginX) / _g.Cell)), i1 = Math.Min(_g.Nx - 1, (int)((x1 + Reach - _g.OriginX) / _g.Cell));
        int j0 = Math.Max(0, (int)((y0 - Reach - _g.OriginY) / _g.Cell)), j1 = Math.Min(_g.Ny - 1, (int)((y1 + Reach - _g.OriginY) / _g.Cell));
        var rows = new List<(int, float, float, float)>[Math.Max(0, j1 - j0 + 1)];
        double hair = 2e-4 * _g.Cell;               // agrees with the cut on which side a node on the line lies
        Parallel.For(0, rows.Length, r =>
        {
            var row = rows[r] = new();
            for (int i = i0; i <= i1; i++)
            {
                double x = _g.OriginX + i * _g.Cell - hair, y = _g.OriginY + (j0 + r) * _g.Cell - hair;
                var (d, s) = plan.Nearest(x, y);
                if (d > Reach) continue;
                var p = plan.At(s); var m = plan.Normal(s);
                double vx = x - p.X, vy = y - p.Y, side = vx * m.X + vy * m.Y >= 0 ? 1 : -1;
                var t = plan.Tangent(s);
                double past = s <= 0 ? -(vx * t.X + vy * t.Y) : s >= plan.Length ? vx * t.X + vy * t.Y : 0;
                if (past > 1e-9 && d > 1e-9) { double q = Math.Abs(vx * m.X + vy * m.Y) / d; side *= Ease(q); }
                // Farther off, the share is read from how much of the view the whole line fills. That has no jump where the end and another
                // part of a bent line are equally near.
                double far = Ease((d - 1) / 9);
                if (far > 0) side = side * (1 - far) + Ease(Math.Abs(plan.Span(x, y)) / (Math.PI / 2)) * (side < 0 ? -1 : 1) * far;
                row.Add(((j0 + r) * _g.Nx + i, (float)d, (float)(d < 12 ? plan.Along(x, y, s) : s), (float)side));
            }
        });
        var all = rows.SelectMany(r => r).ToArray();
        return new(all.Select(a => a.Item1).ToArray(), all.Select(a => a.Item2).ToArray(), all.Select(a => a.Item3).ToArray(), all.Select(a => a.Item4).ToArray());
    }

    internal static double Ease(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }

    // How far back the earth goes behind a wall of this height: 3 times the height, levelling off softly towards the full reach.
    static double Width(double h)
    {
        double a = (6 + 3 * Math.Abs(h)) / Reach; a *= a;
        return Reach * Math.Sqrt(a / Math.Sqrt(1 + a * a));
    }

    // Earth behind a shaped wall meets its top, and goes back to the soft ground on a slope of about 1 in 2.
    void DrawAlong(LandLine line, WallShape shape)
    {
        var near = NodesAround(line.Plan);
        double length = line.Plan.Length, gap = length / Coarse;
        var px = new float[Coarse + 1]; var py = new float[Coarse + 1]; var over = new float[Coarse + 1];
        double most = 0, mostLean = 0;
        for (int k = 0; k <= Coarse; k++)
        {
            double s = length * k / Coarse; var p = line.Plan.At(s);
            (px[k], py[k], over[k]) = ((float)p.X, (float)p.Y, (float)shape.Above(s));
        }
        for (int k = 0; k < Fine; k++) { most = Math.Max(most, Math.Abs(shape.Over[k])); mostLean = Math.Max(mostLean, Math.Abs(shape.Leans[k])); }
        double reach = Math.Min(Reach, Math.Max(6 + 3 * most, 2 + 8 * mostLean));
        float soft = (float)(gap * gap);
        double cut = Math.Min(Reach, reach * 1.3);
        Parallel.For(0, near.Node.Length / 2048 + 1, part =>
        {
            for (int n = part * 2048; n < Math.Min(near.Node.Length, (part + 1) * 2048); n++)
            {
                float side = near.Side[n] * line.Side, d = near.Distance[n];
                if (side <= 0 || d >= cut) continue;
                side *= (float)(1 - Ease((d / cut - 0.6) / 0.4));       // nothing is left where the measuring stops
                int node = near.Node[n];
                float x = (float)(_g.OriginX + node % _g.Nx * _g.Cell), y = (float)(_g.OriginY + node / _g.Nx * _g.Cell);
                // Close to the wall its exact shape counts, farther off an average that leaves no creases inside a bend.
                float sum = 0, h = 0;
                {
                    var vx = MemoryMarshal.Cast<float, Vector<float>>(px); var vy = MemoryMarshal.Cast<float, Vector<float>>(py); var vo = MemoryMarshal.Cast<float, Vector<float>>(over);
                    Vector<float> ws = default, hs = default, x8 = new(x), y8 = new(y), s8 = new(soft);
                    for (int k = 0; k < vx.Length; k++)
                    {
                        var ex = x8 - vx[k]; var ey = y8 - vy[k]; var q = ex * ex + ey * ey + s8; var w = Vector<float>.One / (q * q);
                        ws += w; hs += w * vo[k];
                    }
                    (sum, h) = (Vector.Sum(ws), Vector.Sum(hs));
                }
                h /= sum;
                double mix = Ease(d / (3 * gap));
                // Seen from the whole wall, distance has no jump on the line where two of its parts are equally near.
                d = (float)(d * (1 - mix) + mix * Math.Cbrt(Math.PI / 2 / (gap * sum)));
                if (mix < 1) h = (float)(h * mix + (1 - mix) * shape.Above(near.S[n]));
                _g.Z[node] += (float)(side * h * (1 - Ease(d / Width(h))));
            }
        });
        if (_g.Dx != null && mostLean > 0) LeanAlong(line, shape, near, mostLean);
    }

    // The earth behind a leaning wall moves back with its top. Between two parts of a bent wall that lean towards each other it is pressed
    // together evenly, so that it folds no sooner than they meet: that takes the average of the leans, each weighed by one over its distance squared.
    void LeanAlong(LandLine line, WallShape shape, Around near, double mostLean)
    {
        double length = line.Plan.Length;
        int wide = Vector<float>.Count, count = (int)(Math.Clamp(length / 0.5, 80, 1200) / wide + 1) * wide;
        double gap = length / (count - 1);
        var px = new float[count]; var py = new float[count]; var lx = new float[count]; var ly = new float[count];
        for (int k = 0; k < count; k++)
        {
            double s = gap * k, l = shape.Lean(s) * line.Side; var p = line.Plan.At(s); var m = line.Plan.Normal(s);
            (px[k], py[k], lx[k], ly[k]) = ((float)p.X, (float)p.Y, (float)(l * m.X), (float)(l * m.Y));
        }
        float soft = (float)(gap * gap);
        double far = Math.Min(Reach, 2 + 4 * mostLean);
        Parallel.For(0, near.Node.Length / 2048 + 1, part =>
        {
            var vx = MemoryMarshal.Cast<float, Vector<float>>(px); var vy = MemoryMarshal.Cast<float, Vector<float>>(py);
            var vlx = MemoryMarshal.Cast<float, Vector<float>>(lx); var vly = MemoryMarshal.Cast<float, Vector<float>>(ly);
            for (int n = part * 2048; n < Math.Min(near.Node.Length, (part + 1) * 2048); n++)
            {
                double side = near.Side[n] * line.Side, d = near.Distance[n];
                if (side <= 0 || d >= far) continue;
                int node = near.Node[n];
                Vector<float> ws = default, xs = default, ys = default, s8 = new(soft);
                var x8 = new Vector<float>((float)(_g.OriginX + node % _g.Nx * _g.Cell)); var y8 = new Vector<float>((float)(_g.OriginY + node / _g.Nx * _g.Cell));
                for (int k = 0; k < vx.Length; k++)
                {
                    var ex = x8 - vx[k]; var ey = y8 - vy[k]; var w = Vector<float>.One / (ex * ex + ey * ey + s8);
                    ws += w; xs += w * vlx[k]; ys += w * vly[k];
                }
                // The nearest point of the wall makes up for what the samples miss, so that the earth meets the wall exactly.
                d += 1e-6;
                double own = Math.PI / gap * (1 / d - 1 / Math.Sqrt(d * d + soft)), sum = Vector.Sum(ws);
                // Beside a straight wall the weights add up to pi / gap / d. More of them means that the wall goes around this place: there the move fades later.
                double around = Math.Max(0, (sum + own) * gap * d / Math.PI - 1);
                own *= 1 + soft / (d * d); sum += own;
                var m = line.Plan.Normal(near.S[n]); double l = shape.Lean(near.S[n]) * line.Side;
                double f = side / sum * (1 - Ease(d / far / (1 + 4 * around))) * (1 - Ease((d / far - 0.6) / 0.4));
                _g.Dx![node] += (float)(f * (Vector.Sum(xs) + own * l * m.X)); _g.Dy![node] += (float)(f * (Vector.Sum(ys) + own * l * m.Y));
            }
        });
    }
}

/// <summary>An undo step for a change of lines.</summary>
public sealed class LineStep : Step
{
    readonly Lines _lines;
    readonly StrokeRecord? _earth;
    IReadOnlyList<LandLine> _other;

    /// <param name="earth">The soft ground that changed along with the lines, if any did.</param>
    public LineStep(Lines lines, IReadOnlyList<LandLine> before, StrokeRecord? earth = null) { _lines = lines; _other = before; _earth = earth; }

    public override bool IsEmpty => _other.SequenceEqual(_lines.All) && _earth is not { IsEmpty: false };
    public override long Bytes => 1000 + (_earth?.Bytes ?? 0);
    internal override List<NodeRect> Swap(Ground g)
    {
        var now = _lines.All;
        var earth = _earth?.Swap(g);
        var dirty = _lines.Set(_other);
        _other = now;
        if (earth != null) dirty.AddRange(earth);
        return dirty;
    }
}
