using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Pixels;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Gpu;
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
    public void Proxy_render_matches_the_downscaled_full_render() => AssertProxyMatches("21_orientation_1", 1.0);

    [GoldenFact]
    public void Gain_map_proxy_matches()
    {
        PreparedNegative n = AssertProxyMatches("04_PGTM2_per_profile", 1.5);
        Assert.NotNull(n.Profile?.GainMap);
    }

    [GoldenFact]
    public void Semantic_mask_proxy_matches()
    {
        PreparedNegative n = AssertProxyMatches("17_synthetic_rgbtables_weighted", 1.5);
        Assert.NotEmpty(n.SemanticMasks);
        Assert.Null(ProxyNegative.Unsupported(n, 4));
    }

    [GoldenFact]
    public void Transparency_mask_proxy_matches()
    {
        PreparedNegative n = AssertProxyMatches("02_jxl_linear_raw_float", 1.5);
        SimpleImage mask = ProxyNegative.Downscale(n, 4).Mask!;
        SimpleImage stage3 = ProxyNegative.Downscale(n, 4).Stage3;
        Assert.Equal((stage3.Bounds.W, stage3.Bounds.H), (mask.Bounds.W, mask.Bounds.H));
    }

    // Fixture 23's masks are a step and a checkerboard; 22's are ramps.
    [GoldenTheory]
    [InlineData("23_synthetic_rgbtables_oddmask", false)]
    [InlineData("18_synthetic_rgbtables_sequential", true)]
    [InlineData("22_synthetic_rgbtables_halfmask", true)]
    [InlineData("04_PGTM2_per_profile", true)]
    public void Hard_edged_semantic_masks_have_no_proxy(string sample, bool supported)
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(sample));

        string? reason = ProxyNegative.Unsupported(DngDevelop.Prepare(stream), 4);

        Assert.Equal(supported, reason is null);
    }

    [GoldenFact]
    public void Rotated_proxy_matches()
    {
        // Factor 3 leaves a row over, so the choice of dropped edge takes part.
        PreparedNegative n = AssertProxyMatches("21_orientation_6", 1.5, factor: 3);
        Assert.Equal(6u, n.Orientation);
    }

    // A step every 64 columns, off the block boundaries: 1 block in 32 is hard at factor 2, 1 in 8 at factor 8.
    [GoldenFact]
    public void Hard_edges_weigh_more_at_a_larger_factor()
    {
        using var stream = File.OpenRead(GoldenData.SamplePath("17_synthetic_rgbtables_weighted"));
        PreparedNegative golden = DngDevelop.Prepare(stream);
        var image = new SimpleImage(new DngRect(0, 0, 256, 256), 1, PixelType.UInt8);
        Span<byte> samples = image.Buffer.AsByteSpan();
        for (int i = 0; i < samples.Length; i++) samples[i] = (byte)((i % 256 + 31) / 64 % 2 * 255);
        var n = new PreparedNegative
        {
            Stage3 = golden.Stage3,
            Shared = golden.Shared,
            Profile = golden.Profile,
            SemanticMasks = [new SemanticMask { Name = golden.SemanticMasks[0].Name, Image = image }],
        };

        Assert.Null(ProxyNegative.Unsupported(n, 2));
        Assert.NotNull(ProxyNegative.Unsupported(n, 8));
    }

    // The image reaches the frame's bottom right corner, with a frame origin and a Stage 3 origin that no
    // factor divides: the worst case for rounding. dngSharp throws for a pixel outside its mask grid.
    [Fact]
    public void Proxy_stays_inside_its_frame()
    {
        for (int factor = 2; factor <= 8; factor++)
        for (int width = 16; width < 32; width++)
        for (int margin = 0; margin < 9; margin++)
        for (uint orientation = 1; orientation <= 8; orientation++)
        {
            var frame = new DngRect(3, 5, 3 + width + margin, 5 + width + margin);
            var n = new PreparedNegative
            {
                Stage3 = new SimpleImage(new DngRect(0, 0, width, width), 3, PixelType.Float32),
                Shared = new DngShared(),
                Orientation = orientation,
                UncroppedBounds = frame,
                Stage3OriginX = 7,
                Stage3OriginY = 7,
                CropOffsetX = margin - 2,
                CropOffsetY = margin - 4,
            };
            Assert.Null(ProxyNegative.Unsupported(n, factor));

            PreparedNegative proxy = ProxyNegative.Downscale(n, factor);

            DngRect scaled = proxy.UncroppedBounds;
            int x = proxy.CropOffsetX + proxy.Stage3OriginX - scaled.L;
            int y = proxy.CropOffsetY + proxy.Stage3OriginY - scaled.T;
            Assert.InRange(x, 0, (int)scaled.W - (int)proxy.Stage3.Bounds.W);
            Assert.InRange(y, 0, (int)scaled.H - (int)proxy.Stage3.Bounds.H);
        }
    }

    // A 9x7 image, factor 2: one column and one row are left over. Dropping the upright bottom and right
    // of the rotated image says which sensor edges the proxy has to drop.
    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    [InlineData(5u)]
    [InlineData(6u)]
    [InlineData(7u)]
    [InlineData(8u)]
    public void Remainder_is_dropped_from_the_upright_bottom_and_right(uint orientation)
    {
        var sensor = new byte[9 * 7 * 3];
        for (int i = 0; i < 9 * 7; i++) (sensor[i * 3], sensor[i * 3 + 1]) = ((byte)(i / 9), (byte)(i % 9));
        var (upright, width, height) = OrientedImage.Rotate(sensor, 9, 7, 3, DngOrientation.FromTiff(orientation));
        int firstRow = int.MaxValue, firstCol = int.MaxValue;
        for (int y = 0; y < height / 2 * 2; y++)
        for (int x = 0; x < width / 2 * 2; x++)
        {
            firstRow = Math.Min(firstRow, upright[(y * width + x) * 3]);
            firstCol = Math.Min(firstCol, upright[(y * width + x) * 3 + 1]);
        }

        PreparedNegative n = Negative(new DngRect(0, 0, 7, 9), orientation);

        SimpleImage stage3 = ProxyNegative.Downscale(n, 2).Stage3;

        Assert.Equal(10 * (firstRow + 0.5f) + (firstCol + 0.5f), stage3.Buffer.AsTypedSpan<float>()[0]);
    }

    [Fact]
    public void Transparency_mask_is_averaged_with_the_image()
    {
        // An 8-bit mask the size of Stage 3.
        var bounds = new DngRect(0, 0, 2, 4);
        var mask = new SimpleImage(bounds, 1, PixelType.UInt8);
        new byte[] { 255, 255, 0, 0, 255, 255, 0, 255 }.CopyTo(mask.Buffer.AsByteSpan());
        PreparedNegative n = Negative(bounds, mask: mask);

        SimpleImage result = ProxyNegative.Downscale(n, 2).Mask!;

        Assert.Equal(new DngRect(0, 0, 1, 2), result.Bounds);
        Assert.Equal(PixelType.UInt16, result.PixelType);
        Assert.Equal(new ushort[] { 65535, 16384 }, result.Buffer.AsTypedSpan<ushort>().ToArray()); // 16383.75 for the quarter
        Assert.Null(ProxyNegative.Unsupported(n, 4));
    }

    [Fact]
    public void A_proxy_mask_is_uint16()
    {
        // Two 4x4 blocks: the left one half 255 and half 0, the right one 0 but for one sample.
        var bounds = new DngRect(0, 0, 4, 8);
        var mask = new SimpleImage(bounds, 1, PixelType.UInt8);
        Span<byte> samples = mask.Buffer.AsByteSpan();
        samples.Clear();
        for (int row = 0; row < 4; row++) samples.Slice(row * 8, 2).Fill(255);
        samples[4] = 1;

        SimpleImage result = ProxyNegative.Downscale(Negative(bounds, mask: mask), 4).Mask!;

        Assert.Equal(PixelType.UInt16, result.PixelType);
        Assert.Equal(new DngRect(0, 0, 1, 2), result.Bounds);
        // 0.5 * 65535 = 32767.5, rounded away from zero; 65535 / 255 / 16 = 16.06.
        Assert.Equal(new ushort[] { 32768, 16 }, result.Buffer.AsTypedSpan<ushort>().ToArray());
    }

    [Fact]
    public void A_uint16_mask_rounds_its_midpoint_away_from_zero()
    {
        // One factor 2 block of a UInt16 mask, {0, 0, 0, 2}: the mean is 0.5 / 65535 exactly, 0.5 on the UInt16
        // scale, which rounds to 1 away from zero and to 0 to even.
        var bounds = new DngRect(0, 0, 2, 2);
        var mask = new SimpleImage(bounds, 1, PixelType.UInt16);
        new ushort[] { 0, 0, 0, 2 }.CopyTo(mask.Buffer.AsTypedSpan<ushort>());

        SimpleImage result = ProxyNegative.Downscale(Negative(bounds, mask: mask), 2).Mask!;

        Assert.Equal(PixelType.UInt16, result.PixelType);
        Assert.Equal(new ushort[] { 1 }, result.Buffer.AsTypedSpan<ushort>().ToArray());
    }

    [Fact]
    public void Half_round_trips_within_its_precision()
    {
        float[] values = [0, 1e-3f, 0.5f, 1, 4, 16];
        var image = new SimpleImage(new DngRect(0, 0, 1, 2), 3, PixelType.Float32);
        Span<float> samples = image.Buffer.AsTypedSpan<float>();
        for (int i = 0; i < samples.Length; i++) samples[i] = values[i];

        Half[] half = ProxyNegative.ToHalf(image)!;
        var back = new SimpleImage(image.Bounds, image.Planes, PixelType.Float32);
        ProxyNegative.Expand(half, back);

        Assert.Equal(values.Length, half.Length);
        ReadOnlySpan<float> expanded = back.Buffer.AsTypedSpan<float>();
        for (int i = 0; i < values.Length; i++)
        {
            Assert.True(Math.Abs(expanded[i] - values[i]) <= values[i] * Math.Pow(2, -11), $"{values[i]} came back as {expanded[i]}");
        }
    }

    // 02's proxy has values down in Half's subnormal range (below 6.1e-5).
    [GoldenTheory]
    [InlineData("21_orientation_1")]
    [InlineData("02_jxl_linear_raw_float")]
    public void A_half_stage3_renders_within_one_code(string sample)
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(sample));
        PreparedNegative proxy = ProxyNegative.Downscale(DngDevelop.Prepare(stream), 4);
        var expanded = new SimpleImage(proxy.Stage3.Bounds, proxy.Stage3.Planes, PixelType.Float32);

        ProxyNegative.Expand(ProxyNegative.ToHalf(proxy.Stage3)!, expanded);

        DiffStats stats = ImageDiff.Compare(Render(proxy.WithStage3(expanded)), Render(proxy));
        Assert.True(stats.Max <= 1, $"{sample}: Half vs Float32 Stage 3: max {stats.Max}, mean {stats.Mean:0.000}");
    }

    [Theory]
    [InlineData(70000f)]
    [InlineData(-70000f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void An_out_of_range_stage3_stays_float(float value)
    {
        var image = new SimpleImage(new DngRect(0, 0, 2, 2), 3, PixelType.Float32);
        Span<float> samples = image.Buffer.AsTypedSpan<float>();
        samples.Fill(0.25f);
        samples[7] = value;

        Assert.Null(ProxyNegative.ToHalf(image));

        samples[7] = 65504; // Half.MaxValue
        Assert.Equal((Half)65504, ProxyNegative.ToHalf(image)![7]);
    }

    [Fact]
    public void A_uint16_mask_renders_as_the_float_mask()
    {
        var (proxy, floatProxy) = MaskedProxies();

        DecodedImage result = Render(proxy);

        DiffStats stats = ImageDiff.Compare(result, Render(floatProxy));
        Assert.True(stats.Max <= 1, $"UInt16 vs Float32 mask: max {stats.Max}, mean {stats.Mean:0.000}");
        // The mask takes part, so the comparison above says something about it.
        Assert.True(ImageDiff.Compare(result, Render(PreparedNegatives.WithMask(proxy, null))).Max > 50);
    }

    [GpuFact]
    public void A_uint16_mask_renders_on_the_gpu()
    {
        var (proxy, _) = MaskedProxies();
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");
        var plan = DevelopRenderer.Plan(proxy, DevelopSettings.Empty, new DngDecodeOptions());
        Assert.True(gpu.CanRender(plan.Negative, plan.Settings), "GPU backend declines the masked proxy");

        var notes = new List<string>();
        DecodedImage onGpu = DngDevelop.Render(proxy, DevelopSettings.Empty, new DngDecodeOptions(), gpu, notes.Add);

        Assert.DoesNotContain(notes, n => n.Contains(DngDevelop.GpuFallbackMarker));
        DiffStats stats = ImageDiff.Compare(onGpu, Render(proxy));
        Assert.True(stats.Max <= 1, $"GPU vs CPU: max {stats.Max}, mean {stats.Mean:0.000}");
    }

    // A factor 4 proxy of a dark image under an 8-bit mask that takes every alpha, and the same proxy
    // with the mask averaged to Float32, as proxies held it before.
    private static (PreparedNegative Proxy, PreparedNegative FloatProxy) MaskedProxies()
    {
        var bounds = new DngRect(0, 0, 64, 96);
        var stage3 = new SimpleImage(bounds, 3, PixelType.Float32);
        Span<float> samples = stage3.Buffer.AsTypedSpan<float>();
        for (int i = 0; i < samples.Length; i++) samples[i] = i % 89 / 400f;
        var mask = new SimpleImage(bounds, 1, PixelType.UInt8);
        Span<byte> alpha = mask.Buffer.AsByteSpan();
        for (int i = 0; i < alpha.Length; i++) alpha[i] = (byte)(i / 96 * 4 + i % 7);
        var n = new PreparedNegative { Stage3 = stage3, Shared = new DngShared(), UncroppedBounds = bounds, Mask = mask };

        PreparedNegative proxy = ProxyNegative.Downscale(n, 4);
        SimpleImage floatMask = ProxyNegative.BoxAverage(mask, 4, 0, 0, PixelType.Float32);
        Assert.Equal(PixelType.UInt16, proxy.Mask!.PixelType);
        return (proxy, PreparedNegatives.WithMask(proxy, floatMask));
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

    [Fact]
    public void Reference_blocks_start_at_the_offset()
    {
        var pixels = new byte[5 * 4 * 3];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i / 3 * 4); // 4 * (y * 5 + x)
        var image = new DecodedImage(5, 4, pixels);

        DecodedImage proxy = ProxyNegative.DownscaleReference(image, 2, 1, 1);

        // Blocks at (1,1) and (3,1): the means of source pixels {6,7,11,12} and {8,9,13,14}, times 4.
        Assert.Equal((2, 1), (proxy.Width, proxy.Height));
        Assert.Equal([36, 36, 36, 44, 44, 44], proxy.Pixels);
        Assert.Equal((0, 0), Size(ProxyNegative.DownscaleReference(image, 4, 3, 1)));

        static (int, int) Size(DecodedImage i) => (i.Width, i.Height);
    }

    private static PreparedNegative AssertProxyMatches(string sample, double tolerance, int factor = 4)
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(sample));
        PreparedNegative n = DngDevelop.Prepare(stream);

        DecodedImage full = Render(n);
        DecodedImage proxy = Render(ProxyNegative.Downscale(n, factor));
        DecodedImage expected = ProxyNegative.DownscaleReference(full, factor);

        Assert.Equal((full.Width / factor, full.Height / factor), (proxy.Width, proxy.Height));
        ImageComparison result = ColorMetrics.Compare(proxy, expected);
        Assert.Equal("Compared", result.Status);
        Assert.True(result.MeanDeltaE < tolerance, $"{sample}: mean deltaE {result.MeanDeltaE}");
        return n;
    }

    private static DecodedImage Render(PreparedNegative n) =>
        DngDevelop.Render(n, DevelopSettings.Empty, new DngDecodeOptions(), null, _ => { });

    private static PreparedNegative Negative(DngRect bounds, uint orientation = 1, SimpleImage? mask = null)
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

        return new PreparedNegative { Stage3 = stage3, Shared = new DngShared(), Orientation = orientation, Mask = mask };
    }
}
