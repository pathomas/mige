using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop.Local;

/// <summary>
/// Camera Raw's Texture and Clarity: the luma is split into a guided-filter base and a detail layer, and the
/// detail is scaled up or down. Texture works at a small radius and leaves flat areas alone when it boosts;
/// Clarity then works at a large radius, mostly in the midtones. Not yet fitted to Camera Raw.
/// </summary>
public sealed class LocalContrastStep : IPostRenderStep
{
    private const string Label = "clarity and texture";

    private readonly double _clarity, _texture;
    private readonly double _clarityRadius, _clarityStrength, _midtonePower;
    private readonly double _textureRadius, _textureStrength;
    private readonly float _clarityEpsilon, _textureEpsilon, _textureFloor;

    private LocalContrastStep(double clarity, double texture, DevelopTuning tuning)
    {
        (_clarity, _texture) = (clarity, texture);
        _clarityRadius = tuning["Local.ClarityRadius"];
        _clarityEpsilon = (float)tuning["Local.ClarityEpsilon"];
        _clarityStrength = tuning["Local.ClarityStrength"];
        _midtonePower = tuning["Local.ClarityMidtonePower"];
        _textureRadius = tuning["Local.TextureRadius"];
        _textureEpsilon = (float)tuning["Local.TextureEpsilon"];
        _textureStrength = tuning["Local.TextureStrength"];
        _textureFloor = (float)tuning["Local.TextureFloor"];
    }

    public string Name => Label;

    /// <summary>The radius in pixels that the last <see cref="Apply"/> used for Clarity; 0 before one.</summary>
    public int ClarityRadiusPx { get; private set; }

    /// <summary>
    /// The step for <paramref name="s"/>, or null when <c>Clarity2012</c> and <c>Texture</c> are both absent
    /// or 0.
    /// </summary>
    /// <param name="notes">Receives a message for a value that was clamped or is not a number.</param>
    public static LocalContrastStep? TryCreate(DevelopSettings s, DevelopTuning tuning, List<string> notes)
    {
        double texture = PostPixels.ReadModifier(s, Label, "Texture", 0, -100, 100, notes);
        double clarity = PostPixels.ReadModifier(s, Label, "Clarity2012", 0, -100, 100, notes);
        return texture == 0 && clarity == 0 ? null : new LocalContrastStep(clarity / 100, texture / 100, tuning);
    }

    public DecodedImage Apply(DecodedImage image, Action<string> note)
    {
        int width = image.Width, height = image.Height;
        float[] luma = PostPixels.Luma(image);
        ClarityRadiusPx = PostPixels.ScaledRadius(_clarityRadius, width, height);

        // delta is only read by WithLuma, so it is lent, and cleared since the steps add to it.
        var delta = PlaneScratch.Rent(luma.Length);
        Array.Clear(delta);
        if (_texture != 0) AddTexture(luma, delta, width, height);
        if (_clarity != 0) AddClarity(luma, delta, width, height);

        DecodedImage result = PostPixels.WithLuma(image, delta);
        PlaneScratch.Return(delta);
        return result;
    }

    // Adds Texture's luma change to delta.
    private void AddTexture(float[] luma, float[] delta, int width, int height)
    {
        int radius = PostPixels.ScaledRadius(_textureRadius, width, height);
        float[] detail = GuidedFilter.Apply(luma, luma, width, height, radius, _textureEpsilon);
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++) detail[n] = luma[n] - detail[n];
        });

        // A boost is held back where the local RMS of the detail is near the noise floor.
        float[]? meanSquare = null;
        float floor = _textureFloor;
        if (_texture > 0 && floor > 0)
        {
            var square = PlaneScratch.Rent(detail.Length);
            Parallel.For(0, height, row =>
            {
                for (int n = row * width, end = n + width; n < end; n++) square[n] = detail[n] * detail[n];
            });
            meanSquare = GaussianBlur.Apply(square, width, height, radius);
            PlaneScratch.Return(square);
        }

        float gain = (float)Math.Max(_textureStrength * _texture, -1);
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                float weight = 1;
                if (meanSquare is not null)
                {
                    // Smoothstep from the floor to twice the floor.
                    float t = Math.Clamp((MathF.Sqrt(meanSquare[n]) - floor) / floor, 0f, 1f);
                    weight = t * t * (3 - 2 * t);
                }

                delta[n] += gain * detail[n] * weight;
            }
        });
    }

    // Adds Clarity's luma change, worked out on the luma that already holds delta.
    private void AddClarity(float[] luma, float[] delta, int width, int height)
    {
        var textured = PlaneScratch.Rent(luma.Length);
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++) textured[n] = luma[n] + delta[n];
        });
        float[] baseLayer = GuidedFilter.Apply(textured, textured, width, height, ClarityRadiusPx, _clarityEpsilon);

        float gain = (float)Math.Max(_clarityStrength * _clarity, -1);
        double power = _midtonePower;
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                float y = textured[n];
                // 1 at mid grey, 0 at black and white and beyond.
                float midtone = Math.Max(0, 4 * y * (1 - y));
                if (power != 1) midtone = (float)Math.Pow(midtone, power);
                delta[n] += gain * (y - baseLayer[n]) * midtone;
            }
        });
        PlaneScratch.Return(textured);
    }
}
