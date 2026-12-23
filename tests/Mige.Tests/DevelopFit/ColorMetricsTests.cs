using Mige.Core;
using Mige.DevelopFit;
using SkiaSharp;

namespace Mige.Tests.DevelopFit;

public sealed class ColorMetricsTests
{
    // Sharma, Wu & Dalal (2005) test data, pairs 1, 17 and 25.
    [Theory]
    [InlineData(50.0000, 2.6772, -79.7751, 50.0000, 0.0000, -82.7485, 2.0425)]
    [InlineData(50.0000, 2.5000, 0.0000, 73.0000, 25.0000, -18.0000, 27.1492)]
    [InlineData(60.2574, -34.0099, 36.2677, 60.4626, -34.1751, 39.4387, 1.2644)]
    public void DeltaE2000_matches_the_published_pairs(double l1, double a1, double b1, double l2, double a2, double b2, double expected) =>
        Assert.Equal(expected, ColorMetrics.DeltaE2000(new(l1, a1, b1), new(l2, a2, b2)), 4);

    [Fact]
    public void White_is_L100_and_black_L0()
    {
        Lab white = ColorMetrics.SrgbToLab(255, 255, 255);
        Assert.InRange(white.L, 99.99, 100.01);
        Assert.InRange(white.A, -0.01, 0.01);
        Assert.InRange(white.B, -0.01, 0.01);
        Assert.InRange(ColorMetrics.SrgbToLab(0, 0, 0).L, -0.01, 0.01);
    }

    [Fact]
    public void Identical_images_compare_to_zero()
    {
        DecodedImage image = Noise(64, 48);
        ImageComparison result = ColorMetrics.Compare(image, image);
        Assert.Equal("Compared", result.Status);
        Assert.Equal(0, result.MeanDeltaE);
        Assert.Equal(0, result.P99DeltaE);
        Assert.Equal(0, result.MeanAbs);
        Assert.Equal(1, result.DetailRatio, 12);
        Assert.Equal((64, 48), (result.Width, result.Height));
        Assert.Null(result.Reason);
    }

    [Fact]
    public void One_pixel_size_difference_compares_the_overlap()
    {
        // The wider image repeats the narrower one and adds a column, so only a
        // top-left overlap compare (with each image's own stride) sees no difference.
        DecodedImage narrow = Noise(64, 48);
        var pixels = new byte[65 * 48 * 3];
        for (int y = 0; y < 48; y++)
        {
            narrow.Pixels.AsSpan(y * 64 * 3, 64 * 3).CopyTo(pixels.AsSpan(y * 65 * 3));
        }

        ImageComparison result = ColorMetrics.Compare(narrow, new DecodedImage(65, 48, pixels));
        Assert.Equal("Compared", result.Status);
        Assert.Equal((64, 48), (result.Width, result.Height));
        Assert.Equal(0, result.MeanDeltaE);
        Assert.Equal(0, result.MeanAbs);
    }

    [Fact]
    public void Two_pixel_size_difference_is_skipped()
    {
        ImageComparison result = ColorMetrics.Compare(Noise(64, 48), Noise(66, 48));
        Assert.Equal("Skipped", result.Status);
        Assert.Equal("size 64x48 vs 66x48", result.Reason);
    }

    [Fact]
    public void P99_and_mean_follow_the_share_of_different_pixels()
    {
        // 2 of 100 pixels are white against black (deltaE 100): the 99th percentile
        // is in the top bin, the mean is 2% of 100.
        var render = new byte[10 * 10 * 3];
        render.AsSpan(0, 6).Fill(255);
        ImageComparison result = ColorMetrics.Compare(new(10, 10, render), new(10, 10, new byte[10 * 10 * 3]));
        Assert.Equal(2.0, result.MeanDeltaE, 2);
        Assert.InRange(result.P99DeltaE, 99.9, 100.0);
        Assert.Equal(255 * 6 / 300.0, result.MeanAbs, 12);
        Assert.True(double.IsNaN(result.DetailRatio));
    }

    [Theory]
    [InlineData(255, 255, 255)]
    [InlineData(128, 128, 128)]
    [InlineData(200, 60, 20)]
    public void A_flat_reference_has_no_detail_ratio(byte r, byte g, byte b)
    {
        var pixels = new byte[8 * 8 * 3];
        for (int i = 0; i < pixels.Length; i += 3) (pixels[i], pixels[i + 1], pixels[i + 2]) = (r, g, b);

        var result = ColorMetrics.Compare(Noise(8, 8), new DecodedImage(8, 8, pixels));

        Assert.True(double.IsNaN(result.DetailRatio), $"DetailRatio {result.DetailRatio}");
    }

    [Fact]
    public void A_blurred_render_has_a_detail_ratio_below_one()
    {
        DecodedImage sharp = Noise(64, 48);
        ImageComparison result = ColorMetrics.Compare(BoxBlur(sharp), sharp);
        Assert.True(result.DetailRatio < 0.5, $"DetailRatio {result.DetailRatio}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoadJpeg_reports_sRGB_without_a_profile_or_with_an_sRGB_one(bool profile)
    {
        using SKColorSpace? space = profile ? SKColorSpace.CreateSrgb() : null;
        byte[] jpeg = SolidJpeg(space);
        Assert.Equal(profile, jpeg.AsSpan().IndexOf("ICC_PROFILE"u8) >= 0);

        DecodedImage image = Load(jpeg, out string colorSpace);
        Assert.Equal("sRGB", colorSpace);
        AssertSolid(image);
    }

    [Fact]
    public void LoadJpeg_names_another_profile_and_does_not_convert()
    {
        using SKColorSpace p3 = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Srgb, SKColorSpaceXyz.DisplayP3);
        DecodedImage image = Load(SolidJpeg(p3), out string colorSpace);
        Assert.NotEqual("sRGB", colorSpace);
        Assert.NotEmpty(colorSpace);
        AssertSolid(image);
    }

    private static DecodedImage Load(byte[] jpeg, out string colorSpace)
    {
        string path = Path.Combine(Path.GetTempPath(), $"mige-{Guid.NewGuid():N}.jpg");
        File.WriteAllBytes(path, jpeg);
        try
        {
            return ColorMetrics.LoadJpeg(path, out colorSpace);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static byte[] SolidJpeg(SKColorSpace? space)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(16, 8, SKColorType.Rgba8888, SKAlphaType.Opaque, space));
        var bytes = new byte[16 * 8 * 4];
        for (int i = 0; i < bytes.Length; i += 4)
        {
            (bytes[i], bytes[i + 1], bytes[i + 2], bytes[i + 3]) = (200, 60, 20, 255);
        }

        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, bitmap.GetPixels(), bytes.Length);
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 100);
        return data.ToArray();
    }

    private static void AssertSolid(DecodedImage image)
    {
        image.Validate();
        Assert.Equal((16, 8), (image.Width, image.Height));
        Assert.InRange(image.Pixels[0], 197, 203);
        Assert.InRange(image.Pixels[1], 57, 63);
        Assert.InRange(image.Pixels[2], 17, 23);
    }

    private static DecodedImage Noise(int width, int height)
    {
        var pixels = new byte[width * height * 3];
        new Random(1).NextBytes(pixels);
        return new DecodedImage(width, height, pixels);
    }

    private static DecodedImage BoxBlur(DecodedImage source)
    {
        var pixels = new byte[source.Pixels.Length];
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                for (int c = 0; c < 3; c++)
                {
                    int sum = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int sy = Math.Clamp(y + dy, 0, source.Height - 1);
                            int sx = Math.Clamp(x + dx, 0, source.Width - 1);
                            sum += source.Pixels[(sy * source.Width + sx) * 3 + c];
                        }
                    }

                    pixels[(y * source.Width + x) * 3 + c] = (byte)((sum + 4) / 9);
                }
            }
        }

        return new DecodedImage(source.Width, source.Height, pixels);
    }
}
