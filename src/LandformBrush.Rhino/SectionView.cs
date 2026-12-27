using System.Drawing;
using LandformBrush.Core;
using Rhino.Display;
using Rhino.Geometry;

namespace LandformBrush.RhinoPlugin;

/// <summary>
/// A live section in the corner of the view, at one scale for height and width. With a brush it runs left to right as the view does,
/// through the brush; with a wall selected it cuts across the wall. The ground as it was when it was opened is a dashed line, with
/// fill above it and cut below it in the colours of the brushes. A line on the ground, from A to A′ in every view, shows where it is cut.
/// </summary>
sealed class SectionView
{
    public static readonly Color Fill = Color.FromArgb(202, 84, 26), Cut = Color.FromArgb(28, 102, 176), Level = Color.FromArgb(22, 124, 86), Smooth = Color.FromArgb(122, 70, 146);
    static readonly Color Soil = Color.FromArgb(222, 211, 192), Ink = Color.FromArgb(44, 38, 32), Muted = Color.FromArgb(150, 140, 128), Hair = Color.FromArgb(232, 227, 218);

    readonly BrushSession _s;
    Point2d? _at; Vector2d _along = new Vector2d(1, 0);
    double _span = 120, _z;

    public SectionView(BrushSession session) => _s = session;

    /// <summary>Where it was last drawn, in pixels. A click here does not reach the ground.</summary>
    public RectangleF Box { get; private set; }

    /// <summary>Settles where to cut, for the view that shows the section. Called before anything is drawn.</summary>
    public void Aim(RhinoViewport view, float unit)
    {
        _shown = Width(view.Size, unit) >= 200 && view.Size.Height / unit >= 380;
        if (_shown) Aim(view);
        _shown &= _at != null;
    }
    bool _shown;

    static float Width(Size view, float unit) => Math.Min(360, view.Width / unit * 0.4f);

    /// <summary>The line of the cut on the ground, in document units from the ground's own zero: long and short dashes, with solid ends.</summary>
    public void DrawLine(DrawEventArgs e, float unit)
    {
        if (!_shown) return;
        const int n = 240, end = 9;
        var line = Trace(n);
        int first = line.FindIndex(p => p != null), last = line.FindLastIndex(p => p != null);
        if (last - first < 2 * end) return;
        int Px(double v) => Math.Max(1, (int)Math.Round(v * unit));
        // The ink lies a little nearer to the viewer than the white under it, along the line of sight, so it does not move on the screen.
        var view = e.Viewport; var eye = view.CameraLocation - _s.Offset; var ahead = view.CameraDirection; ahead.Unitize();
        double step = 0.004 * (_s.Ground.Width + _s.Ground.Depth) * _s.Scale;
        Point3d Nearer(Point3d p) => view.IsPerspectiveProjection ? p + 0.006 * (eye - p) : p - ahead * step;
        void Runs(Func<int, bool> on, Color color, int wide, bool near = true)
        {
            var run = new List<Point3d>();
            for (int k = first; k <= last + 1; k++)
            {
                if (k <= last && line[k] is { } p && on(k)) { run.Add(near ? Nearer(p) : p); continue; }
                if (run.Count > 1) e.Display.DrawPolyline(run, color, wide);
                run.Clear();
            }
        }
        bool Solid(int k) => k - first <= end || last - k <= end;
        Runs(_ => true, Color.FromArgb(150, 255, 255, 255), Px(4.5), false);
        Runs(k => Solid(k) || k % 20 is <= 12 or 15 or 16, Ink, Px(1.6));
        Runs(k => k - first <= end, Ink, Px(3)); Runs(k => last - k <= end, Ink, Px(3));
    }

    /// <summary>The letters at both ends of the line, with a pointer the way the section looks.</summary>
    public void DrawEnds(DrawEventArgs e, float unit)
    {
        if (!_shown) return;
        var line = Trace(240);
        int first = line.FindIndex(p => p != null), last = line.FindLastIndex(p => p != null);
        if (last - first < 18) return;
        var view = e.Viewport;
        Point2d Seen(Point3d p) => view.WorldToClient(p + _s.Offset);
        foreach (var (at, text, way) in new[] { (line[first]!.Value, "A", -1), (line[last]!.Value, "A′", 1) })
        {
            var p = Seen(at);
            var out2 = Seen(at + new Vector3d(_along.X, _along.Y, 0) * way * _s.Scale) - p;
            var look = Seen(at + new Vector3d(-_along.Y, _along.X, 0) * _s.Scale) - p;
            if (out2.Unitize()) p += out2 * 10 * unit;
            if (look.Unitize())
            {
                var side = new Vector2d(-look.Y, look.X);
                for (float d = 7; d <= 16; d += 0.5f)
                {
                    var c = p + look * d * unit; double half = (16 - d) * 0.9 * unit;
                    e.Display.Draw2dLine(Pt(c - side * half), Pt(c + side * half), Ink, Math.Max(1, unit));
                }
            }
            Letter(e, Pt(p), text, unit);
        }
        static PointF Pt(Point2d p) => new((float)p.X, (float)p.Y);
    }

    static void Letter(DrawEventArgs e, PointF at, string text, float unit)
    {
        e.Display.DrawRoundedRectangle(at, 20 * unit, 20 * unit, 10 * unit, Ink, 1.5f * unit, Color.FromArgb(253, 252, 249));
        e.Display.Draw2dText(text, Ink, new Point2d(at.X, at.Y), true, (int)(12 * unit), "Segoe UI");
    }

    // Points on the ground along the cut, none where it leaves the site.
    List<Point3d?> Trace(int n)
    {
        var at = _at!.Value; var g = _s.Ground;
        return Enumerable.Range(0, n + 1).Select(k =>
        {
            double u = ((double)k / n - 0.5) * _span, x = at.X + u * _along.X, y = at.Y + u * _along.Y;
            if (!g.OnSite(x, y)) return (Point3d?)null;
            var (px, py) = g.Place(x, y);
            return new Point3d(px, py, g.HeightAt(x, y) + 0.05) * _s.Scale;
        }).ToList();
    }

    public void Draw(DrawEventArgs e, float unit)
    {
        var size = e.Viewport.Size;
        float w = Width(size, unit), h = w * 0.42f;
        Box = default;
        if (!_shown || _at is not { } at) return;
        w *= unit; h *= unit;
        var box = Box = new RectangleF(size.Width - w - 14 * unit, size.Height - h - 14 * unit, w, h);
        var g = _s.Ground;

        e.Display.DrawRoundedRectangle(new PointF(box.X + w / 2, box.Y + h / 2), w, h, 10 * unit, Color.FromArgb(214, 207, 196), 1, Color.FromArgb(250, 252, 251, 247));
        double scale = w / _span;                   // pixels per foot
        double z0 = _z - 0.42 * h / scale, z1 = _z + 0.58 * h / scale;
        float X(double u) => (float)(box.X + w / 2 + u * scale);
        float Y(double z) => (float)Math.Clamp(box.Bottom - (z - z0) * scale, box.Y + 1, box.Bottom - 1);

        // Heights along the cut. A leaning wall moves points along it too.
        int n = (int)(w / 3) - 2;
        var now = new List<(double U, double Z, double Was)>(n + 1);
        for (int k = 0; k <= n; k++)
        {
            double u = ((double)k / n - 0.5) * (_span - 4 / scale), x = at.X + u * _along.X, y = at.Y + u * _along.Y;
            if (!g.OnSite(x, y)) { now.Add((double.NaN, 0, 0)); continue; }
            var (px, py) = g.Place(x, y);
            now.Add(((px - at.X) * _along.X + (py - at.Y) * _along.Y, g.HeightAt(x, y), g.HeightAt(x, y, _s.Before)));
        }
        // A high mound stays in the frame, below the title and with room for the figure, as long as the lowest ground stays in it too.
        double peak = now.Where(p => !double.IsNaN(p.U)).Select(p => Math.Max(p.Z, p.Was)).DefaultIfEmpty(_z).Max() + 7 + 26 * unit / scale;
        double low = now.Where(p => !double.IsNaN(p.U)).Select(p => Math.Min(p.Z, p.Was)).DefaultIfEmpty(_z).Min() - 2;
        double up = Math.Clamp(peak - z1, 0, Math.Max(0, low - z0));
        z0 += up; z1 += up;
        double every = _span < 90 ? 5 : _span < 180 ? 10 : 20;
        for (double z = Math.Ceiling(z0 / every) * every; z < z1; z += every)
        {
            e.Display.Draw2dLine(new PointF(box.X + 1, Y(z)), new PointF(box.Right - 1, Y(z)), Hair, 1);
        }
        List<(PointF A, PointF B)> soil = new(), fill = new(), cut = new(), was0 = new(), top0 = new();
        static (PointF, PointF) Flat(float x0, float y0, float x1, float y1) => (new(x0, y0), new(x1, y1));
        float step = w / n + 1;
        void Column(double u, double z, double was)
        {
            float x = X(u), top = Y(z), old = Y(was);
            if (x < box.X + 2 || x > box.Right - 2) return;
            soil.Add(Flat(x, Math.Max(top, z > was ? old : top), x, box.Bottom - 2));
            if (Math.Abs(top - old) >= 1) (z > was ? fill : cut).Add(Flat(x, top, x, old));
        }
        for (int k = 0; k < now.Count; k++)
        {
            var b = now[k];
            if (double.IsNaN(b.U)) continue;
            Column(b.U, b.Z, b.Was);
            if (k == 0 || double.IsNaN(now[k - 1].U)) continue;
            var a = now[k - 1];                     // the face of a leaning wall spans several columns
            int more = (int)Math.Min(100, Math.Abs(b.U - a.U) * scale / (step - 1) - 0.5);
            for (int m = 1; m <= more; m++) { double t = m / (more + 1.0); Column(a.U + t * (b.U - a.U), a.Z + t * (b.Z - a.Z), a.Was + t * (b.Was - a.Was)); }
        }
        for (int k = 1; k < now.Count; k++)
            if (k / 3 % 2 == 0 && !double.IsNaN(now[k].U) && !double.IsNaN(now[k - 1].U) && Math.Abs(Y(now[k].Was) - Y(now[k].Z)) >= 1)
            {
                double u0 = ((k - 1.0) / n - 0.5) * _span, u1 = ((double)k / n - 0.5) * _span;
                was0.Add(Flat(X(u0), Y(now[k - 1].Was), X(u1), Y(now[k].Was)));
            }
        bool In(double u) => !double.IsNaN(u) && X(u) >= box.X + 1 && X(u) <= box.Right - 1;
        for (int k = 1; k < now.Count; k++) if (In(now[k - 1].U) && In(now[k].U) && Math.Max(now[k - 1].Z, now[k].Z) > z0) top0.Add(Flat(X(now[k - 1].U), Y(now[k - 1].Z), X(now[k].U), Y(now[k].Z)));
        void All(List<(PointF A, PointF B)> lines, Color color, float wide) { foreach (var (a, b) in lines) e.Display.Draw2dLine(a, b, color, wide); }
        All(soil, Soil, step); All(fill, Color.FromArgb(236, 178, 146), step); All(cut, Color.FromArgb(190, 212, 234), step);
        All(was0, Muted, 1.2f * unit); All(top0, Ink, 2.2f * unit);

        for (double z = Math.Ceiling(z0 / every) * every; z < z1; z += every)
            if (Y(z) > box.Y + 33 * unit && Y(z) < box.Bottom - 6 * unit) e.Display.Draw2dText($"{z:0}", Muted, new Point2d(box.X + 14 * unit, Y(z)), true, (int)(10 * unit), "Segoe UI");
        if (!_s.Lining)
        {
            var color = _s.Tool switch { BrushTool.Raise => Fill, BrushTool.Dig => Cut, BrushTool.Smooth => Smooth, _ => Level };
            foreach (int side in new[] { -1, 1 })
            {
                double u = side * _s.Size / 2, x = at.X + u * _along.X, y = at.Y + u * _along.Y;
                if (Math.Abs(u) > _span / 2 || !g.OnSite(x, y)) continue;
                float top = Y(g.HeightAt(x, y));
                e.Display.Draw2dLine(new PointF(X(u), top - 9 * unit), new PointF(X(u), top + 9 * unit), color, 2 * unit);
            }
        }
        Figure(e, _s.Lining ? _span * 0.2 : Math.Min(_s.Size / 2 + 4, _span * 0.42), X, Y, now, scale, box.Y);
        e.Display.Draw2dText(_s.Lining && _s.LineTool.Selected is { } l ? l.Closed ? "Section along the platform" : "Section across the wall" : "Section", Ink, new Point2d(box.X + w / 2, box.Y + 14 * unit), true, (int)(11 * unit), "Segoe UI");
        Letter(e, new PointF(box.X + 15 * unit, box.Y + 15 * unit), "A", unit); Letter(e, new PointF(box.Right - 15 * unit, box.Y + 15 * unit), "A′", unit);
    }

    // The same person as on the ground, for scale.
    static void Figure(DrawEventArgs e, double u, Func<double, float> x, Func<double, float> y, List<(double U, double Z, double)> now, double scale, float top)
    {
        var at = now.Where(p => !double.IsNaN(p.U)).OrderBy(p => Math.Abs(p.U - u)).FirstOrDefault();
        if (at == default || Math.Abs(at.U - u) > 3) return;
        float fx = x(at.U), fy = y(at.Z), s = (float)scale;
        if (fy - 6 * s < top) return;
        e.Display.Draw2dLine(new PointF(fx, fy), new PointF(fx, fy - 4.7f * s), Ink, Math.Max(1.5f, 1.1f * s));
        e.Display.DrawRoundedRectangle(new PointF(fx, fy - 5.25f * s), 0.9f * s, 0.9f * s, 0.45f * s, Ink, 0, Ink);
    }

    void Aim(RhinoViewport view)
    {
        var right = new Vector2d(view.CameraX.X, view.CameraX.Y);
        if (!right.Unitize()) right = new Vector2d(1, 0);
        if (_s.Lining && _s.LineTool.Cut is { } cut)
        {
            (_at, _along) = (cut.At, cut.Along); _along.Unitize();
            if (_along * right < 0) _along = -_along;
            var l = _s.LineTool.Selected!;
            _span = l.Closed ? Math.Clamp(cut.Along.Length * 1.6, 60, 300) : 80;
            _z = _s.Ground.HeightAt(cut.At.X, cut.At.Y, _s.Before);
            double a = _s.Ground.HeightAt(cut.At.X + _along.X, cut.At.Y + _along.Y), b = _s.Ground.HeightAt(cut.At.X - _along.X, cut.At.Y - _along.Y);
            _z = (a + b) / 2;
            if (l.Closed) return;
            // Wide enough at true scale for the foot of the wall and the top of the earth behind it.
            var tall = Enumerable.Range(-20, 41).Select(k => (X: cut.At.X + 2 * k * _along.X, Y: cut.At.Y + 2 * k * _along.Y))
                .Where(p => _s.Ground.OnSite(p.X, p.Y)).Select(p => _s.Ground.HeightAt(p.X, p.Y)).ToList();
            if (tall.Count == 0) return;
            _span = Math.Clamp((tall.Max() - tall.Min() + 11) / 0.3, 80, 200);
            _z = tall.Min() - 2 + 0.42 * 0.42 * _span;
            return;
        }
        if (_s.Lining) { _at = null; return; }
        if (_s.At is { } p) _at = p;
        _at ??= new Point2d(_s.Ground.OriginX + _s.Ground.Width / 2, _s.Ground.OriginY + _s.Ground.Depth / 2);
        _along = right;
        _span = Math.Clamp(_s.Size * 3.2, 60, 260);
        // Held to the ground as it was, so that the earth is seen to rise and fall, and following once it leaves the frame.
        double was = _s.Ground.HeightAt(_at.Value.X, _at.Value.Y, _s.Before), now = _s.Ground.HeightAt(_at.Value.X, _at.Value.Y), room = _span * 0.1;
        _z = Math.Clamp(was, now - room, now + room);
    }
}
