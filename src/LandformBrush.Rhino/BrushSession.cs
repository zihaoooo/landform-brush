using System.Diagnostics;
using LandformBrush.Core;
using Rhino;
using Rhino.Display;
using Rhino.Geometry;

namespace LandformBrush.RhinoPlugin;

/// <summary>A live ground in one document, with its brush, its undo steps and its drawing. Lengths are in feet.</summary>
sealed class BrushSession : IDisposable
{
    /// <summary>Brush sizes offered by the bar and the bracket keys, as widths in feet.</summary>
    static readonly double[] Sizes = { 2, 4, 6, 8, 10, 15, 20, 25, 30, 40, 50, 60, 80, 100, 120, 160 };

    static double _size = 40, _strength = 5;
    static readonly double[] _feather = Enum.GetValues<BrushTool>().Select(t => Math.Round(100 * Stroke.DefaultFeather(t))).ToArray();
    static BrushTool _picked = BrushTool.Raise;

    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly List<Point2d> _path = new();
    Stroke? _stroke;
    double _last;

    public BrushSession(RhinoDoc doc, Ground ground, Vector3d offset = default, IReadOnlyList<LandLine>? lines = null, LineTool? before = null)
    {
        Doc = doc; Ground = ground; Offset = offset; Scale = GroundStore.Scale(doc);
        History = new History(ground);
        Lines = new Lines(ground);
        if (lines != null) Lines.Set(lines);
        Display = new GroundDisplay(ground, Lines, Scale, offset);
        LineTool = new LineTool(this, before);
        Before = (float[])ground.Z.Clone();
        ShowSlopes();
    }

    public RhinoDoc Doc { get; }
    public Ground Ground { get; }
    public History History { get; }
    /// <summary>The heights when this ground was opened, for the section.</summary>
    public float[] Before { get; }
    /// <summary>The elevation under the brush when the stroke began.</summary>
    public double StartedAt { get; private set; }
    public Lines Lines { get; }
    public LineTool LineTool { get; }
    /// <summary>Whether the Line tool is in hand in place of a brush.</summary>
    public bool Lining { get => _lining; set { _lining = value; if (value) LineTool.Refresh(); } }
    static bool _lining;
    /// <summary>Whether the ground is colored by how steep it is.</summary>
    public bool SlopeColors { get => _slopeColors; set { _slopeColors = value; ShowSlopes(); } }
    static bool _slopeColors;
    /// <summary>The steepest slope loose soil is taken to hold, as rise over run.</summary>
    public double LooseSoil { get => _looseSoil; set { _looseSoil = value; ShowSlopes(); } }
    static double _looseSoil = Slopes.LooseSoil;
    void ShowSlopes() => Display.SlopeLimit = _slopeColors ? _looseSoil : null;
    /// <summary>What the user has to know now, such as why a curve was refused. Shown under the bar until the next click.</summary>
    public string? Notice { get; private set; }
    public void Say(string text) { Notice = text; RhinoApp.WriteLine(text); }
    public void Quiet() => Notice = null;
    /// <summary>Pixels per point of the screen, as last drawn.</summary>
    public float Dpi { get; set; } = 1;
    public GroundDisplay Display { get; }
    /// <summary>Document units per foot.</summary>
    public double Scale { get; }
    /// <summary>Where the ground's own zero lies in the document, in document units.</summary>
    public Vector3d Offset { get; }

    /// <summary>Whether this ground began as a new slope and is not in the document yet.</summary>
    public bool IsNew { get; set; }
    /// <summary>Whether the settings of the ground can still change without losing work.</summary>
    public bool Untouched => (IsNew || Reread != null) && StoredId == Guid.Empty && !History.CanUndo && !History.CanRedo;
    public bool Fresh => IsNew && Untouched;
    /// <summary>The landform this ground was read from, hidden once the ground is stored.</summary>
    public List<Guid> Originals { get; set; } = new();
    /// <summary>Reads the original landform again, for another cell size before the first stroke.</summary>
    public Func<BrushSession?>? Reread { get; set; }

    /// <summary>The mesh in the document that holds this ground, and its state when it was written.</summary>
    public Guid StoredId { get; set; }
    public uint StoredSerial { get; set; }
    /// <summary>Whether the ground differs from what the document holds.</summary>
    public bool Changed { get; set; } = true;

    /// <summary>The tool chosen in the bar: Raise, Level or Smooth. Shift turns Raise into Dig. A curve being drawn is ended first, and Line stays in hand when it cannot be used.</summary>
    public BrushTool Picked { get => _picked; set { if (!LineTool.Finish()) return; _picked = value; _lining = false; } }
    public double Size { get => _size; set { _size = Math.Clamp(value, 1, 400); _resized = _clock.Elapsed.TotalSeconds; } }
    /// <summary>Whether the size was changed a moment ago.</summary>
    public bool Resized => _clock.Elapsed.TotalSeconds - _resized < 1.5;
    double _resized = -10;
    /// <summary>From 1 to 10.</summary>
    public double Strength { get => _strength; set => _strength = Math.Clamp(Math.Round(value), 1, 10); }
    /// <summary>How softly the brush ends, from 0 to 100. Every tool in the bar keeps its own.</summary>
    public double Feather { get => _feather[(int)Picked]; set => _feather[(int)Picked] = Math.Clamp(Math.Round(value), 0, 100); }
    public bool Digging { get; set; }
    public bool Stroking => _stroke != null;
    public BrushTool Tool => _stroke?.Tool ?? (Picked == BrushTool.Raise && Digging ? BrushTool.Dig : Picked);
    /// <summary>Where the brush is on the ground, or null when the pointer is off it.</summary>
    public Point2d? At { get; private set; }
    /// <summary>The elevation Level is spreading, during a stroke.</summary>
    public double? Target => _stroke?.Tool == BrushTool.Level ? _stroke.Target : null;

    public void StepSize(int by)
    {
        int k = by > 0 ? Array.FindIndex(Sizes, s => s > Size + 0.01) : Array.FindLastIndex(Sizes, s => s < Size - 0.01);
        if (k >= 0) Size = Sizes[k];
    }

    /// <summary>Follows the pointer. During a stroke it aims at the ground as it was when the stroke began.</summary>
    public void Point(RhinoViewport view, System.Drawing.Point pixel)
    {
        if (!RayAt(view, pixel, out var from, out var d)) return;
        bool hit = _stroke != null
            ? _stroke.Raycast(from.X, from.Y, from.Z, d.X, d.Y, d.Z, out double x, out double y)
            : Ground.Raycast(from.X, from.Y, from.Z, d.X, d.Y, d.Z, out x, out y);
        if (!hit) { if (_stroke == null) At = null; return; }
        MoveTo(x, y);
    }

    /// <summary>The line of sight through a pixel, in feet from the ground's own zero.</summary>
    public bool RayAt(RhinoViewport view, System.Drawing.Point pixel, out Point3d from, out Vector3d d)
    {
        from = default; d = default;
        if (!view.GetFrustumLine(pixel.X, pixel.Y, out var line)) return false;
        d = line.Direction;
        if (d * view.CameraDirection < 0) d = -d;
        from = view.IsPerspectiveProjection ? view.CameraLocation : line.PointAt(0.5) - d * 2;
        from = (from - Offset) / Scale; d.Unitize();
        return true;
    }

    /// <summary>Takes the brush off the ground while the pointer is on the bar.</summary>
    public void Leave() { if (_stroke == null) At = null; LineTool.Leave(); }

    public void MoveTo(double x, double y)
    {
        At = new Point2d(x, y);
        if (_stroke != null) _path.Add(At.Value);
    }

    public bool Press()
    {
        if (At is not { } p || _stroke != null) return false;
        _stroke = new Stroke(Ground, Tool, Size / 2, p.X, p.Y, Stroke.Power(Strength), Stroke.Settle(Strength), Stroke.Evening(Strength), Feather / 100);
        StartedAt = Ground.HeightAt(p.X, p.Y);
        _path.Clear();
        _last = _clock.Elapsed.TotalSeconds;
        Display.Follow(Lines.Settle(_stroke.MoveTo(p.X, p.Y, 0)));
        return true;
    }

    /// <summary>Seconds since the stroke last moved earth.</summary>
    public double Waited => _clock.Elapsed.TotalSeconds - _last;

    /// <summary>Moves earth along the path since the last call. Call it on every frame, also when the hand is still.</summary>
    public void Advance()
    {
        if (_stroke == null || At is not { } p) return;
        double now = _clock.Elapsed.TotalSeconds, dt = Math.Min(now - _last, 0.1);     // a hiccup must not dump a heap
        _last = now;
        if (_path.Count == 0) _path.Add(p);
        while (_path.Count > 12) for (int k = _path.Count - 2; k > 0; k -= 2) _path.RemoveAt(k);
        double total = 0;
        var from = _from ?? _path[0];
        for (int k = 0; k < _path.Count; k++) total += (k == 0 ? from : _path[k - 1]).DistanceTo(_path[k]);
        var dirty = NodeRect.Empty;
        for (int k = 0; k < _path.Count; k++)
        {
            double part = total > 0 ? (k == 0 ? from : _path[k - 1]).DistanceTo(_path[k]) / total : 1.0 / _path.Count;
            dirty = dirty.Union(_stroke.MoveTo(_path[k].X, _path[k].Y, dt * part));
        }
        _from = _path[^1];
        _path.Clear();
        Display.Follow(Lines.Settle(dirty));
    }
    Point2d? _from;

    public void Release()
    {
        LineTool.Release();
        if (_stroke == null) return;
        Advance();
        var record = _stroke.Finish();
        _stroke = null; _from = null;
        Display.Settle();
        if (record.IsEmpty) return;
        History.Add(record);
        Changed = true;
    }

    void Apply(IReadOnlyList<NodeRect> dirty)
    {
        Display.Update(dirty.Select(Lines.Settle).ToArray());
        Changed = true;
        if (Lining) LineTool.Refresh();
    }

    /// <summary>Changes the lines and draws them, without an undo step. Finish with <see cref="Record"/>.</summary>
    public void Show(IReadOnlyList<LandLine> lines) => Display.Update(Lines.Set(lines).ToArray());

    /// <summary>Draws soft ground that changed together with the lines.</summary>
    public void ShowEarth(NodeRect changed) { if (!changed.IsEmpty) Display.Update(new[] { Lines.Settle(changed) }); }

    /// <summary>Adds an undo step for the change of lines since <paramref name="before"/>, and of the soft ground when a copy of it from then is given.</summary>
    public void Record(IReadOnlyList<LandLine> before, float[]? soft = null)
    {
        var step = new LineStep(Lines, before, soft == null ? null : StrokeRecord.Since(Ground, soft));
        if (step.IsEmpty) return;
        History.Add(step);
        Changed = true;
    }

    public void Undo() { if (LineTool.StepBack()) return; if (_stroke == null && !LineTool.Dragging && History.CanUndo) Apply(History.Undo()); }
    public void Redo() { if (!LineTool.Drawing && _stroke == null && !LineTool.Dragging && History.CanRedo) Apply(History.Redo()); }

    public void Dispose() => Display.Enabled = false;
}
