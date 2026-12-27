using Eto.Drawing;
using Rhino.Display;

namespace LandformBrush.RhinoPlugin;

/// <summary>
/// A small picture on the screen, such as the bar. It is painted once, with smooth edges and proper type, and painted again only
/// when what it shows changes.
/// </summary>
sealed class Picture : IDisposable
{
    string? _key;
    DisplayBitmap? _image;

    /// <param name="display">The view being drawn.</param>
    /// <param name="key">Everything the picture depends on.</param>
    /// <param name="x">Left edge in pixels.</param>
    /// <param name="y">Upper edge in pixels.</param>
    /// <param name="width">Width in units of <paramref name="unit"/> pixels.</param>
    /// <param name="height">Height in the same units.</param>
    /// <param name="unit">Pixels per unit.</param>
    /// <param name="paint">Paints it, in units.</param>
    public void Draw(DisplayPipeline display, string key, double x, double y, float width, float height, float unit, Action<Graphics> paint)
    {
        key = $"{key}|{width}|{height}|{unit}";
        if (key != _key || _image == null)
        {
            using var picture = new Bitmap(Math.Max(1, (int)Math.Ceiling(width * unit)), Math.Max(1, (int)Math.Ceiling(height * unit)), PixelFormat.Format32bppRgba);
            using (var g = new Graphics(picture))
            {
                g.AntiAlias = true;
                g.ScaleTransform(unit);
                paint(g);
            }
            using var file = new MemoryStream();
            picture.Save(file, ImageFormat.Png);
            file.Position = 0;
            using var copy = new System.Drawing.Bitmap(file);
            _image?.Dispose();
            _image = new DisplayBitmap(copy);
            _key = key;
        }
        display.DrawBitmap(_image, (int)Math.Round(x), (int)Math.Round(y));
    }

    public void Dispose() { _image?.Dispose(); _image = null; }
}

/// <summary>Colours, type and icons of the interface.</summary>
static class Paint
{
    public static readonly Color Ink = Color.FromArgb(44, 38, 32), Paper = Color.FromArgb(253, 252, 249, 246), Muted = Color.FromArgb(128, 118, 106),
        Hair = Color.FromArgb(226, 221, 212), Hover = Color.FromArgb(240, 236, 228), Pale = Color.FromArgb(190, 184, 174), Alarm = Color.FromArgb(186, 44, 32);

    static readonly Dictionary<(float, bool), Font> _fonts = new();
    static readonly string _family = OperatingSystem.IsWindows() ? "Segoe UI" : SystemFonts.Default().FamilyName;

    /// <summary>The interface type at a height in units.</summary>
    public static Font Type(float size, bool bold = false)
    {
        if (!_fonts.TryGetValue((size, bold), out var f)) _fonts[(size, bold)] = f = new Font(_family, size * 0.75f, bold ? FontStyle.Bold : FontStyle.None);
        return f;
    }

    public static void Text(Graphics g, string text, Font font, Color color, float x, float y, float align = 0)
    {
        var size = g.MeasureString(font, text);
        g.DrawText(font, color, x - align * size.Width, y - size.Height / 2, text);
    }

    /// <summary>A sheet of paper with a soft shadow, inside a margin of 10.</summary>
    public static void Sheet(Graphics g, float width, float height, Color? fill = null, float round = 11)
    {
        for (int k = 7; k > 0; k--) g.FillPath(Color.FromArgb(40, 32, 24, 5), GraphicsPath.GetRoundRect(new RectangleF(10 - k, 12 - k, width + 2 * k, height + 2 * k), round + k));
        g.FillPath(fill ?? Paper, GraphicsPath.GetRoundRect(new RectangleF(10, 10, width, height), round));
    }

    /// <summary>An icon in a square of 24, drawn around a point.</summary>
    public static void Icon(Graphics g, BarAction what, Color color, float x, float y, float size = 24)
    {
        g.SaveTransform();
        g.TranslateTransform(x - size / 2, y - size / 2);
        g.ScaleTransform(size / 24);
        using var pen = new Pen(color, 1.9f) { LineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        using var thin = new Pen(new Color(color, 0.5f), 1.5f) { LineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var soft = new Color(color, 0.22f);
        PointF P(double a, double b) => new((float)a, (float)b);
        void Lines(Pen with, params PointF[] p) { using var path = new GraphicsPath(); path.AddLines(p); g.DrawPath(with, path); }
        switch (what)
        {
            case BarAction.Raise:
                using (var hill = new GraphicsPath())
                {
                    hill.AddBezier(P(1.5, 20), P(7, 20), P(7, 9.5), P(12, 9.5)); hill.AddBezier(P(12, 9.5), P(17, 9.5), P(17, 20), P(22.5, 20));
                    g.FillPath(soft, hill); g.DrawPath(pen, hill);
                }
                Lines(pen, P(12, 6.3), P(12, 1.5)); Lines(pen, P(9.6, 3.8), P(12, 1.4), P(14.4, 3.8));
                break;
            case BarAction.Level:
                using (var fill = new GraphicsPath()) { fill.AddLines(P(1.5, 20.5), P(7, 14), P(17, 14), P(22.5, 7), P(22.5, 20.5)); fill.CloseFigure(); g.FillPath(soft, fill); }
                Lines(thin, P(7, 14), P(17, 14), P(22.5, 7)); Lines(thin, P(1.5, 20.5), P(7, 14));
                using (var pad = new Pen(color, 2.8f) { LineCap = PenLineCap.Round }) Lines(pad, P(6.5, 14), P(17.5, 14));
                break;
            case BarAction.Smooth:
                Lines(thin, P(2, 9), P(5, 4), P(8, 9.5), P(11, 4.5), P(14, 9), P(17, 3.5), P(22, 7));
                using (var wave = new GraphicsPath())
                {
                    wave.AddBezier(P(1.5, 18.5), P(7, 12), P(10, 13.5), P(12.5, 15.5)); wave.AddBezier(P(12.5, 15.5), P(15.5, 17.8), P(18, 17), P(22.5, 12));
                    g.DrawPath(pen, wave);
                }
                break;
            case BarAction.Line:
                using (var face = new GraphicsPath())
                {
                    face.AddBezier(P(2, 9), P(8, 1), P(14, 13), P(22, 4)); face.AddLine(P(22, 4), P(22, 14)); face.AddBezier(P(22, 14), P(14, 23), P(8, 12), P(2, 19)); face.CloseFigure();
                    g.FillPath(soft, face); g.DrawPath(thin, face);
                }
                using (var top = new GraphicsPath()) { top.AddBezier(P(2, 9), P(8, 1), P(14, 13), P(22, 4)); g.DrawPath(pen, top); }
                break;
            case BarAction.Undo or BarAction.Redo:
                if (what == BarAction.Redo) { g.TranslateTransform(24, 0); g.ScaleTransform(-1, 1); }
                Lines(pen, P(8, 4.5), P(3.5, 9), P(8, 13.5));
                using (var turn = new GraphicsPath()) { turn.AddLine(P(3.5, 9), P(14, 9)); turn.AddBezier(P(14, 9), P(22, 9), P(22, 19.5), P(14, 19.5)); turn.AddLine(P(14, 19.5), P(10, 19.5)); g.DrawPath(pen, turn); }
                break;
        }
        g.RestoreTransform();
    }
}
