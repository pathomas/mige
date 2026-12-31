using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng.Develop.Tone;

namespace Mige.Codecs.Dng.Develop.Color;

/// <summary>
/// Camera Raw's <c>Vibrance</c> and <c>Saturation</c> as one edit of a look table's saturation scale, for
/// <see cref="LookTableBuilder"/>. The coefficients are the <c>Color.*</c> entries of
/// <see cref="DevelopTuning"/>.
/// </summary>
public static class ColorSliders
{
    // The hues, in degrees, that Vibrance changes less, to protect skin.
    private const double SkinStart = 15, SkinEnd = 55;

    /// <summary>The sliders the edit applies.</summary>
    public static readonly IReadOnlyList<string> Names = Array.AsReadOnly<string>(["Vibrance", "Saturation"]);

    /// <summary>
    /// The edit for the sliders in <paramref name="settings"/>, as for <see cref="LookTableBuilder.Compose"/>:
    /// it scales saturation by a factor that is never negative and leaves hue and value alone. Vibrance
    /// weighs less the more saturated the colour is, and has a separate strength below 0. Null when both
    /// are 0 or absent.
    /// </summary>
    public static Func<double, double, double, HueSatMap.HsbModify>? Build(DevelopSettings settings, DevelopTuning tuning)
    {
        double vibrance = DevelopSliders.Unit(settings, "Vibrance");
        double saturation = DevelopSliders.Unit(settings, "Saturation");
        if (vibrance == 0 && saturation == 0) return null;

        double saturationStrength = tuning["Color.SaturationStrength"];
        double vibranceStrength = tuning[vibrance < 0 ? "Color.VibranceNegativeStrength" : "Color.VibranceStrength"];
        double falloff = tuning["Color.VibranceFalloff"];
        double skinProtect = tuning["Color.VibranceSkinProtect"];

        // Camera Raw's Vibrance grows faster than the slider: +100 does over four times what +50 does.
        double amount = vibrance > 0 ? Math.Pow(vibrance, tuning["Color.VibrancePower"]) : vibrance;

        double overall = Math.Max(0, 1 + saturationStrength * saturation);

        return (hue, sat, _) =>
        {
            double skin = 1 - skinProtect * ToneSliders.Bump(hue, SkinStart, SkinEnd);
            double weighted = Math.Max(0, 1 + vibranceStrength * amount * Math.Pow(Math.Max(0, 1 - sat), falloff) * skin);
            return new HueSatMap.HsbModify(0, (float)(overall * weighted), 1);
        };
    }
}
