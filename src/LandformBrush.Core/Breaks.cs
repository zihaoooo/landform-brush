namespace LandformBrush.Core;

/// <summary>
/// Fixed curves cut into the ground. The grid keeps one height per node; every cell a curve crosses is split along the
/// curve itself, and each point of the curve gets two vertices, one per side.
/// <para>
/// A break vertex owns no height. Its height is a fixed weighted sum of nodes on its own side, so brushes only ever move
/// nodes, and both the mesh and the wall face follow. At an open end the two sides share one vertex and the wall fades out.
/// </para>
/// Curves may not cross themselves or each other.
/// </summary>
public sealed class Breaks
{
    /// <summary>A vertex on a curve. Its height is the weighted sum of <see cref="Nodes"/>.</summary>
    public sealed record Vertex(double X, double Y, int[] Nodes, float[] Weights);

    /// <summary>A stretch of wall face between two points of a curve: vertex ids on its left and right side.</summary>
    public readonly record struct Face(int Left0, int Right0, int Left1, int Right1);

    readonly record struct Crossing(int Left, int Right);
    sealed record Chain(int CellI, int CellJ, int Enter, int Exit, List<(double X, double Y, double S)> Inside, int Curve);

    readonly Ground _g;
    readonly bool[] _cutX, _cutY, _isCut;
    readonly Dictionary<int, List<int>> _cells = new();     // cell -> triangles, as vertex ids
    readonly Dictionary<int, List<int[]>> _parts = new();   // cell -> polygons
    readonly List<Vertex> _vertices = new();
    readonly List<Face> _faces = new();
    readonly List<(int Id, int A, int B, double T)> _between = new();   // vertices waiting for the two ends of their stretch
    readonly List<(int Curve, int Side, double S)> _where = new();      // for each vertex: its curve, 1 left or -1 right or 0 at a tip, feet along
    readonly List<(double X, double Y, double S)[]> _curves = new();
    readonly HashSet<int> _slivers = new();                             // vertices with no node of their own on their edge

    /// <param name="ground">The ground to cut.</param>
    /// <param name="curves">Curves as fine polylines in plan. A curve whose ends meet is closed.</param>
    public Breaks(Ground ground, IEnumerable<IReadOnlyList<(double X, double Y)>> curves)
    {
        _g = ground;
        int n = ground.Nx * ground.Ny;
        _cutX = new bool[n]; _cutY = new bool[n]; _isCut = new bool[n];

        // 1. Walk every curve from cell to cell, recording where it crosses grid edges.
        var chains = new List<Chain>();
        var crossings = new List<(int Edge, double T, bool LeftIsHigh, double X, double Y, double S, int Curve)>();
        foreach (var c in curves) Walk(c, chains, crossings);

        // 2. Give each crossing its two vertices, now that every cut edge is known.
        var byEdge = new Dictionary<int, List<int>>();
        for (int k = 0; k < crossings.Count; k++)
        {
            int e = crossings[k].Edge;
            if (e < 0) continue;
            if (!byEdge.TryGetValue(e, out var l)) byEdge[e] = l = new();
            l.Add(k);
            if ((e & 1) == 0) _cutX[e >> 1] = true; else _cutY[e >> 1] = true;
        }
        var made = new Crossing[crossings.Count];
        foreach (var (edge, list) in byEdge)
        {
            list.Sort((a, b) => crossings[a].T.CompareTo(crossings[b].T));
            for (int p = 0; p < list.Count; p++)
            {
                var c = crossings[list[p]];
                int low = AddCrossing(c.X, c.Y, edge, c.T, high: false, ownNode: p == 0);
                int high = AddCrossing(c.X, c.Y, edge, c.T, high: true, ownNode: p == list.Count - 1);
                made[list[p]] = c.LeftIsHigh ? new(high, low) : new(low, high);
                _where[made[list[p]].Left - FirstId] = (c.Curve, 1, c.S); _where[made[list[p]].Right - FirstId] = (c.Curve, -1, c.S);
            }
        }

        // 3. Split each crossed cell into polygons along its curves, and triangulate them.
        foreach (var cell in chains.GroupBy(c => c.CellJ * _g.Nx + c.CellI)) SplitCell(cell.Key, cell.ToList(), byEdge, made);

        // 4. Every polygon is known: settle the heights that depend on them.
        foreach (var (cell, parts) in _parts)
            foreach (var part in parts)
                foreach (int id in part.Where(_slivers.Contains).ToArray())
                {
                    var nodes = part.Where(n => n < FirstId).ToArray();
                    if (nodes.Length == 0) continue;
                    var v = _vertices[id - FirstId];
                    double Away(int n) { var q = Position(n); return Dist2(q, (v.X, v.Y)); }
                    _vertices[id - FirstId] = CarryOn(nodes.MinBy(Away), v.X, v.Y);
                    _slivers.Remove(id);
                }
        foreach (var (id, a, b, t) in _between) _vertices[id - FirstId] = Mix(_vertices[id - FirstId], a, b, t);
        Fixed = new float[_vertices.Count];
        Array.Fill(Fixed, float.NaN);
    }

    /// <summary>Heights set by a wall or a platform in place of the ground beside the curve; not a number where the ground decides.</summary>
    public float[] Fixed { get; }
    /// <summary>How far a leaning wall moves each vertex in plan, or null when every wall is upright.</summary>
    public float[]? Dx { get; internal set; }
    public float[]? Dy { get; internal set; }

    /// <summary>The curve a vertex lies on, its side (1 left, -1 right, 0 at an open end) and how many feet along.</summary>
    public (int Curve, int Side, double S) Where(int id) => _where[id - FirstId];
    /// <summary>A curve as it was cut, a hair away from grid lines, with the feet along it at each point.</summary>
    public IReadOnlyList<(double X, double Y, double S)> Curve(int curve) => _curves[curve];

    public IReadOnlyList<Vertex> Vertices => _vertices;
    public IReadOnlyList<Face> Faces => _faces;
    public int FirstId => _g.Nx * _g.Ny;

    public bool IsCut(int cell) => _isCut[cell];
    /// <summary>Whether the edge from a node to the next one in x is cut.</summary>
    public bool CutX(int node) => _cutX[node];
    /// <summary>Whether the edge from a node to the next one in y is cut.</summary>
    public bool CutY(int node) => _cutY[node];
    /// <summary>Triangles of a cut cell. An id below <see cref="FirstId"/> is a node; the rest are break vertices.</summary>
    public IReadOnlyList<int> Triangles(int cell) => _cells[cell];

    public bool AnyCut(NodeRect r)
    {
        for (int j = Math.Max(0, r.J0); j <= Math.Min(_g.Ny - 1, r.J1); j++)
            if (Array.IndexOf(_isCut, true, j * _g.Nx + Math.Max(0, r.I0), Math.Min(_g.Nx - 1, r.I1) - Math.Max(0, r.I0) + 1) >= 0) return true;
        return false;
    }

    public double Height(int id)
    {
        if (id < FirstId) return _g.Z[id];
        float set = Fixed[id - FirstId];
        return float.IsNaN(set) ? Height(id, _g.Z) : set;
    }

    /// <summary>The height that the ground beside the curve gives a vertex, for any set of node heights.</summary>
    public double Height(int id, float[] h)
    {
        if (id < FirstId) return h[id];
        var v = _vertices[id - FirstId];
        double z = 0;
        for (int k = 0; k < v.Nodes.Length; k++) z += v.Weights[k] * h[v.Nodes[k]];
        return z;
    }

    /// <summary>Where a node or vertex is drawn: its position, moved by the lean of a wall.</summary>
    public (double X, double Y) Place(int id)
    {
        var p = Position(id);
        if (id < FirstId) return _g.Dx == null ? p : (p.X + _g.Dx[id], p.Y + _g.Dy![id]);
        return Dx == null ? p : (p.X + Dx[id - FirstId], p.Y + Dy![id - FirstId]);
    }

    /// <summary>Height at a point of a cut cell, on the triangle that holds it.</summary>
    internal double HeightAt(int cell, double x, double y, float[] h)
    {
        var t = _cells[cell];
        double best = double.NegativeInfinity, z = h[cell];
        for (int k = 0; k < t.Count; k += 3)
        {
            var a = Position(t[k]); var b = Position(t[k + 1]); var c = Position(t[k + 2]);
            double area = Cross(a, b, c), u = Cross(b, c, (x, y)) / area, v = Cross(c, a, (x, y)) / area, w = 1 - u - v;
            double least = Math.Min(u, Math.Min(v, w));
            if (least <= best) continue;
            best = least;
            double Of(int id) => ReferenceEquals(h, _g.Z) ? Height(id) : Height(id, h);
            z = u * Of(t[k]) + v * Of(t[k + 1]) + w * Of(t[k + 2]);
            if (least >= 0) break;
        }
        return z;
    }

    public (double X, double Y) Position(int id)
    {
        if (id >= FirstId) { var v = _vertices[id - FirstId]; return (v.X, v.Y); }
        return (_g.OriginX + id % _g.Nx * _g.Cell, _g.OriginY + id / _g.Nx * _g.Cell);
    }

    /// <summary>The nodes of a cell that a point can reach without crossing a curve.</summary>
    internal IEnumerable<int> NodesReachableInCell(int cell, double x, double y)
    {
        if (_isCut[cell])
            foreach (var part in _parts[cell])
                if (Inside(part, x, y))
                {
                    foreach (int id in part) if (id < FirstId) yield return id;
                    yield break;
                }
        yield return cell; yield return cell + 1; yield return cell + _g.Nx; yield return cell + _g.Nx + 1;
    }

    // ---- 1. walking ----

    void Walk(IReadOnlyList<(double X, double Y)> curve, List<Chain> chains, List<(int, double, bool, double, double, double, int)> crossings)
    {
        int curveIndex = _curves.Count;
        _curves.Add(Array.Empty<(double, double, double)>());
        // Work in cells. Points are kept a hair off the grid lines so that "which cell" always has an answer.
        const double hair = 1e-4;
        var p = new List<(double X, double Y)>();
        foreach (var (x, y) in curve)
        {
            var q = (Off((x - _g.OriginX) / _g.Cell), Off((y - _g.OriginY) / _g.Cell));
            if (p.Count == 0 || Math.Abs(p[^1].X - q.Item1) + Math.Abs(p[^1].Y - q.Item2) > 1e-9) p.Add(q);
        }
        if (p.Count < 2) return;
        bool closed = p.Count > 3 && Math.Abs(p[0].X - p[^1].X) + Math.Abs(p[0].Y - p[^1].Y) < 1e-3;
        if (closed) p[^1] = p[0];

        var run = new double[p.Count];              // feet along
        for (int k = 1; k < p.Count; k++) run[k] = run[k - 1] + _g.Cell * Math.Sqrt((p[k].X - p[k - 1].X) * (p[k].X - p[k - 1].X) + (p[k].Y - p[k - 1].Y) * (p[k].Y - p[k - 1].Y));
        _curves[curveIndex] = p.Select((q, k) => { var w = World(q); return (w.Item1, w.Item2, run[k]); }).ToArray();

        int ci = (int)Math.Floor(p[0].X), cj = (int)Math.Floor(p[0].Y), enter = -1;
        var inside = new List<(double, double, double)> { _curves[curveIndex][0] };
        var mine = new List<Chain>();
        for (int s = 1; s < p.Count; s++)
        {
            var (ax, ay) = p[s - 1]; var (bx, by) = p[s];
            int ti = (int)Math.Floor(bx), tj = (int)Math.Floor(by);
            int si = Math.Sign(ti - ci), sj = Math.Sign(tj - cj);
            while (ci != ti || cj != tj)
            {
                double tx = ci == ti ? double.PositiveInfinity : ((si > 0 ? ci + 1 : ci) - ax) / (bx - ax);
                double ty = cj == tj ? double.PositiveInfinity : ((sj > 0 ? cj + 1 : cj) - ay) / (by - ay);
                int id = crossings.Count;
                double wx, wy, t; int edge; bool leftIsHigh;
                if (tx <= ty)
                {
                    int line = si > 0 ? ci + 1 : ci;
                    t = Math.Clamp(ay + tx * (by - ay) - cj, hair, 1 - hair);
                    (wx, wy) = (line, cj + t);
                    edge = InGrid(line, cj) && InGrid(line, cj + 1) ? (cj * _g.Nx + line) * 2 + 1 : -1;
                    leftIsHigh = si > 0;
                    Finish(id); ci += si;
                }
                else
                {
                    int line = sj > 0 ? cj + 1 : cj;
                    t = Math.Clamp(ax + ty * (bx - ax) - ci, hair, 1 - hair);
                    (wx, wy) = (ci + t, line);
                    edge = InGrid(ci, line) && InGrid(ci + 1, line) ? (line * _g.Nx + ci) * 2 : -1;
                    leftIsHigh = sj < 0;
                    Finish(id); cj += sj;
                }
                var w = World((wx, wy));
                crossings.Add((edge, t, leftIsHigh, w.Item1, w.Item2, run[s - 1] + (run[s] - run[s - 1]) * Math.Clamp(Math.Min(tx, ty), 0, 1), curveIndex));
                enter = id;
                inside = new();
            }
            inside.Add(_curves[curveIndex][s]);
        }
        void Finish(int exit) => mine.Add(new(ci, cj, enter, exit, inside, curveIndex));
        Finish(-1);
        if (mine.Count < 2) return;                 // the whole curve sits inside one cell
        if (closed)
        {
            // The curve started somewhere inside a cell: join its last and first stretch.
            var last = mine[^1]; var first = mine[0];
            mine.RemoveAt(mine.Count - 1);
            mine[0] = first with { Enter = last.Enter, Inside = last.Inside.Take(last.Inside.Count - 1).Concat(first.Inside).ToList() };
        }
        chains.AddRange(mine.Where(c => c.CellI >= 0 && c.CellJ >= 0 && c.CellI < _g.Nx - 1 && c.CellJ < _g.Ny - 1));

        static double Off(double v) { double r = Math.Round(v); return Math.Abs(v - r) < hair ? r + 2 * hair : v; }
        (double, double) World((double X, double Y) q) => (_g.OriginX + q.X * _g.Cell, _g.OriginY + q.Y * _g.Cell);
        bool InGrid(int i, int j) => i >= 0 && j >= 0 && i < _g.Nx && j < _g.Ny;
    }

    // ---- 2. heights at the curve ----

    // The height where a curve crosses a grid edge, seen from one side: the ground on that side carried on in a straight line.
    int AddCrossing(double x, double y, int edge, double t, bool high, bool ownNode)
    {
        bool alongY = (edge & 1) == 1;
        int lowNode = edge >> 1, step = alongY ? _g.Nx : 1, side = alongY ? 1 : _g.Nx;
        int a = lowNode, b = lowNode + step;
        if (!ownNode)                               // a sliver of ground between two crossings: settled in step 4
        {
            int id = Add(x, y, (a, 1 - t), (b, t));
            _slivers.Add(id);
            return id;
        }
        int own = high ? b : a, back = high ? step : -step;
        double d = high ? 1 - t : t;
        if (Connected(own, back)) return Add(x, y, (own, 1 + d), (own + back, -d));
        foreach (int s in new[] { side, -side })    // the node behind is cut off: borrow the slope beside it
            if (Connected(own, s) && Connected(own + s, back)) return Add(x, y, (own, 1), (own + s, d), (own + s + back, -d));
        return Add(x, y, (own, 1));
    }

    // The height at a point near a node, carried on from the slope behind the node in both directions.
    Vertex CarryOn(int node, double x, double y)
    {
        var (nx, ny) = Position(node);
        var sum = new Dictionary<int, double> { [node] = 1 };
        foreach (var (d, step) in new[] { ((x - nx) / _g.Cell, 1), ((y - ny) / _g.Cell, _g.Nx) })
        {
            int back = d > 0 ? -step : step, ahead = -back;
            double w = Math.Abs(d);
            if (Connected(node, back)) { sum[node] += w; sum[node + back] = sum.GetValueOrDefault(node + back) - w; }
            else if (Connected(node, ahead)) { sum[node] -= w; sum[node + ahead] = sum.GetValueOrDefault(node + ahead) + w; }
        }
        return new(x, y, sum.Keys.ToArray(), sum.Values.Select(w => (float)w).ToArray());
    }

    int Add(double x, double y, params (int Node, double W)[] sum)
    {
        _where.Add((-1, 0, 0));
        _vertices.Add(new(x, y, sum.Select(s => s.Node).ToArray(), sum.Select(s => (float)s.W).ToArray()));
        return FirstId + _vertices.Count - 1;
    }

    /// <summary>Whether a node and its neighbour at the given offset (±1 or ±Nx) are joined by uncut ground.</summary>
    internal bool Connected(int node, int offset)
    {
        int i = node % _g.Nx, j = node / _g.Nx;
        if (offset == 1) return i + 1 < _g.Nx && !_cutX[node];
        if (offset == -1) return i > 0 && !_cutX[node - 1];
        if (offset == _g.Nx) return j + 1 < _g.Ny && !_cutY[node];
        return j > 0 && !_cutY[node - _g.Nx];
    }

    // ---- 3. splitting cells ----

    void SplitCell(int cell, List<Chain> chains, Dictionary<int, List<int>> byEdge, Crossing[] made)
    {
        int nx = _g.Nx;
        // The rim of the cell, counter-clockwise: corners, and the crossings between them.
        var rim = new List<(int Node, int Cross)>();
        void Side(int corner, int edge, bool forward)
        {
            rim.Add((corner, -1));
            if (byEdge.TryGetValue(edge, out var l)) foreach (int k in forward ? l : Enumerable.Reverse(l)) rim.Add((-1, k));
        }
        Side(cell, cell * 2, true);
        Side(cell + 1, (cell + 1) * 2 + 1, true);
        Side(cell + nx + 1, (cell + nx) * 2, false);
        Side(cell + nx, cell * 2 + 1, false);

        // Vertices along each curve stretch, left and right, shared by the polygons and the wall face.
        var left = new List<int>[chains.Count]; var right = new List<int>[chains.Count];
        var from = new Dictionary<int, (int Chain, bool Forward)>();
        for (int c = 0; c < chains.Count; c++)
        {
            (left[c], right[c]) = Stretch(cell, chains[c], made);
            if (chains[c].Enter >= 0) from[chains[c].Enter] = (c, true);
            if (chains[c].Exit >= 0) from[chains[c].Exit] = (c, false);
            for (int k = 1; k < left[c].Count; k++) _faces.Add(new(left[c][k - 1], right[c][k - 1], left[c][k], right[c][k]));
        }

        // Trace the polygons: follow the rim, and at each crossing turn along the curve, keeping the ground on the left.
        var parts = new List<int[]>();
        var seen = new bool[rim.Count];             // rim items already left behind
        for (int start = 0; start < rim.Count; start++)
        {
            if (seen[start]) continue;
            var poly = new List<int>();
            int at = start;
            if (rim[at].Cross >= 0) { var (c, f) = from[rim[at].Cross]; poly.Add(f ? right[c][0] : left[c][^1]); }
            else poly.Add(rim[at].Node);
            while (true)
            {
                seen[at] = true;
                int next = (at + 1) % rim.Count;
                if (rim[next].Cross < 0)
                {
                    if (next == start) break;
                    poly.Add(rim[next].Node);
                    at = next;
                    continue;
                }
                var (c, forward) = from[rim[next].Cross];
                var ch = chains[c];
                int far = forward ? ch.Exit : ch.Enter;
                if (forward) poly.AddRange(left[c]); else poly.AddRange(Enumerable.Reverse(right[c]));
                if (far < 0)                        // an open end: round the tip and come back on the other side
                {
                    poly.AddRange(forward ? Enumerable.Reverse(right[c]).Skip(1) : left[c].Skip(1));
                    at = next;
                }
                else at = rim.FindIndex(r => r.Cross == far);
                if (at == start) { poly.RemoveAt(poly.Count - 1); break; }
            }
            parts.Add(poly.ToArray());
        }
        var tris = new List<int>();
        foreach (var part in parts) Triangulate(part, tris);
        _parts[cell] = parts;
        _cells[cell] = tris;
        _isCut[cell] = true;
    }

    (List<int> Left, List<int> Right) Stretch(int cell, Chain c, Crossing[] made)
    {
        var l = new List<int>(); var r = new List<int>();
        var pts = c.Inside;
        int tip = c.Enter < 0 ? 0 : c.Exit < 0 ? pts.Count - 1 : -1;
        int tipId = tip >= 0 ? AddTip(cell, pts[tip].X, pts[tip].Y) : -1;
        if (tip >= 0) _where[tipId - FirstId] = (c.Curve, 0, pts[tip].S);
        var a = c.Enter >= 0 ? made[c.Enter] : new(tipId, tipId);
        var b = c.Exit >= 0 ? made[c.Exit] : new(tipId, tipId);
        var (ax, ay) = Position(a.Left); var (bx, by) = Position(b.Left);

        // Heights between the two ends run straight along the curve.
        var run = new double[pts.Count];
        double total = 0, px = ax, py = ay;
        for (int k = 0; k < pts.Count; k++)
        {
            total += Math.Sqrt((pts[k].X - px) * (pts[k].X - px) + (pts[k].Y - py) * (pts[k].Y - py));
            run[k] = total; (px, py) = (pts[k].X, pts[k].Y);
        }
        total += Math.Sqrt((bx - px) * (bx - px) + (by - py) * (by - py));
        l.Add(a.Left); r.Add(a.Right);
        for (int k = 0; k < pts.Count; k++)
        {
            if (k == tip) continue;
            double t = total > 0 ? run[k] / total : 0;
            l.Add(Between(pts[k], a.Left, b.Left, t, c.Curve, 1)); r.Add(Between(pts[k], a.Right, b.Right, t, c.Curve, -1));
        }
        l.Add(b.Left); r.Add(b.Right);
        return (l, r);
    }

    int AddTip(int cell, double x, double y)
    {
        double u = (x - _g.OriginX) / _g.Cell - cell % _g.Nx, v = (y - _g.OriginY) / _g.Cell - cell / _g.Nx;
        return Add(x, y, (cell, (1 - u) * (1 - v)), (cell + 1, u * (1 - v)), (cell + _g.Nx, (1 - u) * v), (cell + _g.Nx + 1, u * v));
    }

    int Between((double X, double Y, double S) p, int a, int b, double t, int curve, int side)
    {
        int id = Add(p.X, p.Y);
        _where[id - FirstId] = (curve, side, p.S);
        _between.Add((id, a, b, t));
        return id;
    }

    Vertex Mix(Vertex at, int a, int b, double t)
    {
        var va = _vertices[a - FirstId]; var vb = _vertices[b - FirstId];
        var sum = va.Nodes.Select((n, k) => (Node: n, W: va.Weights[k] * (1 - t)))
            .Concat(vb.Nodes.Select((n, k) => (Node: n, W: vb.Weights[k] * t)))
            .GroupBy(s => s.Node).Select(s => (Node: s.Key, W: s.Sum(q => q.W))).ToArray();
        return at with { Nodes = sum.Select(s => s.Node).ToArray(), Weights = sum.Select(s => (float)s.W).ToArray() };
    }

    // Ear clipping. The polygons are small, and may touch themselves along an open end.
    void Triangulate(int[] part, List<int> tris)
    {
        var ids = part.ToList();
        var pos = ids.ToDictionary(id => id, Position);
        while (ids.Count >= 3)
        {
            int best = -1; double bestShape = -1;
            for (int k = 0; k < ids.Count; k++)
            {
                var a = pos[ids[(k + ids.Count - 1) % ids.Count]]; var b = pos[ids[k]]; var c = pos[ids[(k + 1) % ids.Count]];
                double area = Cross(a, b, c);
                if (area <= 1e-12 * _g.Cell * _g.Cell) continue;
                if (ids.Any(id => { var q = pos[id]; return q != a && q != b && q != c && Cross(a, b, q) >= 0 && Cross(b, c, q) >= 0 && Cross(c, a, q) >= 0; })) continue;
                double longest = Math.Max(Dist2(a, b), Math.Max(Dist2(b, c), Dist2(c, a)));
                if (area / longest > bestShape) { bestShape = area / longest; best = k; }
            }
            if (best < 0) return;                   // only slivers without area are left
            tris.Add(ids[(best + ids.Count - 1) % ids.Count]); tris.Add(ids[best]); tris.Add(ids[(best + 1) % ids.Count]);
            ids.RemoveAt(best);
        }
    }

    bool Inside(int[] part, double x, double y)
    {
        bool odd = false;
        for (int k = 0, m = part.Length - 1; k < part.Length; m = k++)
        {
            var a = Position(part[k]); var b = Position(part[m]);
            if (a.Y > y != b.Y > y && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X) odd = !odd;
        }
        return odd;
    }

    static double Cross((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) =>
        (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
    static double Dist2((double X, double Y) a, (double X, double Y) b) =>
        (b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y);
}
