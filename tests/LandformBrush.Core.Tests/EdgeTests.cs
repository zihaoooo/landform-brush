using LandformBrush.Core;

/// <summary>The proof behind the ground's data structure: exact breaks, two heights, no cracks, no leaks.</summary>
public class EdgeTests
{
    static readonly (double, double)[] Wall = EdgeSample.Wall(), Platform = EdgeSample.Platform();

    static Ground Cut(double cell = 0.5)
    {
        var g = Ground.Slope(cell: cell);
        g.Breaks = new Breaks(g, new[] { Wall, Platform });
        return g;
    }

    static double DistanceTo((double X, double Y)[] line, double x, double y)
    {
        double best = double.MaxValue;
        for (int k = 1; k < line.Length; k++)
        {
            double dx = line[k].X - line[k - 1].X, dy = line[k].Y - line[k - 1].Y;
            double t = Math.Clamp(((x - line[k - 1].X) * dx + (y - line[k - 1].Y) * dy) / (dx * dx + dy * dy), 0, 1);
            best = Math.Min(best, Math.Sqrt(Math.Pow(x - line[k - 1].X - t * dx, 2) + Math.Pow(y - line[k - 1].Y - t * dy, 2)));
        }
        return best;
    }

    [Fact]
    public void Break_vertices_lie_on_the_curve()
    {
        var g = Cut();
        Assert.True(g.Breaks!.Vertices.Count > 2000);
        foreach (var v in g.Breaks.Vertices.Where((_, k) => k % 7 == 0))
            Assert.True(Math.Min(DistanceTo(Wall, v.X, v.Y), DistanceTo(Platform, v.X, v.Y)) < 0.001);
    }

    [Theory, InlineData(0.25), InlineData(0.5), InlineData(1.0)]
    public void Cut_cells_are_filled_exactly_with_upward_triangles(double cell)
    {
        var g = Cut(cell);
        for (int c = 0; c < g.Nx * g.Ny; c++)
        {
            if (!g.Breaks!.IsCut(c)) continue;
            var t = g.Breaks.Triangles(c);
            double sum = 0;
            for (int k = 0; k < t.Count; k += 3)
            {
                var a = g.Breaks.Position(t[k]); var b = g.Breaks.Position(t[k + 1]); var d = g.Breaks.Position(t[k + 2]);
                double area = ((b.X - a.X) * (d.Y - a.Y) - (b.Y - a.Y) * (d.X - a.X)) / 2;
                Assert.True(area > 0);
                sum += area;
            }
            Assert.Equal(cell * cell, sum, 5);
        }
    }

    [Fact]
    public void The_mesh_opens_only_along_the_curves()
    {
        var g = Cut();
        var br = g.Breaks!;
        var edges = new Dictionary<(int, int), int>();
        void Tri(int a, int b, int c) { Edge(a, b); Edge(b, c); Edge(c, a); }
        void Edge(int a, int b) { var e = a < b ? (a, b) : (b, a); edges[e] = edges.GetValueOrDefault(e) + (a < b ? 1 : 100); }
        for (int j = 0; j < g.Ny - 1; j++)
            for (int i = 0; i < g.Nx - 1; i++)
            {
                int k = j * g.Nx + i;
                if (br.IsCut(k)) { var t = br.Triangles(k); for (int m = 0; m < t.Count; m += 3) Tri(t[m], t[m + 1], t[m + 2]); }
                else { Tri(k, k + 1, k + g.Nx + 1); Tri(k, k + g.Nx + 1, k + g.Nx); }
            }
        var wall = new HashSet<(int, int)>();
        foreach (var f in br.Faces)
        {
            wall.Add((Math.Min(f.Left0, f.Left1), Math.Max(f.Left0, f.Left1)));
            wall.Add((Math.Min(f.Right0, f.Right1), Math.Max(f.Right0, f.Right1)));
        }
        foreach (var ((a, b), n) in edges)
        {
            if (n == 101) { Assert.DoesNotContain((a, b), wall); continue; }
            var p = br.Position(a); var q = br.Position(b);
            bool rim = p.X == q.X && (p.X == 0 || p.X == g.Width) || p.Y == q.Y && (p.Y == 0 || p.Y == g.Depth);
            Assert.True((n == 1 || n == 100) && (rim || wall.Contains((a, b))), $"open edge at {p} - {q}, used {n}");
        }
    }

    [Fact]
    public void On_even_ground_both_sides_of_a_curve_agree()
    {
        var g = Cut();
        foreach (var f in g.Breaks!.Faces)
        {
            Assert.Equal(g.Breaks.Height(f.Left0), g.Breaks.Height(f.Right0), 0.001);
            Assert.Equal(g.Breaks.Position(f.Left0).X / 3, g.Breaks.Height(f.Left0), 0.001);
        }
    }

    [Fact]
    public void A_platform_is_level_right_up_to_its_curve()
    {
        var g = EdgeSample.Build(0.5);
        var br = g.Breaks!;
        int found = 0;
        foreach (var f in br.Faces)
        {
            var (x, y) = br.Position(f.Left0);
            if (DistanceTo(Platform, x, y) > 0.001) continue;
            // The outline runs counter-clockwise, so the platform is on the left.
            Assert.Equal(68, br.Height(f.Left0), 3);
            Assert.True(Math.Abs(br.Height(f.Right0) - x / 3) < 0.75, "the ground outside keeps its slope");
            found++;
        }
        Assert.True(found > 500);
    }

    [Fact]
    public void Smooth_keeps_a_wall_and_the_level_ground_beside_it()
    {
        // Two flats, 0 and 10 ft, meet at a wall across the whole ground. Only the hump beside it may change.
        var g = new Ground(201, 201, 0.5);
        g.Breaks = new Breaks(g, new[] { new[] { (50.1, -5.0), (50.1, 105.0) } });
        for (int j = 0; j < g.Ny; j++) for (int i = 0; i < g.Nx; i++) if (i * 0.5 > 50.1) g.H[j * g.Nx + i] = 10;
        var flat = (float[])g.H.Clone();
        new Stroke(g, BrushTool.Smooth, 20, 45, 50).MoveTo(60, 50, 1);
        Assert.True(flat.Zip(g.H, (a, b) => Math.Abs(a - b)).Max() < 1e-3);
        g.H[100 * g.Nx + 90] = 5;
        new Stroke(g, BrushTool.Smooth, 20, 45, 50).MoveTo(45, 50, 1);
        Assert.True(g.H[100 * g.Nx + 90] < 1);
        for (int j = 0; j < g.Ny; j++) for (int i = 101; i < g.Nx; i++) Assert.Equal(10, g.H[j * g.Nx + i], 3);
    }

    [Fact]
    public void A_stroke_never_enters_a_closed_curve_or_leaves_it()
    {
        foreach (bool fromInside in new[] { false, true })
        {
            var g = Cut();
            var before = (float[])g.H.Clone();
            var (x, y) = fromInside ? (205.0, 120.0) : (150.0, 120.0);
            var s = new Stroke(g, BrushTool.Raise, 60, x, y);
            s.MoveTo(x, y, 1);
            int same = 0, other = 0;
            for (int j = 0; j < g.Ny; j++)
                for (int i = 0; i < g.Nx; i++)
                {
                    int k = j * g.Nx + i;
                    if (g.H[k] == before[k]) continue;
                    if (EdgeSample.Inside(Platform, i * g.Cell, j * g.Cell) == fromInside) same++; else other++;
                }
            Assert.True(same > 1000);
            Assert.Equal(0, other);
        }
    }

    [Fact]
    public void A_stroke_against_the_middle_of_a_wall_stays_on_its_side()
    {
        var g = Cut();
        var before = (float[])g.H.Clone();
        new Stroke(g, BrushTool.Raise, 25, 100, 120).MoveTo(100, 120, 1);   // the wall is at x = 90 here, its ends 70 ft away
        for (int j = 0; j < g.Ny; j++)
            for (int i = 0; i < g.Nx; i++)
            {
                double x = i * g.Cell, y = j * g.Cell;
                if (y > 51 && y < 189 && x < 90 + 25 * Math.Sin(2 * Math.PI * (y - 50.1) / 140))
                    Assert.Equal(before[j * g.Nx + i], g.H[j * g.Nx + i]);
            }
        Assert.True(g.Breaks!.Faces.Max(f => Math.Abs(g.Breaks.Height(f.Left0) - g.Breaks.Height(f.Right0))) > 2);
    }

    [Fact]
    public void A_stroke_reaches_the_far_side_only_around_an_open_end()
    {
        // A straight wall ending at (100, 100). The brush stands 6 ft to its right, 8 ft back from the end.
        var g = new Ground(401, 401, 0.5);
        g.Breaks = new Breaks(g, new[] { new[] { (100.0, 20.0), (100.0, 100.0) } });
        new Stroke(g, BrushTool.Raise, 25, 106, 92).MoveTo(106, 92, 2 / 3.0);
        double At(double x, double y) => g.HeightAt(x, y);
        double Profile(double d) => d >= 25 ? 0 : 5 * Math.Pow(1 - d * d / 625, 2);

        Assert.Equal(Profile(4), At(110, 92), 2);                           // in plain sight: the plain brush
        Assert.InRange(At(96, 92), 0.1, Profile(10 + 6));                   // behind: the walk by the end is about 10 + 9 ft
        Assert.True(At(96, 92) < 0.6 * Profile(10));                        // far less than straight through the wall
        Assert.Equal(0, At(96, 70), 6);                                     // deep behind the wall: out of reach
        // The step across the wall shrinks to nothing at the open end.
        var steps = g.Breaks.Faces.Select(f => (g.Breaks.Position(f.Left1).Y, Step: Math.Abs(g.Breaks.Height(f.Left1) - g.Breaks.Height(f.Right1))))
            .OrderBy(s => s.Y).ToList();
        Assert.Equal(0, steps[^1].Step, 6);
        Assert.True(steps.Where(s => s.Y > 99).Max(s => s.Step) < 0.8);
        Assert.True(steps[^2].Step < 0.3, "within a cell of the end the step is a few inches");
        Assert.True(steps.Where(s => s.Y is > 88 and < 92).Min(s => s.Step) > 2);
    }

    [Fact]
    public void Contours_stop_at_the_curve_and_never_cross_it()
    {
        var g = EdgeSample.Build(0.5);
        var ends = 0;
        foreach (var c in Contours.Extract(g, new(0, 0, g.Nx - 1, g.Ny - 1)))
        {
            for (int k = 1; k < c.Points.Length; k++)
            {
                var m = ((c.Points[k].X + c.Points[k - 1].X) / 2.0, (c.Points[k].Y + c.Points[k - 1].Y) / 2.0);
                bool ia = EdgeSample.Inside(Platform, m.Item1, m.Item2);
                Assert.False(ia, "a level platform holds no contour");
            }
            foreach (var p in new[] { c.Points[0], c.Points[^1] })
            {
                bool rim = p.X <= 0 || p.Y <= 0 || p.X >= g.Width || p.Y >= g.Depth;
                if (rim || c.Points[0] == c.Points[^1]) continue;
                Assert.True(Math.Min(DistanceTo(Wall, p.X, p.Y), DistanceTo(Platform, p.X, p.Y)) < 0.01, $"loose end at {p}");
                ends++;
            }
        }
        Assert.True(ends > 40);
    }

    [Fact]
    public void Curves_on_grid_lines_through_nodes_and_past_the_rim_are_safe()
    {
        var g = new Ground(41, 41, 1);
        g.Breaks = new Breaks(g, new[]
        {
            new[] { (10.0, -5.0), (10.0, 45.0) },               // along a grid line, right across the ground
            new[] { (15.0, 15.0), (25.0, 25.0) },               // through nodes, on the diagonal
            new[] { (30.0, 30.0), (36.0, 30.0), (36.0, 36.0), (30.0, 36.0), (30.0, 30.0) },
        });
        new Stroke(g, BrushTool.Raise, 30, 5, 20).MoveTo(5, 20, 1);
        for (int j = 0; j < 41; j++) for (int i = 11; i < 41; i++) Assert.Equal(0, g.H[j * 41 + i]);
        Assert.True(g.H[20 * 41 + 5] > 1);
    }
}
