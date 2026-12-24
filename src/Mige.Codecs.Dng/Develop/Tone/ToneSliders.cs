namespace Mige.Codecs.Dng.Develop.Tone;

/// <summary>
/// Camera Raw's <c>Contrast2012</c>, <c>Highlights2012</c>, <c>Shadows2012</c>, <c>Whites2012</c> and
/// <c>Blacks2012</c> as one global tone curve on sRGB-gamma values. The coefficients are the <c>Tone.*</c>
/// entries of <see cref="DevelopTuning"/>.
/// </summary>
public static class ToneSliders
{
    private const int TableSize = 4097;

    /// <summary>The sliders the curve applies.</summary>
    public static readonly IReadOnlyList<string> Names = Array.AsReadOnly<string>(
        ["Contrast2012", "Highlights2012", "Shadows2012", "Whites2012", "Blacks2012"]);

    /// <summary>
    /// The curve for the sliders in <paramref name="settings"/>: non-decreasing, from and to [0, 1]
    /// (inputs outside it are clamped). Null when all five are 0 or absent.
    /// </summary>
    public static Func<double, double>? Build(DevelopSettings settings, DevelopTuning tuning) => Build(settings, tuning, 0);

    /// <summary>
    /// The curve of <see cref="Build(DevelopSettings, DevelopTuning)"/> with the Shadows and Highlights terms
    /// scaled by 1 − <paramref name="localShare"/>, the share that a local step applies instead. Null when every
    /// term is 0 after scaling.
    /// </summary>
    /// <param name="localShare">In [0, 1]; 0 is the whole global curve.</param>
    public static Func<double, double>? Build(DevelopSettings settings, DevelopTuning tuning, double localShare)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(localShare, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(localShare, 1);
        double globalShare = 1 - localShare;
        double contrast = Slider(settings, "Contrast2012");
        double highlights = Slider(settings, "Highlights2012") * globalShare;
        double shadows = Slider(settings, "Shadows2012") * globalShare;
        double whites = Slider(settings, "Whites2012");
        double blacks = Slider(settings, "Blacks2012");
        if (contrast == 0 && highlights == 0 && shadows == 0 && whites == 0 && blacks == 0) return null;

        double blacksStrength = tuning["Tone.BlacksStrength"], blacksPower = tuning["Tone.BlacksPower"];
        double whitesStrength = tuning["Tone.WhitesStrength"], whitesPower = tuning["Tone.WhitesPower"];
        double shadowsStrength = tuning["Tone.ShadowsStrength"], shadowsEnd = tuning["Tone.ShadowsEnd"];
        double highlightsStrength = tuning["Tone.HighlightsStrength"], highlightsStart = tuning["Tone.HighlightsStart"];
        double pivot = tuning["Tone.ContrastPivot"];
        double gamma = Math.Pow(2, tuning["Tone.ContrastStrength"] * contrast);

        var table = new double[TableSize];
        double highest = 0;
        for (int i = 0; i < table.Length; i++)
        {
            double x = (double)i / (TableSize - 1);
            x += blacksStrength * blacks * Math.Pow(1 - x, blacksPower);
            // Negative blacks can push x below 0, where a fractional power is NaN.
            x += whitesStrength * whites * Math.Pow(Math.Max(x, 0), whitesPower);
            x += shadowsStrength * shadows * Bump(x, 0, shadowsEnd);
            x += highlightsStrength * highlights * Bump(x, highlightsStart, 1);

            x = Math.Clamp(x, 0, 1);
            x = x < pivot
                ? pivot * Math.Pow(x / pivot, gamma)
                : 1 - (1 - pivot) * Math.Pow((1 - x) / (1 - pivot), gamma);

            // A running maximum, so no coefficients can make the curve turn back.
            highest = Math.Max(highest, Math.Clamp(x, 0, 1));
            table[i] = highest;
        }

        return x =>
        {
            double position = Math.Clamp(x, 0, 1) * (TableSize - 1);
            int index = Math.Min((int)position, TableSize - 2);
            return table[index] + (table[index + 1] - table[index]) * (position - index);
        };
    }

    /// <summary><c>sin²(π·(x − a) / (e − a))</c> for x in [a, e], else 0: 0 at both ends, 1 midway.</summary>
    internal static double Bump(double x, double a, double e)
    {
        if (x < a || x > e) return 0;
        double sine = Math.Sin(Math.PI * (x - a) / (e - a));
        return sine * sine;
    }

    /// <summary>True when any of the five sliders is non-zero, so that the curve at share 0 is not null.</summary>
    internal static bool IsActive(DevelopSettings settings) => Names.Any(name => Slider(settings, name) != 0);

    // A slider's value in [-1, 1].
    internal static double Slider(DevelopSettings settings, string name) =>
        Math.Clamp(settings.GetDouble(name, 0) / 100, -1, 1);
}
