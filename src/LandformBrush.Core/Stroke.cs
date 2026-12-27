using System.Numerics;
using System.Runtime.InteropServices;

namespace LandformBrush.Core;

public enum BrushTool { Raise, Dig, Level, Smooth }

/// <summary>
/// One brush stroke, from press to release. Earth is laid by time and path, never by the number of mouse events, so a
/// stroke feels the same on every machine. All lengths are in feet.
/// </summary>
public sealed partial class Stroke
{
    /// <summary>Feet per second at the middle of a still brush, per foot of radius: every size builds the same shape.</summary>
    public const double RaiseRate = 0.3;
    /// <summary>The feather each tool starts with, from 0 for a clean edge to 1 for the softest.</summary>
    public static double DefaultFeather(BrushTool tool) => tool == BrushTool.Level ? 0.45 : 0.8;
    /// <summary>
    /// The part of the radius that works at full strength. Level always keeps a level middle, a fifth of the brush at the softest. The other tools lose
    /// their flat core at 0.4, and a higher feather draws the mound in towards its middle, with an ever longer, gentler foot.
    /// </summary>
    public static double Core(BrushTool tool, double feather) => Math.Max(0, 1 - feather * (tool == BrushTool.Level ? 0.8 : 2.5));

    readonly Ground _g;
    readonly float _r;
    readonly Reach? _reach;
    readonly Dictionary<int, float[]> _before = new();      // tile -> heights before the stroke
    readonly Dictionary<int, float[]> _weight = new();      // tile -> how far Level has come, 0 to 1
    readonly double _rate, _settle;
    readonly float _core, _perFall, _shoulder;              // the profile: its flat part, 1 / the fall of 1 - d², its shape
    double _x, _y;
    float[]? _startHeights;

    /// <param name="power">How many times <see cref="RaiseRate"/> earth moves.</param>
    /// <param name="settle">Seconds Level needs under the brush to arrive; 0 is at once.</param>
    /// <param name="evening">How fast Smooth works: the share of the way to the average covered per second, for a short moment.</param>
    /// <param name="feather">See <see cref="DefaultFeather"/>.</param>
    public Stroke(Ground ground, BrushTool tool, double radius, double x, double y, double power = 1, double settle = 0, double evening = 6, double? feather = null)
    {
        _g = ground; Tool = tool; _r = (float)radius; _x = x; _y = y;
        _rate = (tool == BrushTool.Dig ? -1 : 1) * RaiseRate * radius * power;
        _settle = settle; _evening = (float)evening;
        double soft = Math.Clamp(feather ?? DefaultFeather(tool), 0, 1);
        // Even a clean edge falls over two cells, so that it reads as a line and not as steps of the grid.
        _core = (float)Math.Max(0, Math.Min(Core(tool, soft), 1 - 2 * ground.Cell / radius));
        _perFall = 1 / (1 - _core * _core);
        _shoulder = (float)Math.Min(1, (0.8 - soft) / 0.4);
        if (ground.Breaks != null) _reach = new Reach(ground);
        Target = (float)ground.HeightAt(x, y);
    }

    /// <summary>What a strength from 1 to 10 means: earth twice as fast as <see cref="RaiseRate"/> in the middle, four times at the top.</summary>
    public static double Power(double strength) => 0.4 * strength;
    /// <summary>Level follows the hand from the middle of the scale up, and eases in more slowly below it.</summary>
    public static double Settle(double strength) => 0.15 * (10 - strength) / strength;
    public static double Evening(double strength) => 1.2 * strength;

    public BrushTool Tool { get; }
    /// <summary>The elevation Level works towards: the ground where the stroke began.</summary>
    public float Target { get; }

    /// <summary>Moves the brush in a straight line to a point over <paramref name="seconds"/>, and returns the nodes it may have changed.</summary>
    public NodeRect MoveTo(double x, double y, double seconds)
    {
        double x0 = _x, y0 = _y;
        (_x, _y) = (x, y);
        var rect = Footprint(Math.Min(x0, x), Math.Min(y0, y), Math.Max(x0, x), Math.Max(y0, y));
        if (rect.IsEmpty) return rect;
        bool cut = _reach != null && _g.Breaks!.AnyCut(rect);
        if (!cut && _g.IsHard(x, y)) return NodeRect.Empty;
        Remember(rect);
        if (cut)
        {
            // Near a curve the brush walks: a stamp every eighth of its size, each measured over connected ground.
            int n = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((x - x0) * (x - x0) + (y - y0) * (y - y0)) / (_r / 4)));
            for (int k = 1; k <= n; k++) Stamp(x0 + (x - x0) * k / n, y0 + (y - y0) * k / n, seconds / n);
        }
        else if (Tool == BrushTool.Level) SweepLevel(rect, x0, y0, x, y, (float)seconds);
        else if (Tool == BrushTool.Smooth)
        {
            var dose = Dose(rect);
            Sweep(rect, x0, y0, x, y, (float)seconds, dose, 0, rect.I1 - rect.I0 + 1);
            Even(rect, dose);
        }
        else Sweep(rect, x0, y0, x, y, (float)(_rate * seconds), _g.H, rect.J0 * _g.Nx + rect.I0, _g.Nx);
        return rect;
    }

    /// <summary>Ends the stroke. The record holds only the tiles it changed.</summary>
    public StrokeRecord Finish()
    {
        var keep = new Dictionary<int, float[]>();
        foreach (var (tile, old) in _before) if (!StrokeRecord.Same(_g, tile, old)) keep[tile] = old;
        return new(keep);
    }

    /// <summary>Aims at the ground as it was when the stroke began.</summary>
    public bool Raycast(double px, double py, double pz, double dx, double dy, double dz, out double x, out double y) =>
        _g.Raycast(px, py, pz, dx, dy, dz, out x, out y, _startHeights ??= (float[])_g.Z.Clone());

    // Raise and Smooth: each node gets the brush profile (1 - d²/r²)² averaged along the path, solved exactly. One pass per frame,
    // whatever the speed of the hand, with no trail of separate stamps. It is added to an array whose value for the
    // rectangle's first node is at "first".
    void Sweep(NodeRect rect, double x0, double y0, double x1, double y1, float amount, float[] into, int first, int stride)
    {
        double len = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
        bool still = len < 0.02 * _r;
        double ux = still ? 1 : (x1 - x0) / len, uy = still ? 0 : (y1 - y0) / len;
        if (still) { x0 = (x0 + x1) / 2; y0 = (y0 + y1) / 2; }
        float invR = 1 / _r, L = (float)(len * invR), cell = (float)(_g.Cell * invR);
        float scale = still ? amount : amount / L;
        var ramp = Ramp;
        ForRows(rect, j =>
        {
            // Everything below is in radii: s along the path, p across it.
            double dy = (_g.OriginY + j * _g.Cell - y0) * invR, dx = (_g.OriginX + rect.I0 * _g.Cell - x0) * invR;
            float s0 = (float)(dx * ux + dy * uy), p0 = (float)(-dx * uy + dy * ux);
            float ds = cell * (float)ux, dp = -cell * (float)uy;
            var row = into.AsSpan(first + (j - rect.J0) * stride, rect.I1 - rect.I0 + 1);
            int w = Vector<float>.Count, i = 0;
            var vec = MemoryMarshal.Cast<float, Vector<float>>(row);
            for (int v = 0; v < vec.Length; v++, i += w) vec[v] += Share(ramp + new Vector<float>(i)) * scale;
            if (i == row.Length) return;
            var rest = Share(ramp + new Vector<float>(i)) * scale;
            for (int k = 0; i < row.Length; i++, k++) row[i] += rest[k];

            Vector<float> Share(Vector<float> t)
            {
                var s = new Vector<float>(s0) + t * ds; var p = new Vector<float>(p0) + t * dp;
                var a = Vector.Max(Vector<float>.One - p * p, Vector<float>.Zero);
                if (still) return Profile(a - s * s);
                var half = Vector.SquareRoot(a);
                var flat = Vector.SquareRoot(Vector.Max(new Vector<float>(_core * _core) - p * p, Vector<float>.Zero));
                return Area(a, flat, Vector.Min(Vector.Max(new Vector<float>(L) - s, -half), half))
                    - Area(a, flat, Vector.Min(Vector.Max(-s, -half), half));
            }
        });
    }

    // How strongly the brush works at a distance d from its middle, in radii, given 1 - d²: 1 in the core, 0 at the ring.
    Vector<float> Profile(Vector<float> q)
    {
        var t = Vector.Min(Vector.Max(q, Vector<float>.Zero) * _perFall, Vector<float>.One);
        return t * t * (new Vector<float>(1 + 2 * _shoulder) - t * (2 * _shoulder));
    }
    float Profile(float q)
    {
        float t = Math.Min(Math.Max(q, 0) * _perFall, 1);
        return t * t * (1 + 2 * _shoulder - t * 2 * _shoulder);
    }

    // Integral of the profile along the path from the point nearest the middle to v. It is v inside the flat core, and
    // a polynomial of degree 6 beyond, for which four Gauss points are exact.
    Vector<float> Area(Vector<float> a, Vector<float> flat, Vector<float> v)
    {
        var far = Vector.Abs(v);
        var rest = Vector.Max(far - flat, Vector<float>.Zero);
        var sum = Vector<float>.Zero;
        for (int k = 0; k < 4; k++) { var x = flat + rest * GaussAt[k]; sum += Profile(a - x * x) * GaussWeight[k]; }
        sum = Vector.Min(far, flat) + rest * sum;
        return Vector.ConditionalSelect(Vector.LessThan(v, Vector<float>.Zero), -sum, sum);
    }
    static readonly float[] GaussAt = { 0.06943184f, 0.33000948f, 0.66999052f, 0.93056816f };
    static readonly float[] GaussWeight = { 0.17392742f, 0.32607258f, 0.32607258f, 0.17392742f };

    static readonly Vector<float> Ramp = new(Enumerable.Range(0, Vector<float>.Count).Select(k => (float)k).ToArray());

    void SweepLevel(NodeRect rect, double x0, double y0, double x1, double y1, float seconds)
    {
        double dx = x1 - x0, dy = y1 - y0, len2 = dx * dx + dy * dy, r2 = _r * _r;
        // A Level that takes time is followed along the path in short pieces. One that works at once needs only the closest point.
        int pieces = _settle > 0 ? Math.Max(1, (int)Math.Ceiling(Math.Sqrt(len2) / (_r / 16))) : 1;
        ForRows(rect, j =>
        {
            double py = _g.OriginY + j * _g.Cell - y0;
            for (int i = rect.I0; i <= rect.I1; i++)
            {
                double px = _g.OriginX + i * _g.Cell - x0;
                double near = len2 > 0 ? Math.Clamp((px * dx + py * dy) / len2, 0, 1) : 0;
                if (Off(near) >= r2) continue;
                if (_settle <= 0) { Pull(i, j, (float)Math.Sqrt(Off(near)), seconds); continue; }
                for (int k = 0; k < pieces; k++)
                {
                    double d2 = Off((k + 0.5) / pieces);
                    if (d2 < r2) Pull(i, j, (float)Math.Sqrt(d2), seconds / pieces);
                }

                double Off(double t) { double ex = px - t * dx, ey = py - t * dy; return ex * ex + ey * ey; }
            }
        });
    }

    void Stamp(double x, double y, double seconds)
    {
        if (_g.IsHard(x, y)) return;                // a platform is set by its line
        _reach!.Measure(x, y, _r);
        float amount = (float)(Tool == BrushTool.Smooth ? seconds : _rate * seconds);
        var win = _reach.Window;
        if (win.IsEmpty) return;
        var dose = Tool == BrushTool.Smooth ? Dose(win) : null;
        for (int j = _reach.Window.J0; j <= _reach.Window.J1; j++)
            for (int i = _reach.Window.I0; i <= _reach.Window.I1; i++)
            {
                float d = _reach[i, j];
                if (d >= _r) continue;
                if (Tool == BrushTool.Level) Pull(i, j, d, (float)seconds);
                else
                {
                    float q = Profile(1 - d * d / (_r * _r));
                    if (dose != null) dose[(j - win.J0) * (win.I1 - win.I0 + 1) + i - win.I0] = amount * q;
                    else _g.H[j * _g.Nx + i] += amount * q;
                }
            }
        if (dose != null) Even(win, dose);
    }

    // Level: a node goes as far towards the target as the closest pass of the brush asks, always counted from the height it
    // had before the stroke. Below full strength it takes time to get there, and never passes what the brush asks at that moment, so
    // the edge keeps the shape of the brush however fast it came and however long it rests.
    void Pull(int i, int j, float distance, float seconds)
    {
        float t = Math.Clamp((_r - distance) / ((1 - _core) * _r), 0, 1), w = t * t * (3 - 2 * t);
        int tile = NodeTile(i, j), local = j % T * T + i % T;
        ref float at = ref _weight[tile][local];
        if (w <= at) return;
        at = _settle > 0 ? Math.Min(w, at + w * seconds / (float)_settle) : w;
        float h0 = _before[tile][local];
        _g.H[j * _g.Nx + i] = at >= 1 ? Target : h0 + (Target - h0) * at;
    }

    NodeRect Footprint(double xa, double ya, double xb, double yb)
    {
        double c = _g.Cell;
        return new(Math.Max(0, (int)Math.Ceiling((xa - _r - _g.OriginX) / c)), Math.Max(0, (int)Math.Ceiling((ya - _r - _g.OriginY) / c)),
            Math.Min(_g.Nx - 1, (int)Math.Floor((xb + _r - _g.OriginX) / c)), Math.Min(_g.Ny - 1, (int)Math.Floor((yb + _r - _g.OriginY) / c)));
    }

    const int T = StrokeRecord.Size;
    int NodeTile(int i, int j) => StrokeRecord.TileOf(_g, i, j);

    void Remember(NodeRect r)
    {
        for (int b = r.J0 / T; b <= r.J1 / T; b++)
            for (int a = r.I0 / T; a <= r.I1 / T; a++)
            {
                int tile = NodeTile(a * T, b * T);
                if (_before.ContainsKey(tile)) continue;
                _before[tile] = StrokeRecord.Read(_g, tile);
                if (Tool == BrushTool.Level) _weight[tile] = new float[T * T];
            }
    }

    static void ForRows(NodeRect r, Action<int> row)
    {
        if ((long)(r.I1 - r.I0 + 1) * (r.J1 - r.J0 + 1) < 20000) for (int j = r.J0; j <= r.J1; j++) row(j);
        else Parallel.For(r.J0, r.J1 + 1, row);
    }
}
