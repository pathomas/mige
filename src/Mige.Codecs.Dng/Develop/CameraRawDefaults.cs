using System.Globalization;

namespace Mige.Codecs.Dng.Develop;

/// <summary>The value at which each Camera Raw setting does nothing, and which settings Mige reports on.</summary>
public static class CameraRawDefaults
{
    private static readonly string[] Colours = ["Red", "Orange", "Yellow", "Green", "Aqua", "Blue", "Purple", "Magenta"];

    public static IReadOnlyList<string> KnownSliders { get; } = BuildKnownSliders();

    public static IReadOnlyDictionary<string, double> Defaults { get; } = BuildDefaults();

    /// <summary>
    /// True when <paramref name="name"/> is present, numeric (or <c>LensProfileEnable</c> = 1) and
    /// different from its default.
    /// </summary>
    public static bool IsActive(DevelopSettings s, string name)
    {
        switch (name)
        {
            case "Temperature" or "Tint":
                // Only a custom white balance changes the render; the stored value of an as-shot file is not an edit.
                if (s.GetString("WhiteBalance") is not { } wb || wb == "As Shot") return false;
                break;
            case "LensProfileEnable":
                return s.TryGetDouble(name, out double enable) && enable == 1;
        }

        if (!s.TryGetDouble(name, out double value)) return false;

        // Camera Raw's defaults for these are real processing that Mige does not do yet, so any non-zero counts.
        double def = name is "Sharpness" or "ColorNoiseReduction" ? 0 : Defaults.GetValueOrDefault(name, 0);
        return value != def;
    }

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
        d["GrainSize"] = 25;
        d["GrainFrequency"] = 50;
        d["PostCropVignetteMidpoint"] = 50;
        d["PostCropVignetteFeather"] = 50;
        return d;
    }
}
