using System.Globalization;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng.Develop.Post;

namespace Mige.Codecs.Dng.Develop.Color;

/// <summary>
/// Camera Raw's grayscale conversion and its B&amp;W mix (<c>GrayMixer*</c>) as one edit of a look table, for
/// <see cref="LookTableBuilder"/>: saturation goes to 0 and the value is scaled to the colour's ProPhoto
/// luminance, raised or lowered per <see cref="HueBands"/> band by the mixer. The coefficients are the
/// <c>Bw.*</c> entries of <see cref="DevelopTuning"/>.
/// </summary>
public static class GrayscaleMix
{
    // ProPhoto RGB (ROMM) luminance weights: the Y row of its RGB to XYZ (D50) matrix.
    private const double ProPhotoRed = 0.2880402, ProPhotoGreen = 0.7118741, ProPhotoBlue = 0.0000857;

    // Camera Raw's range of a mixer slider.
    public const double MixerMin = -200, MixerMax = 200;

    private const string Grayscale = "ConvertToGrayscale";

    /// <summary>The mixer sliders, in band order.</summary>
    public static readonly IReadOnlyList<string> Names =
        Array.AsReadOnly<string>([.. HueBands.Names.Select(band => "GrayMixer" + band)]);

    /// <summary>
    /// The 8 mixer values, in the order of <see cref="Names"/>, when grayscale is on (<c>crs:ConvertToGrayscale</c>
    /// True, or the look's <see cref="CreativeLook.Unsupported"/> holds <c>ConvertToGrayscale</c>), else null.
    /// Per colour the top-level <c>GrayMixer&lt;colour&gt;</c> wins, then the look's parameter (read from
    /// <paramref name="packet"/> by <see cref="LookParameters.Read"/>), then 0. The values are not clamped.
    /// A <c>ConvertToGrayscale</c> in <paramref name="overrides"/> (<c>--set</c>, already applied to
    /// <paramref name="s"/>) beats the look, so <c>--set ConvertToGrayscale=False</c> turns a look's grayscale off;
    /// a file value of False next to a look that turns grayscale on does not.
    /// </summary>
    public static double[]? Mixer(DevelopSettings s, CreativeLook? look, ReadOnlySpan<byte> packet,
        IReadOnlyDictionary<string, string>? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        bool fromLook = look?.Unsupported?.Contains(Grayscale) == true && overrides?.ContainsKey(Grayscale) != true;
        if (!s.GetBool(Grayscale) && !fromLook) return null;

        var parameters = look is null ? null : LookParameters.Read(packet);
        var mixer = new double[Names.Count];
        for (int i = 0; i < mixer.Length; i++)
        {
            if (s.TryGetDouble(Names[i], out double top))
            {
                mixer[i] = top;
            }
            else if (parameters is not null && parameters.TryGetValue(Names[i], out string? text)
                && double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double fromParameters)
                && double.IsFinite(fromParameters))
            {
                mixer[i] = fromParameters;
            }
        }

        return mixer;
    }

    /// <summary>
    /// The edit at a cell of the look table, as for <see cref="LookTableBuilder.Compose"/>: hue in degrees,
    /// saturation in [0, 1], and the cell's value in the table's value coordinate (encoded for an sRGB table).
    /// The table's space is linear ProPhoto HSV. Saturation goes to 0; the linear value is scaled by
    /// k = Yrel·(1 + Bw.MixStrength·s^Bw.MixSatPower·Σ w_i(h)·M_i/100), floored at 0, where Yrel is the
    /// ProPhoto luminance of (h, s, 1). For an sRGB-encoded table the value scale is the one that gives k on the
    /// linear value at <paramref name="val01"/>. A grey (s = 0) keeps its value.
    /// </summary>
    /// <param name="mixer">The 8 mixer values (-200 to 200), in the order of <see cref="Names"/>.</param>
    public static HueSatMap.HsbModify Edit(double hueDeg, double sat01, double val01, double[] mixer,
        DevelopTuning tuning, ProfileTableEncoding encoding)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        ArgumentNullException.ThrowIfNull(tuning);
        if (mixer.Length != Names.Count) throw new ArgumentException($"expected {Names.Count} mixer values", nameof(mixer));

        double sat = Math.Clamp(sat01, 0, 1);
        var (r, g, b) = HsvToRgb(hueDeg, sat);
        double luminance = ProPhotoRed * r + ProPhotoGreen * g + ProPhotoBlue * b;

        var weights = HueBands.Weights(hueDeg);
        double mix = 0;
        for (int i = 0; i < weights.Length; i++) mix += weights[i] * mixer[i] / 100;

        // A grey is not mixed, also when the power is 0 (0^0 would be 1).
        double satWeight = sat == 0 ? 0 : Math.Pow(sat, tuning["Bw.MixSatPower"]);
        double k = Math.Max(0, luminance * (1 + tuning["Bw.MixStrength"] * satWeight * mix));

        if (encoding == ProfileTableEncoding.Linear || val01 <= 0)
        {
            // At an encoded value of 0 the sRGB curve is linear, so the scale is k there too.
            return new HueSatMap.HsbModify(0, 0, (float)k);
        }

        return new HueSatMap.HsbModify(0, 0, (float)(PostPixels.Gamma((float)(k * PostPixels.Linear((float)val01))) / val01));
    }

    // The RGB of the HSV colour (hue in degrees, saturation, value 1).
    private static (double R, double G, double B) HsvToRgb(double hueDeg, double sat)
    {
        double h = hueDeg % 360;
        if (h < 0) h += 360;
        h /= 60;
        int sector = Math.Min((int)h, 5);
        double f = h - sector;
        double p = 1 - sat, q = 1 - sat * f, t = 1 - sat * (1 - f);
        return sector switch
        {
            0 => (1, t, p),
            1 => (q, 1, p),
            2 => (p, 1, t),
            3 => (p, q, 1),
            4 => (t, p, 1),
            _ => (1, p, q),
        };
    }
}
