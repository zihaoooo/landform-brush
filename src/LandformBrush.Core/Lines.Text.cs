using System.Text.Json;

namespace LandformBrush.Core;

/// <summary>Lines as text, to be saved with the ground.</summary>
public static class LinesText
{
    sealed record Saved(string Id, double[] Plan, double Level, double RiseX, double RiseY, int Side, SavedPoint[] Points,
        double[]? Course = null, FootPoint[]? Foot = null, double[]? Corners = null, double Radius = 0);
    sealed record SavedPoint(double S, double? Height, double Lean, bool Extra, bool? Sharp = null, bool? Corner = null);

    public static string Write(IEnumerable<LandLine> lines) => JsonSerializer.Serialize(lines.Select(l => new Saved(l.Id,
        Flat(l.Plan.Points)!, l.Level, l.RiseX, l.RiseY, l.Side,
        l.Points.Select(p => new SavedPoint(p.S, p.Height, p.Lean, p.Extra, p.Sharp, p.Corner ? true : null)).ToArray(),
        Flat(l.Course?.Points), l.Feet.Count == 0 ? null : l.Feet.ToArray(), Flat(l.Corners?.Points), l.Corners?.Radius ?? 0)), Short);

    static readonly JsonSerializerOptions Short = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    static double[]? Flat(IEnumerable<(double X, double Y)>? points) => points?.SelectMany(p => new[] { Math.Round(p.X, 5), Math.Round(p.Y, 5) }).ToArray();
    static IEnumerable<(double X, double Y)> Pairs(double[] flat) => flat.Chunk(2).Select(p => (p[0], p[1]));

    public static List<LandLine> Read(string text) => (JsonSerializer.Deserialize<Saved[]>(text) ?? Array.Empty<Saved>()).Select(s =>
        Foot.Topped(new LandLine(s.Id, new Plan(Pairs(s.Plan)))
        {
            Level = s.Level, RiseX = s.RiseX, RiseY = s.RiseY, Side = s.Side,
            Points = s.Points.Select(p => new WallPoint(p.S, p.Height, p.Lean, p.Extra, p.Sharp, p.Corner == true)).ToArray(),
            Course = s.Course == null ? null : new Plan(Pairs(s.Course)), Feet = s.Foot ?? Array.Empty<FootPoint>(),
            Corners = s.Corners == null ? null : new Corners(Pairs(s.Corners).ToArray(), s.Radius, new Plan(Pairs(s.Plan)).Closed),
        })).ToList();
}
