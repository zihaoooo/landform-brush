using System.Drawing;
using LandformBrush.Core;
using Rhino.Display;
using Rhino.Geometry;
using Ink = Eto.Drawing.Color;

namespace LandformBrush.RhinoPlugin;

enum BarAction { None, Panel, Raise, Level, Smooth, Line, Size, Strength, Feather, Curve, Straight, Corner, TopSmooth, TopSharp, LetGo, MakeLevel, Remove, Undo, Redo, Done, Gentler, Slope, Steeper, Detail, Existing, SlopeColors, PlatformSlope, PlatformElevation }

/// <summary>
/// What the brush shows: the ring, the figure for scale, a label beside it, a section, and a bar at the top of the active view. With
/// Line in hand the sliders make way for the line that is selected. Before the first stroke a second row sets up the ground.
/// </summary>
sealed class BrushBar : IDisposable
{
    const float Top = 26, Height = 56, RowTop = Top + Height + 8, RowHeight = 34, Margin = 10;
    const double Least = 2, Most = 160;             // brush widths on the slider, in feet

    readonly BrushSession _s;
    readonly SectionView _section;
    readonly Picture _bar = new(), _info = new(), _row = new(), _hint = new(), _legend = new(), _numbers = new();
    float _dpi = 1;

    public BrushBar(BrushSession session)
    {
        _s = session;
        _section = new SectionView(session);
        _s.Display.OnGround = DrawBrush;
        _s.Display.OnScreen = DrawScreen;
        _s.Display.OnTop = e => { if (_s.Lining) _s.LineTool.Draw(e); };
    }

    public void Dispose() { _bar.Dispose(); _info.Dispose(); _row.Dispose(); _hint.Dispose(); _legend.Dispose(); _numbers.Dispose(); }

    /// <summary>The view under the pointer. Only this one shows the bar.</summary>
    public Guid View { get; set; }
    /// <summary>The button or slider under the pointer.</summary>
    public BarAction Hover { get; set; }

    // ---- layout, in units of one point of the screen ----

    /// <summary>One thing in the bar: where it starts and how wide it is.</summary>
    readonly record struct Item(BarAction Action, float X, float Width);

    sealed record Plan(float Unit, bool Compact, float Width, List<Item> Items, float RowWidth, List<Item> Row, float ViewWidth)
    {
        public float X => (ViewWidth - Width) / 2;
        public float RowX => (ViewWidth - RowWidth) / 2;
    }

    Plan Arrange(int pixels)
    {
        float wide = pixels / _dpi;
        bool compact = wide < 800;
        float least = 566, unit = _dpi * Math.Min(1, (wide - 12) / least);
        var items = new List<Item>(); float x = 7;
        void Add(BarAction a, float w, float gap = 2) { items.Add(new(a, x, w)); x += w + gap; }
        float tool = compact ? 42 : 62, slider = compact ? 86 : 116;
        Add(BarAction.Raise, tool); Add(BarAction.Level, tool); Add(BarAction.Smooth, tool); Add(BarAction.Line, tool, 14);
        if (!_s.Lining) { Add(BarAction.Size, slider, 6); Add(BarAction.Strength, slider, 6); Add(BarAction.Feather, slider, 14); }
        else
        {
            float end = x + 3 * slider + 12, at = end;
            void Before(BarAction a, float w) { at -= w; items.Add(new(a, at, w)); at -= 5; }
            if (_s.LineTool.Selected is { } l)
            {
                Before(BarAction.Remove, 62);
                if (_s.LineTool.Loose is { } p) Before(BarAction.LetGo, p.Extra ? 78 : 54);
                if (l.Closed && (l.RiseX != 0 || l.RiseY != 0)) Before(BarAction.MakeLevel, 54);
                if (_s.LineTool.Sharp != null) { Before(BarAction.TopSharp, 46); at += 3; Before(BarAction.TopSmooth, 54); }
                else if (l.Corners != null && !compact) Before(BarAction.Corner, 92);
            }
            else
            {
                if (_s.LineTool.Straight) Before(BarAction.Corner, compact ? 86 : 92);
                Before(BarAction.Straight, 52); at += 3; Before(BarAction.Curve, 46);
            }
            x = end + 14;
        }
        Add(BarAction.Undo, 34, 0); Add(BarAction.Redo, 34, 8); Add(BarAction.Done, compact ? 54 : 64, 0);
        float width = x + 7;
        var row = new List<Item>(); x = 7;
        if (_s.Untouched)
        {
            void Next(BarAction a, float w, float gap) { row.Add(new(a, x, w)); x += w + gap; }
            if (_s.Fresh) { Next(BarAction.Gentler, 26, 0); Next(BarAction.Slope, 84, 0); Next(BarAction.Steeper, 26, 12); }
            Next(BarAction.Detail, 104, _s.Fresh ? 12 : 0);
            if (_s.Fresh) Next(BarAction.Existing, 158, 0);
        }
        return new(unit, compact, width, items, x + 7, row, pixels / unit);
    }

    /// <summary>The button or slider under a pixel, or the bar itself between them.</summary>
    public (BarAction Action, RectangleF Box) Hit(RhinoViewport view, System.Drawing.Point p)
    {
        if (view.Id != View) return default;
        var a = Arrange(view.Size.Width);
        RectangleF Box(float x, float y, float w, float h) => new(x * a.Unit, y * a.Unit, w * a.Unit, h * a.Unit);
        foreach (var i in a.Items) if (Box(a.X + i.X, Top + 4, i.Width, Height - 8) is var box && box.Contains(p)) return (i.Action, box);
        foreach (var i in a.Row) if (Box(a.RowX + i.X, RowTop, i.Width, RowHeight) is var box && box.Contains(p)) return (i.Action == BarAction.Slope ? BarAction.Panel : i.Action, box);
        if (_slopeBox.Contains(p)) return (BarAction.PlatformSlope, _slopeBox);
        if (_elevationBox.Contains(p)) return (BarAction.PlatformElevation, _elevationBox);
        if (_legendBox.Contains(p)) return (BarAction.SlopeColors, _legendBox);
        if (Box(a.X, Top, a.Width, Height).Contains(p) || a.Row.Count > 0 && Box(a.RowX, RowTop, a.RowWidth, RowHeight).Contains(p) || _section.Box.Contains(p)) return (BarAction.Panel, default);
        return default;
    }

    /// <summary>Sets a slider from the pointer.</summary>
    public void Slide(BarAction which, RectangleF box, int x)
    {
        double t = Math.Clamp((x - box.Left - Inset * box.Width) / (box.Width * (1 - 2 * Inset)), 0, 1);
        if (which == BarAction.Corner) { _s.LineTool.Round(t); return; }
        if (which == BarAction.Strength) { _s.Strength = 1 + 9 * t; return; }
        if (which == BarAction.Feather) { _s.Feather = Math.Round(20 * t) * 5; return; }
        double size = Least * Math.Pow(Most / Least, t), step = size < 20 ? 1 : 5;
        _s.Size = Math.Round(size / step) * step;
    }
    const double Inset = 0.08;

    double Position(BarAction which) => which == BarAction.Corner ? _s.LineTool.Rounding : which == BarAction.Strength ? (_s.Strength - 1) / 9 : which == BarAction.Feather ? _s.Feather / 100
        : Math.Clamp(Math.Log(_s.Size / Least) / Math.Log(Most / Least), 0, 1);

    // ---- drawing on the screen ----

    void DrawScreen(DrawEventArgs e)
    {
        _section.DrawEnds(e, Math.Max(1, e.Display.DpiScale));
        if (e.Viewport.Id != View) return;
        _s.Dpi = _dpi = Math.Max(1, e.Display.DpiScale);
        var a = Arrange(e.Viewport.Size.Width);
        _section.Draw(e, a.Unit);
        DrawLabel(e);
        DrawLegend(e, a.Unit);
        DrawNumbers(e, a);
        DrawBar(e, a);
        DrawHint(e, a);
    }

    static Ink Ink(Color c) => Eto.Drawing.Color.FromArgb(c.R, c.G, c.B, c.A);

    void DrawBar(DrawEventArgs e, Plan a)
    {
        bool drawing = _s.LineTool.Drawing, undo = drawing || _s.History.CanUndo, redo = !drawing && _s.History.CanRedo;
        var info = _s.Lining ? _s.LineTool.Info : default;
        bool extra = _s.LineTool.Loose?.Extra == true;
        string key = $"{Picked}|{BrushColor.ToArgb()}|{Hover}|{_s.Size}|{_s.Strength}|{_s.Feather}|{undo}|{redo}|{extra}|{_s.LineTool.Straight}|{_s.LineTool.Sharp}|{_s.LineTool.Radius}|{string.Join(',', a.Items)}";
        _bar.Draw(e.Display, key, (a.X - Margin) * a.Unit, (Top - Margin) * a.Unit, a.Width + 2 * Margin, Height + 2 * Margin + 4, a.Unit, g =>
        {
            Paint.Sheet(g, a.Width, Height);
            float mid = Margin + Height / 2;
            foreach (var i in a.Items)
            {
                float x = Margin + i.X, c = x + i.Width / 2;
                bool over = i.Action == Hover, on = i.Action == Picked;
                void Back(Ink fill) => g.FillPath(fill, Eto.Drawing.GraphicsPath.GetRoundRect(new(x, Margin + 6, i.Width, Height - 12), 7));
                switch (i.Action)
                {
                    case BarAction.Raise or BarAction.Level or BarAction.Smooth or BarAction.Line:
                        if (on) Back(Ink(ColorOf(i.Action))); else if (over) Back(Paint.Hover);
                        var ink = on ? Eto.Drawing.Colors.White : Paint.Ink;
                        Paint.Icon(g, i.Action, ink, c, a.Compact ? mid : mid - 7, a.Compact ? 25 : 23);
                        if (!a.Compact) Paint.Text(g, i.Action == BarAction.Raise ? "Raise / dig" : i.Action.ToString(), Paint.Type(10.5f), ink, c, mid + 14, 0.5f);
                        break;
                    case BarAction.Size or BarAction.Strength or BarAction.Feather or BarAction.Corner:
                        if (over) Back(Paint.Hover);
                        string value = i.Action switch { BarAction.Size => Feet(_s.Size), BarAction.Strength => $"{_s.Strength:0}", BarAction.Corner => _s.LineTool.Radius is > 0 and var r ? Feet(r) : "sharp", _ => $"{_s.Feather:0}" };
                        float from = x + (float)Inset * i.Width, to = x + (1 - (float)Inset) * i.Width, at = from + (float)Position(i.Action) * (to - from), y = mid + 10;
                        Paint.Text(g, i.Action.ToString(), Paint.Type(11), Paint.Muted, from, mid - 9);
                        Paint.Text(g, value, Paint.Type(12.5f, true), Paint.Ink, to, mid - 9, 1);
                        g.FillPath(Paint.Hair, Eto.Drawing.GraphicsPath.GetRoundRect(new(from, y - 2, to - from, 4), 2));
                        if (at - from > 4) g.FillPath(Ink(BrushColor), Eto.Drawing.GraphicsPath.GetRoundRect(new(from, y - 2, at - from, 4), 2));
                        g.FillEllipse(Ink(BrushColor), at - 6.5f, y - 6.5f, 13, 13); g.FillEllipse(Eto.Drawing.Colors.White, at - 4, y - 4, 8, 8);
                        break;
                    case BarAction.Curve or BarAction.Straight or BarAction.TopSmooth or BarAction.TopSharp:
                        bool top = i.Action is BarAction.TopSmooth or BarAction.TopSharp;
                        bool chosen = top ? _s.LineTool.Sharp == (i.Action == BarAction.TopSharp) : _s.LineTool.Straight == (i.Action == BarAction.Straight);
                        if (chosen) g.FillPath(Ink(top ? LineTool.Hot : LineTool.Teal), Eto.Drawing.GraphicsPath.GetRoundRect(new(x, mid - 13, i.Width, 26), 6));
                        else if (over) g.FillPath(Paint.Hover, Eto.Drawing.GraphicsPath.GetRoundRect(new(x, mid - 13, i.Width, 26), 6));
                        Paint.Text(g, i.Action switch { BarAction.TopSmooth => "Smooth", BarAction.TopSharp => "Sharp", var a => a.ToString() }, Paint.Type(11.5f), chosen ? Eto.Drawing.Colors.White : Paint.Ink, c, mid, 0.5f);
                        break;
                    case BarAction.Undo or BarAction.Redo:
                        bool can = i.Action == BarAction.Undo ? undo : redo;
                        if (over && can) Back(Paint.Hover);
                        Paint.Icon(g, i.Action, can ? Paint.Ink : Paint.Pale, c, mid, 19);
                        break;
                    case BarAction.Done:
                        g.FillPath(over ? Eto.Drawing.Color.FromArgb(84, 74, 62) : Paint.Ink, Eto.Drawing.GraphicsPath.GetRoundRect(new(x, mid - 16, i.Width, 32), 8));
                        Paint.Text(g, "Done", Paint.Type(13, true), Eto.Drawing.Colors.White, c, mid, 0.5f);
                        break;
                    default:
                        g.FillPath(over ? Paint.Hover : Eto.Drawing.Colors.White, Eto.Drawing.GraphicsPath.GetRoundRect(new(x, mid - 13, i.Width, 26), 6));
                        using (var edge = new Eto.Drawing.Pen(Paint.Hair, 1)) g.DrawPath(edge, Eto.Drawing.GraphicsPath.GetRoundRect(new(x, mid - 13, i.Width, 26), 6));
                        Paint.Text(g, i.Action switch { BarAction.LetGo => extra ? "Take point" : "Let go", BarAction.MakeLevel => "Level it", _ => "Remove" }, Paint.Type(11.5f),
                            i.Action == BarAction.Remove ? Paint.Alarm : Paint.Ink, c, mid, 0.5f);
                        break;
                }
            }
            void Rule(BarAction after) { var i = a.Items.First(q => q.Action == after); g.FillRectangle(Paint.Hair, Margin + i.X + i.Width + 6.5f, Margin + 11, 1, Height - 22); }
            Rule(BarAction.Line);
            float left = a.Items.First(q => q.Action == BarAction.Undo).X;
            g.FillRectangle(Paint.Hair, Margin + left - 7.5f, Margin + 11, 1, Height - 22);
        });
        // The figures beside the buttons are a picture of their own: they change on every frame of a drag.
        if (_s.Lining && !(a.Compact && (_s.LineTool.Selected == null || _s.LineTool.Sharp != null)))       // no room beside the choices, and the hint says it
        {
            var line = a.Items.First(q => q.Action == BarAction.Line);
            float text = line.X + line.Width + 18, room = a.Items.First(q => q.Action == BarAction.Undo).X - 8 - text;
            _info.Draw(e.Display, $"{info}|{a.Compact}", (a.X + text) * a.Unit, (Top - Margin) * a.Unit, room, Height + 2 * Margin + 4, a.Unit, g =>
            {
                float mid = Margin + Height / 2;
                Paint.Text(g, info.Title, Paint.Type(a.Compact ? 11.5f : 13, true), Paint.Ink, 0, mid - 8);
                Paint.Text(g, info.Detail, Paint.Type(a.Compact ? 10.5f : 11.5f), Paint.Muted, 0, mid + 9);
            });
        }
        if (a.Row.Count == 0) return;
        _row.Draw(e.Display, $"{Hover}|{Site.GradeText}|{Site.Detail}|{a.Row.Count}", (a.RowX - Margin) * a.Unit, (RowTop - Margin) * a.Unit, a.RowWidth + 2 * Margin, RowHeight + 2 * Margin + 4, a.Unit, g =>
        {
            Paint.Sheet(g, a.RowWidth, RowHeight, round: 9);
            float mid = Margin + RowHeight / 2;
            foreach (var i in a.Row)
            {
                float x = Margin + i.X, c = x + i.Width / 2;
                if (i.Action == Hover) g.FillPath(Paint.Hover, Eto.Drawing.GraphicsPath.GetRoundRect(new(x, Margin + 4, i.Width, RowHeight - 8), 6));
                string say = i.Action switch
                {
                    BarAction.Gentler => "–", BarAction.Steeper => "+", BarAction.Slope => $"Slope  {Site.GradeText}", BarAction.Detail => $"Detail  {Site.Detail}", _ => "Use existing landform",
                };
                Paint.Text(g, say, Paint.Type(12.5f, i.Action is BarAction.Gentler or BarAction.Steeper or BarAction.Slope), Paint.Ink, c, mid, 0.5f);
            }
        });
    }

    // The colors of the slopes, in the lower left corner. A click turns them on, and off again.
    RectangleF _legendBox;
    void DrawLegend(DrawEventArgs e, float unit)
    {
        var size = e.Viewport.Size; bool on = _s.SlopeColors, over = Hover == BarAction.SlopeColors;
        var bands = Slopes.Bands(_s.LooseSoil);
        const float row = 17, left = 14, under = 64;       // room below for Rhino's axes
        float w = on ? 172 : 104, h = on ? 46 + row * (bands.Length + 1) : 30;
        _legendBox = default;
        if (size.Width / unit < 420 || size.Height / unit < 380) return;
        _legendBox = new RectangleF(left * unit, size.Height - (under + h) * unit, w * unit, h * unit);
        _legend.Draw(e.Display, $"{on}|{over}|{_s.LooseSoil}", _legendBox.X - Margin * unit, _legendBox.Y - Margin * unit, w + 2 * Margin, h + 2 * Margin + 4, unit, g =>
        {
            Paint.Sheet(g, w, h, over && !on ? Paint.Hover : null, 9);
            float x = Margin + 11;
            Paint.Text(g, "Slope colors", Paint.Type(12, true), Paint.Ink, on ? x : Margin + w / 2, Margin + 15, on ? 0 : 0.5f);
            if (!on) return;
            Paint.Text(g, "Hide", Paint.Type(11), over ? Paint.Ink : Paint.Muted, Margin + w - 11, Margin + 15, 1);
            for (int k = bands.Length; k >= 0; k--)
            {
                bool steep = k == bands.Length; int down = bands.Length - k;
                float y = Margin + 37 + row * down + (steep ? 0 : 13);
                g.FillPath(Ink(Relief.BandColor(k, bands.Length)), Eto.Drawing.GraphicsPath.GetRoundRect(new(x, y - 6, 20, 12), 3));
                double to = bands[Math.Min(k, bands.Length - 1)];
                Paint.Text(g, steep ? $"over {Slopes.Say(to)}" : $"up to {Slopes.Say(to)}", Paint.Type(11.5f, steep), Paint.Ink, x + 28, y);
                Paint.Text(g, $"{100 * to:0.#}%", Paint.Type(11), Paint.Muted, Margin + w - 11, y, 1);
                if (steep) Paint.Text(g, "too steep for loose soil", Paint.Type(10.5f), Paint.Alarm, x + 28, y + 13);
            }
        });
    }

    // The slope and the elevation of the selected platform, beside where it was clicked. A click on one opens it for typing.
    RectangleF _slopeBox, _elevationBox;
    void DrawNumbers(DrawEventArgs e, Plan a)
    {
        _slopeBox = _elevationBox = default;
        var line = _s.LineTool; float unit = a.Unit; var view = e.Viewport.Size;
        if (line.NumbersAt is not { } spot || line.Slope is not { } slope || line.Elevation is not { } level) return;
        var at = e.Viewport.WorldToClient(spot);
        if (at.X < 0 || at.Y < 0 || at.X > view.Width || at.Y > view.Height) return;

        const float h = 32, pad = 11;
        var name = Paint.Type(12); var number = Paint.Type(12.5f, true);
        string Sign(double v, string format) => (v < 0 ? "–" : "") + Math.Abs(v).ToString(format, System.Globalization.CultureInfo.InvariantCulture);
        bool level0 = Math.Abs(slope) < 0.0005;
        (string Name, string Now, string Unit, string After, PlatformValue What)[] parts =
        {
            ("Slope", Sign(100 * slope, "0.##"), "%", level0 ? "" : Slopes.Say(Math.Abs(slope)), PlatformValue.Slope),
            ("Elevation", Sign(level, "0.0#"), "ft", "", PlatformValue.Elevation),
        };
        float Wide(Eto.Drawing.Font f, string s) => s == "" ? 0 : f.MeasureString(s).Width;
        var open = line.Typing; string typed = line.Typed;
        var widths = parts.Select(p =>
        {
            float middle = open == p.What ? Math.Max(54, Wide(number, typed) + 18) : Wide(number, p.Now);
            return 2 * pad + Wide(name, p.Name) + 7 + middle + 3 + Wide(name, p.Unit) + (p.After == "" || open == p.What ? 0 : 8 + Wide(name, p.After));
        }).ToArray();
        float w = widths.Sum();

        // Right of the pointer if it fits there, clear of the points to drag and of the bar, the section and the legend.
        var grips = line.Grips.Select(p => e.Viewport.WorldToClient(p)).ToArray();
        float top = (Top + Height + 34) * unit;
        RectangleF Place(int side, int over) => new((float)at.X + (side > 0 ? 16 * unit : -(16 + w) * unit), (float)at.Y + (over > 0 ? 14 * unit : -(14 + h) * unit), w * unit, h * unit);
        bool Clear(RectangleF r) => r.Left >= 4 && r.Right <= view.Width - 4 && r.Top >= top && r.Bottom <= view.Height - 4 && !r.IntersectsWith(_legendBox) && !r.IntersectsWith(_section.Box)
            && !grips.Any(g => g.X > r.Left - 9 * _dpi && g.X < r.Right + 9 * _dpi && g.Y > r.Top - 9 * _dpi && g.Y < r.Bottom + 9 * _dpi);
        var choices = new[] { Place(1, 1), Place(1, -1), Place(-1, 1), Place(-1, -1) };
        var box = choices.FirstOrDefault(Clear);
        if (box.Width == 0)
        {
            box = choices[0];
            box.X = Math.Clamp(box.X, 4, Math.Max(4, view.Width - 4 - box.Width)); box.Y = Math.Clamp(box.Y, top, Math.Max(top, view.Height - 4 - box.Height));
        }
        _slopeBox = new(box.X, box.Y, widths[0] * unit, box.Height);
        _elevationBox = new(box.X + widths[0] * unit, box.Y, widths[1] * unit, box.Height);
        _numbers.Draw(e.Display, $"{Hover}|{open}|{typed}|{string.Join('|', parts)}", box.X - Margin * unit, box.Y - Margin * unit, w + 2 * Margin, h + 2 * Margin + 4, unit, g =>
        {
            Paint.Sheet(g, w, h, round: 9);
            float x = Margin, mid = Margin + h / 2;
            for (int k = 0; k < parts.Length; k++)
            {
                var p = parts[k]; bool mine = open == p.What, over = Hover == (k == 0 ? BarAction.PlatformSlope : BarAction.PlatformElevation);
                if (over && !mine) g.FillPath(Paint.Hover, Eto.Drawing.GraphicsPath.GetRoundRect(new(x + 3, Margin + 3, widths[k] - 6, h - 6), 7));
                if (k > 0) g.FillRectangle(Paint.Hair, x, Margin + 7, 1, h - 14);
                float t = x + pad;
                Paint.Text(g, p.Name, name, Paint.Muted, t, mid); t += Wide(name, p.Name) + 7;
                if (mine)
                {
                    float field = Math.Max(54, Wide(number, typed) + 18);
                    var edge = Eto.Drawing.GraphicsPath.GetRoundRect(new(t, mid - 11, field, 22), 5);
                    g.FillPath(Eto.Drawing.Colors.White, edge);
                    using (var pen = new Eto.Drawing.Pen(Ink(LineTool.Hot), 1.6f)) g.DrawPath(pen, edge);
                    Paint.Text(g, typed == "" ? p.Now : typed, number, typed == "" ? Paint.Pale : Paint.Ink, t + 7, mid);
                    g.FillRectangle(Ink(LineTool.Hot), t + 7 + Wide(number, typed), mid - 7, 1.4f, 14);
                    t += field + 3;
                    if (p.What != PlatformValue.Slope || !typed.Contains(':') && !typed.Contains('/')) Paint.Text(g, p.Unit, name, Paint.Muted, t, mid);
                }
                else
                {
                    Paint.Text(g, p.Now, number, Paint.Ink, t, mid); t += Wide(number, p.Now) + 3;
                    Paint.Text(g, p.Unit, name, Paint.Ink, t, mid); t += Wide(name, p.Unit) + 8;
                    if (p.After != "") Paint.Text(g, p.After, name, Paint.Muted, t, mid);
                }
                x += widths[k];
            }
        });
    }

    string? Tip(BarAction a) => a switch
    {
        BarAction.PlatformSlope => "Click to type an exact slope, in percent or as a ratio such as 1:12.",
        BarAction.PlatformElevation => "Click to type an exact elevation.",
        BarAction.Raise => "Drag to pile up earth. Hold Shift to dig.   Key 1",
        BarAction.Level => "Press to pick an elevation, then drag to spread it.   Key 2",
        BarAction.Smooth => "Drag over humps and hollows to even them out.   Key 3",
        BarAction.Line => "Draw walls and platforms on the ground, or use curves you have.   Key 4",
        BarAction.Size => "Brush width.   Keys [ and ]",
        BarAction.Strength => "How fast earth moves.   Keys - and =",
        BarAction.Feather => "0 ends the brush in a clean edge, 100 fades it out.   Keys Shift [ and Shift ]",
        BarAction.Curve => "Draw the next line as a smooth curve, shaped by control points.",
        BarAction.Straight => "Draw the next line with straight sides.",
        BarAction.Corner => "How round the corners are. All the way left keeps them sharp.",
        BarAction.TopSmooth => "The top runs smoothly through this point.",
        BarAction.TopSharp => "The top turns sharply at this point, and runs straight to the next sharp one.",
        BarAction.LetGo => _s.LineTool.Loose?.Extra == true ? _s.LineTool.OnFoot ? "Take this point away. The wall goes back to the line that the others make.   Key Delete" : "Take away the point you added.   Key Delete"
            : _s.LineTool.OnFoot ? "The point goes back to where it was first.   Key Delete" : "The point follows the earth again.   Key Delete",
        BarAction.MakeLevel => "Turn the platform level about its middle.",
        BarAction.Remove => _s.LineTool.KeepsCurve ? "Take this line out of the ground. Your curve stays." : "Take this line out of the ground.",
        BarAction.Undo => _s.LineTool.Drawing ? "Take back the last point.   Ctrl Z" : "Undo.   Ctrl Z",
        BarAction.Redo => "Redo.   Ctrl Y",
        BarAction.Done => "Put the landform into the document.   Key Enter",
        BarAction.Gentler => "Start from a gentler slope.",
        BarAction.Steeper => "Start from a steeper slope.",
        BarAction.Detail => "How fine the ground is. Auto fits this computer.",
        BarAction.SlopeColors => _s.SlopeColors ? "Click to hide the slope colors. LooseSoilPercent in the command line moves the limit.   Key 5" : "Color the ground by how steep it is.   Key 5",
        BarAction.Existing => "Brush a mesh, surfaces or contour curves from your document.",
        _ => null,
    };

    void DrawHint(DrawEventArgs e, Plan a)
    {
        bool alarm = _s.Notice != null;
        string hint = _s.Notice ?? (_s.LineTool.Typing != PlatformValue.None ? _s.LineTool.Hint : Tip(Hover)) ?? (_s.Lining ? _s.LineTool.Hint : _s.Stroking ? "" : Tip(Picked)!.Split("   ")[0]);
        if (hint == "") return;
        var font = Paint.Type(12, alarm);
        var parts = new List<string> { hint };
        if (font.MeasureString(hint).Width + 40 > a.ViewWidth) parts = hint.Split("   ").ToList();
        float width = Math.Min(a.ViewWidth - 8, parts.Max(p => font.MeasureString(p).Width) + 24), height = 9 + 17 * parts.Count;
        float y = a.Row.Count > 0 ? RowTop + RowHeight + 7 : Top + Height + 7;
        _hint.Draw(e.Display, $"{hint}|{alarm}", (a.ViewWidth - width) / 2 * a.Unit - Margin * a.Unit, (y - Margin) * a.Unit, width + 2 * Margin, height + 2 * Margin + 4, a.Unit, g =>
        {
            if (alarm) Paint.Sheet(g, width, height, Paint.Alarm, 8);
            else g.FillPath(Eto.Drawing.Color.FromArgb(253, 252, 249, 190), Eto.Drawing.GraphicsPath.GetRoundRect(new(Margin, Margin, width, height), 8));
            for (int k = 0; k < parts.Count; k++) Paint.Text(g, parts[k], font, alarm ? Eto.Drawing.Colors.White : Paint.Ink, Margin + width / 2, Margin + 13 + 17 * k, 0.5f);
        });
    }

    static string Feet(double v) => $"{v:0.#} ft";

    BarAction Picked => _s.Lining ? BarAction.Line : _s.Picked switch { BrushTool.Level => BarAction.Level, BrushTool.Smooth => BarAction.Smooth, _ => BarAction.Raise };

    static Color ColorOf(BarAction a) => a switch { BarAction.Level => SectionView.Level, BarAction.Smooth => SectionView.Smooth, BarAction.Line => LineTool.Teal, _ => SectionView.Fill };
    Color BrushColor => _s.Lining ? LineTool.Teal : _s.Tool switch { BrushTool.Raise => SectionView.Fill, BrushTool.Dig => SectionView.Cut, BrushTool.Smooth => SectionView.Smooth, _ => SectionView.Level };

    // ---- drawing on the ground ----

    void DrawBrush(DrawEventArgs e)
    {
        if (e.Viewport.Id == View) _section.Aim(e.Viewport, Arrange(e.Viewport.Size.Width).Unit);
        _section.DrawLine(e, Math.Max(1, e.Display.DpiScale));
        if (_s.Lining || _s.At is not { } at) return;
        double r = _s.Size / 2;
        var ring = Ring(at, r);
        var color = BrushColor;
        int Px(double v) => Math.Max(1, (int)Math.Round(v * _dpi));
        e.Display.PushDepthTesting(false);          // the part behind a rise stays faintly in sight
        e.Display.DrawPolyline(ring, Color.FromArgb(60, color), Px(2));
        e.Display.PopDepthTesting();
        e.Display.DrawPolyline(ring, Color.FromArgb(45, color), Px(8));
        e.Display.DrawPolyline(ring, color, Px(2.5));
        double core = Stroke.Core(_s.Picked, _s.Feather / 100);          // the part that works at full strength
        if (core is > 0.02 and < 0.98)
        {
            e.Display.DrawPolyline(Ring(at, r * core), Color.FromArgb(200, color), Px(1));
            for (int k = 1; k < 4; k++) e.Display.DrawPolyline(Ring(at, r * (core + (1 - core) * k / 4)), Color.FromArgb(110 - 22 * k, color), 1);
        }

        // A person, 5 ft 8 in tall, standing on the ring and facing the viewer.
        var side = e.Viewport.CameraX; side.Z = 0;
        if (!side.Unitize()) side = Vector3d.XAxis;
        var feet = On(at.X + side.X * r, at.Y + side.Y * r);
        var up = e.Viewport.CameraDirection.IsParallelTo(Vector3d.ZAxis, 0.35) != 0 ? e.Viewport.CameraY : Vector3d.ZAxis;
        foreach (var part in Person)
            e.Display.DrawPolygon(part.Select(p => feet + (side * p.X + up * p.Y) * _s.Scale), Color.FromArgb(40, 36, 32), true);
    }

    void DrawLabel(DrawEventArgs e)
    {
        if (_s.Lining)
        {
            if (_s.LineTool.Label is { } l) DrawText(e, e.Viewport.WorldToClient(l.At), l.Text, l.Color);
            return;
        }
        if (_s.At is not { } at) return;
        double z = _s.Ground.HeightAt(at.X, at.Y), run = Math.Max(1, 2 * _s.Ground.Cell);
        double gx = (_s.Ground.HeightAt(at.X + run, at.Y) - _s.Ground.HeightAt(at.X - run, at.Y)) / (2 * run), gy = (_s.Ground.HeightAt(at.X, at.Y + run) - _s.Ground.HeightAt(at.X, at.Y - run)) / (2 * run);
        double grade = Math.Sqrt(gx * gx + gy * gy), moved = z - _s.StartedAt;
        string text = _s.Target is { } level ? $"level at {level:0.0} ft" : $"{z:0.0} ft";
        if (_s.Target == null && _s.Stroking && Math.Abs(moved) >= 0.05) text += $"   {(moved > 0 ? "+" : "–")}{Math.Abs(moved):0.0}";
        // A heap is level under the middle of the brush, so a stroke shows the steepest earth inside the ring.
        if (_s.Stroking) grade = Slopes.Steepest(_s.Ground, at.X, at.Y, _s.Size / 2);
        text += (_s.Stroking ? "   steepest " : "   ") + Slopes.Say(grade);
        if (grade > _s.LooseSoil * Slopes.Slack && !_s.Ground.IsHard(at.X, at.Y)) text += ", too steep for loose soil";
        if (_s.Resized) text += $"   {Feet(_s.Size)} wide";
        DrawText(e, e.Viewport.WorldToClient(On(at.X, at.Y) + _s.Offset), text, BrushColor);
    }

    void DrawText(DrawEventArgs e, Point2d label, string text, Color color)
    {
        int size = (int)(13 * _dpi);
        var box = e.Display.Measure2dText(text, new Point2d(0, 0), false, 0, size, "Segoe UI");
        float w = box.Width + 18 * _dpi, h = size + 12 * _dpi;
        var view = e.Viewport.Size;
        float x = (float)label.X + 20 * _dpi, y = (float)label.Y + 18 * _dpi;
        if (x + w > view.Width - 4) x = (float)label.X - 20 * _dpi - w;
        if (y + h > view.Height - 4) y = (float)label.Y - 18 * _dpi - h;
        var mid = new PointF(x + w / 2, y + h / 2);
        e.Display.DrawRoundedRectangle(mid, w, h, h / 2, color, 0, Color.FromArgb(236, color));
        e.Display.Draw2dText(text, Color.White, new Point2d(mid.X, mid.Y), true, size, "Segoe UI");
    }

    Point3d[] Ring(Point2d at, double r) => Enumerable.Range(0, 97)
        .Select(k => 2 * Math.PI * (k % 96) / 96).Select(a => On(at.X + r * Math.Cos(a), at.Y + r * Math.Sin(a))).ToArray();

    Point3d On(double x, double y)
    {
        var g = _s.Ground;
        x = Math.Clamp(x, g.OriginX, g.OriginX + g.Width); y = Math.Clamp(y, g.OriginY, g.OriginY + g.Depth);
        var (px, py) = g.Place(x, y);
        return new Point3d(px, py, g.HeightAt(x, y) + 0.05) * _s.Scale;
    }

    // Convex pieces, in feet: across, up.
    public static readonly Point2d[][] Person =
    {
        Enumerable.Range(0, 12).Select(k => new Point2d(0.33 * Math.Cos(k * Math.PI / 6), 5.25 + 0.42 * Math.Sin(k * Math.PI / 6))).ToArray(),
        new Point2d[] { new(-0.55, 2.7), new(0.55, 2.7), new(0.75, 4.6), new(0.45, 4.8), new(-0.45, 4.8), new(-0.75, 4.6) },
        new Point2d[] { new(-0.5, 0), new(-0.12, 0), new(-0.02, 2.8), new(-0.52, 2.8) },
        new Point2d[] { new(0.12, 0), new(0.5, 0), new(0.52, 2.8), new(0.02, 2.8) },
    };
}
