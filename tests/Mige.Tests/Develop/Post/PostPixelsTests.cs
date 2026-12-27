using System.Globalization;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;

namespace Mige.Tests.Develop.Post;

public sealed class PostPixelsTests
{
    [Fact]
    public void Gamma_round_trip_is_exact_for_every_byte()
    {
        var pixels = new byte[256 * 2 * 3];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i % 256);
        var image = new DecodedImage(256, 2, pixels);
        var before = (byte[])pixels.Clone();

        float[] rgb = PostPixels.ToGamma(image);
        DecodedImage back = PostPixels.FromGamma(rgb, 256, 2, 8);

        Assert.Equal(1f, rgb[255]);
        Assert.Equal((256, 2), (back.Width, back.Height));
        Assert.Equal(before, back.Pixels);
        Assert.Equal(before, image.Pixels);
    }

    // Sample8.FromUnit replaces Math.Round(Math.Clamp(v, 0, 1) * 255.0, MidpointRounding.AwayFromZero), which it must
    // match for every float (checked once over all 2^32 of them; here at the half-way points and edges).
    [Fact]
    public void FromUnit_matches_round_half_away_from_zero()
    {
        static byte Expected(float v) => (byte)Math.Round(Math.Clamp(v, 0f, 1f) * 255.0, MidpointRounding.AwayFromZero);
        var values = new List<float> { float.NaN, float.NegativeInfinity, float.PositiveInfinity, -0f, 0f, 1f,
            float.Epsilon, -float.Epsilon, float.MaxValue, float.MinValue, 1.0000001f, -1e-30f };
        for (int k = 0; k <= 255; k++)
        {
            float half = (k + 0.5f) / 255f;
            int bits = BitConverter.SingleToInt32Bits(half);
            for (int d = -3; d <= 3; d++) values.Add(BitConverter.Int32BitsToSingle(bits + d));
        }

        var random = new Random(3);
        for (int i = 0; i < 100_000; i++) values.Add(BitConverter.Int32BitsToSingle(random.Next(int.MinValue, int.MaxValue)));

        foreach (float v in values) Assert.Equal(Expected(v), Sample8.FromUnit(v));
    }

    // The fused forms that the luma steps use must give the bits of ToGamma, Luma, AddLuma and FromGamma.
    [Fact]
    public void Luma_and_WithLuma_of_an_image_match_the_float_rgb_path()
    {
        const int w = 37, h = 11;
        var image = TestImages.Noise(w, h, 128, 70, seed: 5);
        var random = new Random(9);
        float[] delta = [.. Enumerable.Range(0, w * h).Select(_ => (float)(random.NextDouble() * 0.6 - 0.3))];

        float[] rgb = PostPixels.ToGamma(image);
        float[] expectedLuma = PostPixels.Luma(rgb, w, h);
        PostPixels.AddLuma(rgb, delta, w);
        byte[] expected = PostPixels.FromGamma(rgb, w, h, 8).Pixels;

        Assert.Equal(expectedLuma.Select(BitConverter.SingleToInt32Bits), PostPixels.Luma(image).Select(BitConverter.SingleToInt32Bits));
        byte[] before = [.. image.Pixels];
        Assert.Equal(expected, PostPixels.WithLuma(image, delta).Pixels);
        Assert.Equal(before, image.Pixels);
        Assert.Throws<ArgumentException>(() => PostPixels.WithLuma(image, new float[w * h - 1]));
    }

    [Fact]
    public void FromGamma_clamps_and_rounds_away_from_zero()
    {
        DecodedImage image = PostPixels.FromGamma([-0.5f, 1.5f, 0.5f], 1, 1, 8);
        Assert.Equal(new byte[] { 0, 255, 128 }, image.Pixels);
    }

    [Fact]
    public void Luma_of_pure_green_is_0_7152()
    {
        float[] y = PostPixels.Luma(PostPixels.ToGamma(TestImages.Solid(2, 2, 0, 255, 0)), 2, 2);
        Assert.Equal(4, y.Length);
        Assert.All(y, v => Assert.Equal(0.7152f, v, 6));
    }

    [Fact]
    public void Luma_rejects_a_size_that_does_not_match()
    {
        Assert.Throws<ArgumentException>(() => PostPixels.Luma(new float[6], 2, 2));
    }

    [Fact]
    public void AddLuma_adds_the_change_to_each_channel_of_its_pixel()
    {
        float[] rgb = [0.1f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f];
        PostPixels.AddLuma(rgb, [0.1f, -0.2f], 2);
        float[] expected = [0.2f, 0.3f, 0.4f, 0.2f, 0.3f, 0.4f];
        for (int i = 0; i < rgb.Length; i++) Assert.Equal(expected[i], rgb[i], 6);
        Assert.Throws<ArgumentException>(() => PostPixels.AddLuma(rgb, new float[1], 1));
        Assert.Throws<ArgumentException>(() => PostPixels.AddLuma(rgb, new float[2], 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => PostPixels.AddLuma(rgb, new float[2], 0));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.002f)]
    [InlineData(0.0031308f)]
    [InlineData(0.04045f)]
    [InlineData(0.5f)]
    [InlineData(1f)]
    public void Srgb_curves_match_dngSharp(float value)
    {
        Assert.Equal((float)Stage3Renderer.SrgbGamma(value), PostPixels.Gamma(value));
        Assert.Equal((float)Stage3Renderer.SrgbLinear(value), PostPixels.Linear(value));
    }

    [Fact]
    public void ScaledRadius_is_nominal_at_6000_and_half_at_3000()
    {
        Assert.Equal(40, PostPixels.ScaledRadius(40, 6000, 4000));
        Assert.Equal(40, PostPixels.ScaledRadius(40, 4000, 6000));
        Assert.Equal(20, PostPixels.ScaledRadius(40, 3000, 2000));
        Assert.Equal(1, PostPixels.ScaledRadius(40, 30, 2));
        Assert.Equal(1, PostPixels.ScaledRadius(40, 1, 1));
        Assert.Equal(1, PostPixels.ScaledRadius(0, 6000, 4000));
        Assert.Equal(5, PostPixels.ScaledRadius(10000, 10, 6000));
    }

    [Fact]
    public void ReadSlider_clamps_and_notes()
    {
        var notes = new List<string>();
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            var settings = TestImages.Settings("""
                crs:PostCropVignetteAmount="500" crs:Dehaze="-300.5" crs:GrainAmount="+25" crs:GrainSize="abc"
                """);

            Assert.True(PostPixels.TryReadSlider(settings, "PostCropVignetteAmount", -100, 100, out double high, notes));
            Assert.Equal(100, high);
            Assert.True(PostPixels.TryReadSlider(settings, "Dehaze", -100, 100, out double low, notes));
            Assert.Equal(-100, low);
            Assert.True(PostPixels.TryReadSlider(settings, "GrainAmount", 0, 100, out double inside, notes));
            Assert.Equal(25, inside);
            Assert.False(PostPixels.TryReadSlider(settings, "GrainSize", 0, 100, out _, notes));
            Assert.False(PostPixels.TryReadSlider(settings, "Texture", -100, 100, out _, notes));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        Assert.Equal(
            ["PostCropVignetteAmount 500 clamped to 100", "Dehaze -300.5 clamped to -100"],
            notes);
    }

    [Fact]
    public void Test_images_have_the_described_pixels()
    {
        Assert.Equal(new byte[] { 0, 0, 0, 128, 128, 128, 255, 255, 255 }, TestImages.Ramp(3).Pixels);

        var checker = TestImages.Checker(4, 4, 2, 10, 20);
        Assert.Equal(10, checker.Pixels[0]);
        Assert.Equal(20, checker.Pixels[2 * 3]);
        Assert.Equal(10, checker.Pixels[(2 * 4 + 2) * 3]);

        var noise = TestImages.Noise(64, 64, 128, 10, seed: 7);
        Assert.Equal(noise.Pixels, TestImages.Noise(64, 64, 128, 10, seed: 7).Pixels);
        Assert.NotEqual(noise.Pixels, TestImages.Noise(64, 64, 128, 10, seed: 8).Pixels);
        double mean = noise.Pixels.Average(p => (double)p);
        double sd = Math.Sqrt(noise.Pixels.Average(p => (p - mean) * (p - mean)));
        Assert.InRange(mean, 127, 129);
        Assert.InRange(sd, 9, 11);
    }
}
