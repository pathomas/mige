using System.Globalization;

namespace Mige.Codecs.Dng.Develop;

/// <summary>Reads the sliders that run from -100 to 100, for the tone and colour edits.</summary>
internal static class DevelopSliders
{
    internal const double Limit = 100;

    /// <summary>The slider's value / 100, clamped to [-1, 1]; 0 when it is absent or not a number.</summary>
    internal static double Unit(DevelopSettings s, string name) => Math.Clamp(s.GetDouble(name, 0) / Limit, -1, 1);

    /// <summary>One note for each of <paramref name="names"/> whose value <see cref="Unit"/> clamps.</summary>
    internal static void NoteClamped(DevelopSettings s, IEnumerable<string> names, Action<string> note)
    {
        foreach (string name in names)
        {
            if (s.TryGetDouble(name, out double value) && Math.Abs(value) > Limit)
            {
                note(string.Create(CultureInfo.InvariantCulture, $"{name} {value:G} clamped to {Math.CopySign(Limit, value):G}"));
            }
        }
    }
}
