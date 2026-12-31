namespace LandformBrush.Core;

/// <summary>How steep the ground is, as rise over run: 0.5 is 1:2, or 50%.</summary>
public static class Slopes
{
    /// <summary>
    /// The steepest slope loose soil is taken to hold, 1:1.5 or about 34 degrees. It is what OSHA allows for temporary excavations in its weakest
    /// class of soil (29 CFR 1926, Subpart P, Appendix B, Type C). Real soil varies with its grain, moisture and compaction, so the user can change it.
    /// </summary>
    public const double LooseSoil = 1 / 1.5;

    /// <summary>A ratio this much over a limit still counts as the limit, so a slope made at exactly 1:3 has one color and not two.</summary>
    public const double Slack = 1.02;

    static readonly double[] Steps = { 1 / 20.0, 1 / 12.0, 1 / 4.0, 1 / 3.0, 1 / 2.0 };

    /// <summary>The upper ends of the bands the ground is colored in, gentlest first. The last is the limit of loose soil.</summary>
    public static double[] Bands(double looseSoil) => Steps.Where(s => s * Slack < looseSoil).Append(looseSoil).ToArray();

    /// <summary>The band a slope falls in. One past the last is steeper than loose soil holds.</summary>
    public static int Band(double grade, double[] bands)
    {
        int k = 0;
        while (k < bands.Length && grade > bands[k] * Slack) k++;
        return k;
    }

    public static float Of(Vec3 normal) => MathF.Sqrt(normal.X * normal.X + normal.Y * normal.Y) / Math.Max(1e-4f, normal.Z);

    /// <summary>The steepest earth within a circle. Platforms, walls and what lies off the site do not count.</summary>
    public static double Steepest(Ground g, double x, double y, double radius)
    {
        double c = g.Cell;
        int i0 = Math.Max(0, (int)Math.Ceiling((x - radius - g.OriginX) / c)), i1 = Math.Min(g.Nx - 1, (int)Math.Floor((x + radius - g.OriginX) / c));
        int j0 = Math.Max(0, (int)Math.Ceiling((y - radius - g.OriginY) / c)), j1 = Math.Min(g.Ny - 1, (int)Math.Floor((y + radius - g.OriginY) / c));
        int step = Math.Max(1, (int)(2 * radius / c / 128));        // a wide brush is sampled, to cost no more than a small one
        double most = 0;
        for (int j = j0; j <= j1; j += step)
            for (int i = i0; i <= i1; i += step)
            {
                double px = g.OriginX + i * c, py = g.OriginY + j * c;
                if ((px - x) * (px - x) + (py - y) * (py - y) > radius * radius || g.Hard?[j * g.Nx + i] == true || !g.OnSite(px, py)) continue;
                most = Math.Max(most, Of(Tile.NormalAt(g, i, j)));
            }
        return most;
    }

    /// <summary>A slope as people write it: "8.33" or "8.33%" in percent, "1:12" or "1/12" as a ratio, with a minus sign in front to turn it around.</summary>
    public static double? Read(string text)
    {
        text = text.Trim().TrimEnd('%').Replace(',', '.');
        var parts = text.Split(':', '/');
        static double? Number(string s) => double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : null;
        if (parts.Length == 1) return Number(text) / 100;
        return parts.Length == 2 && Number(parts[0]) is { } rise && Number(parts[1]) is > 0 and var run ? rise / run : null;
    }

    /// <summary>A slope in words: "flat", "1:3" or, where a ratio says little, "nearly vertical".</summary>
    public static string Say(double grade) => grade < 0.005 ? "flat" : grade > 5 ? "nearly vertical" : FormattableString.Invariant($"1:{1 / grade:0.#}");
}
