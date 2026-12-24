using System.Globalization;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop.Detail;

/// <summary>
/// Camera Raw's colour noise reduction: Cb and Cr are smoothed by a guided filter that follows the edges
/// of Y, which is left alone. A colour edge without a luma edge is therefore smoothed too.
/// </summary>
public sealed class ColorNoiseStep : IPostRenderStep
{
    private ColorNoiseStep(int radius, float epsilon) => (Radius, Epsilon) = (radius, epsilon);

    public string Name => "colour noise reduction";

    /// <summary>The guided filter's radius in pixels of the rendered image.</summary>
    public int Radius { get; }

    /// <summary>The guided filter's epsilon (a variance of Y in 0..1).</summary>
    public float Epsilon { get; }

    /// <summary>
    /// The step for <paramref name="s"/>, or null when there is nothing to do: <c>ColorNoiseReduction</c> is
    /// absent, not a number or not above 0, or the radius rounds to 0 pixels.
    /// </summary>
    /// <param name="frameMaxSide">
    /// The longer side of the whole rendered frame, before any crop (Camera Raw denoises before it crops).
    /// </param>
    /// <param name="note">Receives a message for a value that was clamped or replaced by its default.</param>
    public static ColorNoiseStep? TryCreate(DevelopSettings s, DevelopTuning tuning, int frameMaxSide,
        Action<string> note)
    {
        if (!s.TryGetDouble("ColorNoiseReduction", out double amount)) return null;
        amount = Clamp("ColorNoiseReduction", amount, note);
        if (amount <= 0) return null;

        double detail = Modifier(s, "ColorNoiseReductionDetail", 50, note);
        double smoothness = Modifier(s, "ColorNoiseReductionSmoothness", 50, note);

        int radius = (int)Math.Round(
            tuning["Detail.ChromaRadius"] * amount / 25 * (1 + smoothness / 100) * frameMaxSide / 6000,
            MidpointRounding.AwayFromZero);
        if (radius <= 0) return null;

        // More detail: a smaller epsilon, so the filter follows Y more closely.
        float epsilon = (float)(tuning["Detail.ChromaEpsilon"] * Math.Pow(2, (50 - detail) / 25));
        return new ColorNoiseStep(radius, epsilon);
    }

    public DecodedImage Apply(DecodedImage image, Action<string> note)
    {
        var (y, cb, cr) = Luma.Split(image);
        int width = image.Width, height = image.Height;
        cb = GuidedFilter.Apply(y, cb, width, height, Radius, Epsilon);
        cr = GuidedFilter.Apply(y, cr, width, height, Radius, Epsilon);
        return Luma.Join(width, height, y, cb, cr);
    }

    private static double Modifier(DevelopSettings s, string name, double fallback, Action<string> note)
    {
        if (s.GetString(name) is null) return fallback;
        if (s.TryGetDouble(name, out double value)) return Clamp(name, value, note);
        note(string.Create(CultureInfo.InvariantCulture, $"{name} is not a number; using {fallback:G}"));
        return fallback;
    }

    private static double Clamp(string name, double value, Action<string> note)
    {
        double clamped = Math.Clamp(value, 0, 100);
        if (clamped != value)
        {
            note(string.Create(CultureInfo.InvariantCulture, $"{name} {value:G} clamped to {clamped:G}"));
        }

        return clamped;
    }
}
