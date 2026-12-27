namespace LandformBrush.Core;

/// <summary>
/// The edge of the site: the sides of cells that have ground on one side only. With the heights along it the site can be shown as a
/// solid block, cut clean on every side.
/// </summary>
public sealed class Rim
{
    /// <summary>One side of a cell, with the ground on the left when going from A to B. (OutX, OutY) points away from the site,
    /// and follows the general run of the edge where that goes in small steps from cell to cell.</summary>
    public readonly record struct Side(int A, int B, float OutX, float OutY);

    readonly List<Side>[] _sides;

    public Rim(Ground g)
    {
        _sides = Enumerable.Range(0, g.TileCount).Select(_ => new List<Side>()).ToArray();
        bool Has(int i, int j) => i >= 0 && j >= 0 && i < g.Nx - 1 && j < g.Ny - 1 && !g.IsMissing(j * g.Nx + i);
        for (int t = 0; t < g.TileCount; t++)
        {
            var r = g.TileNodes(t);
            for (int j = r.J0; j < r.J1; j++)
                for (int i = r.I0; i < r.I1; i++)
                {
                    if (!Has(i, j)) continue;
                    int k = j * g.Nx + i;
                    if (!Has(i, j - 1)) _sides[t].Add(new(k, k + 1, 0, -1));
                    if (!Has(i + 1, j)) _sides[t].Add(new(k + 1, k + g.Nx + 1, 1, 0));
                    if (!Has(i, j + 1)) _sides[t].Add(new(k + g.Nx + 1, k + g.Nx, 0, 1));
                    if (!Has(i - 1, j)) _sides[t].Add(new(k + g.Nx, k, -1, 0));
                }
        }
        // Along a slanted or curved edge the sides turn back and forth. They take the mean direction of their neighbours, and a true corner,
        // with one turn in sight, stays sharp.
        const int Sight = 8;
        var from = new Dictionary<int, Side>(); var to = new Dictionary<int, Side>();
        foreach (var s in _sides.SelectMany(l => l)) { from[s.A] = s; to[s.B] = s; }
        foreach (var list in _sides)
            for (int n = 0; n < list.Count; n++)
            {
                var s = list[n]; float x = s.OutX, y = s.OutY; int turns = 0;
                foreach (bool ahead in new[] { true, false })
                {
                    var at = s;
                    for (int k = 0; k < Sight && (ahead ? from.TryGetValue(at.B, out var next) : to.TryGetValue(at.A, out next)); k++)
                    {
                        if (next.OutX != at.OutX || next.OutY != at.OutY) turns++;
                        x += next.OutX; y += next.OutY; at = next;
                    }
                }
                float size = MathF.Sqrt(x * x + y * y);
                if (turns > 1 && size > 1e-3f) list[n] = s with { OutX = x / size, OutY = y / size };
            }
    }

    public IReadOnlyList<Side> Of(int tile) => _sides[tile];
}
