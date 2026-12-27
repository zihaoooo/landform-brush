using System.Drawing;
using LandformBrush.Core;
using Rhino.Display;
using Rhino.Geometry;

namespace LandformBrush.RhinoPlugin;

/// <summary>
/// The elevation of every fifth contour, written where it meets the edge of the site while the ground is brushed. The figures are drawn
/// only, and never enter the document.
/// </summary>
sealed class EdgeMarks
{
    static readonly Color Figures = Color.FromArgb(92, 74, 56);

    readonly Ground _g;
    readonly double _scale;
    readonly Rim _rim;
    readonly (Point3d At, Vector3d Out, string Text)[][] _marks;

    public EdgeMarks(Ground ground, double scale)
    {
        _g = ground; _scale = scale; _rim = new Rim(ground);
        _marks = new (Point3d, Vector3d, string)[ground.TileCount][];
    }

    /// <summary>Takes in the heights of tiles that changed.</summary>
    public void Update(IReadOnlyCollection<int> tiles)
    {
        double every = _g.Interval * GroundDisplay.IndexEvery;
        Point3d At(int k)
        {
            double x = _g.OriginX + k % _g.Nx * _g.Cell, y = _g.OriginY + k / _g.Nx * _g.Cell;
            if (_g.Dx != null) { x += _g.Dx[k]; y += _g.Dy![k]; }
            return new Point3d(x, y, _g.Z[k]) * _scale;
        }
        foreach (int t in tiles)
        {
            var marks = new List<(Point3d, Vector3d, string)>();
            foreach (var s in _rim.Of(t))
            {
                double za = _g.Z[s.A] / every, zb = _g.Z[s.B] / every, level = Math.Ceiling(Math.Min(za, zb) - 1e-6);
                if (Math.Abs(za - zb) <= 1e-6 || level >= Math.Max(za, zb) - 1e-6) continue;
                Point3d a = At(s.A), b = At(s.B);
                marks.Add((a + (level - za) / (zb - za) * (b - a), new Vector3d(s.OutX, s.OutY, 0), $"{level * every + 0.0:0.##}"));
            }
            _marks[t] = marks.ToArray();
        }
    }

    /// <summary>Writes the figures along the edges that face the viewer, thinned out where they would crowd.</summary>
    public void Draw(DrawEventArgs e, Vector3d offset, float unit)
    {
        var view = e.Viewport; var size = view.Size;
        bool above = view.CameraDirection * Vector3d.ZAxis < -0.985 * view.CameraDirection.Length;
        var used = new List<Point2d>();
        foreach (var tile in _marks)
            foreach (var (at, away, text) in tile ?? Array.Empty<(Point3d, Vector3d, string)>())
            {
                var p = at + offset;
                var look = view.IsPerspectiveProjection ? p - view.CameraLocation : view.CameraDirection;
                if (!above && look * away > -0.12 * look.Length) continue;
                var q = view.WorldToClient(p);
                if (above) { var o = view.WorldToClient(p + away * _scale) - q; o.Unitize(); q += o * 15 * unit; } else q.Y += 12 * unit;
                if (q.X < 0 || q.Y < 0 || q.X > size.Width || q.Y > size.Height || used.Any(u => Math.Abs(u.X - q.X) < 26 * unit && Math.Abs(u.Y - q.Y) < 15 * unit)) continue;
                used.Add(q);
                e.Display.Draw2dText(text, Figures, q, true, (int)(11 * unit), "Segoe UI");
            }
    }
}
