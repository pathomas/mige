using System.Globalization;
using Mige.Codecs.Dng.Develop.Tone;

namespace Mige.Codecs.Dng.Develop;

/// <summary>The <c>--set Name=value</c> assignments that <c>mige</c> and DevelopFit accept.</summary>
public static class CameraRawSet
{
    // --set names outside CameraRawDefaults.KnownSliders: the crop, the white balance, the modifiers of
    // sharpening and colour noise reduction, and the parametric curve's split points (ToneCurvePanel.SplitNames).
    private static readonly HashSet<string> ExtraSetNames = new(StringComparer.Ordinal)
    {
        "HasCrop", "CropTop", "CropLeft", "CropBottom", "CropRight", "WhiteBalance",
        "SharpenRadius", "SharpenDetail", "SharpenEdgeMasking", "ColorNoiseReductionDetail", "ColorNoiseReductionSmoothness",
        "ParametricShadowSplit", "ParametricMidtoneSplit", "ParametricHighlightSplit",
    };

    /// <summary>
    /// Splits and checks one <c>Name=value</c>: the name is one of <see cref="CameraRawDefaults.KnownSliders"/>,
    /// the crop, <c>WhiteBalance</c>, a detail modifier or a parametric split; the value is a finite invariant number
    /// (0 to 100 for a split),
    /// True/False for <c>HasCrop</c> (normalised) and non-empty for <c>WhiteBalance</c> ("As Shot" normalised).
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
            case "HasCrop":
                if (bool.TryParse(value, out bool b)) value = b ? "True" : "False";
                else
                {
                    error = "--set HasCrop expects True or False";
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
                break;
        }

        return true;
    }
}
