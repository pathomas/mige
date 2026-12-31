using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop.Detail;

/// <summary>
/// Camera Raw's sharpening: an unsharp mask on gamma-space luma, with large differences held back to limit
/// halos and an optional mask that keeps it to edges. The same change is added to R, G and B, so neutral
/// pixels stay neutral.
/// </summary>
public sealed class SharpenStep : IPostRenderStep
{
    // The blur behind the edge mask's gradient, in pixels.
    private const double MaskSigma = 1;

    private readonly double _detail, _masking, _haloKnee, _edgeMaskScale;

    private SharpenStep(double amount, double sigma, double detail, double masking, DevelopTuning tuning)
    {
        (Amount, Sigma, _detail, _masking) = (amount, sigma, detail, masking);
        _haloKnee = tuning["Detail.HaloKnee"];
        // The gradient at the middle of the mask: the scale at masking 100, and less than in proportion below it.
        _edgeMaskScale = tuning["Detail.EdgeMaskScale"] * Math.Pow(masking, tuning["Detail.EdgeMaskPower"]);
    }

    public string Name => "sharpening";

    /// <summary>The factor the luma detail is added back with.</summary>
    public double Amount { get; }

    /// <summary>The unsharp mask's Gaussian sigma in pixels of the rendered image (not scaled with its size).</summary>
    public double Sigma { get; }

    /// <summary>
    /// The step for <paramref name="s"/>, or null when there is nothing to do: <c>Sharpness</c> is absent or
    /// not above 0; or, with a note, it is not a number.
    /// </summary>
    /// <param name="note">
    /// Receives a message for a value that was clamped or replaced by its default, or why there is no step.
    /// </param>
    public static SharpenStep? TryCreate(DevelopSettings s, DevelopTuning tuning, Action<string> note)
    {
        if (!DetailSettings.TryAmount(s, "Sharpness", 150, note, out double sharpness)) return null;

        double radius = DetailSettings.Modifier(s, "SharpenRadius", 1, 0.5, 3, note);
        double detail = DetailSettings.Modifier(s, "SharpenDetail", 25, 0, 100, note);
        double masking = DetailSettings.Modifier(s, "SharpenEdgeMasking", 0, 0, 100, note);

        return new SharpenStep(tuning["Detail.SharpenGain"] * sharpness / 100,
            radius * tuning["Detail.RadiusScale"], detail / 100, masking / 100, tuning);
    }

    public DecodedImage Apply(DecodedImage image, Action<string> note) => image.BitDepth == 16
        ? Sharpen<ushort, Sample16>(image, image.Pixels16)
        : Sharpen<byte, Sample8>(image, image.Pixels);

    private DecodedImage Sharpen<T, S>(DecodedImage image, T[] source) where T : unmanaged where S : struct, ISample<T>
    {
        float[] y = Luma.Y(image);
        int width = image.Width, height = image.Height;
        float[] blurred = GaussianBlur.Apply(y, width, height, Sigma);
        // The mask rises from 0 to 1 while the gradient goes from half the threshold to one and a half times it.
        // A tiny masking can round the threshold to 0, which would divide 0 by 0 on flat pixels: no mask then.
        float threshold = _masking <= 0 ? 0 : (float)_edgeMaskScale;
        float[]? guide = threshold <= 0 ? null
            : Sigma == MaskSigma ? blurred
            : GaussianBlur.Apply(y, width, height, MaskSigma);

        float gain = (float)(S.Max * Amount), detail = (float)_detail, inverseKnee = (float)(1 / _haloKnee);

        var pixels = new T[source.Length];
        Parallel.For(0, height, row =>
        {
            for (int x = 0, n = row * width; x < width; x++, n++)
            {
                float d = y[n] - blurred[n];
                float u = d * inverseKnee;
                float change = gain * d * (detail + (1 - detail) / (1 + u * u));
                if (guide is not null) change *= Mask(Gradient(guide, width, height, x, row), threshold);

                for (int c = 3 * n, end = c + 3; c < end; c++)
                {
                    float value = MathF.Round(S.ToCode(source[c]) + change, MidpointRounding.AwayFromZero);
                    pixels[c] = S.FromCode((int)Math.Clamp(value, 0, S.Max));
                }
            }
        });
        return S.Image(width, height, pixels);
    }

    // The gradient's length: central differences, one-sided at the borders, 0 across a single row or column.
    private static float Gradient(float[] plane, int width, int height, int x, int y)
    {
        int n = y * width + x;
        int left = x > 0 ? 1 : 0, right = x < width - 1 ? 1 : 0;
        int up = y > 0 ? 1 : 0, down = y < height - 1 ? 1 : 0;
        float gx = (plane[n + right] - plane[n - left]) / Math.Max(1, left + right);
        float gy = (plane[n + down * width] - plane[n - up * width]) / Math.Max(1, up + down);
        return MathF.Sqrt(gx * gx + gy * gy);
    }

    // smoothstep(threshold / 2, 3 threshold / 2, gradient), for a threshold above 0.
    private static float Mask(float gradient, float threshold)
    {
        float u = Math.Clamp(gradient / threshold - 0.5f, 0, 1);
        return u * u * (3 - 2 * u);
    }
}
