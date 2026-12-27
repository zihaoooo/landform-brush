using Rhino;
using Rhino.Commands;

namespace LandformBrush.RhinoPlugin;

/// <summary>
/// Comes back to the ground after a curve was drawn with Rhino's own tools. Starting one of them with Line in hand ends the brush
/// command, as Rhino runs one command at a time; when the curve is done, the brush starts again and shows it.
/// </summary>
sealed class LineReturn
{
    static readonly HashSet<string> Tools = new() { "Curve", "InterpCrv", "Polyline", "Line", "Lines", "Arc", "Circle", "Ellipse", "Rectangle", "Polygon", "Sketch", "HandleCurve", "CurveThroughPt" };

    uint _doc;                  // the document that was left, or 0
    long _since;
    bool _drawing;

    public LineReturn()
    {
        Command.BeginCommand += (_, e) =>
        {
            // Only a tool that starts at once is the one the brush made way for.
            if (_doc != 0) _drawing = Tools.Contains(e.CommandEnglishName) && Environment.TickCount64 - _since < 1500;
            if (!_drawing) _doc = 0;
        };
        Command.EndCommand += (_, e) =>
        {
            if (!_drawing) return;
            _drawing = false;
            if (e.CommandResult == Result.Success) RhinoApp.Idle += Go; else _doc = 0;
        };
    }

    /// <summary>The brush made way for another command in this document.</summary>
    public void Expect(RhinoDoc doc) => (_doc, _since, _drawing) = (doc.RuntimeSerialNumber, Environment.TickCount64, false);

    void Go(object? sender, EventArgs e)
    {
        RhinoApp.Idle -= Go;
        uint doc = _doc; _doc = 0;
        if (doc != 0 && RhinoDoc.ActiveDoc?.RuntimeSerialNumber == doc && !Command.InCommand()) RhinoApp.RunScript(doc, "_LandformBrush", false);
    }
}
