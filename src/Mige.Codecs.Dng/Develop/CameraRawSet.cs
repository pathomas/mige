using System.Globalization;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Codecs.Dng.Develop.Tone;

namespace Mige.Codecs.Dng.Develop;

/// <summary>The <c>--set Name=value</c> assignments that <c>mige</c> and DevelopFit accept.</summary>
public static class CameraRawSet
{
    // --set names outside CameraRawDefaults.KnownSliders: the crop, the white balance, the modifiers of
    // sharpening and colour noise reduction, the parametric curve's split points (ToneCurvePanel.SplitNames),
    // and M9's grayscale, B&W mix and the modifiers of the effects and luminance noise reduction.
    private static readonly HashSet<string> ExtraSetNames = new(StringComparer.Ordinal)
    {
        "HasCrop", "CropTop", "CropLeft", "CropBottom", "CropRight", "WhiteBalance",
        "SharpenRadius", "SharpenDetail", "SharpenEdgeMasking", "ColorNoiseReductionDetail", "ColorNoiseReductionSmoothness",
        "ParametricShadowSplit", "ParametricMidtoneSplit", "ParametricHighlightSplit",
        "ConvertToGrayscale",
        "GrayMixerRed", "GrayMixerOrange", "GrayMixerYellow", "GrayMixerGreen", "GrayMixerAqua", "GrayMixerBlue",
        "GrayMixerPurple", "GrayMixerMagenta",
        "PostCropVignetteMidpoint", "PostCropVignetteFeather", "PostCropVignetteRoundness", "PostCropVignetteStyle",
        "PostCropVignetteHighlightContrast", "GrainSize", "GrainFrequency",
        "ColorGradeBlending", "SplitToningBalance", "ColorGradeBalance",
        "LuminanceNoiseReductionDetail", "LuminanceNoiseReductionContrast",
    };

    // Camera Raw's range of each tone and colour slider and each M9 slider and modifier the plan applies; a --set
    // value outside it is a usage error. A file's value is clamped to the same range, with a note.
    private static readonly Dictionary<string, (double Min, double Max)> Ranges = BuildRanges();

    /// <summary>The range a numeric <c>--set</c> value must lie in, when the name has one.</summary>
    public static bool TryGetRange(string name, out double min, out double max)
    {
        bool known = Ranges.TryGetValue(name, out var range);
        (min, max) = range;
        return known;
    }

    private static Dictionary<string, (double, double)> BuildRanges()
    {
        var r = new Dictionary<string, (double, double)>(StringComparer.Ordinal);
        void Add((double, double) range, params string[] names)
        {
            foreach (string name in names) r[name] = range;
        }

        Add((-DevelopSliders.Limit, DevelopSliders.Limit),
            [.. ToneSliders.Names, .. ToneCurvePanel.ParametricNames, .. ColorSliders.Names, .. HslAdjust.Names]);
        Add((-100, 100), "Texture", "Clarity2012", "Dehaze", "PostCropVignetteAmount", "PostCropVignetteRoundness",
            "SplitToningBalance", "ColorGradeBalance",
            "ColorGradeShadowLum", "ColorGradeMidtoneLum", "ColorGradeHighlightLum", "ColorGradeGlobalLum");
        Add((0, 100), "LuminanceSmoothing", "LuminanceNoiseReductionDetail", "LuminanceNoiseReductionContrast",
            "PostCropVignetteMidpoint", "PostCropVignetteFeather", "PostCropVignetteHighlightContrast",
            "GrainAmount", "GrainSize", "GrainFrequency", "ColorGradeBlending",
            "SplitToningShadowSaturation", "SplitToningHighlightSaturation", "ColorGradeShadowSat",
            "ColorGradeMidtoneSat", "ColorGradeHighlightSat", "ColorGradeGlobalSat");
        Add((0, 360), "SplitToningShadowHue", "SplitToningHighlightHue", "ColorGradeShadowHue", "ColorGradeMidtoneHue",
            "ColorGradeHighlightHue", "ColorGradeGlobalHue");
        Add((1, 3), "PostCropVignetteStyle");
        Add((GrayscaleMix.MixerMin, GrayscaleMix.MixerMax), [.. GrayscaleMix.Names]);
        return r;
    }

    /// <summary>
    /// Splits and checks one <c>Name=value</c>: the name is one of <see cref="CameraRawDefaults.KnownSliders"/>,
    /// the crop, <c>WhiteBalance</c>, a detail modifier, a parametric split, <c>ConvertToGrayscale</c>, a B&amp;W
    /// mix value or an effect modifier; the value is a finite invariant number (0 to 100 for a split, in Camera
    /// Raw's range for a tone or colour slider or an M9 slider or modifier, see <see cref="TryGetRange"/>, and
    /// 1, 2 or 3 for the vignette style), True/False for <c>HasCrop</c> and <c>ConvertToGrayscale</c>
    /// (normalised) and non-empty for <c>WhiteBalance</c> ("As Shot" normalised).
    /// </summary>
    /// <param name="error">What is wrong, worded for the <c>--set</c> option, when the result is false.</param>
    public static bool TryParse(string text, out string name, out string value, out string? error)
    {
        name = value = string.Empty;
        error = null;
        int eq = text.IndexOf('=');
        if (eq <= 0)
        {
            error = $"--set expects Name=value, got '{text}'";
            return false;
        }

        name = text[..eq];
        value = text[(eq + 1)..];
        if (!CameraRawDefaults.KnownSliders.Contains(name) && !ExtraSetNames.Contains(name))
        {
            error = $"unknown setting '{name}'; see README for supported names";
            return false;
        }

        switch (name)
        {
            case "WhiteBalance":
                if (value.Length == 0)
                {
                    error = "--set WhiteBalance expects a value, e.g. 'As Shot' or 'Daylight'";
                    return false;
                }
                // Camera Raw writes exactly "As Shot"; accept it in any case so it reads as the default.
                if (string.Equals(value, "As Shot", StringComparison.OrdinalIgnoreCase)) value = "As Shot";
                break;
            case "HasCrop" or "ConvertToGrayscale":
                if (bool.TryParse(value, out bool b)) value = b ? "True" : "False";
                else
                {
                    error = $"--set {name} expects True or False";
                    return false;
                }
                break;
            default:
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || !double.IsFinite(d))
                {
                    error = $"--set {name} expects a number, got '{value}'";
                    return false;
                }
                if (ToneCurvePanel.SplitNames.Contains(name) && d is < 0 or > 100)
                {
                    error = $"--set {name} expects a number from 0 to 100, got '{value}'";
                    return false;
                }
                if (TryGetRange(name, out double min, out double max) && (d < min || d > max))
                {
                    error = string.Create(CultureInfo.InvariantCulture, $"--set {name} expects a number from {min} to {max}, got '{value}'");
                    return false;
                }
                if (name == "PostCropVignetteStyle" && d != Math.Floor(d))
                {
                    error = $"--set {name} expects 1, 2 or 3, got '{value}'";
                    return false;
                }
                break;
        }

        return true;
    }
}
