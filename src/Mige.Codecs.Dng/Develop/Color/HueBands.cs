namespace Mige.Codecs.Dng.Develop.Color;

/// <summary>
/// Camera Raw's eight hue bands: how much each band takes part in a hue. Neighbouring bands share the hues
/// between their centres with a raised cosine, so the weights are continuous around the circle.
/// </summary>
public static class HueBands
{
    /// <summary>The band centres in degrees, ascending, in the order of <see cref="Names"/>.</summary>
    public static readonly IReadOnlyList<double> Centres = Array.AsReadOnly<double>([0, 30, 60, 120, 180, 240, 270, 300]);

    /// <summary>The band names, as they end the <c>crs:</c> slider names.</summary>
    public static readonly IReadOnlyList<string> Names =
        Array.AsReadOnly<string>(["Red", "Orange", "Yellow", "Green", "Aqua", "Blue", "Purple", "Magenta"]);

    /// <summary>
    /// The weight of each band at <paramref name="hueDeg"/> (degrees, taken mod 360), in the order of
    /// <see cref="Names"/>. At most the two bands around the hue are non-zero, and they sum to 1.
    /// </summary>
    public static double[] Weights(double hueDeg)
    {
        double hue = hueDeg % 360;
        if (hue < 0) hue += 360;

        // The band at or below the hue; the last one reaches round to Red at 360.
        int k = Centres.Count - 1;
        while (k > 0 && Centres[k] > hue) k--;
        int next = (k + 1) % Centres.Count;
        double end = next == 0 ? 360 : Centres[next];

        double angle = Math.PI / 2 * (hue - Centres[k]) / (end - Centres[k]);
        var weights = new double[Centres.Count];
        weights[k] = Math.Cos(angle) * Math.Cos(angle);
        weights[next] = Math.Sin(angle) * Math.Sin(angle);
        return weights;
    }
}
