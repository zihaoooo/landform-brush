namespace LandformBrush.Core;

/// <summary>Makes a ground from landform that already exists, and changes how fine a ground is.</summary>
public static class Terrain
{
    static readonly double[] Cells = { 0.25, 0.5, 1, 2, 3, 5, 10, 20, 50, 100, 200, 500 };

    /// <summary>The smallest cell from a list of round sizes that covers an area with about this many cells.</summary>
    public static double CellFor(double width, double depth, double cells)
    {
        double least = Math.Sqrt(width * depth / cells) * 0.98;
        return Cells.FirstOrDefault(c => c >= least, Cells[^1]);
    }

    /// <summary>One foot where the relief is that of a site, and wider on mountains, so there are at most 150 levels.</summary>
    public static double IntervalFor(Ground g)
    {
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (float h in g.H) { lo = Math.Min(lo, h); hi = Math.Max(hi, h); }
        return new double[] { 1, 2, 5, 10, 20, 50, 100 }.FirstOrDefault(i => (hi - lo) / i <= 150, 200);
    }

    /// <summary>
    /// The upper surface of a set of triangles, in feet, read at the nodes of a grid that starts at the lowest x and y.
    /// Cells whose middle no triangle covers are missing. Null when there is nothing to cover.
    /// </summary>
    /// <param name="points">x, y and z of each vertex.</param>
    /// <param name="triangles">Three vertex indices per triangle.</param>
    public static Ground? FromTriangles((double X, double Y, double Z)[] points, int[] triangles, double cell)
    {
        if (triangles.Length < 3) return null;
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        foreach (int v in triangles)
        {
            var p = points[v];
            x0 = Math.Min(x0, p.X); x1 = Math.Max(x1, p.X); y0 = Math.Min(y0, p.Y); y1 = Math.Max(y1, p.Y);
        }
        int nx = Count(x1 - x0, cell), ny = Count(y1 - y0, cell);
        var g = new Ground(nx, ny, cell, x0, y0);
        Array.Fill(g.H, float.NaN);
        Read(points, triangles, x0, y0, cell, nx, ny, g.H);
        var middle = new float[nx * ny];
        Array.Fill(middle, float.NaN);
        Read(points, triangles, x0 + cell / 2, y0 + cell / 2, cell, nx, ny, middle);
        var missing = new bool[nx * ny];
        int gone = 0;
        for (int j = 0; j < ny - 1; j++)
            for (int i = 0; i < nx - 1; i++)
                if (float.IsNaN(middle[j * nx + i])) { missing[j * nx + i] = true; gone++; }
        if (gone == (nx - 1) * (ny - 1) || !Fill(g.H, nx, ny, 2 * (float)cell)) return null;
        if (gone > 0) g.Missing = missing;
        g.Interval = IntervalFor(g);
        return g;
    }

    /// <summary>
    /// The ground through contours, from a triangulation of points along them. Plain triangles would cut off every summit,
    /// hollow, ridge and saddle, so the ground is bent through the contours like a thin plate, and kept short of the next one.
    /// </summary>
    public static Ground? FromContourTriangles((double X, double Y, double Z)[] points, int[] triangles, double cell)
    {
        triangles = WithoutRimSlivers(points, triangles);
        if (FromTriangles(points, triangles, cell) is not { } g) return null;
        var levels = points.Select(p => p.Z).Distinct().Order().ToArray();
        double step = levels.Zip(levels.Skip(1), (a, b) => b - a).Where(d => d > 1e-3).DefaultIfEmpty(0).Min();
        if (step == 0) return g;
        var flat = new float[g.H.Length];
        var bent = Bend(points, triangles, g.OriginX, g.OriginY, cell, g.Nx, g.Ny, flat);
        float limit = 0.9f * (float)step;
        for (int k = 0; k < bent.Length; k++) g.H[k] = float.IsNaN(flat[k]) ? bent[k] : Math.Clamp(bent[k], flat[k] - limit, flat[k] + limit);
        return g;
    }

    // Contours cut at the site's edge end a hair off one line, and the triangulation closes those gaps with long thin
    // triangles that span many contours. They are peeled from the outside in.
    static int[] WithoutRimSlivers((double X, double Y, double Z)[] p, int[] triangles)
    {
        int count = triangles.Length / 3;
        var sides = new Dictionary<(int, int), (int A, int B)>();
        for (int t = 0; t < count; t++)
            for (int e = 0; e < 3; e++)
            {
                var side = Side(t, e);
                sides[side] = sides.TryGetValue(side, out var s) ? (s.A, t) : (t, -1);
            }
        var gone = new bool[count];
        var todo = new Stack<int>(Enumerable.Range(0, count));
        while (todo.TryPop(out int t))
        {
            if (gone[t] || !Enumerable.Range(0, 3).Any(e => Open(t, e) && Thin(t, e))) continue;
            gone[t] = true;
            for (int e = 0; e < 3; e++) if (Other(t, e) is >= 0 and int o) todo.Push(o);
        }
        return Enumerable.Range(0, count).Where(t => !gone[t]).SelectMany(t => new[] { triangles[3 * t], triangles[3 * t + 1], triangles[3 * t + 2] }).ToArray();

        (int, int) Side(int t, int e)
        {
            int a = triangles[3 * t + e], b = triangles[3 * t + (e + 1) % 3];
            return a < b ? (a, b) : (b, a);
        }
        int Other(int t, int e) { var (a, b) = sides[Side(t, e)]; return a == t ? b : a; }
        bool Open(int t, int e) => Other(t, e) is var o && (o < 0 || gone[o]);
        bool Thin(int t, int e)
        {
            var (a, b, c) = (p[triangles[3 * t + e]], p[triangles[3 * t + (e + 1) % 3]], p[triangles[3 * t + (e + 2) % 3]]);
            double dx = b.X - a.X, dy = b.Y - a.Y;
            return Math.Abs(dx * (c.Y - a.Y) - dy * (c.X - a.X)) < 0.02 * (dx * dx + dy * dy);
        }
    }

    // Holds the nodes beside the points and lets the others settle, starting from the same thing at twice the cell.
    // Hands back the triangles' own heights in flat, empty where there is no triangle.
    static float[] Bend((double X, double Y, double Z)[] points, int[] triangles, double x0, double y0, double cell, int nx, int ny, float[] flat)
    {
        Array.Fill(flat, float.NaN);
        Read(points, triangles, x0, y0, cell, nx, ny, flat);
        var h = (float[])flat.Clone();
        var held = new bool[h.Length];
        foreach (var p in points)
        {
            int k = Math.Clamp((int)Math.Round((p.Y - y0) / cell), 0, ny - 1) * nx + Math.Clamp((int)Math.Round((p.X - x0) / cell), 0, nx - 1);
            if (!float.IsNaN(flat[k])) held[k] = true;
        }
        if (Math.Min(nx, ny) < 24) { if (!Fill(h, nx, ny)) Array.Fill(h, 0); }
        else
        {
            int mx = nx / 2 + 1, my = ny / 2 + 1;
            var wide = Bend(points, triangles, x0, y0, cell * 2, mx, my, new float[mx * my]);
            for (int k = 0; k < h.Length; k++)
            {
                if (held[k]) continue;
                int i = k % nx, j = k / nx, a = i / 2, b = j / 2, c = Math.Min(a + i % 2, mx - 1), d = Math.Min(b + j % 2, my - 1);
                h[k] = (wide[b * mx + a] + wide[b * mx + c] + wide[d * mx + a] + wide[d * mx + c]) / 4;
            }
        }
        // Rows three apart do not read each other, so each third settles in parallel.
        for (int pass = 0; pass < 60; pass++)
            for (int third = 0; third < 3; third++)
                Parallel.For(0, (ny + 2 - third) / 3, q =>
                {
                    int j = q * 3 + third;
                    int m = j * nx, s = m - nx, n = m + nx, ss = s - nx, nn = n + nx;
                    bool inner = j > 1 && j < ny - 2;
                    for (int i = 0; i < nx; i++)
                    {
                        if (held[m + i]) continue;
                        h[m + i] = inner && i > 1 && i < nx - 2
                            ? (8 * (h[m + i - 1] + h[m + i + 1] + h[s + i] + h[n + i]) - 2 * (h[s + i - 1] + h[s + i + 1] + h[n + i - 1] + h[n + i + 1])
                                - (h[m + i - 2] + h[m + i + 2] + h[ss + i] + h[nn + i])) / 20
                            : AtEdge(h, nx, ny, i, j);
                    }
                });
        return h;
    }

    // The same settling beside the edge of the grid, from the bends that lie wholly inside it, so a plane stays a plane.
    static float AtEdge(float[] h, int nx, int ny, int i, int j)
    {
        int k = j * nx + i;
        float sum = 0, weight = 0;
        void Line(int at, int count, int step)
        {
            if (at >= 1 && at < count - 1) { sum += 2 * (h[k - step] + h[k + step]); weight += 4; }
            if (at >= 2) { sum += 2 * h[k - step] - h[k - 2 * step]; weight++; }
            if (at < count - 2) { sum += 2 * h[k + step] - h[k + 2 * step]; weight++; }
        }
        Line(i, nx, 1);
        Line(j, ny, nx);
        for (int b = -1; b <= 1; b += 2)
            for (int a = -1; a <= 1; a += 2)
            {
                if (i + a < 0 || i + a >= nx || j + b < 0 || j + b >= ny) continue;
                sum += 2 * (h[k + a] + h[k + b * nx] - h[k + a + b * nx]); weight += 2;
            }
        return sum / weight;
    }

    /// <summary>The same landform with another cell size.</summary>
    public static Ground Resample(Ground g, double cell)
    {
        var to = new Ground(Count(g.Width, cell), Count(g.Depth, cell), cell, g.OriginX, g.OriginY) { Interval = g.Interval };
        Parallel.For(0, to.Ny, j =>
        {
            for (int i = 0; i < to.Nx; i++) to.H[j * to.Nx + i] = (float)g.HeightAt(to.OriginX + i * cell, to.OriginY + j * cell, g.H);
        });
        if (g.Missing == null) return to;
        to.Missing = new bool[to.H.Length];
        for (int j = 0; j < to.Ny - 1; j++)
            for (int i = 0; i < to.Nx - 1; i++)
                to.Missing[j * to.Nx + i] = !g.OnSite(to.OriginX + (i + 0.5) * cell, to.OriginY + (j + 0.5) * cell);
        return to;
    }

    static int Count(double length, double cell) => Math.Max(1, (int)Math.Ceiling(length / cell - 0.01)) + 1;

    static void Read((double X, double Y, double Z)[] points, int[] triangles, double x0, double y0, double cell, int nx, int ny, float[] h)
    {
        for (int t = 0; t + 2 < triangles.Length; t += 3)
        {
            var a = points[triangles[t]]; var b = points[triangles[t + 1]]; var c = points[triangles[t + 2]];
            // In grid units, so that a node on a shared edge is caught by both triangles despite rounding.
            double ax = (a.X - x0) / cell, ay = (a.Y - y0) / cell, bx = (b.X - x0) / cell, by = (b.Y - y0) / cell, cx = (c.X - x0) / cell, cy = (c.Y - y0) / cell;
            double area = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
            if (Math.Abs(area) < 1e-12) continue;               // standing upright
            const double slip = 1e-5;
            int i0 = Math.Max(0, (int)Math.Ceiling(Math.Min(ax, Math.Min(bx, cx)) - slip)), i1 = Math.Min(nx - 1, (int)Math.Floor(Math.Max(ax, Math.Max(bx, cx)) + slip));
            int j0 = Math.Max(0, (int)Math.Ceiling(Math.Min(ay, Math.Min(by, cy)) - slip)), j1 = Math.Min(ny - 1, (int)Math.Floor(Math.Max(ay, Math.Max(by, cy)) + slip));
            // How far outside an edge still counts, as a share of the triangle's height over that edge.
            double la = slip * Math.Sqrt((cx - bx) * (cx - bx) + (cy - by) * (cy - by)) / Math.Abs(area);
            double lb = slip * Math.Sqrt((ax - cx) * (ax - cx) + (ay - cy) * (ay - cy)) / Math.Abs(area);
            double lc = slip * Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay)) / Math.Abs(area);
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                {
                    double u = ((bx - i) * (cy - j) - (cx - i) * (by - j)) / area;
                    double v = ((cx - i) * (ay - j) - (ax - i) * (cy - j)) / area;
                    double w = 1 - u - v;
                    if (u < -la || v < -lb || w < -lc) continue;
                    u = Math.Max(u, 0); v = Math.Max(v, 0); w = Math.Max(w, 0);
                    float z = (float)((u * a.Z + v * b.Z + w * c.Z) / (u + v + w));
                    ref float at = ref h[j * nx + i];
                    if (!(at >= z)) at = z;                     // also true while the node is empty
                }
        }
    }

    // Gives every empty node a height: the first ring carries the slope on, the rest take the height of their neighbour.
    static bool Fill(float[] h, int nx, int ny, float most = float.MaxValue)
    {
        var todo = new List<int>();
        var known = Array.ConvertAll(h, z => !float.IsNaN(z));
        Span<(int, int)> sides = stackalloc[] { (-1, 0), (1, 0), (0, -1), (0, 1) };
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                int k = j * nx + i;
                if (known[k]) continue;
                double sum = 0; int n = 0;
                foreach (var (a, b) in sides)
                {
                    if (!Has(i + a, j + b)) continue;
                    float near = h[k + a + b * nx];
                    float rise = Has(i + 2 * a, j + 2 * b) ? near - h[k + 2 * a + 2 * b * nx] : 0;
                    sum += near + (Math.Abs(rise) < most ? rise : 0); n++;      // a steep rim does not run on
                }
                if (n > 0) { h[k] = (float)(sum / n); todo.Add(k); }
            }
        if (todo.Count == 0) return !known.Contains(false);
        foreach (int k in todo) known[k] = true;
        for (int at = 0; at < todo.Count; at++)
        {
            int k = todo[at], i = k % nx, j = k / nx;
            foreach (var (a, b) in sides)
            {
                int x = i + a, y = j + b, m = y * nx + x;
                if (x < 0 || y < 0 || x >= nx || y >= ny || known[m]) continue;
                h[m] = h[k]; known[m] = true; todo.Add(m);
            }
        }
        return true;

        bool Has(int x, int y) => x >= 0 && y >= 0 && x < nx && y < ny && known[y * nx + x];
    }
}
