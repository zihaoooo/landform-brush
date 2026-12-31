using System.Runtime.InteropServices;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using LandformBrush.Core;
using Rhino.PlugIns;

[assembly: Guid("6b0f7c52-3c1e-4c0a-9a5e-2f6d1b7c8e41")]
[assembly: PlugInDescription(DescriptionType.Organization, "Zihao Zhang")]
[assembly: PlugInDescription(DescriptionType.Icon, "LandformBrush.icon.ico")]

namespace LandformBrush.RhinoPlugin;

public sealed class LandformBrushPlugin : PlugIn
{
    readonly Dictionary<uint, BrushSession> _sessions = new();      // one per open document, with its undo steps
    StoredGroundDisplay? _stored;
    internal LineReturn Return { get; } = new();

    public LandformBrushPlugin() => Instance = this;

    public static LandformBrushPlugin Instance { get; private set; } = null!;

    // Loaded with Rhino, so that a saved ground looks right as soon as its file opens.
    public override PlugInLoadTime LoadTime => PlugInLoadTime.AtStartup;

    protected override LoadReturnCode OnLoad(ref string errorMessage)
    {
        _stored = new StoredGroundDisplay { Enabled = true };
        RhinoDoc.CloseDocument += (_, e) => { if (_sessions.Remove(e.DocumentSerialNumber, out var s)) s.Dispose(); };
        return LoadReturnCode.Success;
    }

    protected override void OnShutdown() { Relief.Clean(); base.OnShutdown(); }

    /// <summary>The ground to brush: selected landform, the ground already in the document, or a new slope.</summary>
    internal BrushSession? Open(RhinoDoc doc)
    {
        var selected = doc.Objects.GetSelectedObjects(false, false).ToList();
        // Curves drawn flat at one elevation are lines for the ground, not contours of it. So are curves that rise and fall, once there is a ground: a contour is level.
        var heights = selected.Select(o => o.Geometry.GetBoundingBox(false)).ToList();
        double flat = 0.01 * GroundStore.Scale(doc);
        bool plan = selected.Count > 0 && selected.All(o => o.Geometry is Curve && !GroundStore.IsOurs(o))
            && (heights.Max(b => b.Max.Z) - heights.Min(b => b.Min.Z) < flat || heights.Any(b => b.Max.Z - b.Min.Z > flat) && GroundStore.Find(doc, Guid.Empty) != null);
        if (plan) { doc.Objects.UnselectAll(); }
        var s = Open(doc, plan ? new() : selected);
        if (s == null) return null;
        s.LineTool.Follow();
        if (plan) { s.Lining = true; s.LineTool.Fix(selected); }
        return s;
    }

    BrushSession? Open(RhinoDoc doc, List<RhinoObject> selected)
    {
        _sessions.TryGetValue(doc.RuntimeSerialNumber, out var s);
        if (selected.Count > 0 && !selected.Any(GroundStore.IsOurs) && selected.Any(GroundStore.CanBeGround))
        {
            doc.Objects.UnselectAll();
            return Site.FromObjects(doc, selected.Where(GroundStore.CanBeGround).ToList()) is { } made ? Use(made) : null;
        }
        if (GroundStore.Find(doc, s?.StoredId ?? Guid.Empty) is not { } stored) return Use(Site.NewSlope(doc, true));
        if (s != null && s.StoredId == stored.Id && s.StoredSerial == stored.RuntimeSerialNumber && s.Scale == GroundStore.Scale(doc)) return Use(s);
        if (GroundStore.Read(doc, stored) is not { } read)
        {
            RhinoApp.WriteLine("This ground was rotated, stretched or edited, so it is no longer a level grid. Undo that change to brush it again.");
            return null;
        }
        return Use(new BrushSession(doc, read.Ground, read.Offset, read.Lines) { StoredId = stored.Id, StoredSerial = stored.RuntimeSerialNumber, Changed = false });
    }

    /// <summary>Makes a ground the live one of its document, in place of the one before.</summary>
    internal BrushSession Use(BrushSession s)
    {
        if (_sessions.TryGetValue(s.Doc.RuntimeSerialNumber, out var old) && old != s) old.Dispose();
        _sessions[s.Doc.RuntimeSerialNumber] = s;
        _stored!.Live = s.StoredId;
        _stored.LiveParts.Clear();
        if (s.StoredId != Guid.Empty) _stored.LiveParts.UnionWith(GroundStore.PartsOf(s.Doc, s.StoredId));
        s.Display.Stored.Clear();
        s.Display.Stored.UnionWith(s.Originals);
        if (s.StoredId != Guid.Empty) { s.Display.Stored.Add(s.StoredId); s.Display.Stored.UnionWith(GroundStore.PartsOf(s.Doc, s.StoredId)); }
        return s;
    }

    /// <summary>Writes the ground into the document, if a stroke changed it, and hides the landform it was read from.</summary>
    internal void Store(BrushSession s)
    {
        _stored!.Live = Guid.Empty;
        if (!s.Changed) return;
        s.LineTool.WriteCurves();
        var o = GroundStore.Write(s.Doc, s.Ground, s.Lines, s.Offset, s.StoredId);
        s.StoredId = o.Id; s.StoredSerial = o.RuntimeSerialNumber; s.Changed = false; s.IsNew = false;
        if (s.Originals.Count == 0) return;
        foreach (var id in s.Originals) s.Doc.Objects.Hide(id, true);
        s.Originals = new();
        RhinoApp.WriteLine("The original landform is kept, hidden. Show brings it back.");
    }
}
