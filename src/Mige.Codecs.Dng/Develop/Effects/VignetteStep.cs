using System.Runtime.CompilerServices;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop.Effects;

/// <summary>
/// Camera Raw's post-crop vignette: darkens or lightens towards the edges of the image as given, so after
/// the crop. The styles are highlight priority (1), colour priority (2) and paint overlay (3). Not yet
/// fitted to Camera Raw.
/// </summary>
public sealed class VignetteStep : IPostRenderStep
{
    private const int HighlightPriority = 1, ColourPriority = 2, PaintOverlay = 3;
    private const string Label = "post-crop vignette";

    // The linear value of each sRGB code; the 16-bit table is built by the first 16-bit image that needs it.
    private static readonly float[] LinearOfByte = LinearTable<byte, Sample8>();
    private static readonly Lazy<float[]> LinearOfUInt16 = new(LinearTable<ushort, Sample16>);

    private readonly double _amount, _roundness, _highlightContrast;
    private readonly int _style;
    private readonly double _stops, _start, _width, _power, _knee, _paintStrength;

    private VignetteStep(double amount, double midpoint, double roundness, double feather, int style,
        double highlightContrast, DevelopTuning tuning)
    {
        (_amount, _roundness, _style, _highlightContrast) = (amount, roundness, style, highlightContrast);
        _stops = tuning["Effects.VignetteStops"];
        _start = tuning["Effects.VignetteMidpointBase"] + tuning["Effects.VignetteMidpointGain"] * midpoint;
        _width = tuning["Effects.VignetteFeatherMin"] + tuning["Effects.VignetteFeatherWidth"] * feather;
        _power = roundness < 0 ? 2 - roundness * tuning["Effects.VignetteRectPower"] : 2;
        _knee = tuning["Effects.VignetteHighlightKnee"];
        _paintStrength = tuning["Effects.VignettePaintStrength"];
    }

    /// <summary>The settings that only shape the vignette; the step applies them.</summary>
    public static IReadOnlyList<string> ModifierNames { get; } =
    [
        "PostCropVignetteMidpoint", "PostCropVignetteFeather", "PostCropVignetteRoundness",
        "PostCropVignetteStyle", "PostCropVignetteHighlightContrast",
    ];

    public string Name => Label;

    /// <summary>
    /// The step for <paramref name="s"/>, or null when there is nothing to do: <c>PostCropVignetteAmount</c>
    /// is absent or 0; or, with a note, it is not a number or the style is not 1, 2 or 3.
    /// </summary>
    /// <param name="notes">
    /// Receives a message for a value that was clamped or replaced by its default, or why there is no step.
    /// </param>
    public static VignetteStep? TryCreate(DevelopSettings s, DevelopTuning tuning, List<string> notes)
    {
        if (!PostPixels.TryReadSlider(s, "PostCropVignetteAmount", -100, 100, out double amount, notes))
        {
            if (s.GetString("PostCropVignetteAmount") is { } text)
            {
                notes.Add($"post-crop vignette not applied: PostCropVignetteAmount '{text}' is not a number");
            }

            return null;
        }

        if (amount == 0) return null;

        int style = HighlightPriority;
        if (s.GetString("PostCropVignetteStyle") is { } styleText)
        {
            if (!s.TryGetDouble("PostCropVignetteStyle", out double value)
                || value is not (HighlightPriority or ColourPriority or PaintOverlay))
            {
                notes.Add($"post-crop vignette not applied: unknown style {styleText}");
                return null;
            }

            style = (int)value;
        }

        double midpoint = PostPixels.ReadModifier(s, Label, "PostCropVignetteMidpoint", 50, 0, 100, notes);
        double roundness = PostPixels.ReadModifier(s, Label, "PostCropVignetteRoundness", 0, -100, 100, notes);
        double feather = PostPixels.ReadModifier(s, Label, "PostCropVignetteFeather", 50, 0, 100, notes);
        double highlightContrast = PostPixels.ReadModifier(s, Label, "PostCropVignetteHighlightContrast", 0, 0, 100, notes);

        return new VignetteStep(amount / 100, midpoint / 100, roundness / 100, feather / 100, style,
            highlightContrast / 100, tuning);
    }

    public DecodedImage Apply(DecodedImage image, Action<string> note)
    {
        image.Validate();
        // Paint overlay works on the encoded values and needs no table.
        return image.BitDepth == 16
            ? Shaded<ushort, Sample16>(image.Pixels16, image.Width, image.Height, _style == PaintOverlay ? [] : LinearOfUInt16.Value)
            : Shaded<byte, Sample8>(image.Pixels, image.Width, image.Height, LinearOfByte);
    }

    private DecodedImage Shaded<T, S>(T[] source, int width, int height, float[] linearOfCode)
        where T : unmanaged where S : struct, ISample<T>
    {
        T[] pixels = [.. source];

        // Positive roundness blends the ellipse of the frame towards a circle.
        double round = Math.Max(_roundness, 0), longEdge = Math.Max(width, height);
        double scaleX = 1 + round * (width / longEdge - 1), scaleY = 1 + round * (height / longEdge - 1);

        // The column term is the same on every row, so it is worked out once.
        var up = new double[width];
        for (int x = 0; x < width; x++) up[x] = Math.Pow(Math.Abs((x + 0.5 - width / 2.0) / (width / 2.0) * scaleX), _power);

        Parallel.For(0, height, row =>
        {
            double v = Math.Abs((row + 0.5 - height / 2.0) / (height / 2.0) * scaleY);
            double vp = Math.Pow(v, _power);
            for (int x = 0, i = row * width * 3; x < width; x++, i += 3)
            {
                double mask = SmoothStep(_start, _start + _width, Math.Pow(up[x] + vp, 1 / _power));
                if (mask > 0) Shade<T, S>(pixels.AsSpan(i, 3), mask, linearOfCode);
            }
        });
        return S.Image(width, height, pixels);
    }

    private void Shade<T, S>(Span<T> pixel, double mask, float[] linearOfCode)
        where T : unmanaged where S : struct, ISample<T>
    {
        if (_style == PaintOverlay)
        {
            double target = _amount < 0 ? 0 : 1;
            double opacity = Math.Abs(_amount) * mask * _paintStrength;
            for (int c = 0; c < 3; c++)
            {
                double value = S.ToUnitDouble(pixel[c]);
                pixel[c] = S.FromUnit(value + (target - value) * opacity);
            }

            return;
        }

        double gain = Math.Pow(2, _stops * _amount * mask);
        double r = linearOfCode[S.ToCode(pixel[0])], g = linearOfCode[S.ToCode(pixel[1])], b = linearOfCode[S.ToCode(pixel[2])];
        if (_style == HighlightPriority)
        {
            double luminance = PostPixels.LumaRed * r + PostPixels.LumaGreen * g + PostPixels.LumaBlue * b;
            gain += (1 - gain) * _highlightContrast * SmoothStep(_knee, 1, luminance);
        }

        r *= gain;
        g *= gain;
        b *= gain;
        if (_style == ColourPriority)
        {
            // Scaled back as one, so that hue and saturation stay.
            double max = Math.Max(r, Math.Max(g, b));
            if (max > 1) (r, g, b) = (r / max, g / max, b / max);
        }

        pixel[0] = Encode<T, S>(r);
        pixel[1] = Encode<T, S>(g);
        pixel[2] = Encode<T, S>(b);
    }

    private static float[] LinearTable<T, S>() where T : unmanaged where S : struct, ISample<T> =>
        [.. Enumerable.Range(0, S.Max + 1).Select(v => PostPixels.Linear(S.ToUnit(S.FromCode(v))))];

    // 8 bits by the threshold table, 16 by the curve itself. The JIT compiles only the branch of its T.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T Encode<T, S>(double linear) where T : unmanaged where S : struct, ISample<T> =>
        typeof(T) == typeof(byte)
            ? S.FromCode(Encode(linear))
            : S.FromUnit(PostPixels.Gamma((float)Math.Clamp(linear, 0, 1)));

    // Linear to an sRGB byte from EncodeThresholds, which gives the bits of EncodeDirect without its powers: the
    // byte at the start of the float's bucket, then up past the thresholds (rarely more than one) before it.
    internal static byte Encode(double linear)
    {
        float f = (float)Math.Clamp(linear, 0, 1);
        if (!(f > 0)) return 0; // 0, -0 and NaN
        if (EncodeThresholds is not { } thresholds) return EncodeDirect(f);
        int k = BucketStart[BitConverter.SingleToInt32Bits(f) >> BucketShift];
        while (k < thresholds.Length && f >= thresholds[k]) k++;
        return (byte)k;
    }

    // Floats in 0..1 grouped by their bits above this shift.
    private const int BucketShift = 16;

    internal static byte EncodeDirect(double linear) => ToByte(PostPixels.Gamma((float)Math.Clamp(linear, 0, 1)));

    /// <summary>
    /// Element k - 1 is the least float in 0..1 that <see cref="EncodeDirect"/> takes to byte k, for k = 1..255.
    /// EncodeDirect does not decrease as the float grows (checked over every float in 0..1 on one machine), so
    /// the byte of f is the number of elements at or below it. Null when the table fails
    /// <see cref="PassesCheck"/> on this machine; <see cref="Encode"/> then uses EncodeDirect. The check covers
    /// each boundary and the 64 floats on each side of it, not a decrease in EncodeDirect further from a boundary.
    /// </summary>
    internal static float[]? EncodeThresholds { get; } = BuildThresholds();

    // The byte of the first float of each bucket, the number of thresholds at or below it.
    private static readonly byte[] BucketStart = BuildBuckets();

    private static byte[] BuildBuckets()
    {
        if (EncodeThresholds is not { } thresholds) return [];
        var starts = new byte[(BitConverter.SingleToInt32Bits(1f) >> BucketShift) + 1];
        for (int b = 0, k = 0; b < starts.Length; b++)
        {
            float first = BitConverter.Int32BitsToSingle(b << BucketShift);
            while (k < thresholds.Length && thresholds[k] <= first) k++;
            starts[b] = (byte)k;
        }

        return starts;
    }

    private static float[]? BuildThresholds()
    {
        var thresholds = new float[255];
        int one = BitConverter.SingleToInt32Bits(1f);
        for (int k = 1; k <= 255; k++)
        {
            // Floats in 0..1 are ordered as their bits.
            int lo = 0, hi = one;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (EncodeDirect(BitConverter.Int32BitsToSingle(mid)) >= k) hi = mid;
                else lo = mid + 1;
            }

            thresholds[k - 1] = BitConverter.Int32BitsToSingle(lo);
        }

        return PassesCheck(thresholds) ? thresholds : null;
    }

    // The floats this many ulps to each side of a threshold are checked: where rounding noise could flip a byte.
    private const int CheckWindow = 64;

    // Around element k - 1, EncodeDirect gives k - 1 below it and k from it upwards, within 0..1.
    internal static bool PassesCheck(float[] thresholds)
    {
        int one = BitConverter.SingleToInt32Bits(1f);
        for (int k = 1; k <= 255; k++)
        {
            int t = BitConverter.SingleToInt32Bits(thresholds[k - 1]);
            for (int bits = Math.Max(t - CheckWindow, 0), last = Math.Min(t + CheckWindow, one); bits <= last; bits++)
            {
                if (EncodeDirect(BitConverter.Int32BitsToSingle(bits)) != (bits < t ? k - 1 : k)) return false;
            }
        }

        return true;
    }

    private static byte ToByte(double value) =>
        (byte)Math.Round(Math.Clamp(value, 0, 1) * 255, MidpointRounding.AwayFromZero);

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
