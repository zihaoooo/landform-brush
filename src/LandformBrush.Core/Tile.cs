using System.Numerics;
using System.Runtime.CompilerServices;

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

    /// <summary><see cref="Hidden(float[], int, int, float, int, Vec3)"/> for neighbors along a row, several at a time, with the same results to the last bit.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Hidden(float[] z, int nx, int ny, float cell, int first, ReadOnlySpan<Vec3> normals, Span<float> hidden)
    {
        int w = Vector<float>.Count, n = normals.Length, i0 = first % nx, j = first / nx, most = 0;
        Span<int> across = stackalloc int[24]; Span<int> up = stackalloc int[24];
        for (int d = 0; d < 8; d++)
            for (int s = 0; s < 3; s++)
            {
                int a = (int)MathF.Round(Steps[s] * Ways[2 * d] / cell), b = (int)MathF.Round(Steps[s] * Ways[2 * d + 1] / cell);
                (across[3 * d + s], up[3 * d + s]) = (a, b);
                most = Math.Max(most, Math.Abs(a));
            }
        Span<float> x = stackalloc float[w]; Span<float> y = stackalloc float[w];
        var soft = new Vector<float>(0.8f); var eight = new Vector<float>(8f);
        int k = 0;
        while (k < n)
        {
            if (k + w > n || i0 + k < most || i0 + k + w - 1 + most >= nx)      // near the edge of the site, one at a time
            {
                hidden[k] = Hidden(z, nx, ny, cell, first + k, normals[k]); k++;
                continue;
            }
            for (int m = 0; m < w; m++) { var v = normals[k + m]; x[m] = -v.X / v.Z; y[m] = -v.Y / v.Z; }
            var gx = new Vector<float>(x); var gy = new Vector<float>(y); var here = new Vector<float>(z, first + k); var sum = Vector<float>.Zero;
            for (int d = 0; d < 8; d++)
            {
                var along = gx * Ways[2 * d] + gy * Ways[2 * d + 1]; var rise = Vector<float>.Zero;
                for (int s = 0; s < 3; s++)
                {
                    int b = j + up[3 * d + s];
                    if ((uint)b >= (uint)ny) break;
                    var to = (new Vector<float>(z, b * nx + i0 + k + across[3 * d + s]) - here) / new Vector<float>(Steps[s]) - along;
                    rise = Vector.ConditionalSelect(Vector.GreaterThan(to, rise), to, rise);
                }
                sum += rise / (soft + rise);
            }
            (sum / eight).CopyTo(hidden.Slice(k, w));
            k += w;
        }
    }

    /// <summary>
    /// Writes every vertex and normal, and returns the nodes where one of them is new. <paramref name="scale"/> converts feet to the document's units.
    /// </summary>
    public NodeRect Write(Span<Vec3> vertices, Span<Vec3> normals, double scale = 1)
    {
        int k = 0, i0 = int.MaxValue, i1 = int.MinValue, j0 = int.MaxValue, j1 = int.MinValue;
        var g = _g; var h = g.Z; int nx = g.Nx; var br = g.Breaks; float two = (float)g.Cell * 2;
        for (int j = _r.J0; j <= _r.J1; j++)
        {
            float y = (float)((g.OriginY + j * g.Cell) * scale); bool inside = j > 0 && j < g.Ny - 1;
            for (int i = _r.I0; i <= _r.I1; i++, k++)
            {
                int n = j * nx + i;
                Vec3 v = g.Dx == null ? new((float)((g.OriginX + i * g.Cell) * scale), y, (float)(h[n] * scale))
                    : new((float)((g.OriginX + i * g.Cell + g.Dx[n]) * scale), (float)(y + g.Dy![n] * scale), (float)(h[n] * scale));
                var m = inside && i > 0 && i < nx - 1 && (br == null || !br.CutX(n - 1) && !br.CutX(n) && !br.CutY(n - nx) && !br.CutY(n)) ? Unit(-((h[n + 1] - h[n - 1]) / two), -((h[n + nx] - h[n - nx]) / two), 1) : NormalAt(g, i, j);
                ref var v0 = ref vertices[k]; ref var m0 = ref normals[k];
                if (Same(v, v0) && Same(m, m0)) continue;
                (v0, m0) = (v, m);
                if (i < i0) i0 = i; if (i > i1) i1 = i; if (j < j0) j0 = j; if (j > j1) j1 = j;
            }
        }
        foreach (int id in _breakIds)
        {
            var v = _g.Breaks!.Vertices[id - _g.Breaks.FirstId];
            var (px, py) = _g.Breaks.Place(id);
            var at = new Vec3((float)(px * scale), (float)(py * scale), (float)(_g.Breaks.Height(id) * scale));
            float x = 0, y = 0, z = 0;
            for (int n = 0; n < v.Nodes.Length; n++)
            {
                var m = NormalAt(_g, v.Nodes[n] % _g.Nx, v.Nodes[n] / _g.Nx);
                float w = Math.Max(0, v.Weights[n]);
                x += m.X * w; y += m.Y * w; z += m.Z * w;
            }
            var normal = Unit(x, y, z);
            if (!Same(at, vertices[k]) || !Same(normal, normals[k]))
            {
                (vertices[k], normals[k]) = (at, normal);
                foreach (int n in v.Nodes) { int i = n % _g.Nx, j = n / _g.Nx; i0 = Math.Min(i0, i); i1 = Math.Max(i1, i); j0 = Math.Min(j0, j); j1 = Math.Max(j1, j); }
            }
            k++;
        }
        return new(i0, j0, i1, j1);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool Same(Vec3 a, Vec3 b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z;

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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vec3 Unit(float x, float y, float z)
    {
        float m = 1 / MathF.Sqrt(x * x + y * y + z * z);
        return new(x * m, y * m, z * m);
    }
}
