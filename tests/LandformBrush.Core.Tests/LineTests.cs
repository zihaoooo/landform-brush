using LandformBrush.Core;

/// <summary>Platforms and shaped walls, set into the ground without changing the soft ground underneath.</summary>
public class LineTests
{
    static Plan Square(double x = 130, double y = 100, double w = 40, double h = 30) => new(new[] { (x, y), (x + w, y), (x + w, y + h), (x, y + h), (x, y) });
    static Plan Wave() => new(EdgeSample.Wall());

    static (Ground G, Lines L) Site(double cell = 0.5) { var g = Ground.Slope(cell: cell); return (g, new Lines(g)); }

    static LandLine Fix(Lines l, Plan plan)
    {
        var line = l.Make($"{l.All.Count}", plan);
        l.Set(l.All.Append(line).ToList());
        return line;
    }
    static LandLine Put(Lines l, LandLine line) { l.Set(l.All.Select(o => o.Id == line.Id ? line : o).ToList()); return line; }

    static LandLine Shaped(Lines l, double lean = 0)
    {
        var line = Fix(l, Wave());
        double[] up = { 3, 7, 4, 9, 3 }, back = { 0, 1, -0.5, 1, 0 };
        for (int k = 0; k < 5; k++)
        {
            double earth = l.Top(line, line.Points[k].S).Z;
            line = Put(l, l.Move(line, k, earth + up[k], lean * (k == 2 ? 0.3 : back[k] + 0.2)));
        }
        return line;
    }

    [Fact]
    public void A_closed_line_becomes_a_level_platform_at_the_average_height()
    {
        var (g, l) = Site();
        var line = Fix(l, Square());
        Assert.Equal(150 / 3.0, line.Level, 0.1);
        foreach (var (x, y) in new[] { (131.0, 101.0), (150, 115), (169.9, 129.9), (130.1, 100.1) }) Assert.Equal(line.Level, g.HeightAt(x, y), 4);
        Assert.Equal(120 / 3.0, g.HeightAt(120, 110), 4);
        Assert.Equal(129.4 / 3.0, g.HeightAt(129.4, 110), 3);
        Assert.Equal(175 / 3.0, g.HeightAt(175, 110), 4);
        var walls = l.FacesOf(line).Select(f => Math.Abs(g.Breaks!.Height(f.Left0) - g.Breaks.Height(f.Right0))).ToList();
        Assert.Equal(20 / 3.0, walls.Max(), 0.1);
    }

    [Fact]
    public void A_platform_tilts_about_its_far_end()
    {
        var (g, l) = Site();
        var line = Fix(l, Square(w: 60));
        var ends = line.Plan.Ends();
        Assert.Equal(60, Math.Abs(ends[0].X - ends[1].X), 3);
        double low = line.PlaneAt(ends[1].X, ends[1].Y);
        line = Put(l, line.Tilt(ends[0], ends[1], 5));
        Assert.Equal(low, line.PlaneAt(ends[1].X, ends[1].Y), 6);
        Assert.Equal(low + 5, line.PlaneAt(ends[0].X, ends[0].Y), 6);
        Assert.Equal(line.PlaneAt(160, 110), g.HeightAt(160, 110), 3);
    }

    [Fact]
    public void Brushes_leave_a_platform_alone_and_Level_carries_its_elevation_out()
    {
        var (g, l) = Site();
        var line = Fix(l, Square());
        var soft = (float[])g.H.Clone();
        foreach (var tool in Enum.GetValues<BrushTool>()) l.Settle(new Stroke(g, tool, 10, 150, 115).MoveTo(152, 115, 1));
        Assert.Equal(soft, g.H);
        var s = new Stroke(g, BrushTool.Level, 10, 150, 115);
        for (int k = 1; k <= 60; k++) l.Settle(s.MoveTo(150 - k, 115, 0.02));
        Assert.Equal(line.Level, g.HeightAt(110, 115), 3);
        Assert.Equal(line.Level, g.HeightAt(150, 115), 4);
    }

    [Fact]
    public void Taking_the_lines_away_gives_the_soft_ground_back()
    {
        var (g, l) = Site();
        var soft = (float[])g.H.Clone();
        Shaped(l, 3);
        Fix(l, Square(200, 100));
        Assert.Equal(soft, g.H);
        Assert.NotEqual(soft, g.Z);
        l.Set(Array.Empty<LandLine>());
        Assert.Same(g.H, g.Z);
        Assert.Null(g.Breaks); Assert.Null(g.Dx); Assert.Null(g.Hard);
    }

    [Theory, InlineData(0.0), InlineData(3.0)]
    public void The_top_of_a_wall_passes_through_its_points_and_ends_in_the_ground(double lean)
    {
        var (g, l) = Site(0.25);
        var line = Shaped(l, lean);
        foreach (var p in line.Points) Assert.Equal(p.Height!.Value, l.Top(line, p.S).Z, 0.02);
        foreach (double s in new[] { 0, line.Plan.Length }) Assert.Equal(l.Top(line, s).Z, l.Foot(line, s).Z, 0.05);
        // The ground on the other side stays, and earth joins the top without a step or a tear.
        var br = g.Breaks!;
        foreach (var f in l.FacesOf(line))
        {
            int foot = line.Side > 0 ? f.Right0 : f.Left0, top = line.Side > 0 ? f.Left0 : f.Right0;
            Assert.Equal(br.Position(foot).X / 3, br.Height(foot), 0.01);
            if (br.Where(top).Side == 0) continue;
            Assert.True(Math.Abs(br.Height(top) - br.Height(top, g.Z)) < 0.15, $"{br.Where(top).S}: {br.Height(top)} {br.Height(top, g.Z)}");
        }
    }

    /// <summary>Triangles of the ground that are turned over.</summary>
    static int TurnedOver(Ground g)
    {
        var br = g.Breaks!;
        double Turn(int a, int b, int c) { var (p, q, r) = (br.Place(a), br.Place(b), br.Place(c)); return (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X); }
        int bad = 0;
        for (int j = 0; j < g.Ny - 1; j++)
            for (int i = 0; i < g.Nx - 1; i++)
            {
                int k = j * g.Nx + i;
                if (br.IsCut(k)) { var t = br.Triangles(k); for (int m = 0; m < t.Count; m += 3) if (Turn(t[m], t[m + 1], t[m + 2]) < -1e-3) bad++; }
                else if (Turn(k, k + 1, k + g.Nx + 1) <= 0 || Turn(k, k + g.Nx + 1, k + g.Nx) <= 0) bad++;
            }
        return bad;
    }

    [Fact]
    public void Ground_behind_a_leaning_wall_never_folds()
    {
        var (g, l) = Site();
        var line = Shaped(l, 4);
        Assert.True(line.Leans);
        var br = g.Breaks!;
        Assert.Equal(0, TurnedOver(g));
        // Nothing moves on the side of the foot.
        foreach (var f in l.FacesOf(line)) { int foot = line.Side > 0 ? f.Right0 : f.Left0; Assert.Equal(br.Position(foot).X, br.Place(foot).X, 1e-3); }
    }

    [Theory]
    [InlineData(4, 4, false), InlineData(4, 4, true), InlineData(12, 12, false), InlineData(12, 12, true), InlineData(12, 6, true)]
    public void A_wall_in_a_tight_bend_leans_back_to_three_quarters_of_the_room(double radius, double neck, bool whole)
    {
        // A hairpin open to the higher ground, whose sides may come closer together than its tip is wide.
        var (g, l) = Site();
        var corners = new Corners(new[] { (190.0, 72 - neck), (130, 72 - neck), (110, 72 - radius), (90, 72 - radius), (90, 72 + radius), (110, 72 + radius), (130, 72 + neck), (190, 72 + neck) }, radius, false);
        var line = Fix(l, corners.Plan());
        for (int k = 0; whole && k < 5; k++) line = Put(l, l.Move(line, k, l.Top(line, line.Points[k].S).Z + 8, 0.72 * neck));
        line = Put(l, l.Move(line, 2, l.Top(line, line.Points[2].S).Z + 8, 19));
        Assert.True(line.Points[2].Lean > 0.72 * neck);
        if (radius == neck) Assert.Equal(0.75 * radius, line.Points[2].Lean, 0.03 * radius);
        Assert.InRange(TurnedOver(g), 0, whole ? 10 : 0);         // a few remain where both arms lean strongly near their open ends
        Assert.False(new Plan(Enumerable.Range(0, 400).Select(k => { var q = l.Top(line, line.Plan.Length * k / 399); return (q.X, q.Y); })).Crosses());
    }

    [Fact]
    public void A_wall_at_its_limit_keeps_its_leans_while_its_top_is_raised()
    {
        var (_, l) = Site();
        var line = Fix(l, new Corners(new[] { (190.0, 66.0), (90, 66), (90, 78), (190, 78) }, 6, false).Plan());
        line = Put(l, l.Move(line, 2, l.Top(line, line.Points[2].S).Z + 8, 19));
        double most = line.Points[2].Lean;
        foreach (double share in new[] { 0.36, 0.44, 0.47, 0.53, 0.58, 0.66 })
        {
            double s = share * line.Plan.Length; var top = l.Top(line, s); var foot = line.Plan.At(s);
            double lean = Math.Sqrt((top.X - foot.X) * (top.X - foot.X) + (top.Y - foot.Y) * (top.Y - foot.Y));
            line = Put(l, line with { Points = line.Points.Append(new WallPoint(s, top.Z, lean, true)).OrderBy(p => p.S).ToArray() });
            line = Put(l, LinesText.Read(LinesText.Write(new[] { line }))[0]);
            for (int k = 0; k < line.Points.Count; k++)
            {
                var was = line.Points[k];
                if (!was.Moved) continue;
                Assert.Equal(was.Lean, l.Move(line, k, was.Height + 2, was.Lean).Points[k].Lean, 9);
                Assert.True(l.Move(line, k, was.Height, was.Lean + 0.5).Points[k].Lean >= was.Lean);
            }
        }
        Assert.Equal(most, line.Points.Max(p => p.Lean), 9);
    }

    [Fact]
    public void A_moved_point_stays_while_a_free_one_follows_the_earth()
    {
        var (g, l) = Site();
        var line = Fix(l, Wave());
        line = Put(l, l.Move(line, 1, l.Top(line, line.Points[1].S).Z + 5, 0));
        double held = l.Top(line, line.Points[1].S).Z, free = l.Top(line, line.Points[3].S).Z;
        foreach (int k in new[] { 1, 3 })
        {
            var p = line.Plan.At(line.Points[k].S); var m = line.Plan.Normal(line.Points[k].S);
            double x = p.X + 4 * line.Side * m.X, y = p.Y + 4 * line.Side * m.Y;
            l.Settle(new Stroke(g, BrushTool.Raise, 15, x, y).MoveTo(x, y, 1));
        }
        Assert.Equal(held, l.Top(line, line.Points[1].S).Z, 0.02);
        Assert.True(l.Top(line, line.Points[3].S).Z > free + 2);
    }

    [Fact]
    public void Undo_and_redo_go_through_lines_and_strokes()
    {
        var (g, l) = Site();
        var history = new History(g);
        var states = new List<float[]> { (float[])g.Z.Clone() };
        void Do(Action a) { var before = l.All; a(); history.Add(new LineStep(l, before)); states.Add((float[])g.Z.Clone()); }
        Do(() => Fix(l, Square(200, 100)));
        Do(() => Fix(l, Wave()));
        Do(() => Put(l, l.Move(l.All[1], 2, l.Top(l.All[1], 70).Z + 6, 2)));
        var s = new Stroke(g, BrushTool.Raise, 20, 110, 120);
        l.Settle(s.MoveTo(110, 140, 1));
        history.Add(s.Finish()); states.Add((float[])g.Z.Clone());
        Do(() => l.Set(l.All.Skip(1).ToList()));
        void Back(IReadOnlyList<NodeRect> r) { foreach (var q in r) l.Settle(q); }
        for (int k = states.Count - 2; k >= 0; k--) { Back(history.Undo()); Assert.Equal(states[k], g.Z); }
        Assert.False(history.CanUndo);
        for (int k = 1; k < states.Count; k++) { Back(history.Redo()); Assert.Equal(states[k], g.Z); }
    }

    [Fact]
    public void A_pulled_foot_moves_there_and_rests_at_every_other_station()
    {
        var plan = Wave();
        var at = Lines.FootStations(plan);
        for (int k = 0; k < at.Length; k++)
        {
            var pull = Plan.Pull(at, k);
            for (int m = 0; m < at.Length; m++) Assert.Equal(m == k ? 1 : 0, pull(at[m]), 9);
            var bent = plan.Bent(pull, 3, -2); var (x, y) = plan.At(at[k]);
            Assert.True(bent.Nearest(x + 3, y - 2).Distance < 0.02);
            for (double s = 1; s < plan.Length; s++) Assert.True(Math.Abs(pull(s) - pull(s - 1)) < 0.12);
        }
    }

    static LandLine Bent(LandLine spec) => Lines.Refit(spec, Foot.Plan(spec));
    static double Off(Plan a, Plan b) => Enumerable.Range(0, 200).Max(k => { var p = a.At(a.Length * k / 199); return b.Nearest(p.X, p.Y).Distance; });

    [Fact]
    public void A_point_taken_from_the_foot_gives_back_the_curve_that_the_others_make()
    {
        var (_, l) = Site();
        var line = Shaped(l, 4);
        double len = line.Plan.Length;
        Assert.False(Foot.Fits(line, 0.4 * len));
        var other = Bent(Foot.Pull(line, 1, -3, 4));                  // one of the points every wall has
        foreach (var start in new[] { line, other })
            foreach (double share in new[] { 0.05, 0.25, 0.5, 0.7, 0.95 })
            {
                double s = share * start.Plan.Length;
                Assert.True(Foot.Fits(start, s));
                var (added, k) = Foot.Add(start, s);
                Assert.Equal(s, Foot.Handles(added)[k].S, 0.1);
                Assert.True(Off(Foot.Plan(added), start.Plan) < 0.01);             // adding alone changes nothing
                var made = Bent(Foot.Pull(added, k, 2, -3)); var (x, y) = start.Plan.At(s);
                Assert.True(made.Plan.Nearest(x + 2, y - 3).Distance < 0.05);
                var (more, m) = Foot.Add(made, Math.Min(share + 0.05, 0.9) * made.Plan.Length);
                Assert.True(Off(Foot.Plan(more), made.Plan) < 0.01);
                made = LinesText.Read(LinesText.Write(new[] { Bent(Foot.Pull(more, m, 1, 1)) }))[0];
                made = Bent(Foot.Remove(Bent(Foot.Remove(made, k)), k));           // the later one moves up
                Assert.True(Off(made.Plan, start.Plan) < 0.01);
                Assert.Equal(start.Points.Select(p => p.S), made.Points.Select(p => p.S), (a, b) => Math.Abs(a - b) < 0.02);
            }
        Assert.True(Off(Bent(Foot.Remove(other, 1)).Plan, line.Plan) < 1e-3);
    }

    [Fact]
    public void Straight_sides_keep_straight_and_their_corners_are_round_to_the_radius()
    {
        var c = new Corners(new[] { (100.0, 100.0), (160, 100), (160, 150) }, 10, false);
        var plan = c.Plan();
        Assert.Equal(110 - 20 + 5 * Math.PI, plan.Length, 0.01);
        Assert.Equal(110, (c with { Radius = 0 }).Plan().Length, 9);
        for (double s = 0; s < plan.Length; s++) { var (x, y) = plan.At(s); Assert.True(y < 100.001 || x > 159.999 || Math.Abs(Math.Sqrt((x - 150) * (x - 150) + (y - 110) * (y - 110)) - 10) < 0.01); }
        var (_, l) = Site();
        var wall = l.Make("a", plan) with { Corners = c };
        Assert.False(Foot.Fits(wall, plan.Length * 0.52));                         // on the arc
        var (more, k) = Foot.Add(wall, 25);
        Assert.Equal(1, k); Assert.True(Off(Foot.Plan(more), plan) < 1e-6);
        var pulled = Bent(Foot.Pull(more, k, 0, -20));
        Assert.True(pulled.Plan.Length > plan.Length + 5);
        pulled = LinesText.Read(LinesText.Write(new[] { pulled }))[0];
        Assert.True(Off(Bent(Foot.Remove(pulled, k)).Plan, plan) < 1e-3);
        var box = new Corners(new[] { (0.0, 0.0), (40, 0), (40, 20), (0, 20) }, 100, true);
        Assert.True(box.Plan().Closed); Assert.False(box.Plan().Crosses());        // the radius gives way to short sides
        Assert.Equal(800 - (4 - Math.PI) * 100, box.Plan().Area, 1.0);
    }

    static LandLine Vee(Lines l, double radius = 0)
    {
        var c = new Corners(new[] { (170.0, 130.0), (110, 100), (180, 90) }, radius, false);
        var line = l.Make("v", c.Plan(), c); l.Set(new[] { line });
        return line;
    }

    [Fact]
    public void The_top_of_a_wall_with_straight_sides_has_a_point_at_every_corner_and_runs_straight_between_points()
    {
        var (_, l) = Site();
        var line = Vee(l);
        Assert.Equal(5, line.Points.Count);
        Assert.Equal(Math.Sqrt(4500), Assert.Single(line.Points, p => p.Corner).S, 6);
        for (int k = 0; k < 5; k++) line = Put(l, l.Move(line, k, 40 + 6 * Math.Min(k, 4 - k), 0));
        for (int k = 0; k < 4; k++)
        {
            var (a, b) = (line.Points[k], line.Points[k + 1]);
            foreach (double t in new[] { 0.1, 0.35, 0.6, 0.9 }) Assert.Equal(a.Height!.Value + t * (b.Height!.Value - a.Height.Value), l.Top(line, a.S + t * (b.S - a.S)).Z, 0.05);
        }
        // Sharp all along is one choice, and any point can have the other.
        double peak = line.Points[2].S;
        var smooth = Put(l, line.Sharpened(2, false));
        Assert.False(smooth.IsSharp(smooth.Points[2])); Assert.True(l.Top(smooth, peak + 3).Z > l.Top(smooth, peak).Z - 0.3);
        smooth = LinesText.Read(LinesText.Write(new[] { smooth }))[0];
        Assert.Equal(false, smooth.Points[2].Sharp); Assert.True(smooth.Points[2].Corner);
        Assert.Null(smooth.Sharpened(2, true).Points[2].Sharp);
        var wave = Shaped(Site().L); Assert.False(wave.IsSharp(wave.Points[1])); Assert.True(wave.Sharpened(1, true).IsSharp(wave.Sharpened(1, true).Points[1]));
    }

    [Fact]
    public void A_single_raised_corner_comes_down_in_a_straight_line_over_even_ground()
    {
        var (_, l) = Site();
        var line = Vee(l);
        var corner = line.Points[2]; double earth = l.Top(line, corner.S).Z;
        line = Put(l, l.Move(line, 2, earth + 10, 0));
        double end = line.Points[3].S;
        foreach (double t in new[] { 0.2, 0.5, 0.8 })
        {
            double s = corner.S + t * (end - corner.S);
            Assert.Equal(10 * (1 - t), l.Top(line, s).Z - l.Foot(line, s).Z, 0.1);
        }
    }

    [Fact]
    public void Points_over_corners_stay_there_when_the_foot_changes()
    {
        var (_, l) = Site();
        var line = Vee(l);
        for (int k = 0; k < 5; k++) line = Put(l, l.Move(line, k, 50 + 4 * Math.Min(k, 4 - k), 0));
        void Over(LandLine w) => Assert.Equal(w.Corners!.Stations(w.Plan).Skip(1).SkipLast(1).Select(c => Math.Round(c.S, 6)), w.Points.Where(p => p.Corner).Select(p => Math.Round(p.S, 6)));
        var pulled = Bent(Foot.Pull(line, 1, -10, 8)); Over(pulled);
        Assert.Equal(line.Points.Select(p => p.Height), pulled.Points.Select(p => p.Height));
        Assert.Equal(line.Points[1].S / line.Points[2].S, pulled.Points[1].S / pulled.Points[2].S, 6);
        var round = Bent(line with { Corners = line.Corners! with { Radius = 15 } }); Over(round);
        Assert.False(round.IsSharp(round.Points[2])); Assert.True(round.IsSharp(round.Points[1]));
        Put(l, round); Assert.Equal(58, l.Top(round, round.Points[2].S).Z, 0.05);
        // A corner on a side brings a point for the top, and takes it along when it goes.
        Put(l, line);
        double at = line.Points[2].S + 25;
        var (more, m) = Foot.Add(line, at, l.Standing(line, at)); more = Put(l, Bent(more)); Over(more);
        foreach (double s in new[] { 10.0, 40, 70, 90, 100, 120 }) Assert.Equal(l.Top(Put(l, line), s).Z, l.Top(Put(l, more), s).Z, 0.05);
        var back = Bent(Foot.Remove(Bent(Foot.Pull(more, m, 6, -5)), m)); Over(back);
        Assert.Equal(5, back.Points.Count);
        Assert.True(Off(back.Plan, line.Plan) < 1e-6);
        // Taking a corner away keeps a top that only its point makes.
        var flat = Bent(Foot.Remove(line, 1)); Assert.Contains(flat.Points, p => p.Height == 58 && p.Extra && !p.Corner);
        // Lines saved before the top had such points get them.
        var old = line with { Points = line.Points.Where(p => !p.Corner).ToArray() };
        Over(LinesText.Read(LinesText.Write(new[] { old }))[0]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void Contours_cross_the_face_of_a_wall_and_join_those_on_the_ground(double lean)
    {
        var (g, l) = Site();
        var line = Shaped(l, lean);
        var ground = Contours.Extract(g, new(0, 0, g.Nx - 1, g.Ny - 1)); var face = Contours.OnFaces(g, l.FacesOf(line));
        Assert.NotEmpty(face);
        foreach (var c in face)
        {
            Assert.All(c.Points, p => Assert.Equal(c.Level * g.Interval, p.Z, 1e-3));
            foreach (var end in new[] { c.Points[0], c.Points[^1] })
                Assert.Contains(ground, o => o.Level == c.Level && (Near(o.Points[0], end) || Near(o.Points[^1], end)));
            if (lean == 0) Assert.All(c.Points, p => Assert.True(line.Plan.Nearest(p.X, p.Y).Distance < 0.05));
        }
        static bool Near(Vec3 a, Vec3 b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) < 0.02;
    }

    [Fact]
    public void A_wall_keeps_its_top_when_its_foot_is_pulled_and_its_undo_brings_both_back()
    {
        var (g, l) = Site();
        var line = Shaped(l, 4);
        var seen = (float[])g.Z.Clone(); var soft = (float[])g.H.Clone();
        var history = new History(g); var before = l.All;
        var plan = line.Plan.Bent(Plan.Pull(Lines.FootStations(line.Plan), 2), -6, 5);
        Assert.Null(l.Problem(plan, line.Id));
        Assert.NotNull(l.Problem(plan));
        var made = Put(l, Lines.Refit(line, plan));
        history.Add(new LineStep(l, before));
        Assert.Equal(soft, g.H);
        for (int k = 0; k < 5; k++)
        {
            Assert.Equal(line.Points[k].Height!.Value, l.Top(made, made.Points[k].S).Z, 0.02);
            Assert.Equal(line.Points[k].S / line.Plan.Length, made.Points[k].S / plan.Length, 9);
        }
        foreach (var r in history.Undo()) l.Settle(r);
        Assert.Equal(seen, g.Z);
    }

    [Fact]
    public void Lines_that_cannot_be_cut_are_refused_with_a_reason()
    {
        var (_, l) = Site();
        Fix(l, Square());
        Assert.NotNull(l.Problem(Square(140, 110)));                        // crosses the first
        Assert.NotNull(l.Problem(new Plan(new[] { (0.0, 0.0), (20.0, 20.0), (20.0, 0.0), (0.0, 20.0) })));
        Assert.NotNull(l.Problem(new Plan(new[] { (500.0, 0.0), (520.0, 20.0) })));
        Assert.Null(l.Problem(Square(30, 30)));
        Assert.Null(l.Problem(Square(145, 110, 5, 5)));                     // a platform on a platform
    }

    [Fact]
    public void Any_line_shows_the_same_ground_whichever_way_it_was_drawn()
    {
        float[] Z(IEnumerable<(double, double)> p)
        {
            var (g, l) = Site();
            var line = Fix(l, new Plan(p));
            double s = line.Plan.Length / 2;
            var points = line.Points.ToArray(); points[2] = points[2] with { S = s };
            line = Put(l, line with { Points = points });
            Put(l, l.Move(line, 2, 60, 1));
            return g.Z;
        }
        var p = EdgeSample.Wall();
        var gaps = Z(p).Zip(Z(p.Reverse()), (a, b) => Math.Abs(a - b)).ToArray();
        int worst = Array.IndexOf(gaps, gaps.Max());
        Assert.True(gaps[worst] < 0.1, $"{gaps[worst]} at {worst % 601 / 2.0}, {worst / 601 / 2.0}; {gaps.Count(q => q > 0.05)} nodes");
    }

    [Theory]
    [InlineData(12, 0.05)]
    [InlineData(1.5, 0.05)]
    public void Earth_behind_a_high_curved_wall_has_no_steps(double from, double most)
    {
        var g = Ground.Slope(300, 240, 0.5);
        var lines = new Lines(g);
        var curve = Enumerable.Range(0, 81).Select(k => { double t = k / 80.0; return (130 - 45 * Math.Sin(Math.PI * t), 20 + 200 * t); });
        var line = lines.Make("a", new Plan(curve));
        lines.Set(new[] { line });
        foreach (int k in new[] { 0, 1, 2, 3, 4 }) lines.Set(new[] { line = lines.Move(line, k, lines.Top(line, line.Points[k].S).Z + (k is 0 or 4 ? 8 : 26), 0) });
        double steepest = 0;
        for (int j = 1; j < g.Ny - 1; j++)
            for (int i = 1; i < g.Nx - 1; i++)
            {
                double x = i * g.Cell, y = j * g.Cell;
                if (line.Plan.Nearest(x, y).Distance < from) continue;       // the wall itself
                int n = j * g.Nx + i;
                // The bend of the ground from node to node: a step or a crease shows as a large one.
                steepest = Math.Max(steepest, Math.Max(Math.Abs(g.Z[n + 1] - 2 * g.Z[n] + g.Z[n - 1]), Math.Abs(g.Z[n + g.Nx] - 2 * g.Z[n] + g.Z[n - g.Nx])));
            }
        Assert.True(steepest < most, $"bends {steepest:0.000} ft");
    }

    [Fact]
    public void Earth_inside_a_hooked_wall_has_no_crease_from_its_end()
    {
        var g = new Ground(401, 401, 0.5); var l = new Lines(g);
        var hook = Enumerable.Range(0, 201).Select(k => k / 200.0).Select(t => t < 0.6 ? (60 + 100 * t, 60.0) : (120 + 30 * Math.Sin((t - 0.6) / 0.4 * 2.6), 90 - 30 * Math.Cos((t - 0.6) / 0.4 * 2.6)));
        var line = Fix(l, new Plan(hook));
        line = Put(l, line with { Side = 1 });
        for (int k = 0; k < 5; k++) line = Put(l, l.Move(line, k, 16, 0));
        double worst = 0; string at = "";
        for (int j = 1; j < 400; j++)
            for (int i = 1; i < 400; i++)
            {
                double x = i * 0.5, y = j * 0.5;
                if (line.Plan.Nearest(x, y).Distance < 8) continue;       // close by, the fall towards the end is steep by design
                foreach (int s in new[] { 1, 401 })
                {
                    double bend = Math.Abs(g.Z[j * 401 + i + s] + g.Z[j * 401 + i - s] - 2 * g.Z[j * 401 + i]);
                    if (bend > worst) (worst, at) = (bend, $"{x}, {y}");
                }
            }
        Assert.True(worst < 0.05, $"{worst:0.000} ft at {at}");
    }

    [Fact]
    public void The_edge_of_a_round_site_faces_outward_and_a_square_corner_stays_sharp()
    {
        var g = new Ground(121, 121, 0.5);
        var square = new Rim(g);
        Assert.All(Enumerable.Range(0, g.TileCount).SelectMany(square.Of), s => Assert.Equal(1, Math.Abs(s.OutX) + Math.Abs(s.OutY)));
        g.Missing = new bool[121 * 121];
        for (int j = 0; j < 121; j++) for (int i = 0; i < 121; i++) g.Missing[j * 121 + i] = Math.Pow(i - 59.5, 2) + Math.Pow(j - 59.5, 2) > 50 * 50;
        var round = new Rim(g);
        Assert.All(Enumerable.Range(0, g.TileCount).SelectMany(round.Of), s =>
        {
            double x = s.A % 121 - 60, y = s.A / 121 - 60, far = Math.Sqrt(x * x + y * y);
            Assert.True((x * s.OutX + y * s.OutY) / far > 0.9, $"at {x}, {y}: {s.OutX}, {s.OutY}");
        });
    }

    [Fact]
    public void Level_leaves_no_step_after_a_quick_move_and_a_rest()
    {
        double Steepest(double settle)
        {
            var g = Ground.Slope(300, 240, 0.5);
            var stroke = new Stroke(g, BrushTool.Level, 20, 100, 120, settle: settle);
            stroke.MoveTo(100, 120, 0.016);
            stroke.MoveTo(125, 120, 0.016);
            for (int k = 0; k < 40; k++) stroke.MoveTo(140, 120, 0.016);
            double step = 0;
            for (int j = 1; j < g.Ny; j++) for (int i = 1; i < g.Nx; i++) { int n = j * g.Nx + i; step = Math.Max(step, Math.Max(Math.Abs(g.H[n] - g.H[n - 1]), Math.Abs(g.H[n] - g.H[n - g.Nx]))); }
            return step;
        }
        double gentle = Steepest(Stroke.Settle(5)), plain = Steepest(0);
        Assert.True(gentle < 1.05 * plain, $"steps {gentle:0.00} ft, and {plain:0.00} at once");
    }
}
