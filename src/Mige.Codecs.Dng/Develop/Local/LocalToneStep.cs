using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Codecs.Dng.Develop.Tone;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop.Local;

/// <summary>
/// The local share of Camera Raw's <c>Highlights2012</c> and <c>Shadows2012</c> (PV2012): M4's Shadows and
/// Highlights terms, scaled by <c>Local.ToneBlend</c>, applied to a guided-filter base of the luma, so that the
/// detail above the base is carried unchanged. <see cref="ToneSliders"/> applies the rest of the share in the
/// global curve; on a flat grey region the two approximately add up to M4's curve (the global terms act on the
/// curve's input, the local ones on the base of the output luma, so they agree exactly only with Contrast, Whites
/// and Blacks at 0). The share, radius, epsilon and the two strengths are fitted on the reference set (M9 Part A, and
/// all but the radius again in M23).
/// <c>Local.ToneEdgeWeight</c> above 0 makes the base follow strong edges more closely, for a smaller halo beside them;
/// it is 1 by default.
/// </summary>
public sealed class LocalToneStep : IPostRenderStep
{
    /// <summary>The sliders the step reads.</summary>
    public static readonly IReadOnlyList<string> Names = Array.AsReadOnly<string>(["Highlights2012", "Shadows2012"]);

    private readonly double _highlights, _shadows, _share;
    private readonly double _shadowsStrength, _shadowsEnd, _highlightsStrength, _highlightsStart, _radius;
    private readonly float _epsilon;
    private readonly double _edgeWeight;

    private LocalToneStep(double highlights, double shadows, double share, DevelopTuning tuning)
    {
        (_highlights, _shadows, _share) = (highlights, shadows, share);
        _shadowsStrength = tuning["Tone.ShadowsStrength"];
        _shadowsEnd = tuning["Tone.ShadowsEnd"];
        _highlightsStrength = tuning["Tone.HighlightsStrength"];
        _highlightsStart = tuning["Tone.HighlightsStart"];
        _radius = tuning["Local.ToneRadius"];
        _epsilon = (float)tuning["Local.ToneEpsilon"];
        _edgeWeight = tuning["Local.ToneEdgeWeight"];
    }

    public string Name => "local highlights and shadows";

    /// <summary>
    /// The step for <paramref name="s"/>, or null when <c>Local.ToneBlend</c> is 0 or <c>Highlights2012</c> and
    /// <c>Shadows2012</c> are both absent or 0. The sliders are read as <see cref="ToneSliders"/> reads them.
    /// </summary>
    public static LocalToneStep? TryCreate(DevelopSettings s, DevelopTuning tuning)
    {
        double share = tuning["Local.ToneBlend"];
        double highlights = DevelopSliders.Unit(s, "Highlights2012");
        double shadows = DevelopSliders.Unit(s, "Shadows2012");
        return share == 0 || (highlights == 0 && shadows == 0) ? null : new LocalToneStep(highlights, shadows, share, tuning);
    }

    public DecodedImage Apply(DecodedImage image, Action<string> note) => PostPixels.WithLuma(image, LumaChange(image));

    // The step's float output: the luma change at each pixel, which Apply adds to R, G and B.
    internal float[] LumaChange(DecodedImage image)
    {
        int width = image.Width, height = image.Height;
        float[] luma = PostPixels.Luma(image);
        float[] delta = GuidedFilter.ApplyWeighted(luma, width, height, PostPixels.ScaledRadius(_radius, width, height),
            _epsilon, _edgeWeight);

        double shadows = _share * _shadowsStrength * _shadows, shadowsEnd = _shadowsEnd;
        double highlights = _share * _highlightsStrength * _highlights, highlightsStart = _highlightsStart;
        // The base is replaced by its change, in place.
        Parallel.For(0, height, row =>
        {
            for (int n = row * width, end = n + width; n < end; n++)
            {
                double b = delta[n];
                delta[n] = (float)(shadows * ToneSliders.Bump(b, 0, shadowsEnd)
                    + highlights * ToneSliders.Bump(b, highlightsStart, 1));
            }
        });

        return delta;
    }
}
