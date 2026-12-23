using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;

namespace Mige.Codecs.Dng.Develop.Tone;

/// <summary>
/// Puts a curve on sRGB-gamma values after the profile's base tone curve, the placement dngSharp gives a
/// look's curve, so both render backends run it as an ordinary <c>ProfileToneCurve</c>.
/// </summary>
public static class ProfileToneCurve
{
    private const int PointCount = 1025;

    /// <summary>
    /// A copy of the profile <paramref name="settings"/> renders with, whose tone curve is the base curve
    /// followed by <paramref name="gammaCurve"/>. The base is the one dngSharp picks (the profile's curve,
    /// ACR3, or identity for output-referred files). A look's curve is not part of it: dngSharp composes
    /// that after the returned curve. SDR only: values are clamped to [0, 1].
    /// Call it once per plan: with the returned copy as the settings' override, a second call stacks the curves.
    /// </summary>
    /// <param name="n">The negative to be rendered; its profile is not changed.</param>
    /// <param name="settings">The render settings the copy is for.</param>
    /// <param name="gammaCurve">Maps an sRGB-gamma value in [0, 1] to another.</param>
    /// <exception cref="InvalidOperationException">There is no profile, or it is an HDR one.</exception>
    public static DngCameraProfile WithGammaCurve(PreparedNegative n, RenderSettings settings, Func<double, double> gammaCurve)
    {
        ArgumentNullException.ThrowIfNull(n);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(gammaCurve);

        var profile = settings.ProfileOverride ?? n.Profile
            ?? throw new InvalidOperationException("A tone curve needs a camera profile to carry it.");
        if (DngRenderer.IsHdrOutput(n, settings))
        {
            throw new InvalidOperationException("A gamma-space tone curve cannot be applied to an HDR profile.");
        }

        // Without the look: the render applies its curve to the returned one.
        var basePoints = DngRenderer.BuildInputs(n, settings with { Look = null }).CurvePoints;

        // Inputs evenly spaced in gamma, so the points are dense in the shadows.
        var points = new (double Input, double Output)[PointCount];
        double highest = 0;
        for (int i = 0; i < points.Length; i++)
        {
            double x = Stage3Renderer.SrgbLinear((double)i / (PointCount - 1));
            double based = Math.Clamp(HdrToneMapper.EvaluateCurve(x, basePoints), 0, 1);
            double y = Stage3Renderer.SrgbLinear(Math.Clamp(gammaCurve(Stage3Renderer.SrgbGamma(based)), 0, 1));
            highest = Math.Max(highest, y);
            points[i] = (x, highest);
        }

        var copy = profile.CopyForEdit();
        copy.ToneCurve = points;
        return copy;
    }
}
