using System.Buffers.Binary;
using System.Drawing;
using System.IO.Compression;
using System.Text;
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
    // Across the texture lies the light. Up its lower half lies the slope of earth, up its upper half the slope of platforms.
    const int Tones = 256, Kinds = 128, Fine = 2048;
    const float Edge = 0.002f, Half = 0.494f;       // the two halves stay clear of each other

    // The slope is spread so that gentle ones, where the bands lie close together, get the most room.
    static float Place(float grade, bool paved) => (paved ? 0.5f : 0) + Edge + Half * MathF.Sqrt(grade / (1 + grade));
    static (double Grade, bool Paved) SlopeAt(double v)
    {
        bool paved = v >= 0.5;
        double q = Math.Clamp((v - (paved ? 0.5 : 0) - Edge) / Half, 0, 0.9999);
        return (q * q / (1 - q * q), paved);
    }

    static readonly Lazy<DisplayMaterial> _earth = new(() => Ramp("relief", Tones, Kinds, (s, v) =>
    {
        var (grade, paved) = SlopeAt(v);
        if (paved) return Mix((104, 101, 96), (255, 253, 248), s);
        double t = (0.02 + 0.68 * Math.Clamp((grade - 0.08) / 0.6, 0, 1)) / 0.7;
        return Mix(Mix((78, 72, 58), (84, 60, 44), t), Mix((250, 244, 230), (238, 208, 174), t), s);
    }));
    static readonly Lazy<DisplayMaterial> _stone = new(() => Ramp("wall", Tones, 4, (s, _) => Mix((84, 82, 80), (246, 244, 238), s)));

    static (double R, double G, double B) Mix((double R, double G, double B) a, (double R, double G, double B) b, double t) => (a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);

    static DisplayMaterial Ramp(string name, int wide, int high, Func<double, double, (double R, double G, double B)> tone)
    {
        // The picture is written byte by byte: setting its pixels through a bitmap takes seconds.
        var pixels = new byte[high * (1 + 3 * wide)]; int at = 0;
        for (int y = 0; y < high; y++)
        {
            pixels[at++] = 0;                       // every row of a PNG begins with its filter: none
            for (int x = 0; x < wide; x++)
            {
                var (r, g, b) = tone(x / (wide - 1.0), 1 - (y + 0.5) / high);
                pixels[at++] = (byte)r; pixels[at++] = (byte)g; pixels[at++] = (byte)b;
            }
        }
        string file = Path.Combine(Path.GetTempPath(), $"landform-brush-{name}-{Environment.ProcessId}.png");
        File.WriteAllBytes(file, Png(wide, high, pixels));
        _files.Add(file);
        var m = new DisplayMaterial(Color.White) { IsTwoSided = true };
        m.SetBitmapTexture(file, true);
        return m;
    }

    /// <summary>A PNG file from rows of red, green and blue bytes, each row with a zero in front.</summary>
    static byte[] Png(int wide, int high, byte[] rows)
    {
        using var file = new MemoryStream();
        file.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, wide); BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), high);
        head[8] = 8; head[9] = 2;                   // 8 bits each for red, green and blue
        Chunk("IHDR", head);
        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.Fastest, true)) zip.Write(rows);
        Chunk("IDAT", packed.ToArray());
        Chunk("IEND", Array.Empty<byte>());
        return file.ToArray();

        void Chunk(string kind, byte[] data)
        {
            var part = Encoding.ASCII.GetBytes(kind).Concat(data).ToArray();
            uint crc = uint.MaxValue;
            foreach (byte b in part) { crc ^= b; for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1; }
            var number = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, data.Length); file.Write(number);
            file.Write(part);
            BinaryPrimitives.WriteUInt32BigEndian(number, ~crc); file.Write(number);
        }
    }

    // Rhino reads the textures from files, which go when it closes.
    static readonly List<string> _files = new();
    public static void Clean() { foreach (string f in _files) try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    /// <summary>The colors of the bands of <see cref="Slopes.Bands"/>, gentlest first, then the one for ground too steep for loose soil.</summary>
    static readonly (double R, double G, double B)[] Bands = { (222, 233, 214), (184, 212, 186), (244, 234, 184), (238, 208, 138), (222, 164, 94), (190, 118, 66) };
    static readonly (double R, double G, double B) TooSteep = (196, 30, 44);
    /// <summary>The color of a band, the same in the legend and on the ground. The band just under the limit is always the darkest.</summary>
    public static Color BandColor(int band, int count)
    {
        var (r, g, b) = band >= count ? TooSteep : band == count - 1 ? Bands[^1] : Bands[band];
        return Color.FromArgb((int)r, (int)g, (int)b);
    }

    static readonly Dictionary<double, DisplayMaterial> _slopes = new();
    /// <summary>The ground colored by its slope, with a limit for loose soil as rise over run.</summary>
    public static DisplayMaterial SlopeColors(double looseSoil)
    {
        if (_slopes.TryGetValue(looseSoil, out var made)) return made;
        var bands = Slopes.Bands(looseSoil);
        return _slopes[looseSoil] = Ramp(FormattableString.Invariant($"slope-{1000 * looseSoil:0}"), 32, Fine, (s, v) =>
        {
            var c = BandColor(Slopes.Band(SlopeAt(v).Grade, bands), bands.Length);
            return Mix((c.R * 0.45, c.G * 0.45, c.B * 0.45), (c.R, c.G, c.B), Math.Min(1, 1.15 * s));
        });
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
        return new(At(Tile.Shade(normal) * (1 - 0.62f * hidden)), Place(Slopes.Of(normal), paved));
    }
}
