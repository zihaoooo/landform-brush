namespace LandformBrush.Core;

/// <summary>A point on the foot of a curved wall that was pulled or added.</summary>
/// <param name="At">Where it stood before any pull, as a share of the length of <see cref="LandLine.Course"/>.</param>
/// <param name="X">How far it was pulled in x, in feet.</param>
/// <param name="Y">How far it was pulled in y, in feet.</param>
/// <param name="Extra">Whether the user added it to the points every foot starts with.</param>
public sealed record FootPoint(double At, double X = 0, double Y = 0, bool Extra = false);

/// <summary>The corners of a line drawn with straight sides, and the radius that rounds them, in feet.</summary>
public sealed record Corners(IReadOnlyList<(double X, double Y)> Points, double Radius, bool Closed)
{
    /// <summary>One side, or one rounded corner when it has a middle.</summary>
    public readonly record struct Piece((double X, double Y) From, (double X, double Y)? Middle, (double X, double Y) To);

    // The length and direction of every side, and at every corner the tangent of half its turn and how far from it its arc begins.
    // Where a side is too short for the radius, the arcs at its ends share it.
    (double[] Length, (double X, double Y)[] Way, double[] Half, double[] Cut) Measure()
    {
        int n = Points.Count, sides = Closed ? n : n - 1;
        (double X, double Y) P(int k) => Points[(k % n + n) % n];
        var length = new double[sides]; var way = new (double X, double Y)[sides];
        for (int k = 0; k < sides; k++)
        {
            double dx = P(k + 1).X - P(k).X, dy = P(k + 1).Y - P(k).Y;
            length[k] = Math.Sqrt(dx * dx + dy * dy); way[k] = (dx / (length[k] + 1e-30), dy / (length[k] + 1e-30));
        }
        // How far from each corner its arc begins.
        var half = new double[n]; var want = new double[n];
        for (int k = 0; k < n; k++)
        {
            if (!Closed && (k == 0 || k == n - 1)) continue;
            var a = way[(k - 1 + sides) % sides]; var b = way[k];
            half[k] = Math.Tan(Math.Abs(Math.Atan2(a.X * b.Y - a.Y * b.X, a.X * b.X + a.Y * b.Y)) / 2);
            want[k] = Radius * half[k];
        }
        var cut = (double[])want.Clone();
        for (int k = 0; k < sides; k++)
        {
            int m = (k + 1) % n; double sum = want[k] + want[m];
            if (sum <= length[k]) continue;
            cut[k] = Math.Min(cut[k], want[k] * length[k] / sum); cut[m] = Math.Min(cut[m], want[m] * length[k] / sum);
        }
        for (int k = 0; k < n; k++) if (half[k] < 1e-3 || cut[k] / half[k] < 0.05) cut[k] = 0;
        return (length, way, half, cut);
    }

    /// <summary>How far along the line each corner stands, and how many feet of it are rounded to either side.</summary>
    public (double S, double Half)[] Stations(Plan plan)
    {
        var (length, _, half, cut) = Measure();
        var at = new (double S, double Half)[Points.Count]; double s = Closed ? -cut[0] : 0;
        for (int k = 0; k < at.Length; k++)
        {
            double arc = cut[k] > 0 ? cut[k] / half[k] * Math.Atan(half[k]) : 0;
            if (k > 0 || !Closed) s += arc;
            at[k] = (Math.Max(0, s), arc);
            s += arc;
            if (k < length.Length) s += length[k] - cut[k] - cut[(k + 1) % at.Length];
        }
        double by = Closed || s <= 0 ? 1 : plan.Length / s;
        return at.Select(a => (a.S * by, a.Half * by)).ToArray();
    }

    /// <summary>The sides and the arcs between them.</summary>
    public List<Piece> Pieces()
    {
        int n = Points.Count, sides = Closed ? n : n - 1;
        (double X, double Y) P(int k) => Points[(k % n + n) % n];
        var (length, way, half, cut) = Measure();
        var made = new List<Piece>();
        for (int k = 0; k < sides; k++)
        {
            int m = (k + 1) % n; var w = way[k];
            var from = (X: P(k).X + cut[k] * w.X, Y: P(k).Y + cut[k] * w.Y); var to = (X: P(m).X - cut[m] * w.X, Y: P(m).Y - cut[m] * w.Y);
            if (length[k] - cut[k] - cut[m] > 1e-3) made.Add(new(from, null, to));
            if (cut[m] == 0) continue;
            var next = way[(k + 1) % sides];
            double radius = cut[m] / half[m], turn = Math.Atan2(w.X * next.Y - w.Y * next.X, w.X * next.X + w.Y * next.Y), side = Math.Sign(turn);
            var middle = (X: to.X - side * radius * w.Y, Y: to.Y + side * radius * w.X);
            made.Add(new(to, Turned(to, middle, turn / 2), (P(m).X + cut[m] * next.X, P(m).Y + cut[m] * next.Y)));
        }
        return made;
    }

    /// <summary>The line as a fine polyline.</summary>
    public Plan Plan()
    {
        var points = new List<(double X, double Y)>();
        foreach (var p in Pieces())
        {
            points.Add(p.From);
            if (p.Middle is { } q)
            {
                // The middle of the circle through three points, the second halfway along the arc.
                double ax = q.X - p.From.X, ay = q.Y - p.From.Y, bx = p.To.X - p.From.X, by = p.To.Y - p.From.Y, d = 2 * (ax * by - ay * bx);
                double a2 = ax * ax + ay * ay, b2 = bx * bx + by * by;
                var c = (X: p.From.X + (by * a2 - ay * b2) / d, Y: p.From.Y + (ax * b2 - bx * a2) / d);
                double r = Math.Sqrt((q.X - c.X) * (q.X - c.X) + (q.Y - c.Y) * (q.Y - c.Y));
                double turn = 2 * Math.Atan2((p.From.X - c.X) * (q.Y - c.Y) - (p.From.Y - c.Y) * (q.X - c.X), (p.From.X - c.X) * (q.X - c.X) + (p.From.Y - c.Y) * (q.Y - c.Y));
                int n = Math.Max(4, (int)Math.Ceiling(Math.Abs(turn) / Math.Min(0.1, 2 * Math.Acos(1 - Math.Min(1, 0.002 / r)))));
                for (int k = 1; k < n; k++) points.Add(Turned(p.From, c, turn * k / n));
            }
            points.Add(p.To);
        }
        return new(points);
    }

    static (double X, double Y) Turned((double X, double Y) p, (double X, double Y) c, double by)
    {
        double dx = p.X - c.X, dy = p.Y - c.Y, cos = Math.Cos(by), sin = Math.Sin(by);
        return (c.X + dx * cos - dy * sin, c.Y + dx * sin + dy * cos);
    }
}

/// <summary>
/// How the foot of a wall is shaped in plan. A line with straight sides is pulled by its corners. A curve is pulled by points along it:
/// it keeps the course it had before any pull and how far each point was pulled since, so that taking a point away gives back the curve
/// that the others make. The changes here give a line whose <see cref="LandLine.Plan"/> is still the old one: find the new one with
/// <see cref="Plan"/>, then use <see cref="Lines.Refit"/>.
/// </summary>
public static class Foot
{
    /// <summary>The closest that points are set, as a share of the length.</summary>
    const double Gap = 0.03;
    /// <summary>A point on the top gives way to one over a corner that is nearer than this share of the length.</summary>
    const double Close = 0.02;
    static readonly double[] Fixed = Lines.FootShares;

    /// <summary>A point to pull: where along the wall it stands, whether it can be taken away, and whether it was pulled.</summary>
    public readonly record struct Handle(double S, bool Extra, bool Pulled);

    /// <summary>The points of a wall: its corners in order, or first the ones every foot has and then the added ones, oldest first.</summary>
    public static Handle[] Handles(LandLine line)
    {
        if (line.Closed) return Array.Empty<Handle>();
        if (line.Corners is { } c) return c.Stations(line.Plan).Select((at, k) => new Handle(at.S, k > 0 && k < c.Points.Count - 1, false)).ToArray();
        var course = line.Course ?? line.Plan;
        return All(line).Select((f, k) =>
        {
            if (k == 0) return new Handle(0, false, f.X != 0 || f.Y != 0);
            if (k == Fixed.Length - 1) return new Handle(line.Plan.Length, false, f.X != 0 || f.Y != 0);
            var (x, y) = course.At(f.At * course.Length);
            return new Handle(line.Course == null ? f.At * course.Length : line.Plan.Nearest(x + f.X, y + f.Y).S, f.Extra, f.X != 0 || f.Y != 0);
        }).ToArray();
    }

    static List<FootPoint> All(LandLine line) => Fixed.Select(at => line.Feet.FirstOrDefault(f => !f.Extra && f.At == at) ?? new FootPoint(at)).Concat(line.Feet.Where(f => f.Extra)).ToList();

    static LandLine With(LandLine line, IEnumerable<FootPoint> all)
    {
        var feet = all.Where(f => f.Extra || f.X != 0 || f.Y != 0).ToArray();
        return line with { Feet = feet, Course = line.Course ?? line.Plan };
    }

    /// <summary>The wall with one point pulled by a distance.</summary>
    public static LandLine Pull(LandLine line, int point, double dx, double dy)
    {
        if (line.Corners is { } c) return line with { Corners = c with { Points = c.Points.Select((p, k) => k == point ? (p.X + dx, p.Y + dy) : p).ToArray() } };
        return With(line, All(line).Select((f, k) => k == point ? f with { X = f.X + dx, Y = f.Y + dy } : f));
    }

    /// <summary>Whether a point can be added at a distance along the wall.</summary>
    public static bool Fits(LandLine line, double s)
    {
        if (line.Closed || Handles(line).Any(h => Math.Abs(h.S - s) < Gap * line.Plan.Length)) return false;
        return line.Corners is not { } c || OnSide(c, line.Plan.At(s)).Off < 0.02;         // a side takes one, a rounded corner does not
    }

    /// <summary>The wall with one more point, which leaves its shape as it is, and the place of that point among the <see cref="Handles"/>.</summary>
    /// <param name="top">What the top does over a new corner, from <see cref="Lines.Standing"/>.</param>
    public static (LandLine Line, int Point) Add(LandLine line, double s, WallPoint? top = null)
    {
        var p = line.Plan.At(s);
        if (line.Corners is { } c)
        {
            var (_, side, at) = OnSide(c, p);
            var points = c.Points.ToList(); points.Insert(side + 1, at);
            var over = (top ?? Between(line.Points, s)) with { S = s, Extra = true, Corner = true };
            var tops = line.Points.Where(q => q.Corner || Math.Abs(q.S - s) > Close * line.Plan.Length).Append(over).OrderBy(q => q.S).ToArray();
            return (line with { Corners = c with { Points = points }, Points = tops }, side + 1);
        }
        var course = line.Course ?? line.Plan; double u = s / line.Plan.Length;
        if (line.Course != null)
        {
            // Along the course as it was, the place that the pulls brought here.
            var by = Pulls(line); double near = double.MaxValue;
            void Look(double from, double to) { for (int k = 0; k <= 400; k++) { double t = from + (to - from) * k / 400; var q = course.At(t * course.Length); var d = by(t); double far = Math.Pow(q.X + d.X - p.X, 2) + Math.Pow(q.Y + d.Y - p.Y, 2); if (far < near) (near, u) = (far, t); } }
            Look(0, 1); double rough = u; Look(Math.Max(0, rough - 1 / 400.0), Math.Min(1, rough + 1 / 400.0));
        }
        var pulled = Pulls(line)(u);
        return (line with { Feet = line.Feet.Append(new(u, pulled.X, pulled.Y, true)).ToArray() }, Fixed.Length + line.Feet.Count(f => f.Extra));
    }

    /// <summary>The wall without a point it can do without, or with one of the others back where it was before any pull.</summary>
    public static LandLine Remove(LandLine line, int point)
    {
        if (line.Corners is { } c)
        {
            // The point over the corner goes with it, unless it was moved on its own.
            var tops = line.Points.ToList(); int at = tops.IndexOf(tops.Where(p => p.Corner).ElementAtOrDefault(point - 1)!);
            if (at >= 0)
            {
                var over = tops[at]; tops.RemoveAt(at);
                if (over.Moved && !over.Extra) tops.Insert(at, over with { Corner = false, Extra = true, Sharp = line.IsSharp(over) ? null : false });
            }
            return line with { Corners = c with { Points = c.Points.Where((_, k) => k != point).ToArray() }, Points = tops };
        }
        var all = All(line);
        if (all[point].Extra) all.RemoveAt(point); else all[point] = new(all[point].At);
        return With(line, all);
    }

    /// <summary>The same points on a curve that was changed elsewhere. Corners stay when the line was only moved.</summary>
    public static LandLine Follow(LandLine line, Plan plan)
    {
        var (ax, ay) = line.Plan.At(0); var (bx, by) = plan.At(0); double dx = bx - ax, dy = by - ay;
        bool moved = Math.Abs(plan.Length - line.Plan.Length) < 0.02 && Enumerable.Range(0, 33).All(k =>
        {
            var p = line.Plan.At(line.Plan.Length * k / 32); var q = plan.At(plan.Length * k / 32);
            return Math.Abs(q.X - p.X - dx) + Math.Abs(q.Y - p.Y - dy) < 0.02;
        });
        var corners = moved && line.Corners is { } c ? c with { Points = c.Points.Select(p => (p.X + dx, p.Y + dy)).ToArray() } : null;
        // Without its corners the top would turn smooth, so it keeps what it has.
        var tops = line.Corners == null || corners != null ? line.Points : line.Points.Select(p => p with { Corner = false, Sharp = line.IsSharp(p) ? true : null }).ToArray();
        return line with { Course = null, Corners = corners, Points = tops, Feet = line.Corners != null ? Array.Empty<FootPoint>() : Handles(line).Where(h => h.Extra).Select(h => new FootPoint(h.S / line.Plan.Length, Extra: true)).ToArray() };
    }

    /// <summary>The points of the top on another plan. Those over corners go where the corners stand now, and the others keep their place between them.</summary>
    internal static WallPoint[] Along(LandLine line, Plan plan)
    {
        double was = line.Plan.Length, now = plan.Length;
        var from = new List<double> { 0 }; var to = new List<double> { 0 };
        if (line.Corners is { Closed: false } c && line.Points.Count(p => p.Corner) == c.Points.Count - 2)
        {
            from.AddRange(line.Points.Where(p => p.Corner).Select(p => p.S).Order()); to.AddRange(c.Stations(plan).Skip(1).SkipLast(1).Select(a => a.S));
        }
        from.Add(was); to.Add(now);
        return line.Points.Select(p =>
        {
            int k = 0; while (k < from.Count - 2 && p.S > from[k + 1]) k++;
            return p with { S = to[k] + (p.S - from[k]) * (to[k + 1] - to[k]) / Math.Max(1e-9, from[k + 1] - from[k]) };
        }).ToArray();
    }

    /// <summary>The wall with a point of its top over every corner, as every wall with straight sides has. Lines saved before that have none.</summary>
    public static LandLine Topped(LandLine line)
    {
        if (line.Corners is not { Closed: false } c || line.Points.Count(p => p.Corner) == c.Points.Count - 2) return line;
        var tops = line.Points.Select(p => p with { Corner = false }).ToList();
        foreach (var (s, _) in c.Stations(line.Plan).Skip(1).SkipLast(1))
        {
            var over = Between(tops, s) with { Extra = true, Corner = true };
            tops.RemoveAll(p => !p.Corner && Math.Abs(p.S - s) < Close * line.Plan.Length);
            tops.Add(over);
        }
        return line with { Points = tops.OrderBy(p => p.S).ToArray() };
    }

    // What the top does at a place between its points when it runs straight from one to the next.
    static WallPoint Between(IEnumerable<WallPoint> points, double s)
    {
        var a = points.Where(p => p.S <= s).MaxBy(p => p.S); var b = points.Where(p => p.S >= s).MinBy(p => p.S);
        if (a?.Height is not { } low || b?.Height is not { } high) return new(s);
        double t = b.S > a.S ? (s - a.S) / (b.S - a.S) : 0;
        return new(s, low + t * (high - low), a.Lean + t * (b.Lean - a.Lean));
    }

    /// <summary>The curve that the points of a wall make.</summary>
    public static Plan Plan(LandLine line)
    {
        if (line.Corners is { } c) return c.Plan();
        if (line.Course is not { } course) return line.Plan;
        if (Rests(line)) return course;
        var by = Pulls(line);
        return course.Moved(s => by(s / course.Length));
    }

    /// <summary>Whether no point is pulled, so that the wall stands on its first course.</summary>
    public static bool Rests(LandLine line) => line.Feet.All(f => f.X == 0 && f.Y == 0);

    /// <summary>The shortest stretch between two points, as a share of the length.</summary>
    public static double Closest(LandLine line) { var at = All(line).Select(f => f.At).OrderBy(a => a).ToArray(); return Enumerable.Range(1, at.Length - 1).Min(k => at[k] - at[k - 1]); }

    /// <summary>
    /// How far the course is pulled at every share of its length. The points that every foot has bend it like a thin rod. Each added one
    /// then moves the stretch between its neighbours at the time, by what is still missing there, so that adding it changes nothing.
    /// </summary>
    public static Func<double, (double X, double Y)> Pulls(LandLine line)
    {
        var all = All(line);
        var rods = Enumerable.Range(0, Fixed.Length).Where(k => all[k].X != 0 || all[k].Y != 0).Select(k => (Share: Core.Plan.Pull(Fixed, k), all[k].X, all[k].Y)).ToArray();
        var bumps = new List<(double From, double At, double To, double X, double Y)>();
        var known = Fixed.ToList();
        (double X, double Y) Sum(double u)
        {
            double x = 0, y = 0;
            foreach (var r in rods) { double w = r.Share(u); x += w * r.X; y += w * r.Y; }
            foreach (var b in bumps)
            {
                if (u <= b.From || u >= b.To) continue;
                double t = u < b.At ? (u - b.From) / (b.At - b.From) : (b.To - u) / (b.To - b.At), w = t * t * t * (t * (6 * t - 15) + 10);
                x += w * b.X; y += w * b.Y;
            }
            return (x, y);
        }
        foreach (var f in all.Skip(Fixed.Length))
        {
            var now = Sum(f.At);
            double from = known.Where(a => a < f.At).DefaultIfEmpty(f.At - 1).Max(), to = known.Where(a => a > f.At).DefaultIfEmpty(f.At + 1).Min();
            bumps.Add((from, f.At, to, f.X - now.X, f.Y - now.Y));
            known.Add(f.At);
        }
        return Sum;
    }

    static (double Off, int Side, (double X, double Y) At) OnSide(Corners c, (double X, double Y) p)
    {
        var best = (Off: double.MaxValue, Side: 0, At: p);
        for (int k = 1; k < c.Points.Count; k++)
        {
            var a = c.Points[k - 1]; var b = c.Points[k]; double dx = b.X - a.X, dy = b.Y - a.Y;
            double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / (dx * dx + dy * dy + 1e-30), 0, 1);
            var q = (X: a.X + t * dx, Y: a.Y + t * dy); double off = Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y));
            if (off < best.Off) best = (off, k - 1, q);
        }
        return best;
    }
}
