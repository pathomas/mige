using System.Text;
using Mige.Codecs.Dng.Develop;
using Mige.Core;

namespace Mige.Tests.Develop.Post;

/// <summary>Synthetic images and settings for the post step tests. Channel values are bytes.</summary>
internal static class TestImages
{
    public static DecodedImage Solid(int w, int h, byte r, byte g, byte b) =>
        Create(w, h, (_, _) => (r, g, b));

    /// <summary>A w x 1 grey ramp from 0 to 255.</summary>
    public static DecodedImage Ramp(int w) =>
        Create(w, 1, (x, _) => Grey(w == 1 ? 0 : 255.0 * x / (w - 1)));

    /// <summary>Grey squares of <paramref name="cell"/> pixels; the top left one is <paramref name="lo"/>.</summary>
    public static DecodedImage Checker(int w, int h, int cell, byte lo, byte hi) =>
        Create(w, h, (x, y) => Grey((x / cell + y / cell) % 2 == 0 ? lo : hi));

    /// <summary>Gaussian grey noise, the same for the same seed.</summary>
    public static DecodedImage Noise(int w, int h, double mean, double sd, int seed)
    {
        var random = new Random(seed);
        // Box-Muller; Create visits the pixels in row order.
        return Create(w, h, (_, _) => Grey(mean + sd * Math.Sqrt(-2 * Math.Log(1 - random.NextDouble()))
            * Math.Cos(2 * Math.PI * random.NextDouble())));
    }

    /// <summary>Uniform noise, independent in each channel, the same for the same seed.</summary>
    public static DecodedImage ColourNoise(int w, int h, int seed)
    {
        var random = new Random(seed);
        // Create visits the pixels in row order.
        return Create(w, h, (_, _) => ((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
    }

    /// <summary>The 16-bit image of an 8-bit one: each byte times 257, which is the same value in 0..1.</summary>
    public static DecodedImage Widen(DecodedImage image) =>
        new(image.Width, image.Height, [.. image.Pixels.Select(v => (ushort)(v * 257))]);

    /// <summary>256x256 with every 16-bit code once in each channel, in different orders.</summary>
    public static DecodedImage AllCodes16()
    {
        var pixels = new ushort[65536 * 3];
        for (int n = 0; n < 65536; n++)
        {
            pixels[3 * n] = (ushort)n;
            pixels[3 * n + 1] = (ushort)(n * 40503 + 21845);
            pixels[3 * n + 2] = (ushort)(n * 30011 + 43690);
        }

        return new DecodedImage(256, 256, pixels);
    }

    /// <summary>The settings of a one-Description packet with these <c>crs:</c> attributes.</summary>
    public static DevelopSettings Settings(string crsAttributes) => DevelopSettings.Parse(Encoding.UTF8.GetBytes($"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {crsAttributes}/>
        </rdf:RDF></x:xmpmeta>
        """));

    private static (byte, byte, byte) Grey(double value)
    {
        byte v = (byte)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);
        return (v, v, v);
    }

    private static DecodedImage Create(int w, int h, Func<int, int, (byte R, byte G, byte B)> pixel)
    {
        var pixels = new byte[w * h * 3];
        for (int y = 0, i = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++, i += 3) (pixels[i], pixels[i + 1], pixels[i + 2]) = pixel(x, y);
        }

        return new DecodedImage(w, h, pixels);
    }
}
