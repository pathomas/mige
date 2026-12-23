using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Pixels;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Core;
using Mige.DevelopFit;
using Mige.Tests.Support;

namespace Mige.Tests.DevelopFit;

public sealed class ProxyNegativeTests
{
    [Fact]
    public void Factor_one_is_the_same_negative()
    {
        PreparedNegative n = Negative(new DngRect(0, 0, 4, 4));
        Assert.Same(n, ProxyNegative.Downscale(n, 1));
    }

    [GoldenFact]
    public void Proxy_render_matches_the_downscaled_full_render()
    {
        using var stream = File.OpenRead(GoldenData.SamplePath("21_orientation_1"));
        PreparedNegative n = DngDevelop.Prepare(stream);

        DecodedImage full = Render(n);
        DecodedImage proxy = Render(ProxyNegative.Downscale(n, 4));
        DecodedImage expected = ProxyNegative.DownscaleReference(full, 4);

        Assert.Equal((full.Width / 4, full.Height / 4), (proxy.Width, proxy.Height));
        ImageComparison result = ColorMetrics.Compare(proxy, expected);
        Assert.Equal("Compared", result.Status);
        Assert.True(result.MeanDeltaE < 1.0, $"mean deltaE {result.MeanDeltaE}");
    }

    [Fact]
    public void Odd_sizes_drop_the_remainder()
    {
        // 9 wide, 7 high, away from (0, 0); each sample is 100 * plane + 10 * row + col, counted from the origin.
        var bounds = new DngRect(5, 3, 12, 12);
        PreparedNegative n = Negative(bounds);

        SimpleImage stage3 = ProxyNegative.Downscale(n, 2).Stage3;

        Assert.Equal(new DngRect(0, 0, 3, 4), stage3.Bounds);
        Assert.Equal(PixelType.Float32, stage3.PixelType);
        Assert.Equal(3u, stage3.Planes);
        ReadOnlySpan<float> samples = stage3.Buffer.AsTypedSpan<float>();
        for (int row = 0; row < 3; row++)
        for (int col = 0; col < 4; col++)
        for (uint plane = 0; plane < 3; plane++)
        {
            float actual = samples[(int)(stage3.Buffer.OffsetBytes(row, col, plane) / sizeof(float))];
            Assert.Equal(100 * plane + 10 * (2 * row + 0.5f) + (2 * col + 0.5f), actual);
        }
    }

    [Fact]
    public void Reference_is_box_averaged_rounding_half_up()
    {
        // 3x3, factor 2 -> 1x1; the last row and column are dropped. Means: 0.5, 1.25, 1.75.
        var pixels = new byte[3 * 3 * 3];
        Array.Fill(pixels, (byte)200);
        byte[][] block = [[0, 1, 1], [0, 1, 2], [1, 1, 2], [1, 2, 2]];
        for (int i = 0; i < 4; i++) block[i].CopyTo(pixels, (i / 2 * 3 + i % 2) * 3);

        DecodedImage result = ProxyNegative.DownscaleReference(new DecodedImage(3, 3, pixels), 2);

        Assert.Equal((1, 1), (result.Width, result.Height));
        Assert.Equal(new byte[] { 1, 1, 2 }, result.Pixels);
    }

    private static DecodedImage Render(PreparedNegative n) =>
        DngDevelop.Render(n, DevelopSettings.Empty, new DngDecodeOptions(), null, _ => { });

    private static PreparedNegative Negative(DngRect bounds)
    {
        var stage3 = new SimpleImage(bounds, 3, PixelType.Float32);
        Span<float> samples = stage3.Buffer.AsTypedSpan<float>();
        for (int row = bounds.T; row < bounds.B; row++)
        for (int col = bounds.L; col < bounds.R; col++)
        for (uint plane = 0; plane < 3; plane++)
        {
            samples[(int)(stage3.Buffer.OffsetBytes(row, col, plane) / sizeof(float))] =
                100 * plane + 10 * (row - bounds.T) + (col - bounds.L);
        }

        return new PreparedNegative { Stage3 = stage3, Shared = new DngShared() };
    }
}
