namespace Mige.Codecs.Dng.Develop.Tone;

/// <summary>
/// The SDR rendering of a Camera Raw HDR edit (<c>crs:HDREditMode</c>), as one curve on sRGB-gamma values,
/// composed last in the tone curve: <c>x − Hdr.SdrStrength · sin²</c> between <c>Hdr.SdrStart</c> and
/// <c>Hdr.SdrEnd</c>. The <c>SDR*</c> sliders that adjust that rendering are not applied.
/// </summary>
public static class HdrSdrCurve
{
    private const int TableSize = 1024;

    /// <summary>The setting that marks an HDR edit.</summary>
    public const string ModeName = "HDREditMode";

    /// <summary>Camera Raw's sliders for the SDR rendering of an HDR edit.</summary>
    public static readonly IReadOnlyList<string> SdrNames = Array.AsReadOnly<string>(
        ["SDRBrightness", "SDRContrast", "SDRClarity", "SDRHighlights", "SDRShadows", "SDRWhites", "SDRBlend"]);

    /// <summary>
    /// The curve: non-decreasing, within [0, 1] (inputs outside it are clamped). Null unless
    /// <see cref="ModeName"/> is non-zero in <paramref name="settings"/> and <c>Hdr.SdrStrength</c> is above 0.
    /// </summary>
    public static Func<double, double>? Build(DevelopSettings settings, DevelopTuning tuning)
    {
        double strength = tuning["Hdr.SdrStrength"];
        if (strength <= 0 || !CameraRawDefaults.IsActive(settings, ModeName)) return null;

        double start = tuning["Hdr.SdrStart"], end = tuning["Hdr.SdrEnd"];
        var table = new double[TableSize];
        double highest = 0;
        for (int i = 0; i < table.Length; i++)
        {
            double x = (double)i / (TableSize - 1);
            // A running maximum, so no coefficients can make the curve turn back.
            highest = Math.Max(highest, Math.Clamp(x - strength * ToneSliders.Bump(x, start, end), 0, 1));
            table[i] = highest;
        }

        return x =>
        {
            double position = Math.Clamp(x, 0, 1) * (TableSize - 1);
            int index = Math.Min((int)position, TableSize - 2);
            return table[index] + (table[index + 1] - table[index]) * (position - index);
        };
    }
}
