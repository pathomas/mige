using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Local;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;
using Mige.Tests.Develop.Post;

namespace Mige.Tests.Develop.Local;

public sealed class LocalContrastStepTests
{
    private static LocalContrastStep? Create(string crs, List<string>? notes = null) =>
        LocalContrastStep.TryCreate(TestImages.Settings(crs), DevelopTuning.Defaults, notes ?? []);

    private static DecodedImage Apply(string crs, DecodedImage image) =>
        Create(crs)!.Apply(image, _ => { });

    // A w x h grey image of the given byte value at each pixel.
    private static DecodedImage Grey(int w, int h, Func<int, int, double> value)
    {
        var pixels = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                pixels.AsSpan((y * w + x) * 3, 3).Fill((byte)Math.Round(value(x, y), MidpointRounding.AwayFromZero));
            }
        }

        return new DecodedImage(w, h, pixels);
    }

    // A mid-grey sine with a 200 pixel period.
    private static DecodedImage Sine() => Grey(1200, 200, (x, _) => 128 + 40 * Math.Sin(2 * Math.PI * x / 200));

    private static double Std(DecodedImage image)
    {
        double mean = image.Pixels.Average(v => (double)v);
        return Math.Sqrt(image.Pixels.Average(v => (v - mean) * (v - mean)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("""crs:Clarity2012="0" crs:Texture="0" """)]
    public void Both_zero_is_null(string crs)
    {
        var notes = new List<string>();

        Assert.Null(Create(crs, notes));
        Assert.Empty(notes);
    }

    [Fact]
    public void The_name_is_clarity_and_texture() =>
        Assert.Equal("clarity and texture", Create("""crs:Texture="+10" """)!.Name);

    [Fact]
    public void Out_of_range_values_are_clamped_with_a_note()
    {
        var notes = new List<string>();

        Assert.NotNull(Create("""crs:Clarity2012="500" crs:Texture="-300" """, notes));

        Assert.Equal(["Texture -300 clamped to -100", "Clarity2012 500 clamped to 100"], notes);
    }

    [Fact]
    public void A_value_that_is_not_a_number_is_noted()
    {
        var notes = new List<string>();

        Assert.NotNull(Create("""crs:Clarity2012="much" crs:Texture="10" """, notes));

        Assert.Equal(["clarity and texture: Clarity2012 'much' is not a number; using 0"], notes);
    }

    [Fact]
    public void Positive_clarity_raises_local_contrast()
    {
        var image = Sine();

        Assert.True(Std(Apply("""crs:Clarity2012="+100" """, image)) > Std(image) + 0.1);
    }

    [Fact]
    public void Negative_clarity_lowers_it()
    {
        var image = Sine();

        Assert.True(Std(Apply("""crs:Clarity2012="-100" """, image)) < Std(image) - 0.1);
    }

    [Theory]
    [InlineData("+100")]
    [InlineData("-100")]
    public void Clarity_leaves_black_and_white(string clarity)
    {
        var image = TestImages.Checker(64, 48, 8, 0, 255);

        Assert.Equal(image.Pixels, Apply($"""crs:Clarity2012="{clarity}" """, image).Pixels);
    }

    [Fact]
    public void Clarity_halo_at_a_hard_edge_is_small()
    {
        // 0.2 to 0.8.
        const int edge = 600;
        var image = Grey(1200, 200, (x, _) => x < edge ? 51 : 204);

        var output = Apply("""crs:Clarity2012="+100" """, image);

        int worst = 0;
        for (int i = 0; i < image.Pixels.Length; i++)
        {
            int x = i / 3 % image.Width;
            // Distance in pixels from the edge: 1 for the two columns that touch it.
            int distance = x < edge ? edge - x : x - edge + 1;
            if (distance > 3) worst = Math.Max(worst, Math.Abs(output.Pixels[i] - image.Pixels[i]));
        }

        Assert.NotEqual(image.Pixels, output.Pixels);
        Assert.True(worst <= 6, $"overshoot {worst} codes");
    }

    [Theory]
    [InlineData(600, 400)]
    [InlineData(6000, 100)]
    public void Texture_skips_flat_areas(int w, int h)
    {
        var random = new Random(1);
        var image = Grey(w, h, (_, _) => random.Next(127, 130));

        var output = Apply("""crs:Texture="+100" """, image);

        for (int i = 0; i < image.Pixels.Length; i++) Assert.InRange(output.Pixels[i] - image.Pixels[i], -1, 1);
    }

    [Fact]
    public void Texture_boosts_a_fine_checker()
    {
        var image = TestImages.Checker(600, 400, 3, 110, 146);

        Assert.True(Std(Apply("""crs:Texture="+100" """, image)) > Std(image) + 1);
    }

    [Fact]
    public void Negative_texture_smooths_a_fine_checker()
    {
        var image = TestImages.Checker(600, 400, 3, 110, 146);

        Assert.True(Std(Apply("""crs:Texture="-100" """, image)) < Std(image) - 1);
    }

    [Fact]
    public void Radius_scales_with_image_size()
    {
        var step = Create("""crs:Clarity2012="+50" """)!;

        step.Apply(TestImages.Solid(6000, 100, 128, 128, 128), _ => { });
        Assert.Equal(PostPixels.ScaledRadius(40, 6000, 100), step.ClarityRadiusPx);
        Assert.Equal(40, step.ClarityRadiusPx);

        step.Apply(TestImages.Solid(3000, 100, 128, 128, 128), _ => { });
        Assert.Equal(20, step.ClarityRadiusPx);
    }
}
