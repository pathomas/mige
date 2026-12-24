using System.Globalization;

namespace Mige.Codecs.Dng.Develop.Detail;

// How the detail steps read their settings, so that they clamp and word their notes alike.
internal static class DetailSettings
{
    /// <summary>The clamped value of an optional setting; the fallback when it is absent or not a number.</summary>
    public static double Modifier(DevelopSettings s, string name, double fallback, double min, double max,
        Action<string> note)
    {
        if (s.GetString(name) is null) return fallback;
        if (s.TryGetDouble(name, out double value)) return Clamp(name, value, min, max, note);
        note(string.Create(CultureInfo.InvariantCulture, $"{name} is not a number; using {fallback:G}"));
        return fallback;
    }

    public static double Clamp(string name, double value, double min, double max, Action<string> note)
    {
        double clamped = Math.Clamp(value, min, max);
        if (clamped != value)
        {
            note(string.Create(CultureInfo.InvariantCulture, $"{name} {value:G} clamped to {clamped:G}"));
        }

        return clamped;
    }
}
