using LandformBrush.Core;

/// <summary>Walls that are moved in plan after earth was brushed against them.</summary>
public class CarryTests
{
    static Plan Wave() => new(EdgeSample.Wall());

    // A wall with a bank of earth brushed up against its high side, as in use.
    static (Ground G, Lines L, LandLine Line) Banked(double cell = 0.5, double to = 120)
    {
        var g = Ground.Slope(cell: cell); var l = new Lines(g);
        var line = l.Make("0", Wave());
        l.Set(new[] { line });
        int up = l.HighSide(line);
        var (x, y) = line.Plan.At(45); var m = line.Plan.Normal(45);
        var pile = new Stroke(g, BrushTool.Raise, 20, x + 9 * up * m.X, y + 9 * up * m.Y);
        for (double s = 45; s <= to; s += 2) { (x, y) = line.Plan.At(s); m = line.Plan.Normal(s); l.Settle(pile.MoveTo(x + 9 * up * m.X, y + 9 * up * m.Y, 0.22)); }
        return (g, l, line);
    }

    static double Step(Lines l, LandLine line, double s) => l.Top(line, s).Z - l.Foot(line, s).Z;

    // The steepest place in the open ground, as rise per foot between neighbours that no line parts.
    static double Steepest(Ground g)
    {
        double most = 0;
        for (int j = 0; j < g.Ny - 1; j++)
            for (int i = 0; i < g.Nx - 1; i++)
            {
                int k = j * g.Nx + i;
                if (g.Breaks == null || !g.Breaks.CutX(k)) most = Math.Max(most, Math.Abs(g.Z[k + 1] - g.Z[k]) / g.Cell);
                if (g.Breaks == null || !g.Breaks.CutY(k)) most = Math.Max(most, Math.Abs(g.Z[k + g.Nx] - g.Z[k]) / g.Cell);
            }
        return most;
    }

    static LandLine Pull(Ground g, Lines l, LandLine line, int station, double dx, double dy, bool carry = true)
    {
        var plan = line.Plan.Bent(Plan.Pull(Lines.FootStations(line.Plan), station), dx, dy);
        Assert.Null(l.Problem(plan, line.Id));
        var earth = carry ? new Carry(g, l, line) : null;
        earth?.Apply(plan);
        var made = Lines.Refit(line, plan);
        l.Set(new[] { made });
        earth?.Rest();
        return made;
    }

    [Theory]
    [InlineData(2, 12, 0)] [InlineData(2, -12, 0)] [InlineData(3, 12, 0)] [InlineData(3, -12, 0)] [InlineData(1, 8, 5)] [InlineData(4, -8, 5)]
    [InlineData(0, 10, 0)] [InlineData(0, 0, 20)] [InlineData(5, 0, -20)] [InlineData(2, 25, 0)] [InlineData(2, -25, 0)]
    public void Earth_follows_a_wall_whose_foot_is_pulled(int station, double dx, double dy)
    {
        var (g, l, line) = Banked();
        double before = Steepest(g);
        var bare = Ground.Slope(cell: 0.5);
        double peak = g.H.Zip(bare.H).Max(p => p.First - p.Second);
        var tall = Enumerable.Range(0, 60).Max(k => Step(l, line, line.Plan.Length * k / 59));
        var made = Pull(g, l, line, station, dx, dy);
        double after = Steepest(g), now = Enumerable.Range(0, 60).Max(k => Step(l, made, made.Plan.Length * k / 59));
        Assert.True(after < before + 0.6, $"steepest {before:0.00} -> {after:0.00}, wall {tall:0.0} -> {now:0.0}");
        Assert.InRange(now, 0.3 * tall, peak + 1);         // pulled into the bank it cuts through its top
    }

    [Theory]
    [InlineData(-10, -25)] [InlineData(0, -40)] [InlineData(12, -20)] [InlineData(-15, 0)] [InlineData(10, 20)]
    public void Earth_beyond_an_end_that_was_pulled_away_rests_on_a_bank(double dx, double dy)
    {
        var (g, l, line) = Banked(to: 150);
        double before = Steepest(g);
        var made = Pull(g, l, line, 5, dx, dy);
        Assert.True(Steepest(g) < Math.Max(1, before) + 0.1, $"steepest {before:0.00} -> {Steepest(g):0.00}");
        Assert.True(Enumerable.Range(0, 60).Max(k => Step(l, made, made.Plan.Length * k / 59)) > 5);
    }

    [Fact]
    public void Without_it_the_old_step_stays_in_the_ground()
    {
        var (g, l, line) = Banked();
        Pull(g, l, line, 2, 12, 0, carry: false);
        Assert.True(Steepest(g) > 5);
    }

    [Fact]
    public void Ground_without_a_step_stays_as_it_is()
    {
        var g = Ground.Slope(cell: 0.5); var l = new Lines(g);
        var hill = new Stroke(g, BrushTool.Raise, 30, 90, 110); hill.MoveTo(100, 130, 1);
        var line = l.Make("0", Wave()); l.Set(new[] { line });
        var soft = (float[])g.H.Clone();
        Pull(g, l, line, 2, 15, 0);
        Assert.True(soft.Zip(g.H).Max(p => Math.Abs(p.First - p.Second)) < 0.05);
    }

    [Fact]
    public void One_undo_brings_wall_and_earth_back()
    {
        var (g, l, line) = Banked();
        var soft = (float[])g.H.Clone(); var before = l.All;
        Pull(g, l, line, 2, 12, 0);
        var moved = (float[])g.H.Clone();
        var history = new History(g);
        history.Add(new LineStep(l, before, StrokeRecord.Since(g, soft)));
        foreach (var r in history.Undo()) l.Settle(r);
        Assert.Equal(soft, g.H); Assert.Same(line, l.All[0]);
        foreach (var r in history.Redo()) l.Settle(r);
        Assert.Equal(moved, g.H);
        Assert.NotEqual(soft, moved);
    }

    [Theory]
    [InlineData(12)] [InlineData(-12)]
    public void The_foot_is_shown_where_it_will_stand(double dx)
    {
        var (g, l, line) = Banked();
        var carry = new Carry(g, l, line);
        var plan = line.Plan.Bent(Plan.Pull(Lines.FootStations(line.Plan), 2), dx, 0);
        var told = Enumerable.Range(3, 14).Select(k => plan.At(plan.Length * k / 20)).Select(p => carry.Foot(p.X, p.Y)).ToArray();
        carry.Apply(plan);
        var made = Lines.Refit(line, plan); l.Set(new[] { made });
        for (int k = 3; k < 17; k++) Assert.Equal(l.Foot(made, plan.Length * k / 20).Z, told[k - 3], 0.6);
    }
}
