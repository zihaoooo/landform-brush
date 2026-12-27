using LandformBrush.Core;

public class TerrainTests
{
    // A tilted plane z = 0.2 x + 0.1 y over a list of corners, as a fan.
    static Ground Read(double cell, double shift, params (double X, double Y)[] corners)
    {
        var p = corners.Select(c => (c.X + shift, c.Y + shift, 0.2 * c.X + 0.1 * c.Y)).ToArray();
        return Terrain.FromTriangles(p, Enumerable.Range(1, corners.Length - 2).SelectMany(k => new[] { 0, k, k + 1 }).ToArray(), cell)!;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(912345.678)]                                                // survey coordinates
    public void A_plane_is_read_exactly_and_has_no_holes(double shift)
    {
        var g = Read(0.5, shift, (0, 0), (100, 0), (100, 80), (0, 80));
        Assert.Equal((201, 161), (g.Nx, g.Ny));
        Assert.Null(g.Missing);
        for (int j = 0; j < g.Ny; j++) for (int i = 0; i < g.Nx; i++) Assert.Equal(0.1 * i + 0.05 * j, g.H[j * g.Nx + i], 3);
    }

    [Fact]
    public void Outside_the_outline_there_is_no_ground()
    {
        var g = Read(1, 0, (0, 0), (100, 0), (0, 100));
        Assert.True(g.OnSite(20, 20)); Assert.False(g.OnSite(80, 80));
        Assert.All(g.H, z => Assert.True(float.IsFinite(z)));
        int faces = Enumerable.Range(0, g.TileCount).Sum(t => new Tile(g, t).Triangles.Length / 3);
        Assert.InRange(faces, 9800, 10200);
        foreach (var p in Contours.Extract(g, new(0, 0, g.Nx - 1, g.Ny - 1)).SelectMany(c => c.Points)) Assert.True(p.X + p.Y < 101.5);
        Assert.False(g.Raycast(80, 80, 50, 0, 0, -1, out _, out _) && g.OnSite(80, 80));
        // A ray that crosses the empty corner first still finds the ground behind it.
        Assert.True(g.Raycast(100, 100, 60, -1, -1, -0.7, out double x, out double y));
        Assert.True(g.OnSite(x, y));
        Assert.Equal(60 - 0.7 * (100 - x), g.HeightAt(x, y), 1);
    }

    [Fact]
    public void The_upper_of_two_surfaces_counts()
    {
        var p = new[] { (0.0, 0.0, 0.0), (10, 0, 0), (0, 10, 0), (0, 0, 5), (10, 0, 5), (0, 10, 5) };
        foreach (var t in new[] { new[] { 0, 1, 2, 3, 4, 5 }, new[] { 3, 5, 4, 0, 1, 2 } })
            Assert.Equal(5, Terrain.FromTriangles(p, t, 1)!.HeightAt(3, 3), 5);
    }

    [Fact]
    public void Contours_give_a_rounded_hill_that_stays_under_the_next_contour()
    {
        // A dome 11 ft high, given by its contours at 0, 2 ... 10 ft and joined ring to ring.
        static double Dome(double r) => 11 * (1 - r * r / 1600);
        const int n = 90;
        var p = new List<(double, double, double)>(); var t = new List<int>();
        for (int ring = 0; ring < 6; ring++)
            for (int k = 0; k < n; k++)
            {
                double r = 40 * Math.Sqrt(1 - 2 * ring / 11.0), a = 2 * Math.PI * k / n;
                p.Add((r * Math.Cos(a), r * Math.Sin(a), 2 * ring));
                int next = (k + 1) % n, at = ring * n;
                if (ring < 5) t.AddRange(new[] { at + k, at + next, at + n + k, at + next, at + n + next, at + n + k });
                else if (k > 0 && k < n - 1) t.AddRange(new[] { at, at + k, at + k + 1 });
            }
        var g = Terrain.FromContourTriangles(p.ToArray(), t.ToArray(), 0.5)!;
        Assert.InRange(g.HeightAt(0, 0), 10.5, 11.8);                       // the plain triangles stop at 10
        for (double r = 0; r < 39; r += 1) Assert.InRange(g.HeightAt(r, 0.1), Dome(r) - 0.6, Dome(r) + 0.6);
        Assert.False(g.OnSite(38, 38));
    }

    [Fact]
    public void Contours_that_run_off_the_site_leave_a_clean_rim()
    {
        // Straight contours of a 1 in 5 slope, triangulated strip by strip.
        var p = new List<(double, double, double)>(); var t = new List<int>();
        for (int c = 0; c <= 20; c++) for (int k = 0; k <= 80; k++) p.Add((c * 10, k + 0.3, 2 * c));
        for (int c = 0; c < 20; c++) for (int k = 0; k < 80; k++) { int a = c * 81 + k; t.AddRange(new[] { a, a + 81, a + 82, a, a + 82, a + 1 }); }
        var g = Terrain.FromContourTriangles(p.ToArray(), t.ToArray(), 0.25)!;
        for (int k = 0; k < g.H.Length; k++) Assert.Equal((k % g.Nx) * 0.05, g.H[k], 0.1);
    }

    [Fact]
    public void Thin_triangles_across_the_ends_of_contours_are_left_out()
    {
        // A valley whose contours end a hair short of y = 0, closed there by one triangle from foot to foot.
        var p = new List<(double, double, double)>(); var t = new List<int>();
        for (int c = 0; c <= 20; c++) for (int k = 0; k <= 40; k++) p.Add((c * 5, k == 0 && c is > 0 and < 20 ? 0.001 : k, 2 * Math.Abs(c - 10)));
        for (int c = 0; c < 20; c++) for (int k = 0; k < 40; k++) { int a = c * 41 + k; t.AddRange(new[] { a, a + 41, a + 42, a, a + 42, a + 1 }); }
        t.AddRange(new[] { 0, 20 * 41, 10 * 41 });
        var g = Terrain.FromContourTriangles(p.ToArray(), t.ToArray(), 0.25)!;
        for (double x = 1; x < 99; x++) Assert.Equal(0.4 * Math.Abs(x - 50), g.HeightAt(x, 0), 1.0);
    }

    [Fact]
    public void Lighter_ground_keeps_the_landform_and_its_outline()
    {
        var g = Ground.Slope(cell: 0.25);
        new Stroke(g, BrushTool.Raise, 30, 150, 120).MoveTo(150, 120, 1);
        var light = Terrain.Resample(g, 1);
        Assert.Equal((301, 241), (light.Nx, light.Ny));
        foreach (var (x, y) in new[] { (150, 120), (160, 130), (10, 10), (299, 239) }) Assert.Equal(g.HeightAt(x, y), light.HeightAt(x, y), 2);
        var corner = Terrain.Resample(Read(1, 0, (0, 0), (100, 0), (0, 100)), 2);
        Assert.True(corner.OnSite(20, 20)); Assert.False(corner.OnSite(80, 80));
    }

    [Fact]
    public void Cells_and_contours_follow_the_size_of_the_site()
    {
        Assert.Equal(0.25, Terrain.CellFor(300, 240, 1.2e6));
        Assert.Equal(0.5, Terrain.CellFor(300, 240, 3e5));
        Assert.Equal(1, Terrain.CellFor(300, 240, 7.5e4));
        Assert.Equal(5, Terrain.CellFor(5000, 5000, 1.2e6));
        Assert.Equal(1, Terrain.IntervalFor(Ground.Slope(cell: 1)));
        var hill = Ground.Slope(3000, 100, 10, 3);
        hill.Interval = Terrain.IntervalFor(hill);
        Assert.Equal(10, hill.Interval);
        Assert.InRange(Contours.Extract(hill, new(0, 0, hill.Nx - 1, hill.Ny - 1)).Count, 98, 101);
    }

    [Fact]
    public void A_gentle_Level_takes_time_and_ends_in_the_same_place()
    {
        var a = Ground.Slope(cell: 1); var b = Ground.Slope(cell: 1);
        new Stroke(a, BrushTool.Level, 20, 100, 100).MoveTo(100, 100, 0);
        var s = new Stroke(b, BrushTool.Level, 20, 100, 100, settle: 1);
        double start = b.HeightAt(110, 100), end = a.HeightAt(110, 100);
        s.MoveTo(100, 100, 0.5);
        Assert.InRange(b.HeightAt(110, 100), end + 0.1, start - 0.1);
        s.MoveTo(100, 100, 0.6);
        Assert.Equal(end, b.HeightAt(110, 100), 3);
        Assert.Equal(0, Stroke.Settle(10)); Assert.Equal(2, Stroke.Power(5));
    }

    [Fact]
    public void A_gentle_Level_does_not_depend_on_how_often_the_mouse_reports()
    {
        var a = Ground.Slope(cell: 1); var b = Ground.Slope(cell: 1);
        new Stroke(a, BrushTool.Level, 20, 80, 60, settle: 1).MoveTo(180, 150, 2);
        var s = new Stroke(b, BrushTool.Level, 20, 80, 60, settle: 1);
        for (int k = 1; k <= 50; k++) s.MoveTo(80 + 2 * k, 60 + 1.8 * k, 0.04);
        double most = a.H.Zip(b.H, (x, y) => Math.Abs(x - y)).Max();
        Assert.True(most < 0.2, $"steps {most:0.000} ft");
    }
}
