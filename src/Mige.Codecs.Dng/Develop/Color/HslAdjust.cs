using DngSharp.Dng.Sdk.Render;

namespace Mige.Codecs.Dng.Develop.Color;

/// <summary>
/// Camera Raw's 24 HSL sliders as one edit of a look table, for <see cref="LookTableBuilder"/>. The hues
/// are the table's HSV hues, split into <see cref="HueBands"/>. The coefficients are the <c>Hsl.*</c>
/// entries of <see cref="DevelopTuning"/>.
/// </summary>
public static class HslAdjust
{
    /// <summary>The sliders the edit applies: hue, saturation, then luminance, each in band order.</summary>
    public static readonly IReadOnlyList<string> Names = Array.AsReadOnly<string>(
    [
        .. HueBands.Names.Select(band => "HueAdjustment" + band),
        .. HueBands.Names.Select(band => "SaturationAdjustment" + band),
        .. HueBands.Names.Select(band => "LuminanceAdjustment" + band),
    ]);

    /// <summary>
    /// The edit for the sliders in <paramref name="s"/>, as for <see cref="LookTableBuilder.Compose"/>. A hue
    /// slider at 100 moves a band's centre halfway to the neighbouring centre, times <c>Hsl.HueStrength</c>.
    /// Luminance weighs less the less saturated the colour is, so greys keep their value. Null when all
    /// 24 are 0 or absent.
    /// <para>
    /// The saturation and value scales are 1 plus the weighted sum of the bands' changes, not a product of
    /// per-band factors: the weights sum to 1, so the same value on every band gives that factor at every hue
    /// (all saturations at -100 give grey, also between two centres).
    /// </para>
    /// </summary>
    public static Func<double, double, double, HueSatMap.HsbModify>? Edit(DevelopSettings s, DevelopTuning t)
    {
        var values = Names.Select(name => Math.Clamp(s.GetDouble(name, 0) / 100, -1, 1)).ToArray();
        if (values.All(value => value == 0)) return null;

        double hueStrength = t["Hsl.HueStrength"];
        double satStrength = t["Hsl.SatStrength"];
        double lumStrength = t["Hsl.LumStrength"];
        double lumSatPower = t["Hsl.LumSatPower"];

        int bands = HueBands.Centres.Count;
        var shifts = new double[bands];
        for (int k = 0; k < bands; k++)
        {
            int to = (k + (values[k] > 0 ? 1 : bands - 1)) % bands;
            double gap = Math.Abs(HueBands.Centres[to] - HueBands.Centres[k]);
            shifts[k] = hueStrength * values[k] * Math.Min(gap, 360 - gap) / 2;
        }

        return (hue, sat, _) =>
        {
            var weights = HueBands.Weights(hue);
            double lumWeight = Math.Pow(sat, lumSatPower);
            double shift = 0, satScale = 1, valScale = 1;
            for (int k = 0; k < bands; k++)
            {
                shift += weights[k] * shifts[k];
                satScale += weights[k] * satStrength * values[bands + k];
                valScale += weights[k] * lumStrength * values[2 * bands + k] * lumWeight;
            }

            return new HueSatMap.HsbModify((float)shift, (float)Math.Max(0, satScale), (float)Math.Max(0, valScale));
        };
    }
}
