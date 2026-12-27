namespace LandformBrush.Core;

/// <summary>The curves the edge was proven with: an S-shaped wall and a curved platform set into the slope.</summary>
public static class EdgeSample
{
    /// <summary>An S-curve running across the slope, open at both ends.</summary>
    public static (double X, double Y)[] Wall(int points = 2000) => Enumerable.Range(0, points + 1)
        .Select(k => (double)k / points)
        .Select(t => (90 + 25 * Math.Sin(2 * Math.PI * t), 50.1 + 140 * t)).ToArray();

    /// <summary>A soft, bean-like outline, closed.</summary>
    public static (double X, double Y)[] Platform(int points = 2000) => Enumerable.Range(0, points + 1)
        .Select(k => 2 * Math.PI * (k % points) / points)
        .Select(a => (r: 38 + 9 * Math.Cos(2 * a) + 5 * Math.Sin(3 * a), a))
        .Select(q => (205.03 + q.r * Math.Cos(q.a), 120.07 + q.r * Math.Sin(q.a))).ToArray();

    /// <summary>The slope with both curves fixed, the platform level at 68 ft and earth piled against the wall.</summary>
    public static Ground Build(double cell = 0.25)
    {
        var g = Ground.Slope(cell: cell);
        var platform = Platform();
        g.Breaks = new Breaks(g, new[] { Wall(), platform });
        for (int j = 0; j < g.Ny; j++)
            for (int i = 0; i < g.Nx; i++)
                if (Inside(platform, i * cell, j * cell)) g.H[j * g.Nx + i] = 68;
        var pile = new Stroke(g, BrushTool.Raise, 28, 112, 75);
        pile.MoveTo(100, 100, 0.7); pile.MoveTo(85, 130, 0.7); pile.MoveTo(78, 160, 0.3);
        return g;
    }

    public static bool Inside((double X, double Y)[] p, double x, double y)
    {
        bool odd = false;
        for (int k = 0, m = p.Length - 1; k < p.Length; m = k++)
            if (p[k].Y > y != p[m].Y > y && x < (p[m].X - p[k].X) * (y - p[k].Y) / (p[m].Y - p[k].Y) + p[k].X) odd = !odd;
        return odd;
    }
}
