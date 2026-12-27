using LandformBrush.Core;

public class BrushTests
{
    static double MaxGap(float[] a, float[] b) => a.Zip(b, (x, y) => (double)Math.Abs(x - y)).Max();

    [Fact]
    public void Raise_does_not_depend_on_how_often_the_mouse_reports()
    {
        var a = Ground.Slope(cell: 0.5); var b = Ground.Slope(cell: 0.5);
        new Stroke(a, BrushTool.Raise, 20, 60, 60).MoveTo(180, 150, 2);
        var s = new Stroke(b, BrushTool.Raise, 20, 60, 60);
        for (int k = 1; k <= 97; k++) s.MoveTo(60 + 120 * k / 97.0, 60 + 90 * k / 97.0, 2 / 97.0);
        Assert.True(MaxGap(a.H, b.H) < 0.01);
        Assert.True(a.HeightAt(120, 105) > 120 / 3.0 + 0.5);
    }

    [Fact]
    public void Holding_still_builds_the_brush_profile()
    {
        var g = new Ground(401, 401, 0.25);
        new Stroke(g, BrushTool.Raise, 20, 50, 50).MoveTo(50, 50, 1);
        Assert.Equal(6, g.HeightAt(50, 50), 3);                             // 0.3 × 20 ft × 1 s
        Assert.Equal(6 * 0.5625, g.HeightAt(60, 50), 3);
        Assert.Equal(0, g.HeightAt(70, 50), 5);
    }

    [Fact]
    public void Dig_undoes_an_equal_raise()
    {
        var g = Ground.Slope(cell: 1); var before = (float[])g.H.Clone();
        new Stroke(g, BrushTool.Raise, 15, 40, 40).MoveTo(90, 90, 1);
        new Stroke(g, BrushTool.Dig, 15, 40, 40).MoveTo(90, 90, 1);
        Assert.True(MaxGap(before, g.H) < 1e-3);
    }

    [Fact]
    public void Level_makes_a_flat_path_at_the_picked_elevation()
    {
        var g = Ground.Slope(cell: 0.25);
        var s = new Stroke(g, BrushTool.Level, 20, 100, 100);
        s.MoveTo(140, 100, 0.1); s.MoveTo(140, 140, 0.1);
        Assert.Equal(100 / 3f, s.Target, 4);
        foreach (var (x, y) in new[] { (100, 100), (120, 110), (140, 128), (147, 140), (133, 120) }) Assert.Equal(s.Target, g.HeightAt(x, y), 4);
        Assert.Equal(170 / 3.0, g.HeightAt(170, 100), 3);
        var once = (float[])g.H.Clone();
        s.MoveTo(140, 100, 5); s.MoveTo(100, 100, 5);
        Assert.True(MaxGap(once, g.H) < 1e-4);                              // going back over it changes nothing
    }

    static Ground Mound(double feather, double drag = 0, int steps = 1)
    {
        var g = new Ground(801, 401, 0.25);
        var s = new Stroke(g, BrushTool.Raise, 20, 50, 50, feather: feather);
        for (int k = 1; k <= steps; k++) s.MoveTo(50 + drag * k / steps, 50, 1.0 / steps);
        return g;
    }

    [Fact]
    public void Feather_runs_from_a_clean_edge_to_a_long_gentle_foot()
    {
        double Reaching(double f, double share) { var g = Mound(f); return Enumerable.Range(0, 80).Count(k => g.HeightAt(50 + k * 0.25, 50) > 6 * share) * 0.25; }
        foreach (double f in new[] { 0, 0.2, 0.4, 0.6, 0.8, 1 }) Assert.Equal(6, Mound(f).HeightAt(50, 50), 3);
        Assert.True(Reaching(0, 0.999) > 19);
        double last = 21;
        foreach (double f in new[] { 0, 0.1, 0.2, 0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9, 1 }) { double r = Reaching(f, 0.5); Assert.True(r < last || f == 0.1 && r <= last, $"{f}: {r}"); last = r; }
        Assert.Equal(6 * Math.Pow(0.75, 3), Mound(1).HeightAt(60, 50), 3);
    }

    [Theory]
    [InlineData(0), InlineData(0.1), InlineData(0.3), InlineData(0.6), InlineData(1)]
    public void Every_feather_lays_the_same_earth_at_any_speed_of_the_mouse(double feather)
    {
        Ground one = Mound(feather, 60), many = Mound(feather, 60, 40);
        Assert.True(MaxGap(one.H, many.H) < 0.01, $"{MaxGap(one.H, many.H)}");
        // The volume of a drag equals that of a still brush.
        Assert.Equal(1, one.H.Sum(h => (double)h) / Mound(feather).H.Sum(h => (double)h), 0.005);
    }

    [Fact]
    public void Level_with_a_wide_feather_keeps_its_middle_and_eases_out()
    {
        foreach (double f in new[] { 0, 0.45, 1 })
        {
            var g = Ground.Slope(cell: 0.25);
            new Stroke(g, BrushTool.Level, 20, 100, 100, feather: f).MoveTo(100, 140, 0.1);
            foreach (double x in new[] { 97, 100, 103 }) Assert.Equal(100 / 3.0, g.HeightAt(x, 120), 4);
            double at = g.HeightAt(115, 120) - 100 / 3.0;                   // 5 before the stroke
            if (f == 0) Assert.Equal(0, at, 4); else Assert.InRange(at, f == 1 ? 3 : 0.3, 4.9);
        }
    }

    [Fact]
    public void Smooth_lowers_humps_and_fills_hollows()
    {
        var g = Ground.Slope(cell: 0.5);
        new Stroke(g, BrushTool.Raise, 15, 100, 120).MoveTo(100, 120, 1);
        new Stroke(g, BrushTool.Dig, 15, 140, 120).MoveTo(140, 120, 1);
        double hump = g.HeightAt(100, 120) - 100 / 3.0, hollow = 140 / 3.0 - g.HeightAt(140, 120), earth = g.H.Sum(h => (double)h);
        var s = new Stroke(g, BrushTool.Smooth, 30, 100, 120);
        for (int k = 0; k < 60; k++) s.MoveTo(120 + 20 * Math.Cos(k * 0.2), 120, 1 / 60.0);
        Assert.InRange(g.HeightAt(100, 120) - 100 / 3.0, 0, hump * 0.6);
        Assert.InRange(140 / 3.0 - g.HeightAt(140, 120), 0, hollow * 0.6);
        Assert.InRange(g.H.Sum(h => (double)h) - earth, -4000, 4000);       // under 1,000 cubic feet
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public void Smooth_keeps_an_even_slope_up_to_the_edge_of_the_site(bool cornerMissing)
    {
        var g = Ground.Slope(cell: 0.5);
        if (cornerMissing)
        {
            g.Missing = new bool[g.H.Length];
            for (int j = 0; j < g.Ny; j++) for (int i = 0; i < g.Nx; i++) if (i + j < 200) { g.Missing[j * g.Nx + i] = true; if (i + j < 199) g.H[j * g.Nx + i] = -50; }
        }
        var before = (float[])g.H.Clone();
        var s = new Stroke(g, BrushTool.Smooth, 40, 0, 0);
        s.MoveTo(100, 60, 1); s.MoveTo(300, 240, 1); s.MoveTo(300, 240, 1);
        Assert.True(MaxGap(before, g.H) < 0.01, $"{MaxGap(before, g.H)}");
    }

    [Fact]
    public void Smooth_feels_the_same_at_any_frame_rate_and_detail()
    {
        double Top(int frames, double cell)
        {
            var g = new Ground((int)(200 / cell) + 1, (int)(200 / cell) + 1, cell);
            new Stroke(g, BrushTool.Raise, 20, 100, 100).MoveTo(100, 100, 1);
            var s = new Stroke(g, BrushTool.Smooth, 20, 80, 100);
            for (int k = 1; k <= frames; k++) s.MoveTo(80 + 40.0 * k / frames, 100, 0.5 / frames);
            return g.HeightAt(100, 100);
        }
        double fine = Top(30, 0.25);
        Assert.InRange(fine, 1, 5.4);
        Assert.Equal(fine, Top(10, 0.25), 0.25);
        Assert.Equal(fine, Top(30, 1), 0.25);
    }

    [Fact]
    public void Strokes_over_the_rim_are_safe()
    {
        foreach (var tool in Enum.GetValues<BrushTool>())
        {
            var g = Ground.Slope(cell: 0.5);
            var s = new Stroke(g, tool, 60, 0, 0);
            s.MoveTo(300, 240, 0.5); s.MoveTo(400, 400, 0.5); s.MoveTo(-90, 10, 0.5);
            Assert.All(g.H, h => Assert.True(float.IsFinite(h)));
        }
    }

    [Fact]
    public void Undo_and_redo_restore_every_height_exactly()
    {
        var g = Ground.Slope(cell: 0.5);
        var history = new History(g);
        var states = new List<float[]> { (float[])g.H.Clone() };
        foreach (var (tool, x) in new[] { (BrushTool.Raise, 50.0), (BrushTool.Level, 90.0), (BrushTool.Dig, 300.0) })
        {
            var s = new Stroke(g, tool, 25, x, 100);
            s.MoveTo(x - 30, 160, 1);
            history.Add(s.Finish());
            states.Add((float[])g.H.Clone());
        }
        for (int k = 2; k >= 0; k--) { Assert.NotEmpty(history.Undo()); Assert.Equal(states[k], g.H); }
        Assert.False(history.CanUndo);
        for (int k = 1; k <= 3; k++) { history.Redo(); Assert.Equal(states[k], g.H); }
        Assert.False(history.CanRedo);
    }

    [Fact]
    public void A_stroke_stores_only_what_it_touched()
    {
        var g = Ground.Slope();
        var s = new Stroke(g, BrushTool.Raise, 10, 150, 120);
        s.MoveTo(150, 120, 0.2);
        Assert.InRange(s.Finish().Bytes, 1, g.H.Length * 4 / 20);
    }

    [Fact]
    public void Raycast_finds_the_ground_and_a_stroke_aims_at_the_ground_it_started_on()
    {
        var g = Ground.Slope(cell: 0.5);
        Assert.True(g.Raycast(-100, 120, 200, 200, 0.001, -150, out double x, out double y));
        Assert.Equal(200 - 150 * (x + 100) / 200, x / 3, 3);
        Assert.Equal(120, y, 2);
        Assert.True(g.Raycast(80, 70, 500, 0, 0, -1, out x, out y));
        Assert.Equal((80.0, 70.0), (x, y));
        Assert.False(g.Raycast(-100, 120, 200, -1, 0, -1, out _, out _));

        var s = new Stroke(g, BrushTool.Raise, 40, 100, 120);
        s.Raycast(-100, 120, 200, 200, 0.001, -150, out double x0, out _);
        s.MoveTo(x0, 120, 5);
        s.Raycast(-100, 120, 200, 200, 0.001, -150, out double x1, out _);
        Assert.Equal(x0, x1, 9);
    }
}
