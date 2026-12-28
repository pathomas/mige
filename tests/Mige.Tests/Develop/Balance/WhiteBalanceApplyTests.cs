using System.Runtime.InteropServices;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop.Balance;
using Mige.Tests.Support;

namespace Mige.Tests.Develop.Balance;

/// <summary><see cref="WhiteBalanceGains.Apply"/> against the method it replaces, <see cref="ProfileEdits.ApplyGains"/>.</summary>
public sealed class WhiteBalanceApplyTests
{
    // Any bits at all, so every kind of value: negative, denormal, infinite and NaN (quiet and signalling).
    private static PreparedNegative Negative(int width, int height, uint planes, PixelType type = PixelType.Float32, int top = 0, int left = 0)
    {
        var bounds = new DngRect(top, left, top + height, left + width);
        var image = new SimpleImage(bounds, planes, type);
        new Random(width * 100 + height).NextBytes(image.Buffer.AsByteSpan());
        if (type == PixelType.Float32)
        {
            float[] special = [float.NaN, float.NegativeInfinity, float.PositiveInfinity, -0f, 0f, 1f, -0.25f, float.Epsilon, float.MaxValue];
            var samples = image.Buffer.AsTypedSpan<float>();
            for (int i = 0; i < samples.Length; i += 5) samples[i] = special[i / 5 % special.Length];
        }

        return new() { Stage3 = image, Shared = new DngShared(), UncroppedBounds = bounds, Orientation = 1 };
    }

    private static void AssertSame(PreparedNegative n, DngCameraProfile? profile, double red, double blue)
    {
        byte[] before = n.Stage3.Buffer.AsByteSpan().ToArray();
        var expected = new ProfileEdits(RedGain: red, BlueGain: blue).ApplyGains(n, profile);
        var actual = WhiteBalanceGains.Apply(n, profile, red, blue);

        Assert.Equal(ReferenceEquals(expected, n), ReferenceEquals(actual, n));
        Assert.Equal(expected.Stage3.Bounds, actual.Stage3.Bounds);
        Assert.Equal(expected.Stage3.Planes, actual.Stage3.Planes);
        // As integers, so that a NaN must have the same bits and -0 is not 0.
        Assert.Equal(
            MemoryMarshal.Cast<byte, int>(expected.Stage3.Buffer.AsByteSpan()).ToArray(),
            MemoryMarshal.Cast<byte, int>(actual.Stage3.Buffer.AsByteSpan()).ToArray());
        Assert.True(before.AsSpan().SequenceEqual(n.Stage3.Buffer.AsByteSpan()), "the input changed");
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 5)]
    [InlineData(7, 2)]
    [InlineData(8, 4)]
    [InlineData(17, 3)]
    [InlineData(131, 37)]
    public void The_same_bits_as_dngSharp(int width, int height)
    {
        foreach (uint planes in new uint[] { 3, 4 })
        foreach (var (red, blue) in new[] { (1.7, 0.6), (1.0, 2.3), (0.4, 1.0), (1.0, 1.0), (0.001, 1000.0) })
        {
            AssertSame(Negative(width, height, planes), null, red, blue);
        }
    }

    [Fact]
    public void An_image_that_does_not_start_at_the_origin() => AssertSame(Negative(19, 6, 3, top: 5, left: -3), null, 1.3, 0.8);

    [GoldenFact]
    public void The_same_bits_with_the_camera_white_of_a_profile()
    {
        using var stream = File.OpenRead(GoldenData.SamplePath("21_orientation_6"));
        var n = DngDevelop.Prepare(stream);
        Assert.NotNull(n.Profile);
        Assert.NotEqual(1.0, Stage3Renderer.ResolveCameraWhite(n.Profile, n.Shared)[0]);

        AssertSame(n, null, 1.2, 0.7);
        AssertSame(n, n.Profile.CopyForEdit(), 0.7, 1.9);
    }

    [Fact]
    public void Other_images_are_refused_as_before()
    {
        Assert.Throws<NotSupportedException>(() => WhiteBalanceGains.Apply(Negative(4, 4, 1), null, 2, 1));
        Assert.Throws<NotSupportedException>(() => WhiteBalanceGains.Apply(Negative(4, 4, 3, PixelType.UInt16), null, 2, 1));
    }
}
