using LandformBrush.Core;
using Xunit;

public class SlopeTests
{
    [Fact]
    public void An_even_slope_is_read_as_its_ratio()
    {
        foreach (double run in new[] { 20.0, 12, 4, 3, 2 })
        {
            var g = Ground.Slope(cell: 0.5, run: run);
            Assert.Equal(1 / run, Slopes.Steepest(g, 150, 120, 20), 4);
            // Every node of it falls in the band that ends at this ratio, and none in the next.
            var bands = Slopes.Bands(Slopes.LooseSoil); int band = Array.FindIndex(bands, b => Math.Abs(b - 1 / run) < 1e-9);
            Assert.True(band >= 0);
            for (int j = 0; j < g.Ny; j += 7) for (int i = 0; i < g.Nx; i += 7) Assert.Equal(band, Slopes.Band(Slopes.Of(Tile.NormalAt(g, i, j)), bands));
        }
    }

    [Fact]
    public void A_heap_is_steepest_on_its_flank_and_only_within_the_circle()
    {
        var g = Ground.Slope(cell: 0.5, run: double.PositiveInfinity);
        var s = new Stroke(g, BrushTool.Raise, 20, 150, 120);
        for (int k = 0; k < 60; k++) s.MoveTo(150, 120, 0.05);
        s.Finish();
        Assert.True(Slopes.Of(Tile.NormalAt(g, 300, 240)) < 0.01);
        double all = Slopes.Steepest(g, 150, 120, 20);
        Assert.True(all > Slopes.LooseSoil);
        Assert.Equal(0, Slopes.Steepest(g, 220, 120, 20), 6);
        // A wide circle is sampled and still finds the flank.
        Assert.Equal(all, Slopes.Steepest(g, 150, 120, 100), 0.05 * all);
    }

    [Fact]
    public void The_limit_of_loose_soil_ends_the_bands()
    {
        Assert.Equal(6, Slopes.Bands(Slopes.LooseSoil).Length);
        Assert.Equal(new[] { 1 / 20.0, 1 / 12.0, 0.25, 0.3 }, Slopes.Bands(0.3));
        Assert.Equal(new[] { 1 / 20.0, 1 / 12.0, 0.25, 1 / 3.0, 0.5 }, Slopes.Bands(0.5));
        Assert.Equal(5, Slopes.Band(0.51 * 1.001, Slopes.Bands(0.5)));
        Assert.Equal("1:1.5", Slopes.Say(Slopes.LooseSoil));
        Assert.Equal("flat", Slopes.Say(0));
        Assert.Equal("nearly vertical", Slopes.Say(9));
    }

    [Fact]
    public void A_platform_takes_an_exact_slope_about_its_middle()
    {
        var g = Ground.Slope(cell: 0.5); var l = new Lines(g);
        var line = l.Make("a", new Plan(new[] { (100.0, 100.0), (160, 100), (160, 110), (100, 110), (100.0, 100.0) }));
        var ramp = line.Sloped(1 / 12.0, (7, 0));
        l.Set(new[] { ramp });
        Assert.Equal(line.Level, g.HeightAt(130, 105), 3);
        Assert.Equal(50 / 12.0, g.HeightAt(155, 105) - g.HeightAt(105, 105), 3);
        Assert.Equal(g.HeightAt(130, 102), g.HeightAt(130, 108), 3);
        // Tilted across the corner, it keeps its direction and changes only how much it rises.
        var turned = (ramp with { RiseX = 0.03, RiseY = -0.04 }).Sloped(0.1, (1, 0));
        Assert.Equal(0.06, turned.RiseX, 9); Assert.Equal(-0.08, turned.RiseY, 9); Assert.Equal(0.1, turned.Slope, 9);
        Assert.Equal(0, turned.Sloped(0, (1, 0)).Slope);
    }

    [Fact]
    public void The_sign_of_a_slope_keeps_its_direction()
    {
        var level = new Lines(Ground.Slope(cell: 0.5)).Make("a", new Plan(new[] { (100.0, 100.0), (160, 100), (160, 110), (100, 110), (100.0, 100.0) }));
        foreach (var way in new[] { (1.0, 0.0), (-1.0, 0.0), (0.6, -0.8) })
            foreach (var start in new[] { level, level with { RiseX = 0.03, RiseY = -0.04 }, level with { RiseX = -0.1 }, level with { RiseY = 0.1 }, level with { RiseY = -0.1 } })
            {
                var up = start.Sloped(0.08, way); var down = up.Sloped(-0.08, way);
                Assert.Equal(0.08, up.SlopeTowards(way), 9); Assert.Equal(-0.08, down.SlopeTowards(way), 9);
                Assert.Equal(-up.RiseX, down.RiseX, 9); Assert.Equal(-up.RiseY, down.RiseY, 9);
                var again = down.Sloped(-0.08, way).Sloped(0.08, way);
                Assert.Equal(up.RiseX, again.RiseX, 9); Assert.Equal(up.RiseY, again.RiseY, 9);
                Assert.True(up.RiseX * way.Item1 + up.RiseY * way.Item2 > -1e-9);
            }
    }

    [Theory]
    [InlineData("8.33", 0.0833)] [InlineData("-5", -0.05)] [InlineData("1:12", 1 / 12.0)] [InlineData("-1/20", -0.05)] [InlineData("8,33%", 0.0833)] [InlineData("0", 0.0)]
    public void Slopes_are_read_the_way_people_write_them(string text, double slope) => Assert.Equal(slope, Slopes.Read(text)!.Value, 9);

    [Theory]
    [InlineData("")] [InlineData("-")] [InlineData("1:")] [InlineData("1:0")] [InlineData("1:2:3")] [InlineData("1-2")]
    public void What_is_no_slope_is_refused(string text) => Assert.Null(Slopes.Read(text));
}
