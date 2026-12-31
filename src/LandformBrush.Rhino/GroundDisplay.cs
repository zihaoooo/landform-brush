using System.Drawing;
using LandformBrush.Core;
using Rhino.Display;
using Rhino.Geometry;

namespace LandformBrush.RhinoPlugin;

/// <summary>
/// Draws the live ground: one Rhino mesh and one set of contour lines per tile. A stroke rewrites only the tiles it
/// touched, so the work follows the size of the brush and not the size of the site.
/// </summary>
sealed class GroundDisplay : DisplayConduit
{
    public static readonly Color Earth = Color.FromArgb(214, 206, 188);
    public static readonly Color Line = Color.FromArgb(132, 114, 92);
    public static readonly Color IndexLine = Color.FromArgb(58, 46, 34);
    /// <summary>Every fifth contour is drawn heavier.</summary>
    public const int IndexEvery = 5;

    readonly Ground _g;
    readonly double _scale;
    readonly Transform _place;
    readonly Lines _lines;
    readonly Tile[] _tiles;
    readonly Mesh[] _meshes;
    readonly Vec3[]?[] _vertices, _normals;
    readonly Point2f[]?[] _tones;
    readonly Line[][] _thin, _heavy;
    readonly EdgeMarks _marks;
    readonly int[][] _nodes;                        // the node behind every vertex of a tile
    readonly bool[] _cut;                           // tiles that a line runs through
    readonly Dictionary<string, WallMesh> _walls = new();
    Breaks? _breaks;
    BoundingBox _box;

    /// <param name="ground">The ground, in feet.</param>
    /// <param name="lines">Its lines.</param>
    /// <param name="scale">Document units per foot.</param>
    /// <param name="offset">Where the ground's own zero lies in the document.</param>
    public GroundDisplay(Ground ground, Lines lines, double scale, Vector3d offset = default)
    {
        _g = ground; _lines = lines; _scale = scale; _place = Transform.Translation(offset);
        int n = ground.TileCount;
        _tiles = new Tile[n]; _meshes = new Mesh[n]; _vertices = new Vec3[n][]; _normals = new Vec3[n][]; _tones = new Point2f[n][];
        _thin = new Line[n][]; _heavy = new Line[n][];
        _breaks = ground.Breaks; _cut = Enumerable.Range(0, n).Select(IsCut).ToArray();
        _nodes = new int[n][]; _marks = new EdgeMarks(ground, scale);
        Parallel.For(0, n, t => { _tiles[t] = new Tile(ground, t); _nodes[t] = NodesOf(_tiles[t]); _meshes[t] = NewMesh(_tiles[t]); });
        Update(new NodeRect(0, 0, ground.Nx - 1, ground.Ny - 1));
    }

    /// <summary>Objects standing in for this ground in the document, hidden while it is live.</summary>
    public HashSet<Guid> Stored { get; } = new();
    /// <summary>The limit of loose soil, as rise over run, while the ground is colored by its slope. Null for its natural colors.</summary>
    public double? SlopeLimit { get; set; }
    /// <summary>Extra drawing on the ground, such as the brush ring.</summary>
    public Action<DrawEventArgs>? OnGround { get; set; }
    /// <summary>Extra drawing over the ground in document coordinates.</summary>
    public Action<DrawEventArgs>? OnTop { get; set; }
    /// <summary>Extra drawing on the screen, such as the tool bar.</summary>
    public Action<DrawEventArgs>? OnScreen { get; set; }
    /// <summary>Frames drawn so far, in any view.</summary>
    public int Frames { get; private set; }
    /// <summary>Milliseconds the last frame spent handing the ground and the brush to Rhino.</summary>
    public double LastDraw { get; private set; }
    /// <summary>The same, up to the end of the meshes, the contours and the brush.</summary>
    public (double Meshes, double Lines, double Brush) LastParts { get; private set; }
    /// <summary>Milliseconds the last frame spent on the bar, the section and the labels.</summary>
    public double LastScreen { get; private set; }
    /// <summary>Milliseconds the last update spent on heights, shading and contours, and on handing them to Rhino.</summary>
    public double LastCompute { get; private set; }
    public double LastUpload { get; private set; }

    /// <summary>The wall of every line, by the line's id, in document units from the ground's own zero.</summary>
    public IReadOnlyDictionary<string, WallMesh> Walls => _walls;

    static int[] NodesOf(Tile tile) { var nodes = new int[tile.VertexCount]; for (int k = 0; k < nodes.Length; k++) nodes[k] = tile.NodeOf(k); return nodes; }

    bool IsCut(int tile)
    {
        var r = _g.TileNodes(tile);
        return _g.Breaks != null && _g.Breaks.AnyCut(new(r.I0, r.J0, r.I1 - 1, r.J1 - 1));
    }

    // A line was fixed, moved or taken away: the tiles it runs through, or ran through, get new triangles.
    int[] Recut()
    {
        if (ReferenceEquals(_breaks, _g.Breaks)) return Array.Empty<int>();
        _breaks = _g.Breaks;
        var again = Enumerable.Range(0, _tiles.Length).Where(t => _cut[t] | (_cut[t] = IsCut(t))).ToArray();
        Parallel.ForEach(again, t => { _tiles[t] = new Tile(_g, t); _nodes[t] = NodesOf(_tiles[t]); _vertices[t] = null; _normals[t] = null; _tones[t] = null; _meshes[t].Dispose(); _meshes[t] = NewMesh(_tiles[t]); });
        return again;
    }

    // The faces of lines that are new, or that the ground moved at.
    void DrawWalls(NodeRect[] moved)
    {
        foreach (string gone in _walls.Keys.Where(id => _lines.Find(id) == null).ToList()) { _walls[gone].Mesh.Dispose(); _walls.Remove(gone); }
        bool Moved(LandLine l)
        {
            var (x0, y0, x1, y1) = l.Plan.Box; const int near = 4;      // cells: a wall takes its heights from the nodes beside it
            double i0 = (x0 - _g.OriginX) / _g.Cell - near, i1 = (x1 - _g.OriginX) / _g.Cell + near, j0 = (y0 - _g.OriginY) / _g.Cell - near, j1 = (y1 - _g.OriginY) / _g.Cell + near;
            return moved.Any(r => !r.IsEmpty && r.I0 <= i1 && r.I1 >= i0 && r.J0 <= j1 && r.J1 >= j0);
        }
        var again = _lines.All.Where(l => !_walls.ContainsKey(l.Id) || Moved(l)).ToArray(); var made = new WallMesh[again.Length];
        Parallel.For(0, again.Length, k => made[k] = WallMesh.Build(_g, _lines.FacesOf(again[k]), _scale));
        for (int k = 0; k < again.Length; k++)
        {
            if (_walls.TryGetValue(again[k].Id, out var old)) old.Mesh.Dispose();
            _walls[again[k].Id] = made[k];
        }
    }

    /// <summary>Redraws the tiles that show the given nodes.</summary>
    public void Update(params NodeRect[] dirty) => Update(true, dirty);

    /// <summary>
    /// Redraws during a stroke. Tiles that only take some shade from what changed wait their turn, one a frame with a small brush, and the rest
    /// of them come with <see cref="Settle"/>.
    /// </summary>
    public void Follow(NodeRect dirty) => Update(false, dirty);

    /// <summary>Brings the shade up to date after a stroke.</summary>
    public void Settle() { if (_stale.Count > 0) Update(true); }

    // Tiles whose shade is out of date, with the nodes it concerns.
    readonly Dictionary<int, NodeRect> _stale = new();

    void Update(bool all, params NodeRect[] dirty)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool cut = !ReferenceEquals(_breaks, _g.Breaks);
        var again = Recut();
        var touched = dirty.SelectMany(_g.TilesTouching).Concat(again).Distinct().ToArray();
        // What was handed in is where the ground may have changed. Only what really did is drawn again.
        var moved = new NodeRect[touched.Length]; var ends = new (float Lo, float Hi)[touched.Length];
        Parallel.For(0, touched.Length, n =>
        {
            int t = touched[n]; bool made = _vertices[t] == null;
            var v = _vertices[t] ??= new Vec3[_tiles[t].VertexCount]; _normals[t] ??= new Vec3[v.Length];
            moved[n] = _tiles[t].Write(v, _normals[t], _scale);
            if (made) moved[n] = _tiles[t].Nodes;
            if (moved[n].IsEmpty) return;
            WriteContours(t);
            var (lo, hi) = (float.MaxValue, float.MinValue);
            foreach (var p in v) { if (p.Z < lo) lo = p.Z; if (p.Z > hi) hi = p.Z; }
            ends[n] = (lo, hi);
        });
        int far = (int)Math.Ceiling(Tile.ShadeReach / _g.Cell) + 1;     // ground this far away is shaded by what changed
        void Stale(NodeRect r)
        {
            if (r.IsEmpty) return;
            var wide = new NodeRect(Math.Max(0, r.I0 - far), Math.Max(0, r.J0 - far), Math.Min(_g.Nx - 1, r.I1 + far), Math.Min(_g.Ny - 1, r.J1 + far));
            foreach (int t in _g.TilesTouching(wide)) _stale[t] = _stale.TryGetValue(t, out var was) ? was.Union(wide) : wide;
        }
        foreach (var r in moved) Stale(r);
        if (cut) foreach (var r in dirty) Stale(r);                     // earth may have turned into paving, at the same height
        foreach (int t in again) _stale[t] = _tiles[t].Nodes;
        var changed = Enumerable.Range(0, touched.Length).Where(n => !moved[n].IsEmpty).Select(n => touched[n]).ToHashSet();
        var shaded = new HashSet<int>(all ? _stale.Keys : _stale.Keys.Where(changed.Contains));
        if (!all && changed.Count <= 6) foreach (int t in _stale.Keys) if (shaded.Add(t)) break;
        var work = shaded.Select(t => { _stale.Remove(t, out var r); return (Tile: t, Part: r); }).ToArray();
        var toned = new bool[work.Length];
        Parallel.For(0, work.Length, n => toned[n] = Shade(work[n].Tile, work[n].Part));
        LastCompute = clock.Elapsed.TotalMilliseconds;
        // Rhino's meshes are handed over from one thread: from several, each one waits for the graphics card.
        foreach (int t in changed.Union(work.Where((_, n) => toned[n]).Select(w => w.Tile))) WriteMesh(t);
        if (_lines.All.Count + _walls.Count > 0) DrawWalls(moved);
        if (changed.Count > 0)
        {
            _marks.Update(changed);
            _box.Union(new BoundingBox(
                new Point3d(_g.OriginX * _scale, _g.OriginY * _scale, ends.Where((_, n) => !moved[n].IsEmpty).Min(e => e.Lo)),
                new Point3d((_g.OriginX + _g.Width) * _scale, (_g.OriginY + _g.Depth) * _scale, ends.Where((_, n) => !moved[n].IsEmpty).Max(e => e.Hi) + 8 * _scale)));
        }
        LastUpload = clock.Elapsed.TotalMilliseconds - LastCompute;
    }

    // Tones the vertices of a tile again, and returns whether one of them looks different.
    bool Shade(int t, NodeRect part)
    {
        var r = _tiles[t].Nodes; bool other = false;
        if (_tones[t] == null) { _tones[t] = new Point2f[_tiles[t].VertexCount]; part = r; other = true; }
        var tones = _tones[t]!; var nodes = _nodes[t]; var normals = _normals[t]!;
        void One(int k, float hidden)
        {
            var tone = Relief.Tone(normals[k], hidden, _g.Hard?[nodes[k]] == true);
            if (tones[k].X == tone.X && tones[k].Y == tone.Y) return;
            tones[k] = tone; other = true;
        }
        int across = r.I1 - r.I0 + 1;
        int j0 = Math.Max(r.J0, part.J0), j1 = Math.Min(r.J1, part.J1), i0 = Math.Max(r.I0, part.I0), i1 = Math.Min(r.I1, part.I1);
        var row = new float[Math.Max(0, i1 - i0 + 1)];
        if (row.Length > 0)
            for (int j = j0; j <= j1; j++)
            {
                int k = (j - r.J0) * across + i0 - r.I0;
                Tile.Hidden(_g.Z, _g.Nx, _g.Ny, (float)_g.Cell, j * _g.Nx + i0, normals.AsSpan(k, row.Length), row);
                for (int i = 0; i < row.Length; i++) One(k + i, row[i]);
            }
        for (int k = across * (r.J1 - r.J0 + 1); k < tones.Length; k++) One(k, Tile.Hidden(_g.Z, _g.Nx, _g.Ny, (float)_g.Cell, nodes[k], normals[k]));
        return other;
    }

    static Mesh NewMesh(Tile tile)
    {
        var faces = new MeshFace[tile.Triangles.Length / 3];
        for (int k = 0; k < faces.Length; k++) faces[k] = new(tile.Triangles[3 * k], tile.Triangles[3 * k + 1], tile.Triangles[3 * k + 2]);
        return Meshes.Make(new Point3f[tile.VertexCount], Enumerable.Repeat(Vector3f.ZAxis, tile.VertexCount).ToArray(), faces);
    }

    unsafe void WriteMesh(int t)
    {
        var mesh = _meshes[t];
        mesh.TextureCoordinates.SetTextureCoordinates(_tones[t]);
        using var access = mesh.GetUnsafeLock(true);
        var v = access.VertexPoint3fArray(out int nv);
        var n = access.NormalVector3fArray(out int nn);
        _vertices[t].CopyTo(new Span<Vec3>(v, nv)); _normals[t].CopyTo(new Span<Vec3>(n, nn));
        if (mesh.Vertices.UseDoublePrecisionVertices)
        {
            var d = access.VertexPoint3dArray(out int nd);      // Rhino keeps each vertex twice, and both must agree
            var from = _vertices[t]!;
            for (int k = 0; k < nd; k++) d[k] = new Point3d(from[k].X, from[k].Y, from[k].Z);
        }
        mesh.ReleaseUnsafeLock(access);
    }

    void WriteContours(int t)
    {
        var thin = new List<Line>(); var heavy = new List<Line>();
        foreach (var c in Contours.Extract(_g, _tiles[t].Nodes))
        {
            var to = c.Level % IndexEvery == 0 ? heavy : thin;
            for (int k = 1; k < c.Points.Length; k++) to.Add(new Line(Scaled(c.Points[k - 1]), Scaled(c.Points[k])));
        }
        _thin[t] = thin.ToArray(); _heavy[t] = heavy.ToArray();
    }

    Point3d Scaled(Vec3 p) => new(p.X * _scale, p.Y * _scale, p.Z * _scale);

    protected override void CalculateBoundingBox(CalculateBoundingBoxEventArgs e) => e.IncludeBoundingBox(Placed);
    protected override void CalculateBoundingBoxZoomExtents(CalculateBoundingBoxEventArgs e) => e.IncludeBoundingBox(Placed);
    BoundingBox Placed { get { var b = _box; b.Transform(_place); return b; } }

    protected override void ObjectCulling(CullObjectEventArgs e)
    {
        if (Stored.Count > 0 && Stored.Contains(e.RhinoObject.Id)) e.CullObject = true;
    }

    // A sheet of paper behind the model, for as long as the brush is in hand.
    protected override void OnEnable(bool enable)
    {
        DisplayPipeline.InitFrameBuffer -= Paper;
        if (enable) DisplayPipeline.InitFrameBuffer += Paper;
    }
    static void Paper(object? sender, InitFrameBufferEventArgs e) => e.SetFill(Color.FromArgb(250, 249, 246), Color.FromArgb(226, 223, 216));

    protected override void PostDrawObjects(DrawEventArgs e)
    {
        Frames++;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        e.Display.PushModelTransform(_place);
        var earth = SlopeLimit is { } limit ? Relief.SlopeColors(limit) : Relief.Earth;
        foreach (var m in _meshes) if (m.Faces.Count > 0) e.Display.DrawMeshShaded(m, earth);
        float unit = Math.Max(1, e.Display.DpiScale);
        double a = clock.Elapsed.TotalMilliseconds;
        e.Display.ZBiasMode = ZBiasMode.TowardsCamera;
        foreach (var l in _thin) if (l.Length > 0) e.Display.DrawLines(l, Line, 1);
        foreach (var l in _heavy) if (l.Length > 0) e.Display.DrawLines(l, IndexLine, (int)Math.Round(1.5 * unit));
        foreach (var w in _walls.Values)
        {
            if (w.Edges.Length == 0) continue;
            e.Display.DrawMeshShaded(w.Mesh, Relief.Stone);
            if (w.Thin.Length > 0) e.Display.DrawLines(w.Thin, Line, 1);
            if (w.Heavy.Length > 0) e.Display.DrawLines(w.Heavy, IndexLine, (int)Math.Round(1.5 * unit));
            e.Display.DrawLines(w.Edges, IndexLine, 2);
        }
        double b = clock.Elapsed.TotalMilliseconds;
        OnGround?.Invoke(e);
        e.Display.ZBiasMode = ZBiasMode.Neutral;
        e.Display.PopModelTransform();
        OnTop?.Invoke(e);
        LastDraw = clock.Elapsed.TotalMilliseconds;
        LastParts = (a, b - a, LastDraw - b);
    }

    protected override void DrawForeground(DrawEventArgs e)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _marks.Draw(e, new Vector3d(_place.M03, _place.M13, _place.M23), Math.Max(1, e.Display.DpiScale));
        OnScreen?.Invoke(e);
        LastScreen = clock.Elapsed.TotalMilliseconds;
    }
}
