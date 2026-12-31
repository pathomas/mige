namespace Mige.Codecs.Dng.Develop;

/// <summary>A named, tunable coefficient of the develop processing.</summary>
/// <param name="Name"><c>&lt;Family&gt;.&lt;Coefficient&gt;</c>, PascalCase both sides.</param>
/// <param name="Default">The value used when none is set.</param>
/// <param name="Min">Smallest value allowed.</param>
/// <param name="Max">Largest value allowed.</param>
/// <param name="Description">What the coefficient does.</param>
public sealed record TuningParameter(string Name, double Default, double Min, double Max, string Description);

/// <summary>
/// Values for the coefficients in <see cref="Known"/>: each is its default unless set with
/// <see cref="With"/>. Immutable. Names are matched case-sensitively.
/// </summary>
public sealed class DevelopTuning
{
    /// <summary>Every coefficient there is. A new one is added to this list.</summary>
    public static IReadOnlyList<TuningParameter> Known { get; } = Array.AsReadOnly<TuningParameter>(
    [
        new("Tone.WhitesStrength", 0.17029, 0, 1, "How far Whites2012 at 100 moves white."),
        new("Tone.WhitesPower", 1.02, 1, 8, "How tightly Whites2012 stays at the bright end."),
        new("Tone.BlacksStrength", 0.124612, 0, 1, "How far Blacks2012 at 100 moves black."),
        new("Tone.BlacksPower", 1.02, 1, 8, "How tightly Blacks2012 stays at the dark end."),
        new("Tone.ShadowsStrength", 0.0983006, 0, 0.5, "Peak change of Shadows2012 at 100 (refitted in M23)."),
        new("Tone.ShadowsEnd", 0.874, 0.2, 1, "Gamma value above which Shadows2012 changes nothing."),
        new("Tone.HighlightsStrength", 0.0582406, 0, 0.5, "Peak change of Highlights2012 at 100 (refitted in M23)."),
        new("Tone.HighlightsStart", 0.861, 0, 0.95, "Gamma value below which Highlights2012 changes nothing."),
        new("Tone.ContrastStrength", 0.36068, 0, 2, "Stops of curve exponent for Contrast2012 at 100."),
        new("Tone.ContrastPivot", 0.798, 0.2, 0.8, "Gamma value Contrast2012 leaves in place."),
        new("Tone.NegativeExposureLinearShare", 0.65, 0, 1,
            "Share of a negative develop exposure applied as a linear Stage 3 gain; the rest is dngSharp's native tone."
            + " At 1, dngSharp's linear mode (M11 Part B). Fitted on the reference set (M11 Part D, a sweep)."),
        new("Hdr.SdrStrength", 0.17, 0, 0.5, "Peak darkening of the SDR rendering of an HDR edit."),
        new("Hdr.SdrStart", 0.227, 0, 0.9, "Gamma value below which the HDR edit's SDR curve changes nothing."),
        new("Hdr.SdrEnd", 1.81, 1, 2, "End of the HDR edit's SDR bump; above 1 it also lowers white."),
        new("Color.SaturationStrength", 1.0, 0, 2, "How far Saturation at 100 scales saturation."),
        new("Color.VibranceStrength", 1.4, 0, 3, "How far Vibrance at 100 scales the saturation of a grey."),
        new("Color.VibranceNegativeStrength", 1.0, 0, 1,
            "How far Vibrance at -100 scales the saturation of a grey. Not fitted: the reference set has no negative Vibrance."),
        new("Color.VibrancePower", 2, 1, 4,
            "Power of Vibrance / 100 above 0; above 1 a low Vibrance does less than its share of the strength."),
        new("Color.VibranceFalloff", 0.996, 0.5, 6, "How fast Vibrance fades as saturation rises."),
        new("Color.VibranceSkinProtect", 0.249, 0, 1, "Fraction of Vibrance withheld from skin hues."),
        new("Detail.ChromaRadius", 3.61, 1, 30,
            "Colour noise reduction radius in pixels at amount 25, smoothness 0, on a 6000 px frame."),
        new("Detail.ChromaEpsilon", 0.000659, 0.000001, 0.05,
            "Guided filter regulariser (a luma variance) of colour noise reduction at detail 50; larger smooths more edges."),
        new("Detail.LumaRadius", 2, 1, 8, "Luminance noise reduction radius in pixels at amount 50. Not fitted."),
        new("Detail.LumaNoiseSigma", 0.065, 0.001, 0.2, "Luma noise the filter averages out at amount 100, detail 50. Not fitted."),
        new("Detail.LumaDetailPower", 4, 0, 10, "Halvings of the luminance noise epsilon per unit of detail above 0.5. Not fitted."),
        new("Detail.LumaStrength", 1.5, 0, 2, "Share of the smoothed luma taken per unit of amount, at most 1 in all. Not fitted."),
        new("Detail.LumaContrastRestore", 0.5, 0, 1, "Share of the smoothing given back at contrast 100. Not fitted."),
        new("Detail.SharpenGain", 4.42, 0, 8, "Factor of the luma detail added back at Sharpness 100."),
        new("Detail.RadiusScale", 1.73, 0.3, 3, "Gaussian sigma in pixels per unit of SharpenRadius."),
        new("Detail.HaloKnee", 0.0376, 0.005, 0.5, "Luma difference at which halo suppression is at half."),
        new("Detail.EdgeMaskScale", 0.045, 0.01, 0.5, "Luma gradient per pixel at the middle of the edge mask, at SharpenEdgeMasking 100."),
        new("Detail.EdgeMaskPower", 3.5, 1, 8, "Power of SharpenEdgeMasking / 100 that scales the edge mask's gradient; above 1 a low masking masks less."),
        new("WhiteBalance.DaylightKelvin", 5500, 4500, 6500, "Temperature of the Daylight white balance."),
        new("WhiteBalance.DaylightTint", 10, -20, 40, "Tint of the Daylight white balance."),
        new("WhiteBalance.CloudyKelvin", 6500, 5500, 7500, "Temperature of the Cloudy white balance."),
        new("WhiteBalance.CloudyTint", 10, -20, 40, "Tint of the Cloudy white balance."),
        new("WhiteBalance.ShadeKelvin", 7500, 6500, 9000, "Temperature of the Shade white balance."),
        new("WhiteBalance.ShadeTint", 10, -20, 40, "Tint of the Shade white balance."),
        new("WhiteBalance.TungstenKelvin", 2850, 2500, 3500, "Temperature of the Tungsten white balance."),
        new("WhiteBalance.TungstenTint", 0, -30, 30, "Tint of the Tungsten white balance."),
        new("WhiteBalance.FluorescentKelvin", 3800, 3000, 4500, "Temperature of the Fluorescent white balance."),
        new("WhiteBalance.FluorescentTint", 21, -10, 50, "Tint of the Fluorescent white balance."),
        new("WhiteBalance.FlashKelvin", 5500, 4500, 6500, "Temperature of the Flash white balance."),
        new("WhiteBalance.FlashTint", 0, -30, 30, "Tint of the Flash white balance."),
        new("Curve.ParametricStrength", 0.25, 0, 1,
            "Raw shift of a parametric curve region's centre at 100, before the room bound (tanh). Not fitted: only "
            + "IMG_0983-HDR in the reference set has a parametric curve."),
        new("Hsl.HueStrength", 1, 0, 3,
            "Fraction of half the way to the next band centre that an HSL hue at 100 moves. Not fitted."),
        new("Hsl.SatStrength", 1, 0, 1.5, "How far an HSL saturation at 100 scales saturation. Not fitted."),
        new("Hsl.LumStrength", 0.5, 0, 1.5, "How far an HSL luminance at 100 scales the value of a saturated colour. Not fitted."),
        new("Hsl.LumSatPower", 1, 0.1, 4, "How fast HSL luminance fades as saturation falls. Not fitted."),
        new("Bw.MixStrength", 1, 0, 3, "How far a B&W mixer value of 100 scales a saturated colour's grey. Not fitted."),
        new("Bw.MixSatPower", 1, 0, 3, "How fast the B&W mixer fades as saturation falls. Not fitted."),
        new("Effects.VignetteStops", 2, 0, 4, "Stops of the post-crop vignette at amount 100. Not fitted."),
        new("Effects.VignetteMidpointBase", 0.25, 0, 1, "Radius where the vignette starts at midpoint 0. Not fitted."),
        new("Effects.VignetteMidpointGain", 0.9, 0, 2, "How far midpoint 100 moves the start of the vignette out. Not fitted."),
        new("Effects.VignetteFeatherMin", 0.02, 0.001, 0.5, "Width of the vignette's edge at feather 0. Not fitted."),
        new("Effects.VignetteFeatherWidth", 1, 0.1, 3, "How much feather 100 widens the vignette's edge. Not fitted."),
        new("Effects.VignetteRectPower", 6, 0, 20, "How square the vignette is at roundness -100. Not fitted."),
        new("Effects.VignetteHighlightKnee", 0.5, 0, 0.95,
            "Linear luminance above which highlight contrast protects highlights. Not fitted."),
        new("Effects.VignettePaintStrength", 1, 0, 2, "Opacity of the paint overlay vignette at amount 100. Not fitted."),
        new("Effects.GrainStrength", 0.08, 0, 0.5, "Luma standard deviation of the grain at amount 100 in a mid grey. Not fitted."),
        new("Effects.GrainSizeBase", 0.5, 0.1, 3, "Gaussian sigma of the grain at size 0, for a 6000 pixel long edge. Not fitted."),
        new("Effects.GrainSizeGain", 2.5, 0, 10, "How far grain size 100 raises the sigma. Not fitted."),
        new("Effects.GrainRoughRatio", 0.35, 0.1, 1, "Sigma of the rough part of the grain relative to the smooth part. Not fitted."),
        new("Effects.GrainMidtonePower", 1, 0, 4, "How fast grain fades towards black and white. Not fitted."),
        new("Local.ClarityRadius", 40, 5, 200, "Guided filter radius of Clarity, for a 6000 pixel long edge. Not fitted."),
        new("Local.ClarityEpsilon", 0.01, 0.0001, 0.1,
            "Guided filter regulariser (a luma variance) of Clarity's base layer; larger smooths more edges. Not fitted."),
        new("Local.ClarityStrength", 0.8, 0, 3, "Share of the detail that Clarity 100 adds. Not fitted."),
        new("Local.ClarityMidtonePower", 1, 0, 4, "How fast Clarity fades towards black and white. Not fitted."),
        new("Local.TextureRadius", 4, 1, 20, "Guided filter radius of Texture, for a 6000 pixel long edge. Not fitted."),
        new("Local.TextureEpsilon", 0.001, 0.00001, 0.05,
            "Guided filter regulariser (a luma variance) of Texture's base layer; larger smooths more edges. Not fitted."),
        new("Local.TextureStrength", 1, 0, 3, "Share of the detail that Texture 100 adds. Not fitted."),
        new("Local.TextureFloor", 0.005, 0, 0.05,
            "Local detail RMS below which a Texture boost does nothing; in full at twice this. Not fitted."),
        new("Local.DehazePatch", 15, 3, 61, "Width of Dehaze's dark channel patch, for a 6000 pixel long edge. Not fitted."),
        new("Local.DehazeOmega", 0.95, 0, 1, "Share of the haze that Dehaze 100 takes out. Not fitted."),
        new("Local.DehazeMinTransmission", 0.1, 0.01, 0.5, "The least transmission that Dehaze divides by. Not fitted."),
        new("Local.DehazeRefineRadius", 30, 4, 120,
            "Guided filter radius that refines Dehaze's transmission, for a 6000 pixel long edge. Not fitted."),
        new("Local.DehazeEpsilon", 0.001, 0.00001, 0.1,
            "Guided filter regulariser (a luma variance) of the transmission refinement; larger smooths more edges. Not fitted."),
        new("Local.DehazeHazeStrength", 0.6, 0, 1, "Share of the way to the airlight that Dehaze -100 moves. Not fitted."),
        new("Local.ToneBlend", 0.73954, 0, 1,
            "Share of Highlights2012 and Shadows2012 applied by the local step instead of the global curve. Fitted on the reference set (M23)."),
        new("Local.ToneRadius", 299, 5, 600,
            "Guided filter radius of the local Highlights/Shadows base, for a 6000 pixel long edge. Fitted (M9);"
            + " a refit up to 600 (M10) went to about 598 and gained 0.0196 mean dE on the tone files, below the 0.02 rule, so 299 stays."),
        new("Local.ToneEpsilon", 0.107866, 0.0001, 0.2,
            "Guided filter regulariser (a luma variance) of the local Highlights/Shadows base; larger smooths more edges. Fitted (M23)."),
        new("Local.ToneEdgeWeight", 1, 0, 1,
            "How much less the local Highlights/Shadows base smooths a window whose variance is above the image's mean, and more"
            + " one below it: the exponent of that ratio, which divides Local.ToneEpsilon. 0 is off. Not fitted: 1 for the smaller halo"
            + " (M23; it raises the distance to the reference set by 0.002)."),
        new("Grade.TintStrength", 0.15, 0, 0.5, "How far a colour-grade saturation of 100 tints, in gamma units. Not fitted."),
        new("Grade.LumStrength", 0.15, 0, 0.5, "Luma change of a colour-grade luminance of 100. Not fitted."),
        new("Grade.BalanceShift", 0.6, 0, 1, "How far a balance of 100 moves the shadow to highlight split. Not fitted."),
        new("Grade.BlendingPower", 2, 0, 6, "How strongly the blending slider sharpens or softens the zones. Not fitted."),
    ]);

    /// <summary>Every coefficient at its default.</summary>
    public static DevelopTuning Defaults { get; } = new(new Dictionary<string, double>(StringComparer.Ordinal));

    private readonly Dictionary<string, double> _overrides;

    private DevelopTuning(Dictionary<string, double> overrides)
    {
        _overrides = overrides;
        Overrides = overrides.AsReadOnly();
    }

    /// <summary>The values set with <see cref="With"/>, by name.</summary>
    public IReadOnlyDictionary<string, double> Overrides { get; }

    /// <summary>The value set for <paramref name="name"/>, else its default.</summary>
    /// <exception cref="KeyNotFoundException"><paramref name="name"/> is not in <see cref="Known"/>.</exception>
    public double this[string name] => _overrides.TryGetValue(name, out double value) ? value : Find(name).Default;

    /// <summary>A copy with <paramref name="name"/> set to <paramref name="value"/>.</summary>
    /// <exception cref="KeyNotFoundException"><paramref name="name"/> is not in <see cref="Known"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is outside the coefficient's range.</exception>
    public DevelopTuning With(string name, double value)
    {
        var parameter = Find(name);
        // Written so that NaN is rejected too.
        if (!(value >= parameter.Min && value <= parameter.Max))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, $"{name} must be between {parameter.Min} and {parameter.Max}.");
        }

        return new DevelopTuning(new Dictionary<string, double>(_overrides, StringComparer.Ordinal) { [name] = value });
    }

    private static TuningParameter Find(string name) =>
        Known.FirstOrDefault(p => p.Name == name) ?? throw new KeyNotFoundException($"Unknown tuning name '{name}'.");
}
