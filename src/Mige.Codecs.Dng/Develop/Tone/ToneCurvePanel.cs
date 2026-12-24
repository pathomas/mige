using System.Globalization;
using DngSharp.Dng.Sdk.Render;

namespace Mige.Codecs.Dng.Develop.Tone;

/// <summary>
/// Camera Raw's tone curve panel as functions on gamma-space values: the parametric curve and the point
/// curves (<c>ToneCurvePV2012</c> and its <c>Red</c>/<c>Green</c>/<c>Blue</c> variants). The coefficients
/// are the <c>Curve.*</c> entries of <see cref="DevelopTuning"/>.
/// </summary>
public static class ToneCurvePanel
{
    private const int TableSize = 4097;
    private const int DecreaseSamples = 1025;

    // Camera Raw's default split points.
    private const double DefaultShadowSplit = 25;
    private const double DefaultMidtoneSplit = 50;
    private const double DefaultHighlightSplit = 75;

    /// <summary>The parametric curve's region sliders, darkest first.</summary>
    public static readonly IReadOnlyList<string> ParametricNames = Array.AsReadOnly<string>(
        ["ParametricShadows", "ParametricDarks", "ParametricLights", "ParametricHighlights"]);

    /// <summary>The parametric curve's split points, in percent, darkest first.</summary>
    public static readonly IReadOnlyList<string> SplitNames = Array.AsReadOnly<string>(
        ["ParametricShadowSplit", "ParametricMidtoneSplit", "ParametricHighlightSplit"]);

    /// <summary>
    /// The parametric curve of <paramref name="settings"/>: non-decreasing, within [0, 1] (inputs outside
    /// it are clamped). Null when all four regions are 0 or absent. <paramref name="problem"/> is set when
    /// the split points are not numbers increasing inside (0, 100) and the default ones are used instead.
    /// </summary>
    public static Func<double, double>? Parametric(DevelopSettings settings, DevelopTuning tuning, out string? problem)
    {
        problem = null;
        double[] amounts = ParametricNames.Select(n => Math.Clamp(settings.GetDouble(n, 0) / 100, -1, 1)).ToArray();
        if (amounts.All(a => a == 0)) return null;

        double s1 = Split(settings, "ParametricShadowSplit", DefaultShadowSplit);
        double s2 = Split(settings, "ParametricMidtoneSplit", DefaultMidtoneSplit);
        double s3 = Split(settings, "ParametricHighlightSplit", DefaultHighlightSplit);
        if (!(0 < s1 && s1 < s2 && s2 < s3 && s3 < 100))
        {
            (s1, s2, s3) = (DefaultShadowSplit, DefaultMidtoneSplit, DefaultHighlightSplit);
            problem = "parametric curve: split points invalid, 25/50/75 used";
        }

        // Each region peaks at its centre and fades to 0 at its neighbours' centres; 0 and 1 stay put.
        double[] bounds = [0, s1 / 100, s2 / 100, s3 / 100, 1];
        double[] centres = [0, .. Enumerable.Range(0, 4).Select(k => (bounds[k] + bounds[k + 1]) / 2), 1];
        double strength = tuning["Curve.ParametricStrength"];

        var table = new double[TableSize];
        double highest = 0;
        for (int i = 0; i < table.Length; i++)
        {
            double x = (double)i / (TableSize - 1);
            double y = x;
            for (int k = 1; k <= 4; k++) y += strength * amounts[k - 1] * Weight(x, centres[k - 1], centres[k], centres[k + 1]);

            // A running maximum, so no amounts can make the curve turn back.
            highest = Math.Max(highest, Math.Clamp(y, 0, 1));
            table[i] = highest;
        }

        return x =>
        {
            double position = Math.Clamp(x, 0, 1) * (TableSize - 1);
            int index = Math.Min((int)position, TableSize - 2);
            return table[index] + (table[index + 1] - table[index]) * (position - index);
        };
    }

    /// <summary>
    /// The point curve <paramref name="name"/> (items <c>"x, y"</c> in 0-255) as native's spline, within
    /// [0, 1] and flat beyond its end points; it may decrease. Null when it is absent or the identity, and
    /// null with <paramref name="problem"/> set when its points are not usable (a scalar value included).
    /// <see cref="CameraRawDefaults.IsActive"/> counts a curve as active exactly when either is non-null.
    /// </summary>
    public static Func<double, double>? Point(DevelopSettings settings, string name, out string? problem)
    {
        problem = null;
        // A scalar value is never a curve, and it wins over a list: a --set value is not dropped silently.
        bool scalar = !string.IsNullOrWhiteSpace(settings.GetString(name));
        if (!settings.Structured.TryGetValue(name, out var curve) && !scalar) return null;

        if (scalar || ParsePoints(curve!.Items) is not { } points)
        {
            problem = $"tone curve {name} ignored: invalid points";
            return null;
        }

        // A diagonal that stops short of 0 or 255 is not the identity: the spline is flat beyond its ends.
        if (points[0].X == 0 && points[^1].X == 1 && points.All(p => p.X == p.Y)) return null;

        var spline = new SplineSolver(points);
        return x => Math.Clamp(spline.Evaluate(x), 0, 1);
    }

    /// <summary>True when <paramref name="curve"/> falls more than one 8-bit code below an earlier value.</summary>
    public static bool Decreases(Func<double, double> curve)
    {
        double highest = double.NegativeInfinity;
        for (int i = 0; i < DecreaseSamples; i++)
        {
            double y = curve((double)i / (DecreaseSamples - 1));
            if (highest - y > 1.0 / 255) return true;
            highest = Math.Max(highest, y);
        }

        return false;
    }

    /// <summary>The curves applied first to last, skipping nulls; null when there are none.</summary>
    public static Func<double, double>? Compose(params Func<double, double>?[] inOrder)
    {
        Func<double, double>? result = null;
        foreach (var next in inOrder)
        {
            if (next is null) continue;
            var first = result;
            result = first is null ? next : x => next(first(x));
        }

        return result;
    }

    // An absent split is the default; a present one that is not a number is NaN, which no order accepts.
    private static double Split(DevelopSettings settings, string name, double fallback) =>
        settings.GetString(name) is null ? fallback : settings.GetDouble(name, double.NaN);

    // sin^2 rising from `from` to `peak`, cos^2 falling from `peak` to `to`, else 0.
    private static double Weight(double x, double from, double peak, double to)
    {
        if (x < from || x > to) return 0;
        double rise = x <= peak ? (x - from) / (peak - from) : 1 + (x - peak) / (to - peak);
        double sine = Math.Sin(Math.PI / 2 * rise);
        return sine * sine;
    }

    // The points scaled to [0, 1], or null unless there are at least two, all in 0-255, with x strictly increasing.
    private static (double X, double Y)[]? ParsePoints(IReadOnlyList<string> items)
    {
        if (items.Count < 2) return null;
        var points = new (double X, double Y)[items.Count];
        for (int i = 0; i < points.Length; i++)
        {
            if (items[i].Split(',') is not [var first, var second]
                || Coordinate(first) is not { } x
                || Coordinate(second) is not { } y
                || (i > 0 && x <= points[i - 1].X))
            {
                return null;
            }

            points[i] = (x, y);
        }

        return points;
    }

    private static double? Coordinate(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 0 && v <= 255
            ? v / 255
            : null;
}
