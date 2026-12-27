namespace LandformBrush.Core;

/// <summary>
/// How far each node is from the brush, measured over connected ground. Where no curve is near this is the plain
/// distance. Near a curve it is the walk around the open ends, so a brush never works through a wall or into a platform.
/// </summary>
public sealed class Reach
{
    readonly Ground _g;
    float[] _d = Array.Empty<float>();
    bool[] _done = Array.Empty<bool>();
    // Nodes waiting, in rings a quarter of a cell wide. Order inside a ring does not matter, and rings are much faster to
    // keep than a sorted queue.
    const float Ring = 0.25f;
    readonly List<List<int>> _rings = new();

    public Reach(Ground ground) => _g = ground;

    public NodeRect Window { get; private set; }

    /// <summary>Distance in feet of a node inside <see cref="Window"/>; infinite when the brush cannot get there.</summary>
    public float this[int i, int j] => _d[(j - Window.J0) * (Window.I1 - Window.I0 + 1) + i - Window.I0];

    /// <summary>Measures from a point out to <paramref name="radius"/>. The ground must have breaks.</summary>
    public void Measure(double x, double y, double radius)
    {
        var br = _g.Breaks!;
        double cu = (x - _g.OriginX) / _g.Cell, cv = (y - _g.OriginY) / _g.Cell, r = radius / _g.Cell;
        Window = new(Math.Max(0, (int)Math.Floor(cu - r) - 1), Math.Max(0, (int)Math.Floor(cv - r) - 1),
            Math.Min(_g.Nx - 1, (int)Math.Ceiling(cu + r) + 1), Math.Min(_g.Ny - 1, (int)Math.Ceiling(cv + r) + 1));
        if (Window.IsEmpty) return;
        int w = Window.I1 - Window.I0 + 1, h = Window.J1 - Window.J0 + 1, n = w * h;
        if (_d.Length < n) { _d = new float[n]; _done = new bool[n]; }
        Array.Fill(_d, float.PositiveInfinity, 0, n);
        Array.Clear(_done, 0, n);
        int last = (int)((r * 1.1 + 4) / Ring) + 1;
        while (_rings.Count <= last) _rings.Add(new());
        foreach (var ring in _rings) ring.Clear();
        void Wait(int k) { int at = (int)(_d[k] / Ring); if (at <= last) _rings[at].Add(k); }

        int ci = Math.Clamp((int)Math.Floor(cu), 0, _g.Nx - 2), cj = Math.Clamp((int)Math.Floor(cv), 0, _g.Ny - 2);
        foreach (int node in br.NodesReachableInCell(cj * _g.Nx + ci, x, y))
        {
            int i = node % _g.Nx, j = node / _g.Nx, k = (j - Window.J0) * w + i - Window.I0;
            if (i < Window.I0 || i > Window.I1 || j < Window.J0 || j > Window.J1) continue;
            _d[k] = Straight(i, j);
            Wait(k);
        }

        // Fast marching, in cells, over uncut edges only.
        for (int at = 0; at <= last && at * Ring <= r * 1.1 + 2; at++)
        for (int next = 0; next < _rings[at].Count; next++)
        {
            int k = _rings[at][next];
            if (_done[k]) continue;
            _done[k] = true;
            int i = k % w, j = k / w, node = (j + Window.J0) * _g.Nx + i + Window.I0;
            if (i > 0) Relax(k - 1, node - 1, br.CutX(node - 1));
            if (i < w - 1) Relax(k + 1, node + 1, br.CutX(node));
            if (j > 0) Relax(k - w, node - _g.Nx, br.CutY(node - _g.Nx));
            if (j < h - 1) Relax(k + w, node + _g.Nx, br.CutY(node));
        }

        void Relax(int k, int node, bool cut)
        {
            if (cut || _done[k]) return;
            int i = k % w, j = k / w;
            float a = float.PositiveInfinity, b = float.PositiveInfinity;
            if (i > 0 && _done[k - 1] && !br.CutX(node - 1)) a = _d[k - 1];
            if (i < w - 1 && _done[k + 1] && !br.CutX(node)) a = Math.Min(a, _d[k + 1]);
            if (j > 0 && _done[k - w] && !br.CutY(node - _g.Nx)) b = _d[k - w];
            if (j < h - 1 && _done[k + w] && !br.CutY(node)) b = Math.Min(b, _d[k + w]);
            float lo = Math.Min(a, b), gap = Math.Abs(a - b);
            float d = gap < 1 ? (a + b + MathF.Sqrt(2 - gap * gap)) / 2 : lo + 1;
            if (d < _d[k]) { _d[k] = d; Wait(k); }
        }

        // Marching overstates distances a little. In plain sight use the exact one, and ease into the detour behind a curve.
        float cell = (float)_g.Cell;
        for (int j = 0, k = 0; j < h; j++)
            for (int i = 0; i < w; i++, k++)
            {
                if (!_done[k]) { _d[k] = float.PositiveInfinity; continue; }
                float s = Straight(i + Window.I0, j + Window.J0);
                _d[k] = (s + Math.Max(0, _d[k] - s - 0.5f - 0.03f * s)) * cell;
            }

        float Straight(int i, int j) => MathF.Sqrt((float)((i - cu) * (i - cu) + (j - cv) * (j - cv)));
    }
}
