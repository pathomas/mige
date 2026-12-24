using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Render;

namespace Mige.Codecs.Dng.Develop.Balance;

/// <summary>
/// White balance as red and blue camera gains (green is the reference): the as-shot camera neutral over
/// the camera neutral of the target white, both built from dngSharp's interpolated colour matrix. The
/// gains are for <see cref="ProfileEdits.ApplyGains"/>, which keeps the exposure and the camera-white clip.
/// Both methods throw <see cref="ArgumentException"/> when the profile has no colour matrix.
/// </summary>
public static class WhiteBalanceGains
{
    /// <summary>The red and blue gains that move the as-shot white to <paramref name="target"/>.</summary>
    public static (double Red, double Blue) For(DngCameraProfile profile, DngShared shared, DngTemperature target)
    {
        var asShot = Neutral(profile, shared, AsShotWhite(profile, shared));
        var wanted = Neutral(profile, shared, target.GetXy());
        double green = asShot.G / wanted.G;
        return (asShot.R / wanted.R / green, asShot.B / wanted.B / green);
    }

    /// <summary>The temperature and tint of the white the render uses when the white balance is As Shot.</summary>
    public static DngTemperature AsShot(DngCameraProfile profile, DngShared shared)
    {
        var temperature = new DngTemperature();
        temperature.SetXy(AsShotWhite(profile, shared));
        return temperature;
    }

    private static XyCoord AsShotWhite(DngCameraProfile profile, DngShared shared) =>
        Stage3Renderer.ResolveWhiteXy(profile, shared)
        ?? throw new ArgumentException("White balance needs a profile with a colour matrix.", nameof(profile));

    /// <summary>The camera values of <paramref name="white"/>, largest 1, as AsShotNeutral states them.</summary>
    private static (double R, double G, double B) Neutral(DngCameraProfile profile, DngShared shared, XyCoord white)
    {
        var camera = CameraWhitePoint.FindXyzToCamera(profile, shared, white).ColorMatrix * white.ToXyz();
        double max = camera.MaxEntry();
        return (camera[0] / max, camera[1] / max, camera[2] / max);
    }
}
