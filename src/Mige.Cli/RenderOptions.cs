using System.Globalization;
using DngSharp.Dng.Sdk.Imaging.Profile;
using Mige.Codecs.Dng.Develop;

namespace Mige.Cli;

internal static class RenderOptions
{
    // --set names outside CameraRawDefaults.KnownSliders: the crop, the white balance and the modifiers of
    // sharpening and colour noise reduction.
    private static readonly HashSet<string> ExtraSetNames = new(StringComparer.Ordinal)
    {
        "HasCrop", "CropTop", "CropLeft", "CropBottom", "CropRight", "WhiteBalance",
        "SharpenRadius", "SharpenDetail", "SharpenEdgeMasking", "ColorNoiseReductionDetail", "ColorNoiseReductionSmoothness",
    };

    /// <summary>
    /// Removes the render options (<c>--xmp-develop</c>, <c>--exposure</c>, <c>--recover-highlights</c>,
    /// <c>--linear-negative-exposure</c>, <c>--set</c>, <c>--look-dir</c>) from <paramref name="args"/>.
    /// With none present, <paramref name="options"/> equals <see cref="DngDecodeOptions.Default"/>.
    /// <c>--set</c> and <c>--look-dir</c> imply <c>--xmp-develop</c>.
    /// </summary>
    internal static bool TryExtract(ref string[] args, out DngDecodeOptions options, out string? error)
    {
        options = DngDecodeOptions.Default;
        error = null;

        bool develop = false, recover = false, linear = false;
        double exposure = 0;
        Dictionary<string, string>? overrides = null;
        List<string>? lookDirs = null;
        var rest = new List<string>(args.Length);

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--xmp-develop": develop = true; break;
                case "--recover-highlights": recover = true; break;
                case "--linear-negative-exposure": linear = true; break;
                case "--exposure":
                    if (i + 1 >= args.Length
                        || !double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out exposure)
                        || !double.IsFinite(exposure))
                    {
                        error = "--exposure requires a number (stops), e.g. --exposure +0.5";
                        return false;
                    }
                    i++;
                    if (exposure is < -10 or > 10)
                    {
                        error = "--exposure must be between -10 and 10";
                        return false;
                    }
                    break;
                case "--set":
                    if (i + 1 >= args.Length)
                    {
                        error = "--set requires a value (Name=value)";
                        return false;
                    }
                    if (!TryParseSet(args[++i], out string name, out string value, out error)) return false;
                    (overrides ??= new Dictionary<string, string>(StringComparer.Ordinal))[name] = value;
                    break;
                case "--look-dir":
                    if (i + 1 >= args.Length)
                    {
                        error = "--look-dir requires a value (a directory)";
                        return false;
                    }
                    string dir = args[++i];
                    if (!Directory.Exists(dir))
                    {
                        error = $"look directory not found: {dir}";
                        return false;
                    }
                    (lookDirs ??= []).Add(dir);
                    break;
                default:
                    rest.Add(arg);
                    break;
            }
        }

        if (lookDirs is not null) lookDirs.AddRange(XmpLook.DefaultSearchDirectories);

        options = new DngDecodeOptions(
            ApplyXmpDevelop: develop || overrides is not null || lookDirs is not null,
            Exposure: exposure,
            RecoverHighlights: recover,
            LinearNegativeExposure: linear,
            Overrides: overrides,
            LookDirectories: lookDirs);
        args = [.. rest];
        return true;
    }

    private static bool TryParseSet(string text, out string name, out string value, out string? error)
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
                break;
        }

        return true;
    }
}
