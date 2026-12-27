using System.Diagnostics;
using LandformBrush.Core;
using Xunit.Abstractions;

public class SurfaceTests
{
    readonly ITestOutputHelper _out;
    public SurfaceTests(ITestOutputHelper output) => _out = output;

    static NodeRect All(Ground g) => new(0, 0, g.Nx - 1, g.Ny - 1);

    [Fact]
    public void The_untouched_slope_has_one_straight_line_per_foot()
    {
        // At 3 inch cells and 1 in 3, contours fall exactly on rows of nodes, or a rounding error beside them.
        var g = Ground.Slope();
        var lines = Contours.Extract(g, All(g));
        Assert.Equal(lines.Count, lines.Select(c => c.Level).Distinct().Count());
        Assert.InRange(lines.Count, 99, 101);
        foreach (var c in lines)
        {
            Assert.Equal(2, c.Points.Length);
            Assert.All(c.Points, p => Assert.Equal(c.Level * 3.0, p.X, 2));
            Assert.Equal(240, Math.Abs(c.Points[0].Y - c.Points[1].Y), 3);
        }
    }

    [Fact]
    public void Level_ground_on_a_whole_foot_draws_only_its_outline()
    {
        var g = new Ground(101, 101, 1);
        for (int j = 30; j <= 70; j++) for (int i = 30; i <= 70; i++) g.H[j * 101 + i] = 2;
        var lines = Contours.Extract(g, All(g));
        Assert.Equal(new[] { 1, 2 }, lines.Select(c => c.Level).Order());
        Assert.All(lines, c => Assert.Equal(c.Points[0], c.Points[^1]));
    }

    [Fact]
    public void Tiles_meet_without_a_gap_and_their_contours_join()
    {
        var g = EdgeSample.Build(0.5);
        var at = new Dictionary<(float, float), HashSet<float>>();
        int vertices = 0;
        for (int t = 0; t < g.TileCount; t++)
        {
            var tile = new Tile(g, t);
            var v = new Vec3[tile.VertexCount]; var n = new Vec3[tile.VertexCount];
            tile.Write(v, n);
            vertices += v.Length;
            foreach (var p in v) { if (!at.TryGetValue((p.X, p.Y), out var z)) at[(p.X, p.Y)] = z = new(); z.Add(p.Z); }
            Assert.All(n, m => Assert.True(m.Z > 0 && float.IsFinite(m.X)));
        }
        Assert.All(at.Values, z => Assert.True(z.Count <= 2));              // two heights at most, and only on a curve
        Assert.True(vertices > g.Nx * g.Ny);

        double whole = Length(Contours.Extract(g, All(g), tolerance: 0));
        double parts = Enumerable.Range(0, g.TileCount).Sum(t => Length(Contours.Extract(g, g.TileNodes(t), tolerance: 0)));
        Assert.Equal(whole, parts, whole * 1e-4);
        static double Length(List<Contour> l) => l.Sum(c => c.Points.Zip(c.Points.Skip(1), (a, b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2))).Sum());
    }

    [Fact]
    public void A_change_reports_every_tile_that_draws_it()
    {
        var g = Ground.Slope(cell: 0.5);
        Vec3[][] Shot() => Enumerable.Range(0, g.TileCount).Select(t =>
        {
            var tile = new Tile(g, t); var v = new Vec3[tile.VertexCount]; var n = new Vec3[tile.VertexCount];
            tile.Write(v, n); return v.Concat(n).ToArray();
        }).ToArray();
        var before = Shot();
        foreach (var (x, y) in new[] { (32.0, 32.0), (48.0, 32.0), (31.5, 64.5) })
        {
            var dirty = new Stroke(g, BrushTool.Raise, 16, x, y).MoveTo(x, y, 1);
            var told = g.TilesTouching(dirty).ToHashSet();
            var after = Shot();
            for (int t = 0; t < g.TileCount; t++) if (!before[t].SequenceEqual(after[t])) Assert.Contains(t, told);
            before = after;
        }
    }

    [Fact]
    public void Core_timing_at_a_million_cells()
    {
        var g = Ground.Slope();
        var tiles = Enumerable.Range(0, g.TileCount).Select(t => new Tile(g, t)).ToArray();
        var v = tiles.Select(t => new Vec3[t.VertexCount]).ToArray(); var n = tiles.Select(t => new Vec3[t.VertexCount]).ToArray();
        foreach (double r in new[] { 10.0, 20, 60 })
        {
            var s = new Stroke(g, BrushTool.Raise, r, 100, 120);
            var brush = new List<double>(); var draw = new List<double>();
            for (int k = 0; k < 120; k++)
            {
                double a = k * 0.05;
                var w = Stopwatch.StartNew();
                var dirty = s.MoveTo(150 + 50 * Math.Cos(a), 120 + 50 * Math.Sin(a), 0.016);
                brush.Add(w.Elapsed.TotalMilliseconds); w.Restart();
                Parallel.ForEach(g.TilesTouching(dirty), t => { tiles[t].Write(v[t], n[t]); Contours.Extract(g, g.TileNodes(t)); });
                draw.Add(w.Elapsed.TotalMilliseconds);
            }
            brush.Sort(); draw.Sort();
            _out.WriteLine($"radius {r} ft: brush median {brush[60]:0.00} p95 {brush[114]:0.00}, tiles and contours median {draw[60]:0.00} p95 {draw[114]:0.00} ms");
        }
        var e = Ground.Slope(); e.Breaks = new Breaks(e, new[] { EdgeSample.Wall(), EdgeSample.Platform() });
        foreach (double r in new[] { 10.0, 20, 60 })
        {
            var reach = new Reach(e); reach.Measure(100, 120, r);
            var w = Stopwatch.StartNew(); for (int k = 0; k < 10; k++) reach.Measure(100, 120, r);
            _out.WriteLine($"radius {r} ft: reach around a wall {w.Elapsed.TotalMilliseconds / 10:0.00} ms");
        }
    }
}
