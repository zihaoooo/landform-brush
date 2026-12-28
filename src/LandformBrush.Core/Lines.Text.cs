using System.Text.Json;

namespace LandformBrush.Core;

/// <summary>Lines as text, to be saved with the ground.</summary>
public static class LinesText
{
    sealed record Saved(string Id, double[] Plan, double Level, double RiseX, double RiseY, int Side, SavedPoint[] Points, double[]? Feet = null);
    sealed record SavedPoint(double S, double? Height, double Lean, bool Extra);

    public static string Write(IEnumerable<LandLine> lines) => JsonSerializer.Serialize(lines.Select(l => new Saved(l.Id,
        l.Plan.Points.SelectMany(p => new[] { Math.Round(p.X, 5), Math.Round(p.Y, 5) }).ToArray(), l.Level, l.RiseX, l.RiseY, l.Side,
        l.Points.Select(p => new SavedPoint(p.S, p.Height, p.Lean, p.Extra)).ToArray(), l.Feet.Count == 0 ? null : l.Feet.ToArray())));

    public static List<LandLine> Read(string text) => (JsonSerializer.Deserialize<Saved[]>(text) ?? Array.Empty<Saved>()).Select(s =>
        new LandLine(s.Id, new Plan(s.Plan.Chunk(2).Select(p => (p[0], p[1]))))
        {
            Level = s.Level, RiseX = s.RiseX, RiseY = s.RiseY, Side = s.Side,
            Points = s.Points.Select(p => new WallPoint(p.S, p.Height, p.Lean, p.Extra)).ToArray(), Feet = s.Feet ?? Array.Empty<double>(),
        }).ToList();
}
