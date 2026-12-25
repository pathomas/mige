using System.Globalization;
using Mige.Codecs.Dng.Develop.Tone;

namespace Mige.Codecs.Dng.Develop;

/// <summary>The value at which each Camera Raw setting does nothing, and which settings Mige reports on.</summary>
public static class CameraRawDefaults
{
    private static readonly string[] Colours = ["Red", "Orange", "Yellow", "Green", "Aqua", "Blue", "Purple", "Magenta"];

    public static IReadOnlyList<string> KnownSliders { get; } = BuildKnownSliders();

    public static IReadOnlyDictionary<string, double> Defaults { get; } = BuildDefaults();

    /// <summary>
    /// Settings outside <see cref="KnownSliders"/> that <see cref="IsActive"/> also checks: a white
    /// balance other than As Shot, grayscale conversion, the point tone curves (when not the identity, invalid ones included),
    /// local corrections and retouching (when non-empty), point colour and lens blur.
    /// </summary>
    public static IReadOnlyList<string> OtherChecks { get; } =
    [
        "WhiteBalance", "ConvertToGrayscale",
        "ToneCurvePV2012", "ToneCurvePV2012Red", "ToneCurvePV2012Green", "ToneCurvePV2012Blue",
        "MaskGroupBasedCorrections", "GradientBasedCorrections", "CircularGradientBasedCorrections",
        "PaintBasedCorrections", "RetouchAreas", "RemoveAreas", "PointColors", "LensBlur",
    ];

    /// <summary>
    /// <c>crs:</c> names that change nothing on their own, so they are never reported: metadata
    /// (versions, file names, digests, profile and lens-profile identification, crop constraints) and
    /// modifiers that only shape another setting which is itself reported when active, or applied (luminance
    /// noise-reduction detail, parametric splits (applied with the parametric curve), grain size, vignette
    /// shape, defringe hue ranges, colour-grade blending and balance, the B&amp;W mix, the SDR sliders of HDR editing
    /// (listed as not applied by the plan while it applies the HDR edit's SDR curve), point-colour variance).
    /// The reference-set closure test fails on any non-default name in none of: applied, reported, this list.
    /// </summary>
    public static IReadOnlySet<string> NoEffect { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        // metadata
        "Version", "CompatibleVersion", "ProcessVersion", "RawFileName", "HasSettings", "AlreadyApplied",
        "CameraProfileDigest", "AutoToneDigest", "AutoToneDigestNoSat", "ToneCurveName2012", "UUID", "DepthMapInfo",
        "CropConstrainToUnitSquare", "CropConstrainToWarp",
        "LensProfileSetup", "LensProfileName", "LensProfileFilename", "LensProfileDigest", "LensProfileIsEmbedded",
        // modifiers of another setting, which is reported or (the parametric splits) applied
        "LuminanceNoiseReductionDetail", "LuminanceNoiseReductionContrast",
        "ParametricShadowSplit", "ParametricMidtoneSplit", "ParametricHighlightSplit",
        "ColorGradeBlending", "SplitToningBalance", "ColorGradeBalance", "GrainSize", "GrainFrequency",
        "PostCropVignetteMidpoint", "PostCropVignetteFeather", "PostCropVignetteRoundness",
        "PostCropVignetteStyle", "PostCropVignetteHighlightContrast", "OverrideLookVignette",
        "DefringePurpleHueLo", "DefringePurpleHueHi", "DefringeGreenHueLo", "DefringeGreenHueHi",
        "LensProfileDistortionScale", "LensProfileVignettingScale", "LensProfileChromaticAberrationScale",
        "HDRMaxValue", "SDRBrightness", "SDRContrast", "SDRClarity", "SDRHighlights", "SDRShadows", "SDRWhites", "SDRBlend",
        "ColorVariance", // inferred from the reference set: shapes PointColors only (default -50)
        // the B&W mix, which shapes ConvertToGrayscale only
        "GrayMixerRed", "GrayMixerOrange", "GrayMixerYellow", "GrayMixerGreen", "GrayMixerAqua", "GrayMixerBlue",
        "GrayMixerPurple", "GrayMixerMagenta",
    };

    // A hue does nothing while its saturation is zero, so a hue-only setting is not active.
    private static readonly Dictionary<string, string> HueSaturation = new(StringComparer.Ordinal)
    {
        ["ColorGradeGlobalHue"] = "ColorGradeGlobalSat",
        ["ColorGradeMidtoneHue"] = "ColorGradeMidtoneSat",
        ["SplitToningShadowHue"] = "SplitToningShadowSaturation",
        ["SplitToningHighlightHue"] = "SplitToningHighlightSaturation",
        ["ColorGradeShadowHue"] = "ColorGradeShadowSat",
        ["ColorGradeHighlightHue"] = "ColorGradeHighlightSat",
    };

    /// <summary>
    /// True when <paramref name="value"/> is what <paramref name="name"/> holds when it does nothing:
    /// its number in <see cref="Defaults"/> (0 if unknown, and for Sharpness and ColorNoiseReduction; 1 for
    /// CropBottom/CropRight), False for HasCrop and ConvertToGrayscale, As Shot (trimmed, in any case) for
    /// WhiteBalance. Temperature and Tint have no such value: setting either one means a Custom white balance.
    /// Used for <c>--set</c> values.
    /// </summary>
    public static bool IsDefaultValue(string name, string value)
    {
        value = value.Trim();
        switch (name)
        {
            case "HasCrop" or "ConvertToGrayscale": return value is "False" or "false";
            case "WhiteBalance": return IsAsShot(value);
            case "Temperature" or "Tint": return false;
        }

        // Sharpness and ColorNoiseReduction do nothing at 0 (see IsActive), not at Camera Raw's default.
        double def = name is "CropBottom" or "CropRight" ? 1
            : name is "Sharpness" or "ColorNoiseReduction" ? 0
            : Defaults.GetValueOrDefault(name, 0);
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v == def;
    }

    /// <summary>
    /// True when <paramref name="cameraProfile"/> (the <c>crs:CameraProfile</c> value) names a profile
    /// other than the one rendered: not absent, not "Embedded", and not equal (ordinal, trimmed) to
    /// <paramref name="renderedProfileName"/>. The profile's look table (<c>LookTable</c>) goes with it and is
    /// not checked on its own.
    /// </summary>
    public static bool IsOtherProfile(string? cameraProfile, string? renderedProfileName)
    {
        if (cameraProfile is null) return false;
        string wanted = cameraProfile.Trim();
        return wanted.Length > 0 && wanted != "Embedded"
            && !string.Equals(wanted, renderedProfileName?.Trim(), StringComparison.Ordinal);
    }

    /// <summary>
    /// True when <paramref name="name"/> (a <see cref="KnownSliders"/> or <see cref="OtherChecks"/> name)
    /// is present and changes the image: a number different from its default (<c>LensProfileEnable</c> = 1; a
    /// colour-grade or split-toning hue only with its saturation non-zero; Temperature and Tint only with a white
    /// balance other than As Shot, and also when present but not a number; CropAngle only with HasCrop = True), a
    /// white balance other than As Shot, <c>ConvertToGrayscale</c> = True, a tone curve that is not the identity or
    /// not usable, a non-empty list of local corrections or retouch spots, point colours other than Camera Raw's -1
    /// placeholder, or an active lens blur.
    /// </summary>
    public static bool IsActive(DevelopSettings s, string name)
    {
        switch (name)
        {
            case "Temperature" or "Tint":
                // Only a custom white balance changes the render; the stored value of an as-shot file is not an edit.
                if (s.GetString("WhiteBalance") is not { } wb || IsAsShot(wb)) return false;
                // A stored value that is not a number stops a Custom white balance, so it is active too.
                if (s.GetString(name) is not null && !s.TryGetDouble(name, out _)) return true;
                break;
            case "CropAngle":
                // The angle belongs to the crop: without HasCrop=True there is no crop to rotate.
                if (!s.GetBool("HasCrop")) return false;
                break;
            case "LensProfileEnable":
                return s.TryGetDouble(name, out double enable) && enable == 1;
            case "WhiteBalance":
                return s.GetString(name) is { } balance && !IsAsShot(balance);
            case "ConvertToGrayscale":
                return s.GetBool(name);
            case "ToneCurvePV2012" or "ToneCurvePV2012Red" or "ToneCurvePV2012Green" or "ToneCurvePV2012Blue":
                return ToneCurvePanel.Point(s, name, out string? problem) is not null || problem is not null;
            case "MaskGroupBasedCorrections" or "GradientBasedCorrections" or "CircularGradientBasedCorrections"
                or "PaintBasedCorrections" or "RetouchAreas" or "RemoveAreas":
                return s.Structured.TryGetValue(name, out var list) && list.Items.Count > 0;
            case "PointColors":
                return s.Structured.TryGetValue(name, out var points) && !points.Items.All(IsPointColorPlaceholder);
            case "LensBlur":
                return s.Structured.TryGetValue(name, out var blur)
                    && !(blur.Fields.TryGetValue("Active", out string? active) && active is "false" or "False");
        }

        if (IsHueWithoutSaturation(s, name)) return false;

        if (!s.TryGetDouble(name, out double value)) return false;

        // Camera Raw's defaults for these two are real processing, so the value that does nothing is 0.
        double def = name is "Sharpness" or "ColorNoiseReduction" ? 0 : Defaults.GetValueOrDefault(name, 0);
        return value != def;
    }

    /// <summary>
    /// True when <paramref name="name"/> is a colour-grade or split-toning hue whose saturation is not active in
    /// <paramref name="s"/>: on a grey wheel the hue does nothing, whatever its value.
    /// </summary>
    internal static bool IsHueWithoutSaturation(DevelopSettings s, string name) =>
        HueSaturation.TryGetValue(name, out string? saturation) && !IsActive(s, saturation);

    // As WhiteBalanceResolver matches it.
    private static bool IsAsShot(string whiteBalance) =>
        string.Equals(whiteBalance.Trim(), "As Shot", StringComparison.OrdinalIgnoreCase);

    private static string[] BuildKnownSliders()
    {
        var names = new List<string>
        {
            "Exposure2012", "Contrast2012", "Highlights2012", "Shadows2012", "Whites2012", "Blacks2012",
            "Texture", "Clarity2012", "Dehaze", "Vibrance", "Saturation", "Temperature", "Tint",
        };
        foreach (string prefix in new[] { "HueAdjustment", "SaturationAdjustment", "LuminanceAdjustment" })
        {
            foreach (string colour in Colours) names.Add(prefix + colour);
        }

        names.AddRange(
        [
            "ParametricShadows", "ParametricDarks", "ParametricLights", "ParametricHighlights",
            "Sharpness", "LuminanceSmoothing", "ColorNoiseReduction",
            "PostCropVignetteAmount", "GrainAmount",
            "SplitToningShadowSaturation", "SplitToningHighlightSaturation", "ColorGradeMidtoneSat",
            "CropAngle", "LensProfileEnable", "PerspectiveRotate",
            // colour grading beyond the midtone saturation (hues need their saturation, see IsActive)
            "ColorGradeGlobalHue", "ColorGradeGlobalSat", "ColorGradeGlobalLum", "ColorGradeMidtoneHue",
            "ColorGradeShadowLum", "ColorGradeMidtoneLum", "ColorGradeHighlightLum",
            "SplitToningShadowHue", "SplitToningHighlightHue",
            // aliases of the split-toning shadow and highlight wheels
            "ColorGradeShadowHue", "ColorGradeShadowSat", "ColorGradeHighlightHue", "ColorGradeHighlightSat",
            // lens corrections and perspective
            "PerspectiveVertical", "PerspectiveHorizontal", "PerspectiveAspect", "PerspectiveScale",
            "PerspectiveX", "PerspectiveY", "PerspectiveUpright", "LensManualDistortionAmount",
            "VignetteAmount", "AutoLateralCA", "DefringePurpleAmount", "DefringeGreenAmount",
            // camera calibration
            "ShadowTint", "RedHue", "RedSaturation", "GreenHue", "GreenSaturation", "BlueHue", "BlueSaturation",
            // HDR editing (its SDR sliders only matter in this mode)
            "HDREditMode",
            // newer Camera Raw sliders, 0 in every file of the reference set (presumed to do nothing at 0)
            "Glow", "ReshapeAmount",
        ]);
        return [.. names];
    }

    private static Dictionary<string, double> BuildDefaults()
    {
        var d = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (string name in BuildKnownSliders()) d[name] = 0;

        d["Sharpness"] = 40;
        d["SharpenRadius"] = 1;
        d["SharpenDetail"] = 25;
        d["SharpenEdgeMasking"] = 0;
        d["ColorNoiseReduction"] = 25;
        d["ColorNoiseReductionDetail"] = 50;
        d["ColorNoiseReductionSmoothness"] = 50;
        d["LuminanceNoiseReductionDetail"] = 50;
        d["LuminanceNoiseReductionContrast"] = 0;
        d["ParametricShadowSplit"] = 25;
        d["ParametricMidtoneSplit"] = 50;
        d["ParametricHighlightSplit"] = 75;
        d["ColorGradeBlending"] = 50;
        d["ColorGradeBalance"] = 0;
        d["SplitToningBalance"] = 0;
        d["GrainSize"] = 25;
        d["GrainFrequency"] = 50;
        d["PostCropVignetteMidpoint"] = 50;
        d["PostCropVignetteFeather"] = 50;
        d["PostCropVignetteRoundness"] = 0;
        d["PostCropVignetteStyle"] = 1;
        d["PostCropVignetteHighlightContrast"] = 0;
        d["PerspectiveScale"] = 100;
        d["DefringePurpleHueLo"] = 30;
        d["DefringePurpleHueHi"] = 70;
        d["DefringeGreenHueLo"] = 40;
        d["DefringeGreenHueHi"] = 60;
        d["LensProfileDistortionScale"] = 100;
        d["LensProfileVignettingScale"] = 100;
        d["LensProfileChromaticAberrationScale"] = 100;
        d["ColorVariance"] = -50; // a structured one-item list; inferred from the reference set
        return d;
    }

    // Camera Raw writes an unused point-colour slot as a list of -1 values (inferred from the reference set).
    private static bool IsPointColorPlaceholder(string item) =>
        item.Split(',').All(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d == -1);
}
