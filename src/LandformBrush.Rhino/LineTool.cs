using System.Drawing;
using LandformBrush.Core;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Geometry.Intersect;

namespace LandformBrush.RhinoPlugin;

/// <summary>
/// The Line tool. It draws curves on the ground, shows the curves of the document laid on it, fixes the one that is clicked, and lets
/// platforms and walls be shaped by dragging their points. A wall has points on its top, which set height and lean, and on its
/// foot, which move it in plan and take the curve in the document along.
/// </summary>
sealed class LineTool
{
    public static readonly Color Free = Color.FromArgb(24, 110, 190);
    public static readonly Color Foot = Color.FromArgb(0, 128, 138);
    static readonly Color Hot = Color.FromArgb(232, 120, 20), Pin = Color.FromArgb(196, 60, 30), Bad = Color.FromArgb(206, 32, 32), Set = Color.FromArgb(150, 62, 44, 28);
    const double MostLean = 20;

    readonly BrushSession _s;
    readonly List<(string Id, Plan Plan, Point3d[] On)> _curves = new();
    string? _hover;                                 // a curve or a line under the pointer
    int _point = -1, _hoverPoint = -1;              // of the selected line: the point last used, and the one under the pointer
    Drag? _drag;
    int _foot = -1, _hoverFoot = -1;                // the same for the points on its foot
    Pull? _pull;
    bool _above;                                    // the pointer is in a view from straight above
    Sketch? _sketch;                                // the curve being drawn
    Point3d? _start;                                // where a click would begin a new curve
    (double S, bool Foot)? _add;                    // where a click would add a point to the selected wall: feet along it, on its top or its foot
    readonly HashSet<string> _new = new();          // lines drawn here whose curve is not in the document yet
    string? _refused;                               // a curve that could not be fixed, shown until the next click
    readonly Dictionary<Plan, Curve> _drawn = new();        // the curves behind plans whose foot was pulled, in the document's units

    sealed class Drag
    {
        public required LandLine From; public required int Point; public required System.Drawing.Point Start;
        public required IReadOnlyList<LandLine> Before; public required Point3d At; public required Vector3d Back;
        public double Height, Lean; public bool? Leaning; public bool FromAbove; public double Grab;
    }

    sealed class Pull
    {
        public required LandLine From; public required int Foot; public required System.Drawing.Point Start;
        public required Point3d At; public required Point3d Grab; public required Func<double, double> Share; public required double Gap;
        public required Carry Earth;
        public double X, Y; public string? Problem; public Point3d[]? On;
    }

    /// <summary>A curve being drawn: its control points in feet from the ground's own zero, and where the pointer would put the next.</summary>
    sealed class Sketch
    {
        public readonly List<Point2d> Points = new();
        public Point2d? Next; public bool Closing, Ending, Crossing; public Point3d[] On = Array.Empty<Point3d>(); public double Length;
        public System.Drawing.Point Pixel; public System.Drawing.Point? Down;
    }

    /// <param name="before">The tool of the session this one takes over from, whose curves it keeps.</param>
    public LineTool(BrushSession session, LineTool? before = null)
    {
        _s = session;
        if (before == null) return;
        foreach (var (plan, curve) in before._drawn) _drawn[plan] = curve;
        _new.UnionWith(before._new);
    }

    public string? SelectedId { get; private set; }
    public LandLine? Selected => _s.Lines.Find(SelectedId);
    public bool Dragging => _drag != null || _pull != null;
    public bool Drawing => _sketch != null;
    public bool AnyCurves => _curves.Count > 0;
    /// <summary>Whether the selected line has a curve in the document, which stays when the line is removed.</summary>
    public bool KeepsCurve => SelectedId is { } id && !_new.Contains(id);
    /// <summary>Whether an exact elevation can be typed for what is selected.</summary>
    public double? Elevation => Selected is not { } l ? null : l.Closed ? l.Level : _point >= 0 && _point < l.Points.Count ? l.Points[_point].Height ?? _s.Lines.Top(l, l.Points[_point].S).Z : null;

    Point3d World((double X, double Y, double Z) p) => new Point3d(p.X, p.Y, p.Z) * _s.Scale + _s.Offset;
    Point3d OnGround(double x, double y) { var (px, py) = _s.Ground.Place(x, y); return World((px, py, _s.Ground.HeightAt(x, y) + 0.05)); }

    // ---- curves of the document ----

    /// <summary>A curve seen from above, as a plan in feet from the ground's own zero, or null when it is not one.</summary>
    static Plan? PlanOf(RhinoObject o, double scale, Vector3d offset)
    {
        return o.Geometry is Curve c ? PlanOf(c, scale, offset) : null;
    }

    static Plan? PlanOf(Curve c, double scale, Vector3d offset)
    {
        var line = c.TryGetPolyline(out var p) ? p : c.ToPolyline(0.002 * scale, 0.01, 0, scale)?.ToPolyline();
        return line == null || line.Count < 2 ? null : new Plan(line.Select(q => ((q.X - offset.X) / scale, (q.Y - offset.Y) / scale)));
    }

    /// <summary>Finds the curves that could become lines and lays them on the ground.</summary>
    public void Refresh()
    {
        _curves.Clear();
        var g = _s.Ground;
        foreach (var o in _s.Doc.Objects.GetObjectList(new ObjectEnumeratorSettings { ObjectTypeFilter = ObjectType.Curve, HiddenObjects = false, LockedObjects = true }))
        {
            string id = o.Id.ToString();
            if (!o.Visible || !_s.Doc.Layers[o.Attributes.LayerIndex].IsVisible || GroundStore.IsOurs(o) || _s.Originals.Contains(o.Id) || _s.Lines.Find(id) != null) continue;
            if (PlanOf(o, _s.Scale, _s.Offset) is not { } plan) continue;
            var (x0, y0, x1, y1) = plan.Box;
            if (x1 < g.OriginX || y1 < g.OriginY || x0 > g.OriginX + g.Width || y0 > g.OriginY + g.Depth) continue;
            if (plan.Length < 4 * g.Cell) continue;             // it stands upright, or is a speck
            var box = o.Geometry.GetBoundingBox(false);
            double z = box.Min.Z / _s.Scale;
            if (box.Max.Z - box.Min.Z < 0.01 * _s.Scale && Math.Abs(z) > 0.01 && Enumerable.Range(0, 9).Select(k => plan.At(plan.Length * k / 8)).All(p => Math.Abs(g.HeightAt(p.X, p.Y) - z) < 0.75)) continue;     // a contour of this ground
            _curves.Add((id, plan, Drape(plan)));
            if (_curves.Count == 400) break;
        }
    }

    Point3d[] Drape(Plan plan)
    {
        int n = Math.Clamp((int)(plan.Length / 1.5), 8, 2000);
        return Enumerable.Range(0, n + 1).Select(k => plan.At(plan.Length * k / n)).Select(p => OnGround(p.X, p.Y)).ToArray();
    }

    /// <summary>Cuts lines again whose curve was edited in Rhino since. The points of a wall keep their share of its length.</summary>
    public void Follow()
    {
        var before = _s.Lines.All;
        float[]? soft = null;
        foreach (var line in before)
        {
            if (!Guid.TryParse(line.Id, out var id) || _s.Doc.Objects.FindId(id) is not { IsDeleted: false } o || PlanOf(o, _s.Scale, _s.Offset) is not { } plan) continue;
            if (plan.Closed == line.Closed && Same(plan, line.Plan)) continue;
            var others = _s.Lines.All.Where(l => l.Id != line.Id).ToList();
            var keep = _s.Lines.All;
            Carry? carry = null; var earth = NodeRect.Empty;
            if (!line.Closed && !plan.Closed && _s.Lines.Problem(plan, line.Id) == null) { soft ??= (float[])_s.Ground.H.Clone(); carry = new Carry(_s.Ground, _s.Lines, line); earth = carry.Apply(plan); }
            _s.Show(others);
            if (_s.Lines.Problem(plan) is { } why) { _s.Say($"An edited curve keeps its old place in the ground. {why}"); _drawn.Remove(line.Plan); _s.Show(keep); continue; }
            var made = plan.Closed != line.Closed ? _s.Lines.Make(line.Id, plan) : plan.Closed ? Moved(line, plan)
                : Lines.Refit(line, plan);
            _s.Show(others.Append(made).ToList());
            if (carry != null) _s.ShowEarth(earth.Union(carry.Rest()));
        }
        _s.Record(before, soft);

        static LandLine Moved(LandLine line, Plan plan)
        {
            var c = plan.Centroid;
            return new LandLine(line.Id, plan) { Level = line.PlaneAt(c.X, c.Y), RiseX = line.RiseX, RiseY = line.RiseY };
        }
    }

    static bool Same(Plan a, Plan b) => Math.Abs(a.Length - b.Length) < 0.02
            && Enumerable.Range(0, 33).All(k => { var p = a.At(a.Length * k / 32); return b.Nearest(p.X, p.Y).Distance < 0.02; });

    // ---- drawing a curve on the ground ----

    // Where the pointer is on the ground, as a point in plan. A curve that has begun may run on past the edge of the site.
    Point2d? Spot(RhinoViewport view, System.Drawing.Point pixel)
    {
        var g = _s.Ground;
        if (!_s.RayAt(view, pixel, out var from, out var d)) return null;
        if (g.Raycast(from.X, from.Y, from.Z, d.X, d.Y, d.Z, out double x, out double y)) { var (px, py) = g.Place(x, y); return new(px, py); }
        if (_sketch?.Points is not { Count: > 0 } points || OnLevel(view, pixel, OnGround(points[^1].X, points[^1].Y)) is not { } level) return null;
        var p = (level - _s.Offset) / _s.Scale;
        double far = (g.Width + g.Depth) / 4;               // beyond it lies the horizon
        return p.X > g.OriginX - far && p.Y > g.OriginY - far && p.X < g.OriginX + g.Width + far && p.Y < g.OriginY + g.Depth + far ? new(p.X, p.Y) : null;
    }

    /// <summary>The curve of some control points, flat at zero in the units of the document, as Rhino's own Curve command makes it.</summary>
    Curve? Shape(IReadOnlyList<Point2d> points, bool closed)
    {
        var at = points.Select(p => new Point3d(p.X * _s.Scale + _s.Offset.X, p.Y * _s.Scale + _s.Offset.Y, 0)).ToList();
        return closed ? NurbsCurve.Create(true, Math.Min(3, at.Count - 1), at) : at.Count == 2 ? new LineCurve(at[0], at[1]) : Curve.CreateControlPointCurve(at, Math.Min(3, at.Count - 1));
    }

    void Aim(RhinoViewport view, System.Drawing.Point pixel, Sketch k)
    {
        k.Pixel = pixel;
        k.Next = Spot(view, pixel);
        double To(Point2d p) => Apart(pixel, view.WorldToClient(OnGround(p.X, p.Y)));
        k.Closing = k.Points.Count > 2 && To(k.Points[0]) < Near;
        k.Ending = !k.Closing && k.Points.Count > 1 && To(k.Points[^1]) < 5 * _s.Dpi;
        Lay(k);
    }

    // Lays the curve on the ground as it would be with the next point.
    void Lay(Sketch k)
    {
        IReadOnlyList<Point2d> points = k.Closing || k.Ending || k.Next is not { } next || k.Points.Count > 0 && next.DistanceTo(k.Points[^1]) < 0.01 ? k.Points : k.Points.Append(next).ToList();
        (k.On, k.Crossing, k.Length) = (Array.Empty<Point3d>(), false, 0);
        if (points.Count < 2 || Shape(points, k.Closing) is not { } curve || PlanOf(curve, _s.Scale, _s.Offset) is not { } plan) return;
        k.On = Drape(plan); k.Length = plan.Length;
        k.Crossing = plan.Crosses() || _s.Lines.All.Any(l => plan.Crosses(l.Plan, 2 * _s.Ground.Cell));
    }

    void Put(Sketch k)
    {
        if (k.Closing || k.Ending) { Finish(k.Closing); return; }
        if (k.Next is { } p && (k.Points.Count == 0 || p.DistanceTo(k.Points[^1]) > 0.01)) k.Points.Add(p);
    }

    /// <summary>Ends the curve being drawn and fixes it into the ground. A single point is dropped. Returns false when the curve cannot be used and stays in hand.</summary>
    public bool Finish(bool closed = false)
    {
        if (_sketch is not { } k) return true;
        k.Down = null;
        if (k.Points.Count < 2) { _sketch = null; return true; }
        if (Shape(k.Points, closed) is not { } curve || PlanOf(curve, _s.Scale, _s.Offset) is not { } plan) { _sketch = null; return true; }
        if (_s.Lines.Problem(plan) is { } why) { _s.Say($"{why} Ctrl Z takes back a point, Esc the whole curve."); return false; }
        _sketch = null;
        string id = Guid.NewGuid().ToString();
        _new.Add(id); _drawn[plan] = curve;
        Fix(id, plan);
        return true;
    }

    /// <summary>Takes back the last point of the curve being drawn. Returns whether one is being drawn.</summary>
    public bool StepBack()
    {
        if (_sketch is not { } k) return false;
        _s.Quiet();
        k.Points.RemoveAt(k.Points.Count - 1);
        if (k.Points.Count == 0) _sketch = null;
        else { k.Closing = k.Ending = false; k.Down = null; Lay(k); }
        return true;
    }

    /// <summary>Drops the curve being drawn.</summary>
    public void StopDrawing() { _sketch = null; _start = null; _add = null; }

    // ---- the foot ----

    /// <summary>The curve in the document that a wall stands on, or a copy of it when it was deleted.</summary>
    Curve CurveOf(LandLine l)
    {
        if (_drawn.TryGetValue(l.Plan, out var known)) return known;
        return _drawn[l.Plan] = Guid.TryParse(l.Id, out var id) && _s.Doc.Objects.FindId(id) is { IsDeleted: false, Geometry: Curve c } ? c.DuplicateCurve()
            : new PolylineCurve(l.Plan.Points.Select(p => new Point3d(p.X * _s.Scale + _s.Offset.X, p.Y * _s.Scale + _s.Offset.Y, 0)));
    }

    /// <summary>A curve pulled at one station. Smooth stretches stay smooth and corners stay corners.</summary>
    Curve Bend(Curve c, Plan plan, Func<double, double> share, double gap, double dx, double dy)
    {
        var t = new List<double> { c.Domain.Min };
        while (c.GetNextDiscontinuity(Continuity.G1_locus_continuous, t[^1], c.Domain.Max, Math.Cos(RhinoMath.ToRadians(8)), 1e9, out double at) && at < c.Domain.Max - 1e-9) t.Add(at);
        t.Add(c.Domain.Max);
        var parts = new List<Curve>();
        double step = Math.Min(Math.Min(plan.Length / 80, 2), gap / 6) * _s.Scale;
        for (int k = 1; k < t.Count; k++)
        {
            var part = c.Trim(t[k - 1], t[k]) ?? c;
            int n = Math.Clamp((int)Math.Ceiling(part.GetLength() / step), 3, 600);
            var points = (part.DivideByCount(n, true) ?? new[] { part.Domain.Min, part.Domain.Max }).Select(u =>
            {
                var p = part.PointAt(u);
                double w = share(plan.Nearest((p.X - _s.Offset.X) / _s.Scale, (p.Y - _s.Offset.Y) / _s.Scale).S);
                return p + new Vector3d(w * dx, w * dy, 0) * _s.Scale;
            }).ToList();
            parts.Add(Curve.CreateInterpolatedCurve(points, 3, CurveKnotStyle.Chord) ?? new PolylineCurve(points));
        }
        if (parts.Count == 1) return parts[0];
        var whole = new PolyCurve();
        foreach (var p in parts) whole.Append(p);
        return whole;
    }

    /// <summary>
    /// Puts the curves drawn here into the document, and moves the others to where their walls now stand. Called when the ground is put
    /// into the document.
    /// </summary>
    public void WriteCurves()
    {
        foreach (var l in _s.Lines.All)
        {
            if (_new.Remove(l.Id))
            {
                var a = _s.Doc.CreateDefaultAttributes();
                a.ObjectId = Guid.Parse(l.Id);
                _s.Doc.Objects.AddCurve(CurveOf(l), a);
                continue;
            }
            if (!_drawn.TryGetValue(l.Plan, out var curve) || !Guid.TryParse(l.Id, out var id) || _s.Doc.Objects.FindId(id) is not { IsDeleted: false } o) continue;
            if (PlanOf(o, _s.Scale, _s.Offset) is { } plan && Same(plan, l.Plan)) continue;
            bool locked = o.IsLocked;
            if (locked) _s.Doc.Objects.Unlock(id, true);
            if (!_s.Doc.Objects.Replace(id, curve)) RhinoApp.WriteLine("The curve of a wall could not be moved with it. Unlock its layer and move the wall again.");
            if (locked) _s.Doc.Objects.Lock(id, true);
        }
    }

    bool Locked(LandLine l) => Guid.TryParse(l.Id, out var id) && _s.Doc.Objects.FindId(id) is { IsDeleted: false } o && (o.IsLocked || _s.Doc.Layers[o.Attributes.LayerIndex].IsLocked);

    Point3d FootAt(LandLine l, double s) => World(_s.Lines.Foot(l, s));
    Point3d[] FootPoints(LandLine l) => l.Closed ? Array.Empty<Point3d>() : Lines.FootStations(l).Select(s => FootAt(l, s)).ToArray();
    Point3d[] FootLine(LandLine l, int n = 100) => Enumerable.Range(0, n + 1).Select(k => FootAt(l, l.Plan.Length * k / n)).ToArray();

    // Where the pointer is on a level plane through a point.
    Point3d? OnLevel(RhinoViewport view, System.Drawing.Point pixel, Point3d through)
    {
        if (!_s.RayAt(view, pixel, out var from, out var d)) return null;
        from = from * _s.Scale + _s.Offset;
        return Intersection.LinePlane(new Line(from, from + d), new Plane(through, Vector3d.ZAxis), out double t) && t > 0 ? from + t * d : null;
    }

    void MoveFoot(RhinoViewport view, System.Drawing.Point pixel, Pull p)
    {
        if (p.On == null && Apart(pixel, new(p.Start.X, p.Start.Y)) < 4 * _s.Dpi) return;
        if (OnLevel(view, pixel, p.At) is not { } now) return;
        var by = (now - p.Grab) / _s.Scale;
        if (by.Length > _s.Ground.Width + _s.Ground.Depth) return;          // towards the horizon
        (p.X, p.Y) = (by.X, by.Y);
        var plan = p.From.Plan.Bent(p.Share, p.X, p.Y);
        p.Problem = _s.Lines.Problem(plan, p.From.Id);
        int n = Math.Clamp((int)(plan.Length / 1.5), 8, 1000);
        p.On = Enumerable.Range(0, n + 1).Select(k => plan.At(plan.Length * k / n)).Select(q => World((q.X, q.Y, p.Earth.Foot(q.X, q.Y) + 0.05))).ToArray();
    }

    void DropFoot(Pull p)
    {
        _pull = null;
        if (p.On == null) return;
        var was = CurveOf(p.From);
        var curve = Bend(was, p.From.Plan, p.Share, p.Gap, p.X, p.Y);
        var line = curve.ToPolyline(0.002 * _s.Scale, 0.01, 0, _s.Scale)?.ToPolyline();
        var plan = line == null ? p.From.Plan.Bent(p.Share, p.X, p.Y) : new Plan(line.Select(q => ((q.X - _s.Offset.X) / _s.Scale, (q.Y - _s.Offset.Y) / _s.Scale)));
        if ((p.Problem ?? _s.Lines.Problem(plan, p.From.Id)) is { } why) { _s.Say($"The wall stays where it was. {why}"); return; }
        var before = _s.Lines.All;
        _drawn[plan] = curve;
        var soft = (float[])_s.Ground.H.Clone();
        var earth = p.Earth.Apply(plan);
        var made = Lines.Refit(p.From, plan, p.Share, p.X, p.Y);
        _s.Show(Replace(made));
        _s.ShowEarth(earth.Union(p.Earth.Rest()));
        _s.Record(before, soft);
        // The point stays active, though its place in the row may have changed.
        double s = Lines.FootStations(p.From)[p.Foot]; int extra = p.From.Feet.ToList().IndexOf(s);
        double now = extra >= 0 ? made.Feet[extra] : s * plan.Length / p.From.Plan.Length;
        _foot = Lines.FootStations(made).Select((f, k) => (Math.Abs(f - now), k)).Min().k;
        _s.Lines.Prepare(made);
        Refresh();
    }

    /// <summary>Steps back once: a drag is called off, or the selection is let go. Returns whether there was anything to step back from.</summary>
    public bool Escape()
    {
        if (_drag is { } d) { _drag = null; _s.Show(d.Before); return true; }
        if (_pull != null) { _pull = null; return true; }
        if (_sketch != null) { _sketch = null; _s.Quiet(); return true; }
        if (Selected == null) return false;
        Deselect();
        return true;
    }

    public void Deselect() { SelectedId = null; _point = _foot = -1; }

    /// <summary>Fixes a curve of the document into the ground. Returns whether it could.</summary>
    public bool Fix(string id, Plan plan)
    {
        if (_s.Lines.Problem(plan) is { } why) { _s.Say(why); _refused = id; return false; }
        var before = _s.Lines.All;
        _s.Show(before.Append(_s.Lines.Make(id, plan)).ToList());
        _s.Record(before);
        SelectedId = id; _point = _foot = -1;
        if (Selected is { } made) _s.Lines.Prepare(made);
        Refresh();
        return true;
    }

    public void Fix(IEnumerable<RhinoObject> objects)
    {
        foreach (var o in objects) if (PlanOf(o, _s.Scale, _s.Offset) is { } plan && _s.Lines.Find(o.Id.ToString()) == null) Fix(o.Id.ToString(), plan);
    }

    // ---- points ----

    /// <summary>The points to drag: on a platform its middle and four ends, on a wall the points of its top.</summary>
    Point3d[] Points(LandLine l) => l.Closed
        ? l.Plan.Ends().Prepend(l.Middle).Select(p => World((p.X, p.Y, l.PlaneAt(p.X, p.Y)))).ToArray()
        : l.Points.Select(p => World(_s.Lines.Top(l, p.S))).ToArray();

    double Near => 11 * _s.Dpi;

    static double Apart(System.Drawing.Point p, Point2d q) => Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y));

    static (double Distance, double Share) Nearest(RhinoViewport view, System.Drawing.Point p, IReadOnlyList<Point3d> line)
    {
        double best = double.MaxValue, at = 0;
        var a = view.WorldToClient(line[0]);
        for (int k = 1; k < line.Count; k++)
        {
            var b = view.WorldToClient(line[k]);
            double dx = b.X - a.X, dy = b.Y - a.Y, t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / (dx * dx + dy * dy + 1e-9), 0, 1);
            double d = Apart(p, new(a.X + t * dx, a.Y + t * dy));
            if (d < best) { best = d; at = (k - 1 + t) / (line.Count - 1); }
            a = b;
        }
        return (best, at);
    }

    Point3d[] TopLine(LandLine l, int n = 100) => Enumerable.Range(0, n + 1).Select(k => World(_s.Lines.Top(l, l.Plan.Length * k / n))).ToArray();

    int PointAt(RhinoViewport view, System.Drawing.Point p)
    {
        if (Selected is not { } l) return -1;
        return Closest(view, p, Points(l));
    }

    // The points on the top come first where both lie close together, as they do from above.
    int FootAt(RhinoViewport view, System.Drawing.Point p) => Selected is { Closed: false } l ? Closest(view, p, FootPoints(l)) : -1;

    int Closest(RhinoViewport view, System.Drawing.Point p, Point3d[] at)
    {
        int best = -1; double near = Near;
        for (int k = 0; k < at.Length; k++) { double d = Apart(p, view.WorldToClient(at[k])); if (d < near) { near = d; best = k; } }
        return best;
    }

    // What lies under the pointer: a line that is set, by its edges, its wall or its platform, or a curve still to be set.
    string? Under(RhinoViewport view, System.Drawing.Point p)
    {
        string? found = null; double near = 8 * _s.Dpi;
        foreach (var c in _curves) { double d = Nearest(view, p, c.On).Distance; if (d < near) { near = d; found = c.Id; } }
        foreach (var l in _s.Lines.All) { double d = Nearest(view, p, TopLine(l)).Distance; if (d < near) { near = d; found = l.Id; } }
        if (found != null) return found;
        if (!_s.RayAt(view, p, out var from, out var dir)) return null;
        double first = double.MaxValue, flat = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
        if (_s.Ground.Raycast(from.X, from.Y, from.Z, dir.X, dir.Y, dir.Z, out double x, out double y))
        {
            // Measured in plan along the line of sight: at a wall the ground has two heights, and either may be read here.
            var (px, py) = _s.Ground.Place(x, y);
            first = flat > 0.01 ? ((px - from.X) * dir.X + (py - from.Y) * dir.Y) / (flat * flat) : Math.Abs(from.Z - _s.Ground.HeightAt(x, y));
        }
        if (first < double.MaxValue && _s.Ground.IsHard(x, y)) found = _s.Lines.All.LastOrDefault(l => l.Closed && l.Plan.Contains(x, y))?.Id;
        foreach (var (id, wall) in _s.Display.Walls)
        {
            double t = Intersection.MeshRay(wall.Mesh, new Ray3d(from * _s.Scale, dir));
            // In front of a leaning wall the ground can be read too high, over about as far as the wall leans.
            double slack = 3 + 1.5 * (_s.Lines.Find(id)?.Points.Select(p => p.Lean).DefaultIfEmpty().Max() ?? 0);
            if (t >= 0 && t / _s.Scale < first + slack) { first = t / _s.Scale; found = id; }
        }
        return found;
    }

    // ---- the mouse ----

    public void Press(RhinoViewport view, System.Drawing.Point pixel)
    {
        _refused = null; _start = null; _add = null;
        if (_sketch is { } drawn) { drawn.Down = pixel; Aim(view, pixel, drawn); Put(drawn); return; }
        int k = PointAt(view, pixel);
        int foot = k < 0 ? FootAt(view, pixel) : -1;
        var add = k < 0 && foot < 0 && Selected is { Closed: false } open ? AddAt(view, pixel, open) : null;
        if (add is { Foot: true } on && Selected is { } stood && !Locked(stood))
        {
            var before = _s.Lines.All;
            var made = stood with { Feet = stood.Feet.Append(on.S).OrderBy(f => f).ToArray() };
            _s.Show(Replace(made));
            _s.Record(before);
            foot = Array.IndexOf(Lines.FootStations(made), on.S);
        }
        if ((foot >= 0 || add is { Foot: true }) && Selected is { } standing)
        {
            if (foot < 0) { _s.Say("The curve of this wall is locked. Unlock it, or its layer, to add a point to the foot."); return; }
            var stations = Lines.FootStations(standing); var at = FootAt(standing, stations[foot]);
            (_foot, _point) = (foot, -1);
            if (Locked(standing)) { _s.Say("The curve of this wall is locked. Unlock it, or its layer, to move the foot."); return; }
            _pull = new Pull { From = standing, Foot = foot, Start = pixel, At = at, Grab = OnLevel(view, pixel, at) ?? at, Share = Plan.Pull(stations, foot),
                Gap = Enumerable.Range(1, stations.Length - 1).Min(n => stations[n] - stations[n - 1]),
                Earth = new Carry(_s.Ground, _s.Lines, standing) };
            return;
        }
        if (k < 0 && Selected is { Closed: false } wall)
        {
            // An empty spot on the top of the selected wall gets a point of its own.
            if (add is { S: var s })
            {
                var before = _s.Lines.All;
                // It keeps the wall as it stands there. Between points that follow the earth it follows the earth too.
                var top = _s.Lines.Top(wall, s); var under = _s.Lines.Foot(wall, s);
                bool stands = wall.Points.LastOrDefault(p => p.S < s)?.Moved == true || wall.Points.FirstOrDefault(p => p.S > s)?.Moved == true;
                var added = stands ? new WallPoint(s, top.Z, Math.Sqrt((top.X - under.X) * (top.X - under.X) + (top.Y - under.Y) * (top.Y - under.Y)), true) : new WallPoint(s, Extra: true);
                var points = wall.Points.Append(added).OrderBy(p => p.S).ToArray();
                _s.Show(Replace(wall with { Points = points }));
                _s.Record(before);
                k = Array.FindIndex(points, p => p.S == s);
            }
        }
        if (k >= 0 && Selected is { } l)
        {
            _point = k; _foot = -1;
            var back = Vector3d.Zero; double height, lean = 0;
            if (l.Closed) { var p = Points(l)[k] - _s.Offset; height = p.Z / _s.Scale; }
            else
            {
                var m = l.Plan.Normal(l.Points[k].S); int side = _s.Lines.HighSide(l);
                back = new Vector3d(m.X * side, m.Y * side, 0); back.Unitize();
                height = _s.Lines.Top(l, l.Points[k].S).Z; lean = l.Points[k].Lean;
            }
            _drag = new Drag { From = l, Point = k, Start = pixel, Before = _s.Lines.All, At = Points(l)[k], Back = back, Height = height, Lean = lean };
            return;
        }
        var id = Under(view, pixel);
        if (id != null && _curves.FirstOrDefault(c => c.Id == id) is { Plan: not null } curve) { Fix(curve.Id, curve.Plan); return; }
        if (id == null && Selected == null && Spot(view, pixel) != null)
        {
            _sketch = new Sketch { Down = pixel };
            Aim(view, pixel, _sketch); Put(_sketch);
            return;
        }
        SelectedId = id; _point = _foot = -1;
        if (Selected is { } known) _s.Lines.Prepare(known);
    }

    static bool FromAbove(RhinoViewport view) => view.CameraDirection is var look && look.Unitize() && look.Z < -0.99;

    // Where a click adds a point to a wall, on the nearer of its two lines. Where they lie on each other, a view from above means the
    // foot, which moves in plan, and any other view the top, which rises.
    (double S, bool Foot)? AddAt(RhinoViewport view, System.Drawing.Point pixel, LandLine wall)
    {
        var top = Nearest(view, pixel, TopLine(wall)); var under = Nearest(view, pixel, FootLine(wall));
        bool foot = Math.Abs(top.Distance - under.Distance) < 3 * _s.Dpi ? FromAbove(view) : under.Distance < top.Distance;
        var (d, share) = foot ? under : top;
        double s = share * wall.Plan.Length;
        return d < 8 * _s.Dpi && share > 0.02 && share < 0.98 && (!foot || Lines.FootFits(wall, s)) ? (s, foot) : null;
    }

    IReadOnlyList<LandLine> Replace(LandLine l) => _s.Lines.All.Select(o => o.Id == l.Id ? l : o).ToList();

    public void Move(RhinoViewport view, System.Drawing.Point pixel)
    {
        _above = FromAbove(view);
        _start = null; _add = null;
        if (_pull is { } pull) { MoveFoot(view, pixel, pull); return; }
        if (_sketch is { } k) { Aim(view, pixel, k); return; }
        if (_drag is not { } d)
        {
            _hoverPoint = PointAt(view, pixel);
            _hoverFoot = _hoverPoint >= 0 ? -1 : FootAt(view, pixel);
            _hover = _hoverPoint >= 0 || _hoverFoot >= 0 ? null : Under(view, pixel);
            if (_hoverPoint < 0 && _hoverFoot < 0 && Selected is { Closed: false } wall) _add = AddAt(view, pixel, wall);
            if (Selected == null && _hover == null && Spot(view, pixel) is { } at) _start = OnGround(at.X, at.Y);
            return;
        }
        if (d.Leaning == null)
        {
            // The first few pixels decide between height and lean, by the direction they follow on the screen.
            var way = new Vector2d(pixel.X - d.Start.X, pixel.Y - d.Start.Y);
            if (way.Length < 5 * _s.Dpi) return;
            way.Unitize();
            Vector2d Seen(Vector3d v) => view.WorldToClient(d.At + v * _s.Scale) - view.WorldToClient(d.At);
            var up = Seen(Vector3d.ZAxis); var back = Seen(d.Back);
            bool seesUp = up.Length > 0.12 * Math.Max(back.Length, up.Length) && up.Length > 0.05, seesBack = !d.From.Closed && back.Length > 0.12 * up.Length;
            if (!seesUp && !seesBack && !d.From.Closed) return;
            d.FromAbove = !seesUp && d.From.Closed;
            d.Leaning = !d.FromAbove && (!seesUp || seesBack && Math.Abs(way * back) / back.Length > Math.Abs(way * up) / up.Length);
            d.Grab = Along(view, d.Start, d) ?? 0;
        }
        if (Along(view, pixel, d) is not { } now) return;
        double by = now - d.Grab;
        LandLine made;
        if (d.From.Closed)
        {
            by = Math.Round(d.Height + by, 1) - d.Height;
            var ends = d.From.Plan.Ends();
            made = d.Point == 0 ? d.From with { Level = d.From.Level + by } : d.From.Tilt(ends[d.Point - 1], ends[(d.Point - 1) ^ 1], by);
        }
        else
        {
            double height = d.Leaning!.Value ? d.Height : Math.Round(d.Height + by, 1), lean = d.Leaning.Value ? Math.Clamp(Math.Round(d.Lean + by, 1), 0, MostLean) : d.Lean;
            made = _s.Lines.Move(d.From, d.Point, height, lean);
        }
        _s.Show(Replace(made));
    }

    // Feet along the axis of the drag, up or back, where the pointer passes it.
    double? Along(RhinoViewport view, System.Drawing.Point pixel, Drag d)
    {
        if (d.FromAbove) return -pixel.Y / (6 * _s.Dpi);        // a platform seen from above: a foot for every few pixels up the screen
        if (!view.GetFrustumLine(pixel.X, pixel.Y, out var ray)) return null;
        var axis = new Line(d.At, d.At + (d.Leaning!.Value ? d.Back : Vector3d.ZAxis) * _s.Scale);
        return Intersection.LineLine(axis, ray, out double a, out _, 0, false) ? a : null;
    }

    public void Release()
    {
        if (_pull is { } p) { DropFoot(p); return; }
        if (_sketch is { Down: { } down } k)
        {
            // A drag draws from where it was pressed to where it is let go.
            k.Down = null;
            if (Math.Sqrt(Math.Pow(k.Pixel.X - down.X, 2) + Math.Pow(k.Pixel.Y - down.Y, 2)) > 12 * _s.Dpi && !k.Ending) Put(k);
            return;
        }
        if (_drag is not { } d) return;
        _drag = null;
        _s.Record(d.Before);
        Refresh();
    }

    /// <summary>Forgets what the pointer was over, when it leaves the ground for the bar.</summary>
    public void Leave()
    {
        _hover = null; _hoverPoint = _hoverFoot = -1; _start = null; _add = null;
        if (_sketch is { } k) { k.Next = null; k.Closing = k.Ending = false; Lay(k); }
    }

    /// <summary>The active point on the foot, in feet along it.</summary>
    double? ActiveFoot => Selected is { Closed: false } l && _foot >= 0 && Lines.FootStations(l) is var at && _foot < at.Length ? at[_foot] : null;

    /// <summary>The active point of a wall, when there is something to let go or take away.</summary>
    public WallPoint? Loose => ActiveFoot is { } s ? Selected!.Feet.Contains(s) ? new WallPoint(s, Extra: true) : null : Selected is { Closed: false } l && _point >= 0 && _point < l.Points.Count && (l.Points[_point].Moved || l.Points[_point].Extra) ? l.Points[_point] : null;

    /// <summary>Takes the selected line out of the ground, whatever point is active.</summary>
    public void Remove() { if (Dragging) return; _point = _foot = -1; Delete(); }

    /// <summary>Turns a tilted platform level again, about its middle.</summary>
    public void MakeLevel()
    {
        if (Dragging || Selected is not { Closed: true } l) return;
        var before = _s.Lines.All;
        _s.Show(Replace(l with { RiseX = 0, RiseY = 0 }));
        _s.Record(before);
        Refresh();
    }

    /// <summary>Lets a moved point go back to the earth, takes away an added one, or takes the selected line out of the ground.</summary>
    public void Delete()
    {
        if (Dragging || Selected is not { } l) return;
        var before = _s.Lines.All;
        if (ActiveFoot is { } foot)
        {
            if (!l.Feet.Contains(foot)) { _s.Say("This point on the foot always stays. Remove in the bar takes the whole wall away."); return; }
            _s.Show(Replace(l with { Feet = l.Feet.Where(f => f != foot).ToArray() }));      // the wall keeps its course
            _foot = -1;
            _s.Record(before);
            return;
        }
        if (!l.Closed && _point >= 0 && _point < l.Points.Count)
        {
            var p = l.Points[_point];
            if (p.Moved && !p.Extra) _s.Show(Replace(_s.Lines.Move(l, _point, null, 0)));
            else if (p.Extra) { _s.Show(Replace(l with { Points = l.Points.Where((_, k) => k != _point).ToArray() })); _point = -1; }
            else _point = -1;
        }
        else { _s.Show(before.Where(o => o.Id != l.Id).ToList()); Deselect(); }
        _s.Record(before);
        Refresh();
    }

    /// <summary>Sets the selected platform or wall point to an exact elevation.</summary>
    public void SetElevation(double z)
    {
        if (Selected is not { } l || Elevation == null) return;
        var before = _s.Lines.All;
        _s.Show(Replace(l.Closed ? l with { Level = z } : _s.Lines.Move(l, _point, z, l.Points[_point].Lean)));
        _s.Record(before);
        Refresh();
    }

    // ---- drawing ----

    public string Hint => _pull != null ? "Drag the foot to where the wall should stand. Esc puts it back."
        : _drag != null ? _drag.From.Closed ? "Esc puts the platform back." : _above ? "Drag back from the foot to lean. Esc puts it back." : "Up and down for the height, back from the foot to lean. Esc puts it back."
        : _sketch is { } k
        ? k.Closing ? "Click to close the curve into a platform."
            : k.Points.Count < 2 ? "Click the next point.   Esc drops the curve."
            : (k.Points.Count > 2 ? "Click on. Enter ends it as a wall, the first point closes it into a platform." : "Click on, or press Enter to end it as a wall.") + "   Ctrl Z takes back a point. Esc drops the curve."
        : _add is { } add ? add.Foot ? "Click to add a point to the foot, to bend the wall there." : "Click to add a point to the top."
        : Selected is { } l
        ? l.Closed ? "Drag the middle to lift, an end to tilt.   Click another line to switch, or empty ground to let go."
            : (_above ? "Orange top: drag a point back to lean, or lift it in Perspective." : "Orange top: drag a point up, down or back.") + "   Teal foot: drag a point to move the wall.   Click either line to add a point.   Click empty ground to let go."
        : _hover != null && _curves.Any(c => c.Id == _hover) ? "Click to use this curve: open for a wall, closed for a platform."
        : AnyCurves ? "Click on the ground to draw a wall or a platform, or click a blue curve to use it."
        : _s.Lines.All.Count > 0 ? "Click on the ground to draw another, or click a wall or a platform to shape it."
        : "Click on the ground to draw a wall. Close the curve for a platform.";

    /// <summary>What the bar says about the selected line, in two short lines.</summary>
    public (string Title, string Detail) Info
    {
        get
        {
            if (_sketch is { } k) return ("New line", k.Points.Count == 1 ? "1 point" : $"{k.Points.Count} points");
            if (Selected is not { } l)
            {
                int walls = _s.Lines.All.Count(o => !o.Closed), platforms = _s.Lines.All.Count - walls;
                static string Many(int n, string one) => n == 1 ? $"1 {one}" : $"{n} {one}s";
                return ($"{Many(walls, "wall")}, {Many(platforms, "platform")}", _curves.Count == 0 ? "click on the ground to draw" : $"{Many(_curves.Count, "curve")} ready to click");
            }
            if (l.Closed)
            {
                double grade = 100 * Math.Sqrt(l.RiseX * l.RiseX + l.RiseY * l.RiseY);
                return ($"Platform at {l.Level:0.0} ft", $"{l.Plan.Area:#,0} sq ft, {(grade < 0.05 ? "level" : $"slope {grade:0.0}%")}");
            }
            double high = Enumerable.Range(0, 41).Max(k => _s.Lines.Top(l, l.Plan.Length * k / 40).Z - _s.Lines.Foot(l, l.Plan.Length * k / 40).Z);
            return ($"Wall, {l.Plan.Length:0} ft long", high < 0.05 ? "no height yet" : $"up to {high:0.0} ft high");
        }
    }

    /// <summary>Where a section shows the selected line best: across a wall at its active point, along a platform through its middle.</summary>
    public (Point2d At, Vector2d Along)? Cut
    {
        get
        {
            if (Selected is not { } l) return null;
            if (l.Closed) { var c = l.Middle; var e = l.Plan.Ends(); return (new(c.X, c.Y), new(e[0].X - e[1].X, e[0].Y - e[1].Y)); }
            double s = ActiveFoot is { } foot && (_pull != null || _hoverPoint < 0) ? foot : _drag != null ? l.Points[_drag.Point].S : _hoverPoint >= 0 && _hoverPoint < l.Points.Count ? l.Points[_hoverPoint].S
                : _point >= 0 && _point < l.Points.Count ? l.Points[_point].S : l.Plan.Length / 2;
            var p = l.Plan.At(s); var m = l.Plan.Normal(s);
            return (new(p.X, p.Y), new(m.X, m.Y));
        }
    }

    /// <summary>Drawn in document coordinates over the ground.</summary>
    public void Draw(DrawEventArgs e)
    {
        float w = _s.Dpi;
        int Px(double v) => Math.Max(1, (int)Math.Round(v * w));
        e.Display.PushDepthTesting(false);
        foreach (var l in _s.Lines.All) if (l.Id != SelectedId) e.Display.DrawPolyline(TopLine(l), l.Id == _hover ? Hot : Set, Px(l.Id == _hover ? 3 : 2));
        foreach (var c in _curves)
        {
            bool hot = c.Id == _hover;
            e.Display.DrawPolyline(c.On, Color.FromArgb(hot ? 110 : 50, Free), Px(hot ? 11 : 8));      // wide enough to be found on the ground
            e.Display.DrawPolyline(c.On, c.Id == _refused ? Bad : Free, Px(3));
        }
        if (Selected is { } sel)
        {
            if (!sel.Closed)
            {
                e.Display.DrawPolyline(FootLine(sel), _pull == null ? Foot : Color.FromArgb(90, Foot), Px(4));
                foreach (var (p, k) in FootPoints(sel).Select((p, k) => (p, k)))
                    if (_pull == null) Handle(p, PointStyle.Square, k == _hoverFoot || k == _foot, false, Foot);
            }
            e.Display.DrawPolyline(TopLine(sel), Hot, Px(2.5));
            var at = Points(sel);
            for (int k = 0; k < at.Length; k++)
            {
                bool hot = k == _hoverPoint || k == _point, held = sel.Closed || sel.Points[k].Moved;
                if (!sel.Closed && (sel.Points[k].Moved || hot)) e.Display.DrawLine(FootAt(sel, sel.Points[k].S), at[k], hot ? Hot : Pin, Px(1));
                if (_pull == null) Handle(at[k], PointStyle.RoundControlPoint, hot, held, sel.Closed ? Pin : held ? Pin : Hot);
            }
        }
        if (_pull is { On: { } on } pull)
        {
            var color = pull.Problem != null ? Bad : Foot;
            e.Display.DrawPolyline(on, Color.FromArgb(70, color), Px(10));
            e.Display.DrawPolyline(on, color, Px(3));
            var to = OnGround(pull.At.X / _s.Scale - _s.Offset.X / _s.Scale + pull.X, pull.At.Y / _s.Scale - _s.Offset.Y / _s.Scale + pull.Y);
            e.Display.DrawLine(pull.At, to, color, Px(1));
            Handle(to, PointStyle.Square, true, true, color);
        }
        if (_add is { } add && Selected is { Closed: false } open)
            Handle(add.Foot ? FootAt(open, add.S) : World(_s.Lines.Top(open, add.S)), add.Foot ? PointStyle.Square : PointStyle.RoundControlPoint, true, false, add.Foot ? Foot : Hot);
        if (_start is { } begin) Handle(begin, PointStyle.RoundControlPoint, false, false, Free);
        if (_sketch is { } k2)
        {
            var color = k2.Crossing ? Bad : Free;
            var points = k2.Points.Select(p => OnGround(p.X, p.Y)).ToList();
            var frame = k2.Closing ? points.Append(points[0]) : k2.Next is { } q && !k2.Ending ? points.Append(OnGround(q.X, q.Y)) : points;
            if (frame.Count() > 2) e.Display.DrawPatternedPolyline(frame, Color.FromArgb(120, color), 0x0F0F0F0F, Px(1), false);
            if (k2.On.Length > 1) { e.Display.DrawPolyline(k2.On, Color.FromArgb(70, color), Px(9)); e.Display.DrawPolyline(k2.On, color, Px(3)); }
            for (int n = 0; n < points.Count; n++) Handle(points[n], PointStyle.RoundControlPoint, n == 0 && k2.Closing || n == points.Count - 1 && k2.Ending, n == 0 && k2.Closing, color);
            if (k2.Next is { } next && !k2.Closing && !k2.Ending) Handle(OnGround(next.X, next.Y), PointStyle.RoundControlPoint, false, false, color);
        }
        e.Display.PopDepthTesting();

        // White inside while a point follows the earth, filled once it holds the wall.
        void Handle(Point3d p, PointStyle style, bool hot, bool held, Color color)
        {
            if (hot) e.Display.DrawPoint(p, PointStyle.RoundSimple, 13 * w, Color.FromArgb(80, color));
            e.Display.DrawPoint(p, style, color, held ? color : Color.White, (style == PointStyle.Square ? 5 : 6) * w, 2 * w, 0, 0, true, false);
        }
    }

    /// <summary>Where to write a label, and what.</summary>
    public (Point3d At, string Text, Color Color)? Label
    {
        get
        {
            if (_pull is { On: not null } p)
                return (OnGround((p.At.X - _s.Offset.X) / _s.Scale + p.X, (p.At.Y - _s.Offset.Y) / _s.Scale + p.Y), p.Problem != null ? "too close to another line" : $"moved {Math.Sqrt(p.X * p.X + p.Y * p.Y):0.0} ft", p.Problem != null ? Bad : Foot);
            if (_sketch is { } q)
            {
                if (q.On.Length == 0 || (q.Closing ? q.Points[0] : q.Next) is not { } end) return null;
                return (OnGround(end.X, end.Y), q.Crossing ? "crosses a line" : q.Closing ? "platform" : $"{q.Length:0} ft long", q.Crossing ? Bad : Free);
            }
            if (Selected is not { } l) return null;
            if (_drag == null && _hoverFoot >= 0 && !l.Closed && Lines.FootStations(l) is var stations && _hoverFoot < stations.Length)
            {
                var foot = _s.Lines.Foot(l, stations[_hoverFoot]);
                return (World(foot), $"foot {foot.Z:0.0} ft", Foot);
            }
            int k = _drag?.Point ?? (_hoverPoint >= 0 ? _hoverPoint : _point);
            if (l.Closed)
            {
                double grade = 100 * Math.Sqrt(l.RiseX * l.RiseX + l.RiseY * l.RiseY);
                var at = Points(l)[Math.Max(0, k)];
                string slope = grade < 0.05 ? "level" : $"slope {grade:0.0}%";
                return (at, $"{(at.Z - _s.Offset.Z) / _s.Scale:0.0} ft   {slope}", Pin);
            }
            if (k < 0 || k >= l.Points.Count) return null;
            var top = _s.Lines.Top(l, l.Points[k].S); var under = _s.Lines.Foot(l, l.Points[k].S);
            string lean = l.Points[k].Lean != 0 ? $"   leans {l.Points[k].Lean:0.0} ft" : "";
            return (World(top), $"top {top.Z:0.0} ft   wall {Math.Max(0, top.Z - under.Z):0.0} ft{lean}{(l.Points[k].Moved ? "" : "   follows the earth")}", Pin);
        }
    }
}
