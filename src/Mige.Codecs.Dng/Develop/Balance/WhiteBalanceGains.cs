using System.Numerics;
using System.Runtime.InteropServices;
using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Render;

namespace Mige.Codecs.Dng.Develop.Balance;

/// <summary>
/// White balance as red and blue camera gains (green is the reference): the as-shot camera neutral over
/// the camera neutral of the target white, both built from dngSharp's interpolated colour matrix. The
/// gains are for <see cref="Apply"/>, which keeps the exposure and the camera-white clip.
/// <see cref="For"/> and <see cref="AsShot"/> throw <see cref="ArgumentException"/> when the profile has no colour matrix.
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

    /// <summary>
    /// <paramref name="negative"/> with the gains applied to a copy of its Stage 3, or itself when both are 1. The same
    /// samples as dngSharp's <see cref="ProfileEdits.ApplyGains"/>, which works on one thread and one sample at a time:
    /// the first three planes are multiplied by the gain times a common factor, which keeps the camera white's
    /// largest entry at 1 and so the exposure unchanged; any other plane is copied.
    /// </summary>
    /// <param name="profile">The profile the render uses, which decides the camera white; null for the file's own.</param>
    public static PreparedNegative Apply(PreparedNegative negative, DngCameraProfile? profile, double red, double blue)
    {
        if (red == 1 && blue == 1) return negative;
        var source = negative.Stage3;
        if (source.PixelType != PixelType.Float32 || source.Planes < 3)
        {
            throw new NotSupportedException("White-balance gains need a Float32 image with at least three planes.");
        }

        double[] gains = [red, 1, blue];
        var white = Stage3Renderer.ResolveCameraWhite(profile ?? negative.Profile, negative.Shared);
        double common = 0;
        for (int i = 0; i < 3; i++) common = Math.Max(common, white[i] / gains[i]);

        // A SimpleImage holds one plane after the other, each row by row without gaps.
        var image = new SimpleImage(source.Bounds, source.Planes, source.PixelType);
        int width = (int)source.Bounds.W, height = (int)source.Bounds.H;
        Parallel.For(0, (int)source.Planes * height, row =>
        {
            var from = source.Buffer.AsTypedSpan<float>().Slice(row * width, width);
            var to = image.Buffer.AsTypedSpan<float>().Slice(row * width, width);
            int plane = row / height;
            if (plane < 3) Multiply(from, (float)(common * gains[plane]), to);
            else from.CopyTo(to);
        });

        return negative.WithStage3(image);
    }

    private static void Multiply(ReadOnlySpan<float> from, float factor, Span<float> to)
    {
        var vectors = MemoryMarshal.Cast<float, Vector<float>>(from);
        var results = MemoryMarshal.Cast<float, Vector<float>>(to);
        for (int i = 0; i < vectors.Length; i++) results[i] = vectors[i] * factor;
        for (int i = vectors.Length * Vector<float>.Count; i < from.Length; i++) to[i] = from[i] * factor;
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

    /// <summary>
    /// The camera values of <paramref name="white"/>, largest 1 and each pinned to [0.001, 1], as the render
    /// builds its camera white (native <c>dng_color_spec</c>). Without the pin an extreme white (2000 K,
    /// tint +150) has a camera value near 0, and so a gain in the hundreds of thousands.
    /// </summary>
    private static (double R, double G, double B) Neutral(DngCameraProfile profile, DngShared shared, XyCoord white)
    {
        var camera = CameraWhitePoint.FindXyzToCamera(profile, shared, white).ColorMatrix * white.ToXyz();
        double max = camera.MaxEntry();
        return (Pin(camera[0]), Pin(camera[1]), Pin(camera[2]));

        double Pin(double value) => Math.Clamp(value / max, 0.001, 1.0);
    }
}
