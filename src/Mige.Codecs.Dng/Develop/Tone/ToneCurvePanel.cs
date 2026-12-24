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
    /// The parametric curve of <paramref name="settings"/>: strictly increasing from f(0) = 0 to f(1) = 1
    /// (inputs outside [0, 1] are clamped). Null when all four regions are 0 or absent.
    /// <paramref name="problem"/> is set when the split points are not numbers increasing inside (0, 100) and
    /// the default ones are used instead.
    /// </summary>
    /// <remarks>
    /// Each region has a centre <c>c_k</c> halfway between its split points, and 0 and 1 are fixed centres at
    /// the ends. Between neighbouring centres the curve is <c>x + D_j + (D_(j+1) - D_j) sin^2(pi t / 2)</c>,
    /// with <c>t</c> running from 0 to 1 across the gap, so each region's weight peaks at its centre, fades to
    /// 0 at its neighbours' centres, and neighbouring weights sum to 1. The shift <c>D_k</c> of a centre is
    /// the raw shift <c>s = Curve.ParametricStrength * amount / 100</c> bounded by the room the centre has
    /// in the direction it moves: <c>D_k = R tanh(s / R)</c> with <c>R = gap / pi</c>, where gap is the
    /// distance to the next centre above (lifting) or below (darkening). Two neighbours moving toward each
    /// other then close a gap by less than <c>2 gap / pi</c>, which is the most the sin^2 blend (steepest
    /// slope <c>pi / 2</c> times the average) takes before it turns back, so every combination of the
    /// sliders and every valid split stays strictly increasing. For small amounts <c>D_k</c> is the raw
    /// shift (tanh(u) ~ u), the unbounded formula of M8 Part A; the default splits give a shadow or
    /// highlight centre 0.04 of room toward its end and 0.08 toward the middle.
    /// </remarks>
    public static Func<double, double>? Parametric(DevelopSettings settings, DevelopTuning tuning, out string? problem) =>
        Parametric(settings, tuning, out problem, out _);

    /// <summary>
    /// <see cref="Parametric(DevelopSettings, DevelopTuning, out string?)"/>, with <paramref name="flattened"/>
    /// true when the table's running maximum had to hold a value (a guard: the curve is increasing by
    /// construction, so this means a numerical failure that the caller notes).
    /// </summary>
    public static Func<double, double>? Parametric(DevelopSettings settings, DevelopTuning tuning, out string? problem, out bool flattened)
    {
        problem = null;
        flattened = false;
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

        double[] bounds = [0, s1 / 100, s2 / 100, s3 / 100, 1];
        double[] centres = [0, .. Enumerable.Range(0, 4).Select(k => (bounds[k] + bounds[k + 1]) / 2), 1];
        double strength = tuning["Curve.ParametricStrength"];

        // The bounded shift of each centre; the ends stay put.
        var shifts = new double[centres.Length];
        for (int k = 1; k <= 4; k++)
        {
            double raw = strength * amounts[k - 1];
            double gap = raw >= 0 ? centres[k + 1] - centres[k] : centres[k] - centres[k - 1];
            double room = gap / Math.PI;
            shifts[k] = room * Math.Tanh(raw / room);
        }

        var table = new double[TableSize];
        double highest = 0;
        int j = 0;
        for (int i = 0; i < table.Length; i++)
        {
            double x = (double)i / (TableSize - 1);
            while (j < centres.Length - 2 && x > centres[j + 1]) j++;
            double t = (x - centres[j]) / (centres[j + 1] - centres[j]);
            double blend = Math.Sin(Math.PI / 2 * t);
            double y = x + shifts[j] + (shifts[j + 1] - shifts[j]) * blend * blend;

            // A guard only: the curve cannot turn back or leave [0, 1], so this holds nothing in exact arithmetic.
            double clamped = Math.Clamp(y, 0, 1);
            if (clamped < highest || clamped != y) flattened = true;
            highest = Math.Max(highest, clamped);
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
