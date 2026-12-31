using LandformBrush.Core;
using Rhino;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace LandformBrush.RhinoPlugin;

/// <summary>
/// The ground as ordinary document objects: a mesh and contour curves. The mesh is the record. Its vertices are the
/// nodes of the grid in order, so saving, copying, moving and Rhino's own undo all work without private data.
/// </summary>
static class GroundStore
{
    const string GridKey = "LandformBrush.Grid", ContourKey = "LandformBrush.Contour", WallKey = "LandformBrush.Wall", FaceKey = "LandformBrush.OnFace", LinesKey = "LandformBrush.Lines", IntervalKey = "LandformBrush.Interval";
    const double Far = 1e4;                         // beyond this, single precision shows

    public static double Scale(RhinoDoc doc) => RhinoMath.UnitScale(UnitSystem.Feet, doc.ModelUnitSystem);

    public static bool IsGround(RhinoObject o) => o is MeshObject && o.Attributes.GetUserString(GridKey) != null;

    /// <summary>Whether this tool made the object.</summary>
    /// <summary>Whether a curve is a contour across the face of a wall, where several elevations share one place.</summary>
    public static bool IsOnFace(RhinoObject o) => o.Attributes.GetUserString(FaceKey) != null;
    public static bool IsOurs(RhinoObject o) => IsGround(o) || IsWall(o) || o.Attributes.GetUserString(ContourKey) != null;
    public static bool IsWall(RhinoObject o) => o is MeshObject && o.Attributes.GetUserString(WallKey) != null;

    public const ObjectType Landform = ObjectType.Mesh | ObjectType.Brep | ObjectType.Surface | ObjectType.Extrusion | ObjectType.SubD | ObjectType.Curve;
    public static bool CanBeGround(RhinoObject o) => (o.ObjectType & Landform) != 0 && !IsOurs(o);

    /// <summary>The ground to brush: the selected one, else the last one brushed, else any.</summary>
    public static RhinoObject? Find(RhinoDoc doc, Guid last)
    {
        var all = doc.Objects.GetObjectList(ObjectType.Mesh).Where(IsGround).ToList();
        return all.FirstOrDefault(o => o.IsSelected(false) > 0) ?? all.FirstOrDefault(o => o.Id == last) ?? all.FirstOrDefault();
    }

    /// <summary>The grid of a stored ground and its heights in feet, for shading. Without heights when the mesh is no longer a grid.</summary>
    public static (int Nx, int Ny, float Cell, float[]? Z) Grid(RhinoObject o, Mesh mesh)
    {
        var size = o.Attributes.GetUserString(GridKey)?.Split('x');
        if (size is not { Length: 2 } || !int.TryParse(size[0], out int nx) || !int.TryParse(size[1], out int ny) || nx < 2 || mesh.Vertices.Count < (long)nx * ny) return default;
        double s = Scale(o.Document);
        var v = mesh.Vertices.ToPoint3dArray();
        float cell = (float)((v[nx - 1].X - v[0].X) / (nx - 1) / s);
        return cell > 0 ? (nx, ny, cell, v.Select(p => (float)(p.Z / s)).ToArray()) : default;
    }

    /// <summary>Reads the grid back, or null when the mesh was turned, stretched or edited so that it is no longer a grid.</summary>
    public static (Ground Ground, Vector3d Offset, List<LandLine> Lines)? Read(RhinoDoc doc, RhinoObject o)
    {
        var size = o.Attributes.GetUserString(GridKey)!.Split('x');
        if (size.Length != 2 || !int.TryParse(size[0], out int nx) || !int.TryParse(size[1], out int ny)) return null;
        var mesh = (Mesh)o.Geometry;
        var v = mesh.Vertices.ToPoint3dArray();
        if (nx < 2 || ny < 2 || v.Length < (long)nx * ny) return null;       // nodes first, then the points of the lines
        int count = nx * ny;
        double s = Scale(doc), cell = (v[nx - 1].X - v[0].X) / (nx - 1);
        var far = v[count - 1];
        double slip = Math.Abs(v[nx - 1].Y - v[0].Y) + Math.Abs(far.X - v[nx - 1].X) + Math.Abs((far.Y - v[0].Y) - cell * (ny - 1));
        if (!(cell > 0) || slip > cell * 0.1) return null;
        // Undo the rounding of single-precision vertices: cells are always a whole number of 1/1000 ft.
        var g = new Ground(nx, ny, Math.Round(cell / s, 3));
        for (int k = 0; k < count; k++) g.H[k] = (float)(v[k].Z / s);
        var lines = o.Attributes.GetUserString(LinesKey) is { } text ? LinesText.Read(text) : new();
        // Platforms and shaped walls stand over the soft ground, by the first texture coordinate of each node.
        var above = lines.Count > 0 ? Meshes.Texture(mesh) : Array.Empty<Point2f>();
        if (above.Length == v.Length) for (int k = 0; k < count; k++) g.H[k] -= above[k].X;
        var filled = new bool[count];
        var pieces = new HashSet<(int, int, int)>();
        foreach (var f in Meshes.Faces(mesh)) if (f.IsQuad) filled[f.A] = true; else pieces.Add((f.A, f.B, f.C));
        var cut = lines.Count > 0 ? new Breaks(g, lines.Select(l => l.Plan.Points)) : null;
        bool same = cut != null && v.Length == count + cut.Vertices.Count;      // the lines cut the ground as they did when it was saved
        bool Gap(int i, int j)
        {
            int k = j * nx + i;
            if (filled[k]) return false;
            if (cut?.IsCut(k) != true) return true;
            // A cell on a line is drawn in pieces, which are in the mesh when the cell belongs to the site.
            if (same) { var t = cut.Triangles(k); return t.Count < 3 || !pieces.Contains((t[0], t[1], t[2])); }
            // Failing that, it belongs to the site when a cell beside it does.
            for (int b = Math.Max(0, j - 1); b <= Math.Min(ny - 2, j + 1); b++) for (int a = Math.Max(0, i - 1); a <= Math.Min(nx - 2, i + 1); a++) if (filled[b * nx + a]) return false;
            return true;
        }
        for (int j = 0; j < ny - 1; j++)
            for (int i = 0; i < nx - 1; i++)
                if (Gap(i, j)) { if (g.Missing == null) { g.Missing = new bool[count]; Array.Fill(g.Missing, true); for (int b = 0; b < ny - 1; b++) for (int a = 0; a < nx - 1; a++) g.Missing[b * nx + a] = false; } g.Missing[j * nx + i] = true; }
        g.Interval = double.TryParse(o.Attributes.GetUserString(IntervalKey), System.Globalization.CultureInfo.InvariantCulture, out double every) && every > 0 ? every : 1;
        return (g, new Vector3d(v[0].X, v[0].Y, 0), lines);
    }

    /// <summary>Puts the ground and its contours into the document, replacing the ones it came from. Returns the mesh object.</summary>
    public static RhinoObject Write(RhinoDoc doc, Ground g, Lines lines, Vector3d offset, Guid replace)
    {
        double s = Scale(doc);
        int count = g.Nx * g.Ny;
        var points = new Point3d[count + (g.Breaks?.Vertices.Count ?? 0)]; var normals = new Vector3f[points.Length];
        // First the height of platforms and shaped walls over the soft ground, then the shade: below 2 on earth, from 2 on paving.
        var over = lines.All.Count > 0 ? new Point2f[points.Length] : null;
        var faces = new MeshFace[(g.Nx - 1) * (g.Ny - 1)];
        Parallel.For(0, g.Ny, j =>
        {
            var row = over == null ? null : new Vec3[g.Nx];
            for (int i = 0; i < g.Nx; i++)
            {
                int k = j * g.Nx + i;
                var (dx, dy) = g.Dx == null ? (0, 0) : (g.Dx[k], g.Dy![k]);
                points[k] = new Point3d((g.OriginX + i * g.Cell + dx) * s, (g.OriginY + j * g.Cell + dy) * s, g.Z[k] * s) + offset;
                var n = Tile.NormalAt(g, i, j);
                if (row != null) row[i] = n;
                normals[k] = new(n.X, n.Y, n.Z);
                if (i < g.Nx - 1 && j < g.Ny - 1) faces[j * (g.Nx - 1) + i] = new(k, k + 1, k + g.Nx + 1, k + g.Nx);
            }
            if (row == null) return;
            var hidden = new float[g.Nx];
            Tile.Hidden(g.Z, g.Nx, g.Ny, (float)g.Cell, j * g.Nx, row, hidden);
            for (int i = 0, k = j * g.Nx; i < g.Nx; i++, k++) over![k] = new(g.Z[k] - g.H[k], Shade(k, hidden[i]));
        });
        float Shade(int node, float hidden) => MathF.Round(hidden * 64) / 64 + (g.Hard?[node] == true ? 2 : 0);      // in steps, which pack small
        var pieces = new List<MeshFace>();
        if (g.Breaks is { } br)
        {
            for (int k = count; k < points.Length; k++)
            {
                var (x, y) = br.Place(k); var v = br.Vertices[k - count];
                points[k] = new Point3d(x * s, y * s, br.Height(k) * s) + offset;
                var m = Vector3f.Zero;
                for (int n = 0; n < v.Nodes.Length; n++) m += normals[v.Nodes[n]] * Math.Max(0, v.Weights[n]);
                if (!m.Unitize()) m = Vector3f.ZAxis;
                normals[k] = m;
                int near = v.Nodes[0]; float most = v.Weights[0];
                for (int n = 1; n < v.Nodes.Length; n++) if (v.Weights[n] > most) (near, most) = (v.Nodes[n], v.Weights[n]);
                over![k] = new(0, Shade(near, Tile.Hidden(g.Z, g.Nx, g.Ny, (float)g.Cell, near, new(m.X, m.Y, m.Z))));
            }
            for (int k = 0; k < count; k++)
                if (br.IsCut(k) && !g.IsMissing(k)) { var t = br.Triangles(k); for (int n = 0; n < t.Count; n += 3) pieces.Add(new(t[n], t[n + 1], t[n + 2])); }
        }
        if (g.Missing != null || g.Breaks != null) faces = faces.Where(f => !g.IsMissing(f.A) && g.Breaks?.IsCut(f.A) != true).Concat(pieces).ToArray();
        var mesh = Meshes.Make(points, normals, faces, exact: offset.Length > Far);        // saving takes three times as long in double precision
        if (over != null) mesh.TextureCoordinates.SetTextureCoordinates(over);

        int parent = Layer(doc, "Landform", Guid.Empty, System.Drawing.Color.Black);
        var parentId = doc.Layers[parent].Id;
        int ground = Layer(doc, "Ground", parentId, GroundDisplay.Earth);
        int thin = Layer(doc, "Contours", parentId, GroundDisplay.Line), heavy = Layer(doc, "Index contours", parentId, GroundDisplay.IndexLine);

        var old = replace == Guid.Empty ? null : doc.Objects.FindId(replace);
        Guid id;
        string? text = lines.All.Count > 0 ? LinesText.Write(lines.All) : null;
        string size = $"{g.Nx}x{g.Ny}", every = g.Interval.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (old != null)
        {
            id = replace;
            var a = old.Attributes.Duplicate();
            a.SetUserString(GridKey, size); a.SetUserString(IntervalKey, every); a.SetUserString(LinesKey, text);
            doc.Objects.ModifyAttributes(replace, a, true);
            doc.Objects.Replace(replace, mesh);
        }
        else
        {
            var a = new ObjectAttributes { LayerIndex = ground, Name = "Landform ground" };
            a.SetUserString(GridKey, size); a.SetUserString(IntervalKey, every); a.SetUserString(LinesKey, text);
            id = doc.Objects.AddMesh(mesh, a);
        }
        foreach (var c in PartsOf(doc, id)) doc.Objects.Delete(c, true);
        void Draw(Contour c, bool face)
        {
            var a = new ObjectAttributes { LayerIndex = c.Level % GroundDisplay.IndexEvery == 0 ? heavy : thin, Name = $"{c.Level * g.Interval:0.##} ft" };
            a.SetUserString(ContourKey, id.ToString());
            if (face) a.SetUserString(FaceKey, "1");
            doc.Objects.AddCurve(new PolylineCurve(c.Points.Select(p => new Point3d(p.X * s, p.Y * s, p.Z * s) + offset)), a);
        }
        foreach (var c in Contours.Extract(g, new(0, 0, g.Nx - 1, g.Ny - 1))) Draw(c, false);
        foreach (var l in lines.All) foreach (var c in Contours.OnFaces(g, lines.FacesOf(l))) Draw(c, true);
        foreach (var l in lines.All)
        {
            var wall = WallMesh.Build(g, lines.FacesOf(l), s).Mesh;
            wall.Faces.CullDegenerateFaces();
            if (wall.Faces.Count == 0) continue;
            wall.Compact();
            wall.Translate(offset);
            var a = new ObjectAttributes { LayerIndex = Layer(doc, "Walls", parentId, Relief.StoneColor), Name = l.Closed ? "Platform edge" : "Wall" };
            a.SetUserString(WallKey, id.ToString());
            doc.Objects.AddMesh(wall, a);
        }
        return doc.Objects.FindId(id);
    }

    /// <summary>The contours and walls stored with a ground.</summary>
    public static List<Guid> PartsOf(RhinoDoc doc, Guid ground)
    {
        string key = ground.ToString();
        return doc.Objects.GetObjectList(ObjectType.Curve | ObjectType.Mesh).Where(o => (o.Attributes.GetUserString(ContourKey) ?? o.Attributes.GetUserString(WallKey)) == key).Select(o => o.Id).ToList();
    }

    static int Layer(RhinoDoc doc, string name, Guid parent, System.Drawing.Color color)
    {
        foreach (var l in doc.Layers) if (!l.IsDeleted && l.Name == name && l.ParentLayerId == parent) return l.Index;
        return doc.Layers.Add(new Layer { Name = name, ParentLayerId = parent, Color = color });
    }
}

/// <summary>Draws a stored ground as a clean surface. Rhino would otherwise cover it with a million cell edges.</summary>
sealed class StoredGroundDisplay : DisplayConduit
{
    readonly DisplayMaterial _picked = new(System.Drawing.Color.FromArgb(250, 226, 120)) { IsTwoSided = true };

    readonly Dictionary<uint, (Mesh Mesh, Transform Place)> _toned = new();     // by the serial number of the object, which changes with every edit

    public StoredGroundDisplay() => GeometryFilter = ObjectType.Mesh;

    /// <summary>The stored mesh whose live ground is on screen instead.</summary>
    public Guid Live { get; set; }
    /// <summary>The walls stored with it.</summary>
    public HashSet<Guid> LiveParts { get; } = new();

    protected override void ObjectCulling(CullObjectEventArgs e)
    {
        if (GroundStore.IsGround(e.RhinoObject) || GroundStore.IsWall(e.RhinoObject)) e.CullObject = true;
    }

    // Drawn here and not in place of the object: there, Rhino sends the whole mesh to the graphics card on every frame.
    protected override void PostDrawObjects(DrawEventArgs e)
    {
        if (e.RhinoDoc is not { } doc) return;
        e.Display.ZBiasMode = ZBiasMode.AwayFromCamera;     // the contour curves lie exactly on this surface
        foreach (var o in doc.Objects.GetObjectList(ObjectType.Mesh))
        {
            if (o.Id == Live || !o.Visible) continue;
            bool wall = GroundStore.IsWall(o);
            if (wall ? Live != Guid.Empty && LiveParts.Contains(o.Id) : !GroundStore.IsGround(o)) continue;
            var (mesh, place) = Toned(doc, o);
            e.Display.PushModelTransform(place);
            e.Display.DrawMeshShaded(mesh, o.IsSelected(false) > 0 ? _picked : wall ? Relief.Stone : Relief.Earth);
            e.Display.PopModelTransform();
        }
        e.Display.ZBiasMode = ZBiasMode.Neutral;
    }

    // Curves drawn flat with Project on lie at zero, mostly under the ground. From above they are drawn through it, so that lines can be laid out.
    protected override void DrawForeground(DrawEventArgs e)
    {
        if (Live != Guid.Empty || e.RhinoDoc is not { } doc || !e.Viewport.IsParallelProjection || e.Viewport.CameraDirection.IsParallelTo(Vector3d.ZAxis, 0.01) != -1) return;
        if (!doc.Objects.GetObjectList(ObjectType.Mesh).Any(o => o.Visible && GroundStore.IsGround(o))) return;
        foreach (var o in doc.Objects.GetObjectList(ObjectType.Curve))
        {
            if (!o.Visible || GroundStore.IsOurs(o) || o.Geometry is not Curve c) continue;
            var box = c.GetBoundingBox(false);
            if (Math.Max(Math.Abs(box.Max.Z), Math.Abs(box.Min.Z)) > 0.01 * GroundStore.Scale(doc) || !doc.Layers[o.Attributes.LayerIndex].IsVisible) continue;
            e.Display.DrawCurve(c, o.IsSelected(false) > 0 ? Rhino.ApplicationSettings.AppearanceSettings.SelectedObjectColor : LineTool.Free, 2);
        }
    }

    // A copy that starts at zero, so that a ground at survey coordinates is drawn as exactly as any other.
    (Mesh, Transform) Toned(RhinoDoc doc, RhinoObject o)
    {
        if (_toned.TryGetValue(o.RuntimeSerialNumber, out var known)) return known;
        foreach (uint gone in _toned.Keys.Where(k => doc.Objects.Find(k) is not { IsDeleted: false }).ToList()) { _toned[gone].Mesh.Dispose(); _toned.Remove(gone); }
        var mesh = ((Mesh)o.Geometry).DuplicateMesh();
        var first = mesh.Vertices.Point3dAt(0);
        var home = new Vector3d(first.X, first.Y, 0);
        mesh.Translate(-home);
        var tones = new Point2f[mesh.Vertices.Count];
        if (GroundStore.IsWall(o)) for (int k = 0; k < tones.Length; k++) tones[k] = Relief.WallTone(mesh.Normals[k]);
        else
        {
            var normals = Meshes.Normals(mesh); var shade = mesh.TextureCoordinates.Count == tones.Length ? Meshes.Texture(mesh) : null;
            var (nx, ny, cell, z) = shade == null ? GroundStore.Grid(o, mesh) : default;
            Parallel.For(0, tones.Length, k =>
            {
                var n = new Vec3(normals[k].X, normals[k].Y, normals[k].Z);
                float hidden = shade != null ? shade[k].Y : z != null && k < nx * ny ? Tile.Hidden(z, nx, ny, cell, k, n) : 0;
                tones[k] = Relief.Tone(n, hidden >= 2 ? hidden - 2 : hidden, hidden >= 2);
            });
        }
        mesh.TextureCoordinates.SetTextureCoordinates(tones);
        return _toned[o.RuntimeSerialNumber] = (mesh, Transform.Translation(home));
    }
}
