using System.Drawing;
using LandformBrush.Core;
using Rhino.Display;
using Rhino.Geometry;

namespace LandformBrush.RhinoPlugin;

/// <summary>
/// The colours of the ground: sand where it lies gently, turning to ochre as it steepens, and pale paving on platforms, lit as on a
/// relief map. The tones are a texture and each vertex points into it, because Rhino keeps textured meshes on the graphics card but
/// sends meshes with vertex colours again on every frame.
/// </summary>
static class Relief
{
    const int Tones = 256, Kinds = 64;
    const float Steepest = 0.7f, Paved = 0.93f;     // where the steepest earth and the paving lie in the texture

    static readonly Lazy<DisplayMaterial> _earth = new(() => Ramp("relief", (s, v) =>
    {
        if (v > 0.82) return Mix((104, 101, 96), (255, 253, 248), s);
        double t = Math.Clamp(v / Steepest, 0, 1);
        return Mix(Mix3((78, 72, 58), (84, 60, 44), t), Mix3((250, 244, 230), (238, 208, 174), t), s);
    }));
    static readonly Lazy<DisplayMaterial> _stone = new(() => Ramp("wall", (s, _) => Mix((84, 82, 80), (246, 244, 238), s)));

    static (double R, double G, double B) Mix3((double R, double G, double B) a, (double R, double G, double B) b, double t) => (a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);
    static Eto.Drawing.Color Mix((double, double, double) a, (double, double, double) b, double t) { var (r, g, l) = Mix3(a, b, t); return Eto.Drawing.Color.FromArgb((int)r, (int)g, (int)l); }

    static DisplayMaterial Ramp(string name, Func<double, double, Eto.Drawing.Color> tone)
    {
        using var ramp = new Eto.Drawing.Bitmap(Tones, Kinds, Eto.Drawing.PixelFormat.Format32bppRgba);
        for (int y = 0; y < Kinds; y++) for (int x = 0; x < Tones; x++) ramp.SetPixel(x, y, tone(x / (Tones - 1.0), 1 - y / (Kinds - 1.0)));
        string file = Path.Combine(Path.GetTempPath(), $"landform-brush-{name}-{Environment.ProcessId}.png");
        ramp.Save(file, Eto.Drawing.ImageFormat.Png);
        var m = new DisplayMaterial(Color.White) { IsTwoSided = true };
        m.SetBitmapTexture(file, true);
        return m;
    }

    public static DisplayMaterial Earth => _earth.Value;
    public static DisplayMaterial Stone => _stone.Value;
    public static readonly Color StoneColor = Color.FromArgb(206, 204, 198);
    static float At(float shade) => (0.5f + (Tones - 1) * Math.Clamp(shade, 0, 1)) / Tones;
    public static Point2f WallTone(Vector3f n) => new(At(Tile.ShadeWall(new(n.X, n.Y, n.Z))), 0.5f);

    /// <summary>Where in the texture a point of the ground finds its tone.</summary>
    /// <param name="normal">The way it faces.</param>
    /// <param name="hidden">How much of the sky the ground around it hides, from 0 to 1.</param>
    /// <param name="paved">Whether it is on a platform.</param>
    public static Point2f Tone(Vec3 normal, float hidden = 0, bool paved = false)
    {
        float grade = MathF.Sqrt(Math.Max(0, 1 - normal.Z * normal.Z)) / Math.Max(0.05f, normal.Z);
        return new(At(Tile.Shade(normal) * (1 - 0.62f * hidden)), paved ? Paved : 0.02f + (Steepest - 0.02f) * Math.Clamp((grade - 0.08f) / 0.6f, 0, 1));
    }
}
