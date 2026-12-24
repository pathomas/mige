using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Core;
using Mige.Tests.Develop.Post;

namespace Mige.Tests.Develop.Detail;

public sealed class LuminanceNoiseStepTests
{
    private static LuminanceNoiseStep? Create(string attributes, List<string>? notes = null) =>
        LuminanceNoiseStep.TryCreate(TestImages.Settings(attributes), DevelopTuning.Defaults, notes ?? []);

    private static DecodedImage Apply(string attributes, DecodedImage image)
    {
        var step = Create(attributes);
        Assert.NotNull(step);
        return step.Apply(image, _ => { });
    }

    // The standard deviation of a grey image's values.
    private static double Spread(DecodedImage image)
    {
        double sum = 0, squares = 0;
        int count = image.Width * image.Height;
        for (int i = 0; i < image.Pixels.Length; i += 3)
        {
            double v = image.Pixels[i];
            sum += v;
            squares += v * v;
        }

        double mean = sum / count;
        return Math.Sqrt(squares / count - mean * mean);
    }

    [Theory]
    [InlineData("")]
    [InlineData("""crs:LuminanceSmoothing="0" """)]
    [InlineData("""crs:LuminanceNoiseReductionDetail="70" crs:LuminanceNoiseReductionContrast="30" """)]
    public void Zero_is_null(string attributes)
    {
        var notes = new List<string>();

        Assert.Null(Create(attributes, notes));
        Assert.Empty(notes);
    }

    [Fact]
    public void Amount_out_of_range_is_clamped_with_a_note()
    {
        var notes = new List<string>();

        Assert.NotNull(Create("""crs:LuminanceSmoothing="250" """, notes));
        Assert.Equal("LuminanceSmoothing 250 clamped to 100", Assert.Single(notes));
    }

    // r = max(1, round(2·(0.5 + a))), halves away from zero; epsilon = (0.065·a)² at detail 50.
    [Theory]
    [InlineData(1, 1)]
    [InlineData(25, 2)]
    [InlineData(50, 2)]
    [InlineData(75, 3)]
    [InlineData(100, 3)]
    public void Radius_and_epsilon_follow_the_amount(int amount, int radius)
    {
        var step = Create($"""crs:LuminanceSmoothing="{amount}" """);

        Assert.NotNull(step);
        Assert.Equal(radius, step.Radius);
        double sigma = 0.065 * amount / 100;
        Assert.Equal(sigma * sigma, step.Epsilon, 1e-8);
    }

    // The share of the smoothed luma is already 1 at 67; the radius and epsilon still grow.
    [Fact]
    public void Amount_100_smooths_more_than_67()
    {
        var image = TestImages.Noise(256, 256, 128, 6, 1);

        double at67 = Spread(Apply("""crs:LuminanceSmoothing="67" """, image));
        double at100 = Spread(Apply("""crs:LuminanceSmoothing="100" """, image));

        Assert.True(at100 < at67 - 0.1, $"amount 67: {at67:0.000}, amount 100: {at100:0.000}");
    }

    [Fact]
    public void Reduces_noise_on_a_flat_patch()
    {
        var image = TestImages.Noise(256, 256, 128, 6, 1);

        var output = Apply("""crs:LuminanceSmoothing="50" """, image);

        Assert.True(Spread(output) <= 0.6 * Spread(image), $"std {Spread(image):0.000} -> {Spread(output):0.000}");
    }

    [Fact]
    public void Keeps_a_strong_edge()
    {
        const int width = 64, edge = width / 2;
        var image = TestImages.Checker(width, 16, edge, 50, 200);
        var step = Create("""crs:LuminanceSmoothing="50" """);
        Assert.NotNull(step);

        var output = step.Apply(image, _ => { });

        for (int i = 0; i < image.Pixels.Length; i++)
        {
            int x = i / 3 % width;
            if (x >= edge - step.Radius - 1 && x <= edge + step.Radius) continue;
            Assert.InRange(output.Pixels[i] - image.Pixels[i], -1, 1);
        }
    }

    [Fact]
    public void Higher_detail_keeps_more_noise()
    {
        var image = TestImages.Noise(256, 256, 128, 6, 1);

        double low = Spread(Apply("""crs:LuminanceSmoothing="50" crs:LuminanceNoiseReductionDetail="20" """, image));
        double high = Spread(Apply("""crs:LuminanceSmoothing="50" crs:LuminanceNoiseReductionDetail="80" """, image));

        Assert.True(high > low + 0.2, $"detail 20: {low:0.000}, detail 80: {high:0.000}");
    }

    [Fact]
    public void Contrast_restores_part_of_the_detail()
    {
        var image = TestImages.Noise(256, 256, 128, 6, 1);

        double plain = Spread(Apply("""crs:LuminanceSmoothing="50" """, image));
        double restored = Spread(Apply("""crs:LuminanceSmoothing="50" crs:LuminanceNoiseReductionContrast="100" """, image));

        Assert.True(restored > plain + 0.2, $"contrast 0: {plain:0.000}, contrast 100: {restored:0.000}");
        Assert.True(restored < Spread(image));
    }
}
