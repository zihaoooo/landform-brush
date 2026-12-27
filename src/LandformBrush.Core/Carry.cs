namespace LandformBrush.Core;

/// <summary>
/// Takes the earth along when a wall is moved in plan. The ground between the old line and the new one changes sides: it was behind the
/// wall and now lies in front of it, or the other way round. There the ground of the side it now belongs to is carried on, on the grade of
/// the land around it, so that no step is left where the wall used to stand. Ground without a step across the old line stays as it is.
/// <para>Call <see cref="Apply"/> while the ground is cut along the old line, then set the lines, then call <see cref="Rest"/>.</para>
/// </summary>
public sealed class Carry
{
    const int Count = 80;
    /// <summary>A step of this many feet counts as a full one.</summary>
    const double Full = 2;

    readonly record struct Spot(double X, double Y, double Left, double Right, double Gx, double Gy);

    readonly Ground _g;
    readonly Lines _lines;
    readonly LandLine _line;
    readonly Spot[] _at = new Spot[Count];
    readonly int _high;
    readonly double _gap;
    NodeRect _area = NodeRect.Empty;
    double _steep;

    /// <summary>Reads the ground on both sides of a wall that is about to move.</summary>
    public Carry(Ground ground, Lines lines, LandLine line)
    {
        _g = ground; _lines = lines; _line = line;
        _high = lines.HighSide(line);
        _gap = line.Plan.Length / (Count - 1);
        var grade = Grades();
        for (int k = 0; k < Count; k++)
        {
            var (x, y) = line.Plan.At(k * _gap);
            _at[k] = new(x, y, Edge(1, k * _gap), Edge(-1, k * _gap), grade[k].X, grade[k].Y);
        }
    }

    double Edge(int side, double s) => _lines.Edge(_line, side, s, soft: true);

    // The grade of the land along the line. A plane is laid through the ground on either side, and the side that is closer to its plane
    // counts more: brushed earth is lumpy, and the land it was put on is not.
    (double X, double Y)[] Grades()
    {
        const double along = 20, deep = 25;
        var near = _lines.NodesAround(_line.Plan);
        int every = Math.Max(1, (int)Math.Round(2 / _g.Cell));
        var sums = new double[Count * 2, 10];       // 1, x, y, xx, xy, yy, z, xz, yz, zz
        for (int n = 0; n < near.Node.Length; n++)
        {
            int node = near.Node[n], i = node % _g.Nx, j = node / _g.Nx;
            if (i % every != 0 || j % every != 0 || near.Distance[n] < 1 || near.Distance[n] > deep || Math.Abs(near.Side[n]) < 0.5) continue;
            int from = Math.Max(0, (int)Math.Ceiling((near.S[n] - along) / _gap)), to = Math.Min(Count - 1, (int)((near.S[n] + along) / _gap));
            for (int k = from; k <= to; k++)
            {
                var p = _line.Plan.At(k * _gap);
                double x = _g.OriginX + i * _g.Cell - p.X, y = _g.OriginY + j * _g.Cell - p.Y, z = _g.H[node];
                int q = 2 * k + (near.Side[n] > 0 ? 0 : 1);
                sums[q, 0]++; sums[q, 1] += x; sums[q, 2] += y; sums[q, 3] += x * x; sums[q, 4] += x * y; sums[q, 5] += y * y;
                sums[q, 6] += z; sums[q, 7] += x * z; sums[q, 8] += y * z; sums[q, 9] += z * z;
            }
        }
        var grade = new (double, double)[Count];
        for (int k = 0; k < Count; k++)
        {
            double gx = 0, gy = 0, all = 0;
            for (int q = 2 * k; q < 2 * k + 2; q++)
            {
                double c = sums[q, 0];
                if (c < 12) continue;
                double mx = sums[q, 1] / c, my = sums[q, 2] / c, mz = sums[q, 6] / c;
                double xx = sums[q, 3] / c - mx * mx, xy = sums[q, 4] / c - mx * my, yy = sums[q, 5] / c - my * my;
                double xz = sums[q, 7] / c - mx * mz, yz = sums[q, 8] / c - my * mz, zz = sums[q, 9] / c - mz * mz, det = xx * yy - xy * xy;
                if (det < 1e-3 * xx * yy) continue;
                double a = (xz * yy - yz * xy) / det, b = (yz * xx - xz * xy) / det;
                double w = 1 / (0.01 + Math.Max(0, zz - a * xz - b * yz));
                gx += w * a; gy += w * b; all += w;
            }
            if (all > 0) grade[k] = (gx / all, gy / all);
        }
        return grade;
    }

    /// <summary>The height of a point that comes to lie on a side of the wall, 1 left or -1 right, when its height was <paramref name="h"/>.</summary>
    double Height(double x, double y, int side, double h)
    {
        var (d, s) = _line.Plan.Nearest(x, y);
        // Farther off an average along the line counts, which has no creases where two parts of a bent line are equally near.
        double sum = 0, on = 0, step = 0, soft = _gap * _gap;
        foreach (var p in _at)
        {
            double dx = x - p.X, dy = y - p.Y, w = 1 / (dx * dx + dy * dy + soft);
            w *= w;
            double mine = side > 0 ? p.Left : p.Right, other = side > 0 ? p.Right : p.Left;
            sum += w; on += w * (mine + p.Gx * dx + p.Gy * dy); step += w * (mine - other);
        }
        on /= sum; step /= sum;
        double mix = Lines.Ease(d / (3 * _gap));
        if (mix < 1)
        {
            double u = s / _gap; int k = Math.Clamp((int)u, 0, Count - 2); u -= k;
            var (px, py) = _line.Plan.At(s);
            double gx = _at[k].Gx + u * (_at[k + 1].Gx - _at[k].Gx), gy = _at[k].Gy + u * (_at[k + 1].Gy - _at[k].Gy);
            double mine = Edge(side, s);
            on = on * mix + (1 - mix) * (mine + gx * (x - px) + gy * (y - py));
            step = step * mix + (1 - mix) * (mine - Edge(-side, s));
        }
        double full = Lines.Ease(Math.Abs(step) / Full);
        return h + (1 - full) * step + full * (on - h);
    }

    /// <summary>The height of the foot when the wall comes to stand at a point.</summary>
    public double Foot(double x, double y)
    {
        double h = _g.HeightAt(x, y, _g.H);
        var (_, s) = _line.Plan.Nearest(x, y);
        var p = _line.Plan.At(s); var m = _line.Plan.Normal(s);
        bool behind = ((x - p.X) * m.X + (y - p.Y) * m.Y) * _high > 0;
        return behind ? Height(x, y, -_high, h) : h;
    }

    /// <summary>Changes the soft ground for a wall that moves to another curve, and returns the nodes it changed.</summary>
    public NodeRect Apply(Plan to)
    {
        var a = _line.Plan.Points; var b = to.Points;
        if (_line.Closed || to.Closed) return NodeRect.Empty;
        static double Far((double X, double Y) p, (double X, double Y) q) => Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y));
        if (Far(a[0], b[0]) + Far(a[^1], b[^1]) > Far(a[0], b[^1]) + Far(a[^1], b[0])) return NodeRect.Empty;     // drawn the other way round

        // Once around, along the old line and back along the new one. Ground that this runs around counter-clockwise lay to the left of the old
        // line and comes to lie to the right of the new one.
        var ring = a.Concat(b.Reverse()).Append(a[0]).ToArray();
        double hair = 2e-4 * _g.Cell;               // agrees with the cut on which side a node on the line lies
        int j0 = Math.Max(0, (int)((ring.Min(p => p.Y) - _g.OriginY) / _g.Cell)), j1 = Math.Min(_g.Ny - 1, (int)Math.Ceiling((ring.Max(p => p.Y) - _g.OriginY) / _g.Cell));
        if (j1 < j0) return NodeRect.Empty;
        double tall = _at.Max(p => Math.Abs(p.Left - p.Right));
        int more = 4 + (int)Math.Ceiling(tall / _g.Cell);
        _area = new(Math.Max(0, (int)((ring.Min(p => p.X) - _g.OriginX) / _g.Cell) - more), Math.Max(0, j0 - more),
            Math.Min(_g.Nx - 1, (int)Math.Ceiling((ring.Max(p => p.X) - _g.OriginX) / _g.Cell) + more), Math.Min(_g.Ny - 1, j1 + more));
        if (_area.IsEmpty) return NodeRect.Empty;
        _steep = Math.Clamp(Steepest(_area), 1, 3);
        var rows = new List<(int Node, float Z)>[j1 - j0 + 1];
        Parallel.For(0, rows.Length, r =>
        {
            var row = rows[r] = new();
            double y = _g.OriginY + (j0 + r) * _g.Cell - hair;
            var at = new List<(double X, int Turn)>();
            for (int k = 1; k < ring.Length; k++)
            {
                var p = ring[k - 1]; var q = ring[k];
                if (p.Y > y != q.Y > y) at.Add(((p.X - q.X) * (y - q.Y) / (p.Y - q.Y) + q.X, q.Y > p.Y ? -1 : 1));
            }
            at.Sort();
            int turn = 0;
            for (int m = 0; m + 1 < at.Count; m++)
            {
                turn += at[m].Turn;                 // walking to the right, a line running down is entered counter-clockwise
                if (turn == 0) continue;
                for (int i = Math.Max(0, (int)Math.Ceiling((at[m].X + hair - _g.OriginX) / _g.Cell)); i < _g.Nx && _g.OriginX + i * _g.Cell - hair < at[m + 1].X; i++)
                {
                    int node = (j0 + r) * _g.Nx + i;
                    if (_g.Hard != null && _g.Hard[node]) continue;
                    row.Add((node, (float)Height(_g.OriginX + i * _g.Cell, _g.OriginY + (j0 + r) * _g.Cell, turn > 0 ? -1 : 1, _g.H[node])));
                }
            }
        });
        var changed = NodeRect.Empty;
        foreach (var (node, z) in rows.SelectMany(r => r))
        {
            _g.H[node] = z;
            changed = changed.Union(new(node % _g.Nx, node / _g.Nx, node % _g.Nx, node / _g.Nx));
        }
        return changed;
    }

    bool Free(int node) => _g.Hard == null || !_g.Hard[node];
    bool Joined(int node, int offset) => (_g.Breaks == null || _g.Breaks.Connected(node, offset)) && Free(node) && Free(node + offset);

    double Steepest(NodeRect r)
    {
        double most = 0;
        for (int j = r.J0; j < r.J1; j++)
            for (int i = r.I0; i < r.I1; i++)
            {
                int k = j * _g.Nx + i;
                if (Joined(k, 1)) most = Math.Max(most, Math.Abs(_g.H[k + 1] - _g.H[k]));
                if (Joined(k, _g.Nx)) most = Math.Max(most, Math.Abs(_g.H[k + _g.Nx] - _g.H[k]));
            }
        return most / _g.Cell;
    }

    /// <summary>
    /// Lets earth that lost its wall, as beyond an end that was pulled back, come to rest on a bank no steeper than the ground was before.
    /// Returns the nodes it changed.
    /// </summary>
    public NodeRect Rest()
    {
        if (_area.IsEmpty || Steepest(_area) <= _steep * 1.02) return NodeRect.Empty;
        // The highest ground of this grade that fits under the surface, and the lowest that fits over it, both measured around the walls. Halfway
        // between them lies a bank that cuts as much as it fills, and ground that is flat enough is not touched.
        int w = _area.I1 - _area.I0 + 1, h = _area.J1 - _area.J0 + 1;
        var under = new float[w * h]; var over = new float[w * h];
        for (int j = 0; j < h; j++) for (int i = 0; i < w; i++) under[j * w + i] = -(over[j * w + i] = _g.H[Node(i, j)]);
        Parallel.Invoke(() => Fit(under), () => Fit(over));
        var changed = NodeRect.Empty;
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                int node = Node(i, j); float z = (over[j * w + i] - under[j * w + i]) / 2;
                if (Math.Abs(z - _g.H[node]) < 1e-3) continue;
                _g.H[node] = z;
                changed = changed.Union(new(_area.I0 + i, _area.J0 + j, _area.I0 + i, _area.J0 + j));
            }
        return changed;

        int Node(int i, int j) => (_area.J0 + j) * _g.Nx + _area.I0 + i;

        // Lowers every node to what its neighbours allow, sweeping to and fro until nothing moves.
        void Fit(float[] z)
        {
            float side = (float)(_steep * _g.Cell), corner = side * 1.41421356f;
            bool moved = true;
            for (int pass = 0; pass < 40 && moved; pass++)
            {
                moved = false;
                int d = pass % 2 == 0 ? 1 : -1;
                for (int j = d > 0 ? 0 : h - 1; j >= 0 && j < h; j += d)
                    for (int i = d > 0 ? 0 : w - 1; i >= 0 && i < w; i += d)
                    {
                        int k = j * w + i, node = Node(i, j);
                        if (!Free(node)) continue;
                        float at = z[k];
                        bool a = i - d >= 0 && i - d < w && Joined(node, -d), b = j - d >= 0 && j - d < h && Joined(node, -d * _g.Nx);
                        if (a) at = Math.Min(at, z[k - d] + side);
                        if (b) at = Math.Min(at, z[k - d * w] + side);
                        if (a && b && Joined(node - d, -d * _g.Nx) && Joined(node - d * _g.Nx, -d)) at = Math.Min(at, z[k - d - d * w] + corner);
                        if (b && i + d >= 0 && i + d < w && Joined(node, d) && Joined(node + d, -d * _g.Nx) && Joined(node - d * _g.Nx, d)) at = Math.Min(at, z[k + d - d * w] + corner);
                        if (at < z[k] - 1e-5f) { z[k] = at; moved = true; }
                    }
            }
        }
    }
}
