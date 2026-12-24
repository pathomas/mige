using System.Globalization;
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

    // sRGB byte to linear.
    private static readonly float[] LinearOfByte = [.. Enumerable.Range(0, 256).Select(v => PostPixels.Linear(v / 255f))];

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

    public string Name => "post-crop vignette";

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

        double midpoint = Modifier(s, "PostCropVignetteMidpoint", 50, 0, 100, notes);
        double roundness = Modifier(s, "PostCropVignetteRoundness", 0, -100, 100, notes);
        double feather = Modifier(s, "PostCropVignetteFeather", 50, 0, 100, notes);
        double highlightContrast = Modifier(s, "PostCropVignetteHighlightContrast", 0, 0, 100, notes);

        return new VignetteStep(amount / 100, midpoint / 100, roundness / 100, feather / 100, style,
            highlightContrast / 100, tuning);
    }

    private static double Modifier(DevelopSettings s, string name, double fallback, double min, double max,
        List<string> notes)
    {
        if (PostPixels.TryReadSlider(s, name, min, max, out double value, notes)) return value;
        if (s.GetString(name) is { } text)
        {
            notes.Add(string.Create(CultureInfo.InvariantCulture,
                $"post-crop vignette: {name} '{text}' is not a number; using {fallback}"));
        }

        return fallback;
    }

    public DecodedImage Apply(DecodedImage image, Action<string> note)
    {
        image.Validate();
        int width = image.Width, height = image.Height;
        byte[] pixels = [.. image.Pixels];

        // Positive roundness blends the ellipse of the frame towards a circle.
        double round = Math.Max(_roundness, 0), longEdge = Math.Max(width, height);
        double scaleX = 1 + round * (width / longEdge - 1), scaleY = 1 + round * (height / longEdge - 1);

        Parallel.For(0, height, row =>
        {
            double v = Math.Abs((row + 0.5 - height / 2.0) / (height / 2.0) * scaleY);
            double vp = Math.Pow(v, _power);
            for (int x = 0, i = row * width * 3; x < width; x++, i += 3)
            {
                double u = Math.Abs((x + 0.5 - width / 2.0) / (width / 2.0) * scaleX);
                double mask = SmoothStep(_start, _start + _width, Math.Pow(Math.Pow(u, _power) + vp, 1 / _power));
                if (mask > 0) Shade(pixels.AsSpan(i, 3), mask);
            }
        });
        return new DecodedImage(width, height, pixels);
    }

    private void Shade(Span<byte> pixel, double mask)
    {
        if (_style == PaintOverlay)
        {
            double target = _amount < 0 ? 0 : 1;
            double opacity = Math.Abs(_amount) * mask * _paintStrength;
            for (int c = 0; c < 3; c++)
            {
                double value = pixel[c] / 255.0;
                pixel[c] = ToByte(value + (target - value) * opacity);
            }

            return;
        }

        double gain = Math.Pow(2, _stops * _amount * mask);
        double r = LinearOfByte[pixel[0]], g = LinearOfByte[pixel[1]], b = LinearOfByte[pixel[2]];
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

        pixel[0] = Encode(r);
        pixel[1] = Encode(g);
        pixel[2] = Encode(b);
    }

    private static byte Encode(double linear) => ToByte(PostPixels.Gamma((float)Math.Clamp(linear, 0, 1)));

    private static byte ToByte(double value) =>
        (byte)Math.Round(Math.Clamp(value, 0, 1) * 255, MidpointRounding.AwayFromZero);

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
