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
    /// absent or not above 0; or, with a note, it is not a number or the radius rounds to 0 pixels.
    /// </summary>
    /// <param name="frameMaxSide">
    /// The longer side of the whole rendered frame, before any crop (Camera Raw denoises before it crops).
    /// </param>
    /// <param name="note">
    /// Receives a message for a value that was clamped or replaced by its default, or why there is no step.
    /// </param>
    public static ColorNoiseStep? TryCreate(DevelopSettings s, DevelopTuning tuning, int frameMaxSide,
        Action<string> note)
    {
        if (!DetailSettings.TryAmount(s, "ColorNoiseReduction", 100, note, out double amount)) return null;

        double detail = DetailSettings.Modifier(s, "ColorNoiseReductionDetail", 50, 0, 100, note);
        double smoothness = DetailSettings.Modifier(s, "ColorNoiseReductionSmoothness", 50, 0, 100, note);

        int radius = (int)Math.Round(
            tuning["Detail.ChromaRadius"] * amount / 25 * (1 + smoothness / 100) * frameMaxSide / 6000,
            MidpointRounding.AwayFromZero);
        if (radius <= 0)
        {
            note(string.Create(CultureInfo.InvariantCulture, $"radius rounds to 0 at {frameMaxSide:G} px; not applied"));
            return null;
        }

        // More detail: a smaller epsilon, so the filter follows Y more closely.
        float epsilon = (float)(tuning["Detail.ChromaEpsilon"] * Math.Pow(2, (50 - detail) / 25));
        return new ColorNoiseStep(radius, epsilon);
    }

    public DecodedImage Apply(DecodedImage image, Action<string> note)
    {
        var (y, cb, cr) = Luma.Split(image);
        int width = image.Width, height = image.Height;
        (cb, cr) = GuidedFilter.ApplyPair(y, cb, cr, width, height, Radius, Epsilon);
        return Luma.Join(width, height, y, cb, cr, image.BitDepth);
    }
}
