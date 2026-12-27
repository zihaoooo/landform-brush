using System.Runtime.InteropServices;

namespace LandformBrush.Core;

/// <summary>Three floats, laid out like a mesh vertex so tiles can be written straight into display memory.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Vec3(float X, float Y, float Z);

/// <summary>A rectangle of nodes, both ends included. Empty when <see cref="I1"/> is below <see cref="I0"/>.</summary>
public readonly record struct NodeRect(int I0, int J0, int I1, int J1)
{
    public static readonly NodeRect Empty = new(int.MaxValue, int.MaxValue, int.MinValue, int.MinValue);
    public bool IsEmpty => I1 < I0 || J1 < J0;
    public NodeRect Union(NodeRect o) => new(Math.Min(I0, o.I0), Math.Min(J0, o.J0), Math.Max(I1, o.I1), Math.Max(J1, o.J1));
}

/// <summary>
/// The ground: one height per node of a regular grid, in feet. Fixed curves live in <see cref="Breaks"/>, which cuts only
/// the cells a curve crosses, so open ground keeps the speed of a plain grid.
/// </summary>
public sealed class Ground
{
    /// <summary>Cells along one side of a tile, the unit of display, contours and undo.</summary>
    public const int TileCells = 128;

    public Ground(int nx, int ny, double cell, double originX = 0, double originY = 0)
    {
        if (nx < 2 || ny < 2) throw new ArgumentException("The ground needs at least one cell.");
        if (!(cell > 0)) throw new ArgumentOutOfRangeException(nameof(cell));
        Nx = nx; Ny = ny; Cell = cell; OriginX = originX; OriginY = originY;
        H = Z = new float[nx * ny];
    }

    public int Nx { get; }
    public int Ny { get; }
    public double Cell { get; }
    public double OriginX { get; }
    public double OriginY { get; }
    public double Width => (Nx - 1) * Cell;
    public double Depth => (Ny - 1) * Cell;

    /// <summary>Heights of the soft ground, which brushes move, row by row: node (i, j) is at j * Nx + i.</summary>
    public float[] H { get; }
    /// <summary>Heights as seen: the soft ground with platforms and shaped walls set into it. The same array until there are any.</summary>
    public float[] Z { get; internal set; }
    /// <summary>How far leaning walls move each node in plan, or null when every wall is upright.</summary>
    public float[]? Dx { get; internal set; }
    public float[]? Dy { get; internal set; }
    /// <summary>Nodes on a platform, which brushes leave alone, or null.</summary>
    public bool[]? Hard { get; internal set; }

    /// <summary>Whether a point is on a platform.</summary>
    public bool IsHard(double x, double y)
    {
        if (Hard == null) return false;
        int cell = CellAt(x, y);
        return Breaks is { } b && b.IsCut(cell) ? b.NodesReachableInCell(cell, x, y).Any(n => Hard[n]) : Hard[cell];
    }

    /// <summary>Fixed curves, or null when the ground has none.</summary>
    public Breaks? Breaks { get; set; }

    /// <summary>Cells outside the site, by the index of their first node, or null when the site fills the whole grid.</summary>
    public bool[]? Missing { get; set; }
    public bool IsMissing(int cell) => Missing != null && Missing[cell];

    /// <summary>Feet between contours.</summary>
    public double Interval { get; set; } = 1;

    public int TilesX => (Nx - 2) / TileCells + 1;
    public int TilesY => (Ny - 2) / TileCells + 1;
    public int TileCount => TilesX * TilesY;

    /// <summary>The nodes of a tile. Neighbouring tiles share their border nodes.</summary>
    public NodeRect TileNodes(int tile)
    {
        int i0 = tile % TilesX * TileCells, j0 = tile / TilesX * TileCells;
        return new(i0, j0, Math.Min(i0 + TileCells, Nx - 1), Math.Min(j0 + TileCells, Ny - 1));
    }

    /// <summary>Tiles whose drawing depends on the given nodes. Shading and break heights read up to two nodes away.</summary>
    public IEnumerable<int> TilesTouching(NodeRect r)
    {
        if (r.IsEmpty) yield break;
        const int reach = 3;
        int a0 = Math.Max(0, r.I0 - reach) / TileCells, a1 = Math.Min(TilesX - 1, (r.I1 + reach) / TileCells);
        int b0 = Math.Max(0, r.J0 - reach) / TileCells, b1 = Math.Min(TilesY - 1, (r.J1 + reach) / TileCells);
        // A node on a tile's first row or column also belongs to the tile before it.
        if (a0 > 0 && Math.Max(0, r.I0 - reach) % TileCells == 0) a0--;
        if (b0 > 0 && Math.Max(0, r.J0 - reach) % TileCells == 0) b0--;
        for (int b = b0; b <= b1; b++)
            for (int a = a0; a <= a1; a++)
                yield return b * TilesX + a;
    }

    /// <summary>The prototype site: a slope rising 1 in 3 along its length.</summary>
    public static Ground Slope(double length = 300, double width = 240, double cell = 0.25, double run = 3)
    {
        var g = new Ground((int)Math.Round(length / cell) + 1, (int)Math.Round(width / cell) + 1, cell);
        for (int j = 0; j < g.Ny; j++)
            for (int i = 0; i < g.Nx; i++)
                g.H[j * g.Nx + i] = (float)(i * cell / run);
        return g;
    }

    public bool Contains(double x, double y) =>
        x >= OriginX && y >= OriginY && x <= OriginX + Width && y <= OriginY + Depth;

    /// <summary>Whether a point is on the site.</summary>
    public bool OnSite(double x, double y) => Contains(x, y) && !IsMissing(CellAt(x, y));

    int CellAt(double x, double y) =>
        Math.Clamp((int)((y - OriginY) / Cell), 0, Ny - 2) * Nx + Math.Clamp((int)((x - OriginX) / Cell), 0, Nx - 2);

    /// <summary>Height at a point, on the same two triangles per cell that are drawn.</summary>
    public double HeightAt(double x, double y) => HeightAt(x, y, Z);

    /// <summary>Where a point of the ground is drawn: moved by the lean of a wall near it.</summary>
    public (double X, double Y) Place(double x, double y) { var (dx, dy) = Lean(x, y); return (x + dx, y + dy); }

    (double, double) Lean(double x, double y)
    {
        if (Dx == null) return (0, 0);
        double u = Math.Clamp((x - OriginX) / Cell, 0, Nx - 1), v = Math.Clamp((y - OriginY) / Cell, 0, Ny - 1);
        int i = Math.Min((int)u, Nx - 2), j = Math.Min((int)v, Ny - 2), k = j * Nx + i;
        u -= i; v -= j;
        double On(float[] d) => (1 - v) * ((1 - u) * d[k] + u * d[k + 1]) + v * ((1 - u) * d[k + Nx] + u * d[k + Nx + 1]);
        return (On(Dx), On(Dy!));
    }

    // The point of the ground that is drawn at a place.
    (double X, double Y) Unplace(double x, double y)
    {
        if (Dx == null) return (x, y);
        double qx = x, qy = y;
        for (int n = 0; n < 4; n++) { var (dx, dy) = Lean(qx, qy); (qx, qy) = (x - dx, y - dy); }
        return (qx, qy);
    }

    /// <summary>The same for another set of heights, such as the ground before it was changed.</summary>
    public double HeightAt(double x, double y, float[] h)
    {
        double u = Math.Clamp((x - OriginX) / Cell, 0, Nx - 1), v = Math.Clamp((y - OriginY) / Cell, 0, Ny - 1);
        int i = Math.Min((int)u, Nx - 2), j = Math.Min((int)v, Ny - 2);
        u -= i; v -= j;
        int k = j * Nx + i;
        if (Breaks is { } br && br.IsCut(k)) return br.HeightAt(k, x, y, h);
        double a = h[k], c = h[k + Nx + 1];
        return u >= v
            ? a + u * (h[k + 1] - a) + v * (c - h[k + 1])
            : a + v * (h[k + Nx] - a) + u * (c - h[k + Nx]);
    }

    /// <summary>
    /// First point where a ray meets the ground, or false. <paramref name="heights"/> lets a stroke aim at the ground as it
    /// was when the stroke began, so the brush stays under the pointer while the earth rises.
    /// </summary>
    public bool Raycast(double px, double py, double pz, double dx, double dy, double dz,
        out double x, out double y, float[]? heights = null)
    {
        x = y = 0;
        var h = heights ?? Z;
        double t0 = double.NegativeInfinity, t1 = double.PositiveInfinity;
        if (!Clip(px, dx, OriginX, OriginX + Width, ref t0, ref t1) || !Clip(py, dy, OriginY, OriginY + Depth, ref t0, ref t1)) return false;
        double flat = Math.Sqrt(dx * dx + dy * dy);
        if (flat < 1e-9 * Math.Abs(dz))
        {
            (x, y) = Unplace(px, py);
            return OnSite(x, y);
        }
        if (double.IsInfinity(t0) || double.IsInfinity(t1)) return false;
        t0 = Math.Max(t0, 0);                       // nothing behind the eye
        if (t1 <= t0) return false;
        double step = Cell * 0.9 / flat, last = t0;
        double above = Above(t0);
        if (above < 0) return false;                // looking from under the ground
        for (double t = t0; ; t += step)
        {
            t = Math.Min(t, t1);
            if (Above(t) <= 0)
            {
                for (int n = 0; n < 24; n++)
                {
                    double m = (last + t) / 2;
                    if (Above(m) <= 0) t = m; else last = m;
                }
                (x, y) = Unplace(px + t * dx, py + t * dy);
                return true;
            }
            if (t >= t1) return false;
            last = t;
        }

        double Above(double t)
        {
            var (ax, ay) = Unplace(px + t * dx, py + t * dy);
            return Missing != null && Missing[CellAt(ax, ay)] ? 1 : pz + t * dz - HeightAt(ax, ay, h);
        }
    }

    static bool Clip(double p, double d, double lo, double hi, ref double t0, ref double t1)
    {
        if (Math.Abs(d) < 1e-12) return p >= lo && p <= hi;
        double a = (lo - p) / d, b = (hi - p) / d;
        if (a > b) (a, b) = (b, a);
        t0 = Math.Max(t0, a); t1 = Math.Min(t1, b);
        return t0 <= t1;
    }
}
