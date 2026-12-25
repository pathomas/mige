using Mige.Core;
using Mige.DevelopFit;

namespace Mige.Tests.DevelopFit;

public sealed class ToneMetricsTests
{
    // A grey gradient from left to right, codes 40 to 200, through a code mapping.
    private static DecodedImage Gradient(int width, int height, Func<int, int>? map = null)
    {
        var pixels = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int code = 40 + (int)Math.Round(160.0 * x / (width - 1));
                byte value = (byte)Math.Clamp(map?.Invoke(code) ?? code, 0, 255);
                pixels.AsSpan((y * width + x) * 3, 3).Fill(value);
            }
        }

        return new DecodedImage(width, height, pixels);
    }

    // Vertical grey stripes 3 px wide (period 6), codes 70 and 180, moved right by shift (the uncovered columns as unshifted).
    private static DecodedImage Stripes(int width, int height, int shift)
    {
        var pixels = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int source = x >= shift ? x - shift : x;
                pixels.AsSpan((y * width + x) * 3, 3).Fill(source / 3 % 2 == 0 ? (byte)70 : (byte)180);
            }
        }

        return new DecodedImage(width, height, pixels);
    }

    [Fact]
    public void Identical_images_have_no_tone_difference()
    {
        var image = Gradient(600, 400);

        var tone = ToneMetrics.Compare(image, image);

        Assert.Equal(0, tone.CoarseDeltaE);
        Assert.Equal(0, tone.LumaShift);
        Assert.Equal(1, tone.ContrastRatio);
        Assert.Equal(9, tone.QuantileShift.Length);
        Assert.All(tone.QuantileShift, q => Assert.Equal(0, q));
    }

    [Fact]
    public void A_small_shift_is_forgiven_by_the_coarse_metric()
    {
        var reference = Stripes(1200, 800, 0);
        var render = Stripes(1200, 800, 2);

        var tone = ToneMetrics.Compare(render, reference);

        // A 6 px block holds exactly one period wherever the stripes start: only the filled columns differ.
        Assert.Equal(6, tone.BlockFactor);
        double meanDeltaE = ColorMetrics.Compare(render, reference).MeanDeltaE;
        Assert.True(meanDeltaE > 10 * tone.CoarseDeltaE, $"MeanDeltaE {meanDeltaE}, CoarseDeltaE {tone.CoarseDeltaE}");
        Assert.All(tone.QuantileShift, q => Assert.True(Math.Abs(q) < 0.5, $"quantile shift {q}"));
    }

    [Fact]
    public void A_uniform_brightening_shows_in_shift_and_quantiles()
    {
        var reference = Gradient(600, 400);
        var render = Gradient(600, 400, c => c + 10);

        var tone = ToneMetrics.Compare(render, reference);

        Assert.InRange(tone.LumaShift, 3, 6);
        Assert.All(tone.QuantileShift, q => Assert.True(q > 2, $"quantile shift {q}"));
        Assert.InRange(tone.ContrastRatio, 0.95, 1.05);
    }

    [Fact]
    public void A_steeper_curve_shows_in_contrast_ratio()
    {
        var reference = Gradient(600, 400);
        var render = Gradient(600, 400, c => (int)Math.Round(128 + 1.3 * (c - 128)));

        var tone = ToneMetrics.Compare(render, reference);

        Assert.True(tone.ContrastRatio > 1.2, $"contrast ratio {tone.ContrastRatio}");
        Assert.True(tone.QuantileShift[0] < 0);
        Assert.True(tone.QuantileShift[8] > 0);
    }

    [Fact]
    public void Small_images_use_block_factor_one()
    {
        var reference = Gradient(250, 180);
        var render = Gradient(250, 180, c => c + 10);

        var tone = ToneMetrics.Compare(render, reference);

        Assert.Equal(1, tone.BlockFactor);
        Assert.Equal(ColorMetrics.Compare(render, reference).MeanDeltaE, tone.CoarseDeltaE, 1e-9);
    }

    [Fact]
    public void Flat_reference_has_no_contrast_ratio()
    {
        var reference = new DecodedImage(300, 200, Enumerable.Repeat((byte)97, 300 * 200 * 3).ToArray());

        var tone = ToneMetrics.Compare(Gradient(300, 200), reference);

        Assert.True(double.IsNaN(tone.ContrastRatio));
    }
}
