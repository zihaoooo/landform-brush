using LandformBrush.Core;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace LandformBrush.RhinoPlugin;

enum Detail { Auto, Fine, Medium, Light }

/// <summary>Where a ground comes from: a new slope, or landform already in the document. Also decides how fine it is.</summary>
static class Site
{
    /// <summary>Slopes offered by the bar, in percent.</summary>
    static readonly double[] Grades = { 0, 5, 100 / 12.0, 10, 12.5, 100 / 6.0, 20, 25, 100 / 3.0, 40, 50 };
    /// <summary>Cells to aim for: about 3, 6 and 12 inches on the first slope.</summary>
    static readonly double[] Cells = { 1.2e6, 3e5, 7.5e4 };
    static int? _auto;                      // the level this computer can draw, once it has been measured

    public static double Grade { get; set; } = 100 / 3.0;
    public static double Length { get; set; } = 300;
    public static double Width { get; set; } = 240;
    public static Detail Detail { get; set; }

    public static string GradeText => Grade < 0.05 ? "Flat" : $"1:{100 / Grade:0.#}";
    public static void StepGrade(int by)
    {
        int k = by > 0 ? Array.FindIndex(Grades, g => g > Grade + 0.01) : Array.FindLastIndex(Grades, g => g < Grade - 0.01);
        if (k >= 0) Grade = Grades[k];
    }
    public static void NextDetail() => Detail = (Detail)(((int)Detail + 1) % 4);

    /// <summary>A new slope from the settings. <paramref name="show"/> turns the views to it.</summary>
    public static BrushSession NewSlope(RhinoDoc doc, bool show)
    {
        bool empty = !doc.Objects.Any();
        return Fit(Length, Width, cell =>
        {
            var s = new BrushSession(doc, Ground.Slope(Length, Width, cell, 100 / Grade)) { IsNew = true };
            if (show) Show(doc, s, empty);
            show = false;
            return s;
        })!;
    }

    /// <summary>The same ground with the detail now set. Its undo steps end here.</summary>
    public static BrushSession Refine(BrushSession old) => old.Untouched && old.Reread?.Invoke() is { } again ? again : Fit(old.Ground.Width, old.Ground.Depth, cell =>
        new BrushSession(old.Doc, Terrain.Resample(old.Ground, cell), old.Offset, old.Lines.All, old.LineTool)
        { StoredId = old.StoredId, StoredSerial = old.StoredSerial, Originals = old.Originals })!;

    /// <summary>A ground read from meshes, surfaces or contour curves, or null with a reason on the command line.</summary>
    public static BrushSession? FromObjects(RhinoDoc doc, IReadOnlyList<RhinoObject> objects)
    {
        double scale = GroundStore.Scale(doc);
        var meshes = new List<Mesh>();
        var curves = new List<Curve>();
        foreach (var o in objects)
            switch (o.Geometry)
            {
                case Mesh m: meshes.Add(m); break;
                case Extrusion x: Add(x.ToBrep()); break;
                case SubD d: Add(d.ToBrep(SubDToBrepOptions.Default)); break;
                case Brep b: Add(b); break;
                case Surface f: Add(f.ToBrep()); break;
                case Curve c: if (!GroundStore.IsOnFace(o)) curves.Add(c); break;
            }
        bool contours = meshes.Count == 0 && curves.Count > 0;
        if (contours)
        {
            if (FromContours(curves) is not { } m) return null;
            meshes.Add(m);
        }
        if (meshes.Count == 0) return Fail("Select a mesh, a surface or contour curves.");

        var box = BoundingBox.Empty;
        foreach (var m in meshes) box.Union(m.GetBoundingBox(true));
        // The ground starts at zero and carries its place in the document along, so survey coordinates stay exact.
        var offset = new Vector3d(box.Min.X, box.Min.Y, 0);
        var points = new List<(double, double, double)>(); var triangles = new List<int>();
        foreach (var m in meshes)
        {
            int first = points.Count;
            foreach (var p in m.Vertices.ToPoint3dArray()) points.Add(((p.X - offset.X) / scale, (p.Y - offset.Y) / scale, p.Z / scale));
            foreach (var f in m.Faces)
            {
                triangles.Add(first + f.A); triangles.Add(first + f.B); triangles.Add(first + f.C);
                if (f.IsQuad) { triangles.Add(first + f.A); triangles.Add(first + f.C); triangles.Add(first + f.D); }
            }
        }
        var (pa, ta) = (points.ToArray(), triangles.ToArray());
        var originals = objects.Select(o => o.Id).ToList();
        var s = Fit((box.Max.X - box.Min.X) / scale, (box.Max.Y - box.Min.Y) / scale, cell =>
            (contours ? Terrain.FromContourTriangles(pa, ta, cell) : Terrain.FromTriangles(pa, ta, cell)) is { } g ? new BrushSession(doc, g, offset) { Originals = originals } : null);
        if (s == null) return Fail("The selected objects have no surface that can be seen from above.");
        s.Reread = () => FromObjects(doc, objects);
        RhinoApp.WriteLine($"Ground read at {s.Ground.Cell:0.##} ft cells, contours every {s.Ground.Interval:0} ft.");
        return s;

        void Add(Brep? b)
        {
            if (b == null) return;
            // Close enough that contours run smooth across nearly level ground.
            var how = new MeshingParameters
            {
                Tolerance = Math.Max(0.005 * scale, b.GetBoundingBox(true).Diagonal.Length / 80000),
                GridAspectRatio = 4, RefineGrid = true, JaggedSeams = true,
            };
            meshes.AddRange(Mesh.CreateFromBrep(b, how) ?? Array.Empty<Mesh>());
        }
    }

    static BrushSession? Fail(string why) { RhinoApp.WriteLine(why); return null; }

    static Mesh? FromContours(List<Curve> curves)
    {
        var box = BoundingBox.Empty;
        foreach (var c in curves) box.Union(c.GetBoundingBox(true));
        if (box.Max.Z - box.Min.Z < 1e-6 * box.Diagonal.Length)
        {
            RhinoApp.WriteLine("These curves all lie at one elevation. Move each contour to its elevation first.");
            return null;
        }
        // Triangulated near the origin, from points much closer along a contour than contours are to each other.
        var home = new Vector3d(-box.Center.X, -box.Center.Y, 0);
        double step = Math.Max(Math.Max(box.Max.X - box.Min.X, box.Max.Y - box.Min.Y) / 400, curves.Sum(c => c.GetLength()) / 150000);
        var all = new List<Point3d>();
        foreach (var c in curves)
        {
            var line = c.TryGetPolyline(out var p) ? p : c.ToPolyline(step / 20, 0.1, 0, step)?.ToPolyline();
            if (line == null || line.Count < 2) continue;
            if (!line.IsClosed) all.Add(line[0] + home);
            for (int k = 1; k < line.Count; k++)
            {
                var seg = new Line(line[k - 1] + home, line[k] + home);
                int n = Math.Max(1, (int)Math.Ceiling(seg.Length / step));
                for (int m = 1; m <= n; m++) all.Add(seg.PointAt((double)m / n));
            }
        }
        var mesh = Mesh.CreateFromTessellation(all, null, Plane.WorldXY, false);
        if (mesh == null || mesh.Faces.Count == 0) { RhinoApp.WriteLine("These curves could not be joined into a ground."); return null; }
        mesh.Translate(-home);
        return mesh;
    }

    /// <summary>Makes the ground as fine as the setting asks, or in Auto as fine as this computer draws fluidly.</summary>
    static BrushSession? Fit(double width, double depth, Func<double, BrushSession?> make)
    {
        bool auto = Detail == Detail.Auto;
        int level = auto ? _auto ?? 0 : (int)Detail - 1;
        while (true)
        {
            if (make(Terrain.CellFor(width, depth, Cells[level])) is not { } s) return null;
            if (!auto || _auto != null) return s;
            // Fluid strokes come first: a machine that cannot keep up gets larger cells.
            double time = FrameTime(s);
            if (time < 28 || level == Cells.Length - 1)
            {
                if (level > 0) RhinoApp.WriteLine($"Using {s.Ground.Cell * 12:0} inch cells to keep strokes fluid on this machine.");
                if (time > 0 && s.Ground.H.Length > Cells[level] / 2) _auto = level;
                return s;
            }
            s.Dispose();
            level++;
        }
    }

    static void Show(RhinoDoc doc, BrushSession s, bool emptyDocument)
    {
        var g = s.Ground;
        var box = new BoundingBox(Point3d.Origin, new Point3d(g.Width, g.Depth, Math.Max(g.H.Max(), 20)) * s.Scale);
        foreach (var view in doc.Views)
        {
            var port = view.ActiveViewport;
            if (port.IsPerspectiveProjection)
            {
                // From the foot of the slope, a little to one side, looking uphill.
                port.SetCameraLocations(box.Center, box.Center + new Vector3d(-320, -330, 210) * s.Scale);
                port.CameraUp = Vector3d.ZAxis;
            }
            port.ZoomBoundingBox(box);
        }
        if (!emptyDocument) return;
        var perspective = doc.Views.FirstOrDefault(v => v.ActiveViewport.IsPerspectiveProjection);
        if (perspective == null) return;
        doc.Views.ActiveView = perspective;
        perspective.Maximized = true;
    }

    /// <summary>Median milliseconds per frame while a 40 ft patch is redrawn; 0 when nothing reaches the screen.</summary>
    static double FrameTime(BrushSession s)
    {
        var view = s.Doc.Views.ActiveView;
        s.Display.Enabled = true;
        var times = new List<double>();
        int c = (int)(20 / s.Ground.Cell), i = s.Ground.Nx / 2, j = s.Ground.Ny / 2;
        var patch = new NodeRect(Math.Max(0, i - c), Math.Max(0, j - c), Math.Min(s.Ground.Nx - 1, i + c), Math.Min(s.Ground.Ny - 1, j + c));
        int before = s.Display.Frames;
        for (int k = 0; k < 11; k++)
        {
            var w = System.Diagnostics.Stopwatch.StartNew();
            s.Display.Update(patch);
            view.Redraw();
            RhinoApp.Wait();
            if (k > 2) times.Add(w.Elapsed.TotalMilliseconds);     // the first frames load the graphics card
        }
        s.Display.Enabled = false;
        times.Sort();
        return s.Display.Frames - before < 8 ? 0 : times[times.Count / 2];
    }
}
