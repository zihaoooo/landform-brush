using LandformBrush.Core;
using Rhino;
using Rhino.Commands;
using Rhino.Display;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;

namespace LandformBrush.RhinoPlugin;

/// <summary>The one command: finds or makes the ground, and brushes it.</summary>
[System.Runtime.InteropServices.Guid("3f0c2b57-9e0d-4f0e-8f43-9b1c1d6a7e02")]
public sealed class LandformBrushCommand : Command
{
    public override string EnglishName => "LandformBrush";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
        var session = LandformBrushPlugin.Instance.Open(doc);
        if (session == null) return Result.Failure;
        // The model stands on plain paper while it is brushed: the grids of the views go away and come back.
        bool away = false;
        var grids = doc.Views.Select(v => (v.ActiveViewport, v.ActiveViewport.ConstructionGridVisible, v.ActiveViewport.ConstructionAxesVisible)).ToList();
        foreach (var (v, _, _) in grids) v.ConstructionGridVisible = v.ConstructionAxesVisible = false;
        try
        {
            while (true)
            {
                session.Display.Enabled = true;
                if (session.Lining) session.LineTool.Refresh();
                var ask = Brush(doc, session);
                session.Release();
                session.LineTool.StopDrawing();
                away = ask == Ask.Away;
                if (ask is Ask.Done or Ask.Away) break;
                session.Display.Enabled = false;
                var next = ask switch
                {
                    Ask.Slope => Site.NewSlope(doc, false),
                    Ask.Site => Site.NewSlope(doc, true),
                    Ask.Detail => session.Fresh ? Site.NewSlope(doc, false) : Site.Refine(session),
                    _ => PickLandform(doc),
                };
                if (next != null) session = LandformBrushPlugin.Instance.Use(next);
            }
            LandformBrushPlugin.Instance.Store(session);
        }
        finally
        {
            session.Display.Enabled = false;
            foreach (var (v, grid, axes) in grids) (v.ConstructionGridVisible, v.ConstructionAxesVisible) = (grid, axes);
            doc.Views.Redraw();
        }
        RhinoApp.WriteLine("The landform is in the document. Run LandformBrush to go on shaping it.");
        if (away) LandformBrushPlugin.Instance.Return.Expect(doc);
        return Result.Success;
    }

    /// <summary>What ends a spell of brushing: the user is done, went to another command with Line in hand, or wants another ground.</summary>
    enum Ask { Done, Away, Slope, Site, Detail, Existing }

    static BrushSession? PickLandform(RhinoDoc doc)
    {
        var get = new GetObject { GeometryFilter = GroundStore.Landform, SubObjectSelect = false };
        get.SetCommandPrompt("Select existing landform: a mesh, surfaces or contour curves. Press Enter when done");
        get.SetCustomGeometryFilter((o, _, _) => GroundStore.CanBeGround(o));
        get.EnablePreSelect(false, true);
        doc.Views.Redraw();
        if (get.GetMultiple(1, 0) != GetResult.Object) return null;
        var picked = get.Objects().Select(r => r.Object()).ToList();
        doc.Objects.UnselectAll();
        return Site.FromObjects(doc, picked);
    }

    static Ask Brush(RhinoDoc doc, BrushSession s)
    {
        using var bar = new BrushBar(s) { View = doc.Views.ActiveView.ActiveViewportID };
        void Redraw() => doc.Views.ActiveView.Redraw();
        using var keys = new BrushKeys(by => { s.StepSize(by); Redraw(); }, by => { s.Strength += by; Redraw(); },
            by => { s.Feather += 5 * by; Redraw(); },
            () => { if (!s.Lining || !s.LineTool.Drawing && s.LineTool.Selected == null) return false; if (s.LineTool.StepBack()) { doc.Views.Redraw(); return true; } s.LineTool.Delete(); doc.Views.Redraw(); return true; },
            () => { if (!s.Lining || !s.LineTool.Escape()) return false; doc.Views.Redraw(); return true; },
            k => { if (k == 4) { s.SlopeColors = !s.SlopeColors; doc.Views.Redraw(); return; } if (s.Stroking || s.LineTool.Dragging) return; s.Quiet(); if (k == 3) s.Lining = true; else s.Picked = new[] { BrushTool.Raise, BrushTool.Level, BrushTool.Smooth }[k]; doc.Views.Redraw(); },
            () => { if (s.LineTool.Typing != PlatformValue.None) s.LineTool.StopTyping(); else s.Undo(); doc.Views.Redraw(); }, () => { s.Redo(); doc.Views.Redraw(); },
            (key, shift) => { if (s.LineTool.Typing == PlatformValue.None) return false; TypeInto(s.LineTool, key, shift); doc.Views.Redraw(); return true; });

        using var twice = new DoubleClick(s) { Enabled = true };

        // The clock keeps earth coming while the button is held and the hand is still.
        var clock = new Eto.Forms.UITimer { Interval = 0.015 };
        clock.Elapsed += (_, _) =>
        {
            bool dig = Eto.Forms.Keyboard.Modifiers.HasFlag(Eto.Forms.Keys.Shift);
            if (s.Stroking) { if (s.Waited > 0.01) { s.Advance(); Redraw(); } }
            else if (dig != s.Digging) { s.Digging = dig; Redraw(); }
        };
        clock.Start();
        try
        {
            doc.Views.Redraw();
            while (true)
            {
                var get = new BrushPoint(s, bar);
                keys.Fresh();
                get.SetCommandPrompt(BrushKeys.Prompt + (s.LineTool.Drawing ? " click the points of the curve. Press Enter to end it" : s.Lining ? " draw and shape lines. Press Enter when done" : " brush the ground. Press Enter when done"));
                int raise = get.AddOption("Raise"), level = get.AddOption("Level"), smooth = get.AddOption("Smooth"), line = get.AddOption("Line");
                int delete = -1, elevationOption = -1, tiltOption = -1;
                var elevation = new OptionDouble(s.LineTool.Elevation ?? 0);
                var tilt = new OptionDouble(100 * (s.LineTool.Slope ?? 0), -100, 100);
                if (s.Lining && s.LineTool.Selected != null)
                {
                    delete = get.AddOption("Delete");
                    if (s.LineTool.Elevation != null) elevationOption = get.AddOptionDouble("Elevation", ref elevation, "Elevation in feet");
                    if (s.LineTool.Slope != null) tiltOption = get.AddOptionDouble("Slope", ref tilt, "Slope of the platform in percent, 8.33 for 1:12, below zero to turn it around");
                }
                int straightOption = -1, radiusOption = -1;
                var radius = new OptionDouble(s.LineTool.Radius ?? 0, 0, 1000); var straight = new OptionToggle(s.LineTool.Straight, "Curve", "Straight");
                if (s.Lining)
                {
                    if (s.LineTool.Selected == null) straightOption = get.AddOptionToggle("Draw", ref straight);
                    if (s.LineTool.Radius != null) radiusOption = get.AddOptionDouble("CornerRadius", ref radius, "Radius of the corners in feet, 0 for sharp ones");
                }
                var size = new OptionDouble(s.Size, 1, 400);
                int sizeOption = get.AddOptionDouble("Size", ref size, "Brush width in feet");
                var strength = new OptionDouble(s.Strength, 1, 10);
                int strengthOption = get.AddOptionDouble("Strength", ref strength, "Strength from 1 to 10");
                var feather = new OptionDouble(s.Feather, 0, 100);
                int featherOption = get.AddOptionDouble("Feather", ref feather, "Feather from 0 for a clean edge to 100 for the softest");
                var (grade, length, width) = (new OptionDouble(Site.Grade, 0, 100), new OptionDouble(Site.Length, 20, 5000), new OptionDouble(Site.Width, 20, 5000));
                int slopeOption = -1, lengthOption = -1, widthOption = -1, existing = -1;
                if (s.Fresh)
                {
                    slopeOption = get.AddOptionDouble("SlopePercent", ref grade, "Slope in percent, 0 for flat ground");
                    lengthOption = get.AddOptionDouble("Length", ref length, "Length of the slope in feet");
                    widthOption = get.AddOptionDouble("Width", ref width, "Width of the slope in feet");
                    existing = get.AddOption("ExistingLandform");
                }
                var colors = new OptionToggle(s.SlopeColors, "Off", "On"); var loose = new OptionDouble(100 * s.LooseSoil, 10, 200);
                int colorsOption = get.AddOptionToggle("SlopeColors", ref colors);
                int looseOption = s.SlopeColors ? get.AddOptionDouble("LooseSoilPercent", ref loose, "Steepest slope that loose soil holds, in percent") : -1;
                int detail = get.AddOptionList("Detail", Enum.GetNames<Detail>(), (int)Site.Detail);
                int undo = get.AddOption("Undo"), redo = get.AddOption("Redo");
                var result = get.Get(true);
                s.Release();
                if (result == GetResult.Point)
                {
                    switch (get.Bar)
                    {
                        case BarAction.Done: if (s.LineTool.Finish()) return Ask.Done; break;
                        case BarAction.Gentler: Site.StepGrade(-1); return Ask.Slope;
                        case BarAction.Steeper: Site.StepGrade(1); return Ask.Slope;
                        case BarAction.Detail: Site.NextDetail(); return Ask.Detail;
                        case BarAction.Existing: return Ask.Existing;
                        case BarAction.PlatformSlope or BarAction.PlatformElevation when !OperatingSystem.IsWindows(): AskFor(s.LineTool, get.Bar == BarAction.PlatformSlope); break;
                    }
                    doc.Views.Redraw();             // the other views catch up after the stroke
                    continue;
                }
                s.LineTool.StopTyping();
                if (result == GetResult.Undo) s.Undo();
                else if (result == GetResult.Option)
                {
                    int o = get.Option().Index;
                    if (o == raise) s.Picked = BrushTool.Raise;
                    else if (o == level) s.Picked = BrushTool.Level;
                    else if (o == smooth) s.Picked = BrushTool.Smooth;
                    else if (o == line) s.Lining = true;
                    else if (o == delete) s.LineTool.Delete();
                    else if (o == elevationOption) s.LineTool.SetElevation(elevation.CurrentValue);
                    else if (o == tiltOption) s.LineTool.SetSlope(tilt.CurrentValue / 100);
                    else if (o == colorsOption) s.SlopeColors = colors.CurrentValue;
                    else if (o == looseOption) s.LooseSoil = loose.CurrentValue / 100;
                    else if (o == straightOption) s.LineTool.Straight = straight.CurrentValue;
                    else if (o == radiusOption) s.LineTool.SetRadius(radius.CurrentValue);
                    else if (o == sizeOption) s.Size = size.CurrentValue;
                    else if (o == strengthOption) s.Strength = strength.CurrentValue;
                    else if (o == featherOption) s.Feather = feather.CurrentValue;
                    else if (o == slopeOption) { Site.Grade = grade.CurrentValue; return Ask.Slope; }
                    else if (o == lengthOption) { Site.Length = length.CurrentValue; return Ask.Site; }
                    else if (o == widthOption) { Site.Width = width.CurrentValue; return Ask.Site; }
                    else if (o == existing) return Ask.Existing;
                    else if (o == detail)
                    {
                        var chosen = (Detail)get.Option().CurrentListOptionIndex;
                        if (chosen != Site.Detail) { Site.Detail = chosen; return Ask.Detail; }
                    }
                    else if (o == undo) s.Undo();
                    else if (o == redo) s.Redo();
                }
                else if (result == GetResult.Nothing && s.LineTool.Drawing) s.LineTool.Finish();
                else if (result == GetResult.Cancel && s.Lining && !keys.Left) return Ask.Away;
                else return Ask.Done;                   // Enter or Esc: the work stays, and Rhino's undo takes it back
                doc.Views.Redraw();
            }
        }
        finally { clock.Stop(); clock.Dispose(); }
    }

    /// <summary>A key pressed while a number of a platform is typed beside it. Every other key waits until that is done.</summary>
    static void TypeInto(LineTool line, int key, bool shift)
    {
        switch (key)
        {
            case 0x0D or 0x20: line.SetTyped(); break;
            case 0x08: line.TakeBack(); break;
            case >= '0' and <= '9' when !shift: line.Add((char)key); break;
            case >= 0x60 and <= 0x69: line.Add((char)('0' + key - 0x60)); break;
            case 0xBD or 0x6D when !shift: line.Add('-'); break;
            case 0xBE or 0xBC or 0x6E when !shift: line.Add('.'); break;
            case 0xBA: line.Add(':'); break;
            case 0xBF or 0x6F when !shift: line.Add('/'); break;
        }
    }

    /// <summary>On a Mac, where the brush cannot read keys itself, the command line asks for the number.</summary>
    static void AskFor(LineTool line, bool slope)
    {
        line.StopTyping();
        double value = slope ? 100 * (line.Slope ?? 0) : line.Elevation ?? 0;
        if (RhinoGet.GetNumber(slope ? "Slope in percent, below zero to turn it around" : "Elevation in feet", true, ref value, slope ? -100 : -1e6, slope ? 100 : 1e6) != Result.Success) return;
        if (slope) line.SetSlope(value / 100); else line.SetElevation(value);
    }

    /// <summary>Ends a curve being drawn at a double-click, whose second press the point picker does not pass on.</summary>
    sealed class DoubleClick : Rhino.UI.MouseCallback, IDisposable
    {
        readonly BrushSession _s;
        public DoubleClick(BrushSession session) => _s = session;
        public void Dispose() => Enabled = false;

        protected override void OnMouseDoubleClick(Rhino.UI.MouseCallbackEventArgs e)
        {
            if (!_s.LineTool.Drawing || e.MouseButton != Rhino.UI.MouseButton.Left) return;
            _s.LineTool.Finish();
            e.Cancel = true;
            _s.Doc.Views.Redraw();
        }
    }

    /// <summary>One press of the mouse, from Rhino's point picker with all its drafting aids switched off.</summary>
    sealed class BrushPoint : GetPoint
    {
        readonly BrushSession _s;
        readonly BrushBar _bar;
        System.Drawing.RectangleF _box;

        public BrushPoint(BrushSession session, BrushBar bar)
        {
            _s = session; _bar = bar;
            AcceptNothing(true);
            AcceptUndo(true);
            PermitObjectSnap(false); PermitOrthoSnap(false); PermitElevatorMode(0);
            PermitTabMode(false); PermitConstraintOptions(false); PermitFromOption(false);
            EnableObjectSnapCursors(false);
            FullFrameRedrawDuringGet = true;
        }

        public BarAction Bar { get; private set; }

        protected override void OnMouseDown(GetPointMouseEventArgs e)
        {
            base.OnMouseDown(e);
            _bar.View = e.Viewport.Id;
            (Bar, _box) = _bar.Hit(e.Viewport, e.WindowPoint);
            _s.Quiet();
            if (Bar != (_s.LineTool.Typing == PlatformValue.Slope ? BarAction.PlatformSlope : BarAction.PlatformElevation)) _s.LineTool.SetTyped(true);
            switch (Bar)
            {
                case BarAction.Raise: _s.Picked = BrushTool.Raise; break;
                case BarAction.Level: _s.Picked = BrushTool.Level; break;
                case BarAction.Smooth: _s.Picked = BrushTool.Smooth; break;
                case BarAction.Line: _s.Lining = true; break;
                case BarAction.Size: case BarAction.Strength: case BarAction.Feather:
                    _s.Point(e.Viewport, new(e.Viewport.Size.Width / 2, e.Viewport.Size.Height * 11 / 20));       // the ring shows the setting
                    _bar.Slide(Bar, _box, e.WindowPoint.X);
                    break;
                case BarAction.PlatformSlope: _s.LineTool.Type(PlatformValue.Slope); break;
                case BarAction.PlatformElevation: _s.LineTool.Type(PlatformValue.Elevation); break;
                case BarAction.SlopeColors: _s.SlopeColors = !_s.SlopeColors; break;
                case BarAction.Curve: _s.LineTool.Straight = false; break;
                case BarAction.Straight: _s.LineTool.Straight = true; break;
                case BarAction.TopSmooth: _s.LineTool.SetSharp(false); break;
                case BarAction.TopSharp: _s.LineTool.SetSharp(true); break;
                case BarAction.Corner: _bar.Slide(Bar, _box, e.WindowPoint.X); break;
                case BarAction.LetGo: _s.LineTool.Delete(); break;
                case BarAction.MakeLevel: _s.LineTool.MakeLevel(); break;
                case BarAction.Remove: _s.LineTool.Remove(); break;
                case BarAction.Undo: _s.Undo(); break;
                case BarAction.Redo: _s.Redo(); break;
                case BarAction.None when _s.Lining: _s.LineTool.Press(e.Viewport, e.WindowPoint); break;
                case BarAction.None:
                    _s.Digging = e.ShiftKeyDown;
                    _s.Point(e.Viewport, e.WindowPoint);
                    _s.Press();
                    break;
            }
        }

        protected override void OnMouseMove(GetPointMouseEventArgs e)
        {
            base.OnMouseMove(e);
            _bar.View = e.Viewport.Id;
            if (Bar is BarAction.Size or BarAction.Strength or BarAction.Feather or BarAction.Corner) { _bar.Slide(Bar, _box, e.WindowPoint.X); return; }
            _bar.Hover = _s.Stroking || _s.LineTool.Dragging ? BarAction.None : _bar.Hit(e.Viewport, e.WindowPoint).Action;
            if (_bar.Hover != BarAction.None) { _s.Leave(); return; }
            if (_s.Lining) { _s.LineTool.Move(e.Viewport, e.WindowPoint); return; }
            _s.Point(e.Viewport, e.WindowPoint);
            if (_s.Stroking && _s.Waited > 0.008) _s.Advance();
        }
    }
}
