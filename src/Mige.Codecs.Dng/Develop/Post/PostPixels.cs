using System.Globalization;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop.Post;

/// <summary>
/// What the post-render effect steps share: float planes of an RGB24 image (interleaved RGB in 0..1,
/// gamma-encoded), Rec.709 luma, the sRGB curve, size scaling and slider reading.
/// </summary>
public static class PostPixels
{
    // Rec.709 luminance weights.
    internal const float LumaRed = 0.2126f, LumaGreen = 0.7152f, LumaBlue = 0.0722f;

    // The long edge, in pixels, that a nominal radius refers to.
    internal const double NominalLongEdge = 6000;

    public static float[] ToGamma(DecodedImage image)
    {
        image.Validate();
        int stride = image.Width * 3;
        byte[] pixels = image.Pixels;
        var rgb = GC.AllocateUninitializedArray<float>(pixels.Length);
        Parallel.For(0, image.Height, row =>
        {
            for (int i = row * stride, end = i + stride; i < end; i++) rgb[i] = pixels[i] / 255f;
        });
        return rgb;
    }

    /// <summary>Clamps to 0..1 and rounds to bytes, half away from zero (NaN gives 0).</summary>
    public static DecodedImage FromGamma(float[] rgb, int width, int height)
    {
        Plane.CheckLength(rgb.Length, width * 3, height, nameof(rgb));
        var pixels = GC.AllocateUninitializedArray<byte>(rgb.Length);
        int stride = width * 3;
        Parallel.For(0, height, row =>
        {
            for (int i = row * stride, end = i + stride; i < end; i++) pixels[i] = ToByte(rgb[i]);
        });
        return new DecodedImage(width, height, pixels);
    }

    // Math.Round(Math.Clamp(v, 0, 1) * 255.0, MidpointRounding.AwayFromZero) as a byte, without the calls, which
    // a Debug build does not inline: v * 255.0 is exact in double, so adding 0.5 and truncating rounds the same.
    // Checked against that expression for every one of the 2^32 float values.
    internal static byte ToByte(float v)
    {
        float clamped = v < 0f ? 0f : v > 1f ? 1f : v; // NaN stays NaN, and the conversion makes it 0
        return (byte)(int)(clamped * 255.0 + 0.5);
    }

    /// <summary>
    /// The Rec.709 luma plane of an image: <see cref="Luma(float[], int, int)"/> of <see cref="ToGamma"/>, to the
    /// bit, without the float RGB copy.
    /// </summary>
    public static float[] Luma(DecodedImage image)
    {
        image.Validate();
        int width = image.Width;
        byte[] p = image.Pixels;
        var luma = GC.AllocateUninitializedArray<float>(width * image.Height);
        Parallel.For(0, image.Height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                luma[n] = LumaRed * (p[3 * n] / 255f) + LumaGreen * (p[3 * n + 1] / 255f) + LumaBlue * (p[3 * n + 2] / 255f);
            }
        });
        return luma;
    }

    /// <summary>
    /// The image with each pixel's luma change added to its three channels: <see cref="FromGamma"/> of
    /// <see cref="AddLuma(float[], float[], int)"/> on <see cref="ToGamma"/>, to the bit, without the float RGB copy.
    /// </summary>
    public static DecodedImage WithLuma(DecodedImage image, float[] deltaY)
    {
        image.Validate();
        int width = image.Width, height = image.Height;
        Plane.CheckLength(deltaY.Length, width, height, nameof(deltaY));
        byte[] source = image.Pixels;
        var pixels = GC.AllocateUninitializedArray<byte>(source.Length);
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                float d = deltaY[n];
                pixels[3 * n] = ToByte(source[3 * n] / 255f + d);
                pixels[3 * n + 1] = ToByte(source[3 * n + 1] / 255f + d);
                pixels[3 * n + 2] = ToByte(source[3 * n + 2] / 255f + d);
            }
        });
        return new DecodedImage(width, height, pixels);
    }

    /// <summary>The Rec.709 luma plane of gamma-encoded values.</summary>
    public static float[] Luma(float[] rgb, int width, int height)
    {
        Plane.CheckLength(rgb.Length, width * 3, height, nameof(rgb));
        var luma = GC.AllocateUninitializedArray<float>(width * height);
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                luma[n] = LumaRed * rgb[3 * n] + LumaGreen * rgb[3 * n + 1] + LumaBlue * rgb[3 * n + 2];
            }
        });
        return luma;
    }

    /// <summary>
    /// Adds each pixel's luma change to its three channels, in place. Nothing is clamped here;
    /// <see cref="FromGamma"/> does that.
    /// </summary>
    public static void AddLuma(float[] rgb, float[] deltaY, int width)
    {
        if (rgb.Length != 3L * deltaY.Length)
        {
            throw new ArgumentException($"length {deltaY.Length} does not match {rgb.Length} RGB values", nameof(deltaY));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        if (deltaY.Length % width != 0)
        {
            throw new ArgumentException($"length {deltaY.Length} is not a whole number of rows of {width}", nameof(deltaY));
        }

        Parallel.For(0, deltaY.Length / width, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                float d = deltaY[n];
                rgb[3 * n] += d;
                rgb[3 * n + 1] += d;
                rgb[3 * n + 2] += d;
            }
        });
    }

    /// <summary>sRGB-encoded to linear; dngSharp's <c>Stage3Renderer.SrgbLinear</c>.</summary>
    public static float Linear(float gamma) =>
        (float)(gamma <= 0.04045 ? gamma / 12.92 : Math.Pow((gamma + 0.055) / 1.055, 2.4));

    /// <summary>Linear to sRGB-encoded; dngSharp's <c>Stage3Renderer.SrgbGamma</c>.</summary>
    public static float Gamma(float linear) =>
        (float)(linear <= 0.0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1.0 / 2.4) - 0.055);

    /// <summary>
    /// A radius given for a 6000 pixel long edge, scaled to this image: at least 1 and at most half
    /// the short edge (1 when that is less than 1).
    /// </summary>
    public static int ScaledRadius(double nominalAt6000, int width, int height)
    {
        double scaled = Math.Round(nominalAt6000 * Math.Max(width, height) / NominalLongEdge,
            MidpointRounding.AwayFromZero);
        return (int)Math.Clamp(scaled, 1, Math.Max(1, Math.Min(width, height) / 2));
    }

    /// <summary>
    /// Reads a numeric slider, clamped to Camera Raw's range for it with a note when it was outside.
    /// False when the setting is absent or not a finite number.
    /// </summary>
    public static bool TryReadSlider(DevelopSettings s, string name, double min, double max, out double value,
        List<string> notes)
    {
        if (!s.TryGetDouble(name, out double raw))
        {
            value = 0;
            return false;
        }

        value = Math.Clamp(raw, min, max);
        if (value != raw)
        {
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"{name} {raw} clamped to {value}"));
        }

        return true;
    }

    /// <summary>
    /// A setting that shapes a step's effect: <see cref="TryReadSlider"/>, and <paramref name="fallback"/> when
    /// it is absent or, with a note that names <paramref name="step"/>, not a number.
    /// </summary>
    internal static double ReadModifier(DevelopSettings s, string step, string name, double fallback, double min,
        double max, List<string> notes)
    {
        if (TryReadSlider(s, name, min, max, out double value, notes)) return value;
        if (s.GetString(name) is { } text)
        {
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"{step}: {name} '{text}' is not a number; using {fallback}"));
        }

        return fallback;
    }
}
