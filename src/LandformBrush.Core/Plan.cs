namespace LandformBrush.Core;

/// <summary>A curve in plan, as a fine polyline in feet, with the distance along it at every point.</summary>
public sealed class Plan
{
    readonly (double X, double Y)[] _p;
    readonly double[] _run;
    readonly (double X, double Y)[] _normal;        // to the left, long enough that an offset keeps its corners

    /// <param name="points">The curve. When its ends meet it is closed, and is turned to run counter-clockwise.</param>
    public Plan(IEnumerable<(double X, double Y)> points)
    {
        var p = new List<(double X, double Y)>();
        foreach (var q in points) if (p.Count == 0 || Far(p[^1], q) > 1e-4) p.Add(q);
        if (p.Count < 2) p.Add((p.Count > 0 ? p[0].X : 0, p.Count > 0 ? p[0].Y : 0));
        Closed = p.Count > 3 && Far(p[0], p[^1]) < 1e-2;
        if (Closed)
        {
            p[^1] = p[0];
            if (Twice(p) < 0) p.Reverse();
        }
        _p = p.ToArray();
        _run = new double[_p.Length];
        for (int k = 1; k < _p.Length; k++) _run[k] = _run[k - 1] + Far(_p[k - 1], _p[k]);
        _normal = new (double, double)[_p.Length];
        for (int k = 0; k < _p.Length; k++)
        {
            var a = Left(k > 0 ? k - 1 : Closed ? _p.Length - 2 : 0); var b = Left(k < _p.Length - 1 ? k : Closed ? 0 : k - 1);
            double x = a.X + b.X, y = a.Y + b.Y, m = Math.Max(0.5, (x * x + y * y) / 2);      // at most twice as long as the offset
            _normal[k] = (x / m, y / m);
        }
    }

    public bool Closed { get; }
    public IReadOnlyList<(double X, double Y)> Points => _p;
    public double Length => _run[^1];

    public (double X, double Y) At(double s) { var (k, t) = Find(s); return Mix(_p[k], _p[k + 1], t); }
    /// <summary>Points to the left. Moving every point by it, times a distance, gives the parallel curve.</summary>
    public (double X, double Y) Normal(double s) { var (k, t) = Find(s); return Mix(_normal[k], _normal[k + 1], t); }
    public (double X, double Y) Tangent(double s) { var (k, _) = Find(s); var n = Left(k); return (n.Y, -n.X); }

    /// <summary>
    /// How far along the curve a point beside it belongs, given its nearest point. It follows the normals, which turn steadily along the
    /// curve, so neighbours get neighbouring answers; the nearest point itself jumps or rests at every vertex.
    /// </summary>
    public double Along(double x, double y, double s)
    {
        if (s <= 0 || s >= Length) return s;
        double from = s;
        for (int n = 0; n < 8; n++)
        {
            var p = At(s); var m = Normal(s);
            double off = ((x - p.X) * m.Y - (y - p.Y) * m.X) / Math.Sqrt(m.X * m.X + m.Y * m.Y);
            s = Math.Clamp(s + 0.7 * off, Math.Max(0, from - 1), Math.Min(Length, from + 1));
            if (Math.Abs(off) < 1e-3) break;
        }
        return s;
    }

    (int, double) Find(double s)
    {
        s = Math.Clamp(s, 0, Length);
        int k = Array.BinarySearch(_run, s);
        if (k < 0) k = ~k - 1;
        k = Math.Clamp(k, 0, _p.Length - 2);
        double d = _run[k + 1] - _run[k];
        return (k, d > 0 ? (s - _run[k]) / d : 0);
    }

    /// <summary>The nearest point of the curve: how far away, and how many feet along.</summary>
    public (double Distance, double S) Nearest(double x, double y)
    {
        // A coarse version finds the stretch, and the exact curve settles it.
        var (rough, at) = Nearest(_coarse ??= Coarse(), x, y, 0, _coarse!.Length - 1);
        double s = _coarse[at.K].S + at.T * (_coarse[at.K + 1].S - _coarse[at.K].S);
        double reach = rough + 1;
        if (reach > 6) return (rough, s);           // far away a hundredth of a foot does not matter
        int a = Find(s - reach).Item1, b = Find(s + reach).Item1;
        double best = double.MaxValue;
        for (int k = a; k <= b; k++)
        {
            double t = Along(_p[k], _p[k + 1], x, y), d = Far(Mix(_p[k], _p[k + 1], t), (x, y));
            if (d < best) { best = d; s = _run[k] + t * (_run[k + 1] - _run[k]); }
        }
        return (best, s);
    }
    (double X, double Y, double S)[]? _coarse;

    (double X, double Y, double S)[] Coarse()
    {
        var keep = new List<(double, double, double)>();
        var todo = new Stack<(int, int)>();
        int n = _p.Length - 1;
        if (Closed) { todo.Push((n / 2, n)); todo.Push((0, n / 2)); } else todo.Push((0, n));
        keep.Add((_p[0].X, _p[0].Y, 0));
        while (todo.TryPop(out var w))
        {
            var (a, b) = w;
            int at = -1; double worst = 0.01;
            for (int k = a + 1; k < b; k++)
            {
                double d = Far(Mix(_p[a], _p[b], Along(_p[a], _p[b], _p[k].X, _p[k].Y)), _p[k]);
                if (d > worst) { worst = d; at = k; }
            }
            if (at < 0) keep.Add((_p[b].X, _p[b].Y, _run[b])); else { todo.Push((at, b)); todo.Push((a, at)); }
        }
        return keep.ToArray();
    }

    static (double, (int K, double T)) Nearest((double X, double Y, double S)[] c, double x, double y, int from, int to)
    {
        double best = double.MaxValue; int at = from; double along = 0;
        for (int k = from; k < to; k++)
        {
            double dx = c[k + 1].X - c[k].X, dy = c[k + 1].Y - c[k].Y, px = x - c[k].X, py = y - c[k].Y;
            double t = Math.Clamp((px * dx + py * dy) / (dx * dx + dy * dy + 1e-30), 0, 1);
            double ex = px - t * dx, ey = py - t * dy, d = ex * ex + ey * ey;
            if (d < best) { best = d; at = k; along = t; }
        }
        return (Math.Sqrt(best), (at, along));
    }

    /// <summary>
    /// The angle an open curve spans as seen from a point: near half a turn close beside it, falling smoothly past its ends and far
    /// away. Positive on the left.
    /// </summary>
    public double Span(double x, double y)
    {
        var c = _coarse ??= Coarse();
        // The turn from the start to the end, plus a full turn for every pass of the curve behind the point.
        double turn = Math.Atan2(c[^1].Y - y, c[^1].X - x) - Math.Atan2(c[0].Y - y, c[0].X - x);
        for (int k = 1; k < c.Length; k++)
        {
            var (ax, ay, _) = c[k - 1]; var (bx, by, _) = c[k];
            if (ay >= y == by >= y) continue;
            if (ax + (y - ay) / (by - ay) * (bx - ax) < x) turn += by < y ? 2 * Math.PI : -2 * Math.PI;
        }
        return turn;
    }

    public bool Contains(double x, double y)
    {
        bool odd = false;
        for (int k = 1; k < _p.Length; k++)
            if (_p[k].Y > y != _p[k - 1].Y > y && x < (_p[k - 1].X - _p[k].X) * (y - _p[k].Y) / (_p[k - 1].Y - _p[k].Y) + _p[k].X) odd = !odd;
        return odd;
    }

    public (double X0, double Y0, double X1, double Y1) Box => (_p.Min(q => q.X), _p.Min(q => q.Y), _p.Max(q => q.X), _p.Max(q => q.Y));

    /// <summary>The middle of a closed curve, by area.</summary>
    public (double X, double Y) Centroid
    {
        get
        {
            double a = 0, x = 0, y = 0; var o = _p[0];
            for (int k = 1; k < _p.Length; k++)
            {
                double ax = _p[k - 1].X - o.X, ay = _p[k - 1].Y - o.Y, bx = _p[k].X - o.X, by = _p[k].Y - o.Y, c = ax * by - bx * ay;
                a += c; x += c * (ax + bx); y += c * (ay + by);
            }
            return Math.Abs(a) < 1e-9 ? o : (o.X + x / (3 * a), o.Y + y / (3 * a));
        }
    }

    /// <summary>Square feet inside a closed curve.</summary>
    public double Area => Math.Abs(Twice(_p.ToList())) / 2;

    /// <summary>Four points of a closed curve: the ends of its long axis, then of its short one.</summary>
    public (double X, double Y)[] Ends()
    {
        var c = Centroid;
        double xx = 0, yy = 0, xy = 0;
        for (int k = 1; k < _p.Length; k++)
        {
            double w = _run[k] - _run[k - 1], x = (_p[k].X + _p[k - 1].X) / 2 - c.X, y = (_p[k].Y + _p[k - 1].Y) / 2 - c.Y;
            double lx = (_p[k].X - _p[k - 1].X), ly = (_p[k].Y - _p[k - 1].Y);
            xx += w * (x * x + lx * lx / 12); yy += w * (y * y + ly * ly / 12); xy += w * (x * y + lx * ly / 12);
        }
        double angle = Math.Abs(xx - yy) + Math.Abs(xy) < 1e-3 * (xx + yy) ? 0 : 0.5 * Math.Atan2(2 * xy, xx - yy);
        return new[] { 0, Math.PI, Math.PI / 2, -Math.PI / 2 }.Select(a => Shoot(angle + a)).ToArray();

        (double, double) Shoot(double a)
        {
            double dx = Math.Cos(a), dy = Math.Sin(a), far = 0;
            for (int k = 1; k < _p.Length; k++)
            {
                double ax = _p[k - 1].X - c.X, ay = _p[k - 1].Y - c.Y, bx = _p[k].X - c.X, by = _p[k].Y - c.Y;
                double u = ax * dy - ay * dx, v = bx * dy - by * dx;
                if (u > 0 == v > 0) continue;
                double t = u / (u - v);
                far = Math.Max(far, (ax + t * (bx - ax)) * dx + (ay + t * (by - ay)) * dy);
            }
            return (c.X + far * dx, c.Y + far * dy);
        }
    }

    /// <summary>
    /// How much of a pull at one station reaches the rest of a curve: 1 there, 0 at every other station, along the smoothest curve
    /// between them, so that a pulled line bends like a thin rod. Where stations stand so unevenly that the rod would swing far out on
    /// the other side, the pull fades out at the two stations beside it instead.
    /// </summary>
    public static Func<double, double> Pull(IReadOnlyList<double> stations, int pulled)
    {
        int n = stations.Count;
        var y = new double[n]; y[pulled] = 1;
        var m = new double[n]; var c = new double[n];        // second derivatives of the natural spline, by forward elimination
        for (int k = 1; k < n - 1; k++)
        {
            double a = stations[k] - stations[k - 1], b = stations[k + 1] - stations[k];
            double w = 2 * (a + b) - a * c[k - 1];
            c[k] = b / w;
            m[k] = (6 * ((y[k + 1] - y[k]) / b - (y[k] - y[k - 1]) / a) - a * m[k - 1]) / w;
        }
        for (int k = n - 2; k > 0; k--) m[k] -= c[k] * m[k + 1];
        double Rod(double s)
        {
            int k = 0;
            while (k < n - 2 && s > stations[k + 1]) k++;
            double h = stations[k + 1] - stations[k], b = Math.Clamp((s - stations[k]) / h, 0, 1), a = 1 - b;
            return a * y[k] + b * y[k + 1] + ((a * a * a - a) * m[k] + (b * b * b - b) * m[k + 1]) * h * h / 6;
        }
        double Near(double s)
        {
            int to = s < stations[pulled] ? pulled - 1 : pulled + 1;
            if (to < 0 || to == n) return 1;
            double t = Math.Clamp((s - stations[to]) / (stations[pulled] - stations[to]), 0, 1);
            return t * t * t * (t * (6 * t - 15) + 10);
        }
        bool swings = Enumerable.Range(0, 201).Select(k => Rod(stations[0] + (stations[n - 1] - stations[0]) * k / 200)).Any(w => w < -0.3 || w > 1.2);
        return swings ? Near : Rod;
    }

    /// <summary>The curve with one of its stations pulled by a distance.</summary>
    public Plan Bent(Func<double, double> pull, double dx, double dy)
    {
        int n = (int)Math.Clamp(Length / 0.5, 60, 1500);
        return new(_run.Concat(Enumerable.Range(1, n - 1).Select(k => Length * k / n)).OrderBy(s => s)
            .Select(s => { var p = At(s); double w = pull(s); return (p.X + w * dx, p.Y + w * dy); }));
    }

    /// <summary>Whether the curve crosses itself, or another one, or comes closer to the other one than a distance.</summary>
    public bool Crosses(Plan? other = null, double gap = 0)
    {
        var a = _coarse ??= Coarse(); var b = other == null ? a : other._coarse ??= other.Coarse();
        for (int i = 1; i < a.Length; i++)
            for (int j = other == null ? i + 2 : 1; j < b.Length; j++)
            {
                if (other == null && Closed && i == 1 && j == a.Length - 1) continue;
                if (Meet((a[i - 1].X, a[i - 1].Y), (a[i].X, a[i].Y), (b[j - 1].X, b[j - 1].Y), (b[j].X, b[j].Y))) return true;
                if (gap > 0 && (Apart(a[i], b[j - 1], b[j]) < gap || Apart(a[i - 1], b[j - 1], b[j]) < gap || Apart(b[j], a[i - 1], a[i]) < gap || Apart(b[j - 1], a[i - 1], a[i]) < gap)) return true;
            }
        return false;

        static double Apart((double X, double Y, double) p, (double X, double Y, double) a, (double X, double Y, double) b) =>
            Far(Mix((a.X, a.Y), (b.X, b.Y), Along((a.X, a.Y), (b.X, b.Y), p.X, p.Y)), (p.X, p.Y));
        static bool Meet((double X, double Y) a, (double X, double Y) b, (double X, double Y) c, (double X, double Y) d) =>
            Turn(a, b, c) > 0 != Turn(a, b, d) > 0 && Turn(c, d, a) > 0 != Turn(c, d, b) > 0;
        static double Turn((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
    }

    (double X, double Y) Left(int k)
    {
        double dx = _p[k + 1].X - _p[k].X, dy = _p[k + 1].Y - _p[k].Y, m = Math.Sqrt(dx * dx + dy * dy) + 1e-30;
        return (-dy / m, dx / m);
    }
    static double Twice(List<(double X, double Y)> p) => Enumerable.Range(1, p.Count - 1).Sum(k => (p[k - 1].X - p[0].X) * (p[k].Y - p[0].Y) - (p[k].X - p[0].X) * (p[k - 1].Y - p[0].Y));
    static double Far((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    static (double X, double Y) Mix((double X, double Y) a, (double X, double Y) b, double t) => (a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y));
    static double Along((double X, double Y) a, (double X, double Y) b, double x, double y)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        return Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / (dx * dx + dy * dy + 1e-30), 0, 1);
    }
}
