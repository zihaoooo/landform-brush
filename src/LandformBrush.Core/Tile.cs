namespace LandformBrush.Core;

/// <summary>
/// The mesh of one tile. Its vertices and triangles stay the same until a curve is fixed or removed; a brush only
/// rewrites heights and normals.
/// </summary>
public sealed class Tile
{
    readonly Ground _g;
    readonly NodeRect _r;
    readonly List<int> _breakIds = new();

    public Tile(Ground ground, int index)
    {
        _g = ground; _r = ground.TileNodes(index);
        int w = _r.I1 - _r.I0 + 1;
        var tris = new List<int>((_r.I1 - _r.I0) * (_r.J1 - _r.J0) * 6);
        var local = new Dictionary<int, int>();
        int nodes = w * (_r.J1 - _r.J0 + 1);
        for (int j = _r.J0; j < _r.J1; j++)
            for (int i = _r.I0; i < _r.I1; i++)
            {
                int cell = j * _g.Nx + i, k = (j - _r.J0) * w + i - _r.I0;
                if (_g.IsMissing(cell)) continue;
                if (_g.Breaks is { } br && br.IsCut(cell))
                {
                    foreach (int id in br.Triangles(cell))
                    {
                        if (id < br.FirstId) { tris.Add((id / _g.Nx - _r.J0) * w + id % _g.Nx - _r.I0); continue; }
                        if (!local.TryGetValue(id, out int at)) { local[id] = at = nodes + _breakIds.Count; _breakIds.Add(id); }
                        tris.Add(at);
                    }
                    continue;
                }
                tris.Add(k); tris.Add(k + 1); tris.Add(k + w + 1);
                tris.Add(k); tris.Add(k + w + 1); tris.Add(k + w);
            }
        Triangles = tris.ToArray();
        VertexCount = nodes + _breakIds.Count;
    }

    public NodeRect Nodes => _r;
    public int VertexCount { get; }
    /// <summary>Vertex indices, three per triangle, counter-clockwise from above.</summary>
    public int[] Triangles { get; }

    /// <summary>The node a vertex is, or for a point of a line the node on the same side that counts most for it.</summary>
    public int NodeOf(int vertex)
    {
        int w = _r.I1 - _r.I0 + 1, nodes = w * (_r.J1 - _r.J0 + 1);
        if (vertex < nodes) return (_r.J0 + vertex / w) * _g.Nx + _r.I0 + vertex % w;
        var v = _g.Breaks!.Vertices[_breakIds[vertex - nodes] - _g.Breaks.FirstId];
        int best = 0;
        for (int n = 1; n < v.Nodes.Length; n++) if (v.Weights[n] > v.Weights[best]) best = n;
        return v.Nodes[best];
    }

    /// <summary>How far away ground still shades a point, in feet.</summary>
    public const double ShadeReach = 7;

    /// <summary>
    /// How much of the sky the ground around a node hides, from 0 in the open to 1: the soft shade in a hollow and at the foot of a
    /// wall. The slope the node lies on does not count, so an even slope stays bright.
    /// </summary>
    public static float Hidden(float[] z, int nx, int ny, float cell, int node, Vec3 normal)
    {
        int i = node % nx, j = node / nx;
        float here = z[node], gx = -normal.X / normal.Z, gy = -normal.Y / normal.Z, sum = 0;
        for (int d = 0; d < 8; d++)
        {
            float ux = Ways[2 * d], uy = Ways[2 * d + 1], along = gx * ux + gy * uy, most = 0;
            for (int s = 0; s < 3; s++)
            {
                float r = Steps[s];
                int a = i + (int)MathF.Round(r * ux / cell), b = j + (int)MathF.Round(r * uy / cell);
                if ((uint)a >= (uint)nx || (uint)b >= (uint)ny) break;
                float up = (z[b * nx + a] - here) / r - along;
                if (up > most) most = up;
            }
            sum += most / (0.8f + most);
        }
        return sum / 8;
    }
    static readonly float[] Steps = { 1.2f, 3.2f, (float)ShadeReach }, Ways = { 1, 0, 0.7071f, 0.7071f, 0, 1, -0.7071f, 0.7071f, -1, 0, -0.7071f, -0.7071f, 0, -1, 0.7071f, -0.7071f };

    /// <summary>Writes every vertex and normal. <paramref name="scale"/> converts feet to the document's units.</summary>
    public void Write(Span<Vec3> vertices, Span<Vec3> normals, double scale = 1)
    {
        int k = 0;
        for (int j = _r.J0; j <= _r.J1; j++)
        {
            float y = (float)((_g.OriginY + j * _g.Cell) * scale);
            for (int i = _r.I0; i <= _r.I1; i++, k++)
            {
                int n = j * _g.Nx + i;
                vertices[k] = _g.Dx == null ? new((float)((_g.OriginX + i * _g.Cell) * scale), y, (float)(_g.Z[n] * scale))
                    : new((float)((_g.OriginX + i * _g.Cell + _g.Dx[n]) * scale), (float)(y + _g.Dy![n] * scale), (float)(_g.Z[n] * scale));
                normals[k] = NormalAt(_g, i, j);
            }
        }
        foreach (int id in _breakIds)
        {
            var v = _g.Breaks!.Vertices[id - _g.Breaks.FirstId];
            var (px, py) = _g.Breaks.Place(id);
            vertices[k] = new((float)(px * scale), (float)(py * scale), (float)(_g.Breaks.Height(id) * scale));
            float x = 0, y = 0, z = 0;
            for (int n = 0; n < v.Nodes.Length; n++)
            {
                var m = NormalAt(_g, v.Nodes[n] % _g.Nx, v.Nodes[n] / _g.Nx);
                float w = Math.Max(0, v.Weights[n]);
                x += m.X * w; y += m.Y * w; z += m.Z * w;
            }
            normals[k++] = Unit(x, y, z);
        }
    }

    /// <summary>The upward normal at a node, read from the neighbours it is connected to.</summary>
    public static Vec3 NormalAt(Ground g, int i, int j)
    {
        int k = j * g.Nx + i;
        var h = g.Z; var br = g.Breaks;
        bool w = i > 0 && br?.CutX(k - 1) != true, e = i < g.Nx - 1 && br?.CutX(k) != true;
        bool s = j > 0 && br?.CutY(k - g.Nx) != true, n = j < g.Ny - 1 && br?.CutY(k) != true;
        float c = (float)g.Cell;
        float dx = ((e ? h[k + 1] : h[k]) - (w ? h[k - 1] : h[k])) / (c * (e && w ? 2 : 1));
        float dy = ((n ? h[k + g.Nx] : h[k]) - (s ? h[k - g.Nx] : h[k])) / (c * (n && s ? 2 : 1));
        return Unit(-dx, -dy, 1);
    }

    /// <summary>
    /// Hillshade from 0 to 1, lit from the upper left of the plan as on a map, with the relief drawn half again as steep
    /// so that low landform reads.
    /// </summary>
    public static float Shade(Vec3 normal)
    {
        var n = Unit(normal.X * 1.5f, normal.Y * 1.5f, normal.Z);
        return Math.Clamp(-0.45f * n.X + 0.45f * n.Y + 0.77f * n.Z, 0, 1);
    }

    /// <summary>The same light on a wall whose normal looks out over the lower ground, never black.</summary>
    public static float ShadeWall(Vec3 normal)
    {
        var n = Unit(normal.X, normal.Y, normal.Z);
        return Math.Clamp(0.62f + 0.3f * (-0.7f * n.X + 0.7f * n.Y) + 0.2f * Math.Abs(n.Z), 0, 1);
    }

    static Vec3 Unit(float x, float y, float z)
    {
        float m = 1 / MathF.Sqrt(x * x + y * y + z * z);
        return new(x * m, y * m, z * m);
    }
}
