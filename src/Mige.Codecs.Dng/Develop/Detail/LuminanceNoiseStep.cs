using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop.Detail;

/// <summary>
/// Camera Raw's luminance noise reduction: the luma is smoothed by a guided filter that follows its own
/// edges, and the change is added to R, G and B alike. The radius is in pixels of the rendered image and is
/// not scaled with its size, as for sharpening. Not yet fitted to Camera Raw.
/// </summary>
public sealed class LuminanceNoiseStep : IPostRenderStep
{
    private const string Label = "luminance noise reduction";

    // Keeps the filter's epsilon positive when the amount is next to nothing.
    private const float MinEpsilon = 1e-12f;

    private readonly float _share;

    private LuminanceNoiseStep(int radius, float epsilon, float share) =>
        (Radius, Epsilon, _share) = (radius, epsilon, share);

    public string Name => Label;

    /// <summary>The guided filter's radius in pixels of the rendered image.</summary>
    public int Radius { get; }

    /// <summary>The guided filter's epsilon (a variance of Y in 0..1).</summary>
    public float Epsilon { get; }

    /// <summary>The step for <paramref name="s"/>, or null when <c>LuminanceSmoothing</c> is absent or 0.</summary>
    /// <param name="notes">Receives a message for a value that was clamped or is not a number.</param>
    public static LuminanceNoiseStep? TryCreate(DevelopSettings s, DevelopTuning tuning, List<string> notes)
    {
        double amount = PostPixels.ReadModifier(s, Label, "LuminanceSmoothing", 0, 0, 100, notes) / 100;
        if (amount == 0) return null;

        double detail = PostPixels.ReadModifier(s, Label, "LuminanceNoiseReductionDetail", 50, 0, 100, notes) / 100;
        double contrast = PostPixels.ReadModifier(s, Label, "LuminanceNoiseReductionContrast", 0, 0, 100, notes) / 100;

        int radius = Math.Max(1, (int)Math.Round(tuning["Detail.LumaRadius"] * (0.5 + amount), MidpointRounding.AwayFromZero));
        double sigma = tuning["Detail.LumaNoiseSigma"] * amount;
        // More detail: a smaller epsilon, so the filter follows Y more closely.
        float epsilon = (float)(sigma * sigma * Math.Pow(2, -tuning["Detail.LumaDetailPower"] * (detail - 0.5)));
        // Contrast gives part of what was smoothed away back.
        double share = Math.Min(1, tuning["Detail.LumaStrength"] * amount)
            * (1 - tuning["Detail.LumaContrastRestore"] * contrast);
        return new LuminanceNoiseStep(radius, Math.Max(epsilon, MinEpsilon), (float)share);
    }

    public DecodedImage Apply(DecodedImage image, Action<string> note)
    {
        float[] rgb = PostPixels.ToGamma(image);
        int width = image.Width, height = image.Height;
        float[] luma = PostPixels.Luma(rgb, width, height);
        // The filtered plane becomes the luma change.
        float[] delta = GuidedFilter.Apply(luma, luma, width, height, Radius, Epsilon);
        float share = _share;
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++) delta[n] = share * (delta[n] - luma[n]);
        });
        PostPixels.AddLuma(rgb, delta);
        return PostPixels.FromGamma(rgb, width, height);
    }
}
