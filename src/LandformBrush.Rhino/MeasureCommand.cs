using System.Diagnostics;
using LandformBrush.Core;
using Rhino;
using Rhino.Commands;

namespace LandformBrush.RhinoPlugin;

/// <summary>
/// Replays strokes through the same code as the mouse and reports the time from brush to finished frame. It works on a
/// ground of its own and leaves the document as it was. The report goes to landform-brush-timing.txt in the temp folder.
/// </summary>
[System.Runtime.InteropServices.Guid("a4f3c8d0-52c1-4b7a-9c36-60a4f7f1b903")]
[CommandStyle(Style.Hidden)]
public sealed class MeasureCommand : Command
{
    public override string EnglishName => "LandformBrushMeasure";

    protected override Result RunCommand(RhinoDoc doc, RunMode mode)
    {
        // Views only draw once the command has ended.
        void Run(object? sender, EventArgs e)
        {
            RhinoApp.Idle -= Run;
            string report;
            try { report = Measure(doc); } catch (Exception x) { report = x.ToString(); }
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "landform-brush-timing.txt"), report);
            RhinoApp.WriteLine(report);
        }
        RhinoApp.Idle += Run;
        return Result.Success;
    }

    static string Measure(RhinoDoc doc)
    {
        var view = doc.Views.ActiveView;
        using var s = new BrushSession(doc, Ground.Slope());
        using var bar = new BrushBar(s) { View = view.ActiveViewportID };
        var (size, picked) = (s.Size, s.Picked);
        s.Display.Enabled = true;
        void Frame() { view.Redraw(); RhinoApp.Wait(); }
        for (int k = 0; k < 10; k++) Frame();
        var report = new System.Text.StringBuilder();
        report.AppendLine($"{(s.Ground.Nx - 1) * (s.Ground.Ny - 1):N0} cells, view {view.ActiveViewport.Size.Width} x {view.ActiveViewport.Size.Height}, {view.ActiveViewport.DisplayMode.EnglishName}");
        var idle = new List<double>(); var idleDraw = new List<double>();
        (double Meshes, double Lines, double Brush) parts = default;
        s.MoveTo(150, 120);
        for (int k = 0; k < 40; k++) { var t = Stopwatch.StartNew(); Frame(); idle.Add(t.Elapsed.TotalMilliseconds); idleDraw.Add(s.Display.LastDraw); parts = s.Display.LastParts; }
        report.AppendLine($"no change: drawing calls {Stats(idleDraw)}; whole frame {Stats(idle)}; last frame: meshes {parts.Meshes:0.0}, contours {parts.Lines:0.0}, brush {parts.Brush:0.0}, bar and section {s.Display.LastScreen:0.0}");
        report.AppendLine("ms, median / 95th percentile / worst");
        foreach (var tool in new[] { BrushTool.Raise, BrushTool.Level, BrushTool.Smooth })
            foreach (double w in new[] { 20.0, 40, 80, 120 })
            {
                s.Size = w; s.Picked = tool;
                var work = new List<double>(); var comp = new List<double>(); var up = new List<double>(); var draw = new List<double>(); var frame = new List<double>();
                s.MoveTo(200, 120); s.Press();
                int before = s.Display.Frames;
                for (int k = 1; k <= 60; k++)
                {
                    double a = k * 0.1;
                    var t = Stopwatch.StartNew();
                    s.MoveTo(150 + 50 * Math.Cos(a), 120 + 50 * Math.Sin(a));
                    s.Advance();
                    work.Add(t.Elapsed.TotalMilliseconds); comp.Add(s.Display.LastCompute); up.Add(s.Display.LastUpload);
                    Frame();
                    frame.Add(t.Elapsed.TotalMilliseconds);
                    draw.Add(s.Display.LastDraw);
                }
                int frames = s.Display.Frames - before;
                s.Release();
                var u = Stopwatch.StartNew(); s.Undo(); double undo = u.Elapsed.TotalMilliseconds; Frame(); double undoFrame = u.Elapsed.TotalMilliseconds;
                report.AppendLine($"{tool} {w} ft: brush and contours {Stats(work)} (tiles {Stats(comp)}, handover {Stats(up)}); drawing calls {Stats(draw)}; whole frame {Stats(frame)}; {frames} of 60 frames shown; undo {undo:0.0}, on screen {undoFrame:0.0}");
            }
        (s.Size, s.Picked) = (size, picked);
        s.Display.Enabled = false;
        doc.Views.Redraw();
        return report.ToString();
    }

    static string Stats(List<double> t) { t.Sort(); return $"{t[t.Count / 2]:0.0} / {t[(int)(t.Count * 0.95)]:0.0} / {t[^1]:0.0}"; }
}
