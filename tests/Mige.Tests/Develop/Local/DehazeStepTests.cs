using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Local;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;
using Mige.Tests.Develop.Post;

namespace Mige.Tests.Develop.Local;

public sealed class DehazeStepTests
{
    private static DehazeStep? Create(string crs, List<string>? notes = null) =>
        DehazeStep.TryCreate(TestImages.Settings(crs), DevelopTuning.Defaults, notes ?? []);

    private static DecodedImage Apply(int dehaze, DecodedImage image) =>
        Create($"""crs:Dehaze="{dehaze}" """)!.Apply(image, _ => { });

    private static double MeanDistance(DecodedImage a, DecodedImage b) =>
        a.Pixels.Zip(b.Pixels, (x, y) => (double)Math.Abs(x - y)).Average();

    [Theory]
    [InlineData("")]
    [InlineData("""crs:Dehaze="0" """)]
    [InlineData("""crs:Dehaze="+0" """)]
    public void Zero_is_null(string crs)
    {
        var notes = new List<string>();

        Assert.Null(Create(crs, notes));
        Assert.Empty(notes);
    }

    [Fact]
    public void Out_of_range_and_non_numbers_are_noted()
    {
        var clamped = new List<string>();
        var text = new List<string>();

        Assert.NotNull(Create("""crs:Dehaze="-300" """, clamped));
        Assert.Null(Create("""crs:Dehaze="abc" """, text));
        Assert.Equal(["Dehaze -300 clamped to -100"], clamped);
        Assert.Equal(["dehaze: Dehaze 'abc' is not a number; using 0"], text);
    }

    [Fact]
    public void Airlight_is_the_brightest_dark_channel()
    {
        // The top 0.1% of 100 x 100 is 10 pixels, so the dark channel needs at least that many from the patch.
        const int size = 100;
        var rgb = new float[size * size * 3];
        var dark = new float[size * size];
        for (int y = 0, n = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++, n++)
            {
                bool patch = x is >= 40 and < 44 && y is >= 50 and < 54;
                (rgb[3 * n], rgb[3 * n + 1], rgb[3 * n + 2]) = patch
                    ? (230 / 255f, 235 / 255f, 240 / 255f)
                    : (60 / 255f, 60 / 255f, 60 / 255f);
                dark[n] = patch ? 230 / 255f : 60 / 255f;
            }
        }

        var (r, g, b) = DehazeStep.EstimateAirlight(rgb, dark, size, size);

        Assert.InRange(r, 229 / 255f, 231 / 255f);
        Assert.InRange(g, 234 / 255f, 236 / 255f);
        Assert.InRange(b, 239 / 255f, 241 / 255f);
    }

    [Fact]
    public void Airlight_takes_ties_by_index_and_is_floored()
    {
        // 2000 pixels, so the 2 brightest count: the one at 0.9 and the first of the two at 0.5.
        var rgb = new float[2000 * 3];
        var dark = new float[2000];
        void Set(int n, float d, float r)
        {
            dark[n] = d;
            rgb[3 * n] = r;
        }

        Set(700, 0.5f, 0.2f);
        Set(900, 0.5f, 1f);
        Set(1500, 0.9f, 0.6f);

        var (red, green, blue) = DehazeStep.EstimateAirlight(rgb, dark, 2000, 1);

        Assert.Equal(0.4f, red, 1e-6f);
        Assert.Equal((0.05f, 0.05f), (green, blue));
    }

    [Fact]
    public void Airlight_orders_values_that_are_close_together()
    {
        var rgb = new float[3000 * 3];
        var dark = new float[3000];
        for (int n = 0; n < 3000; n++)
        {
            dark[n] = 0.5f + n * 1e-9f * 100;
            rgb[3 * n] = n >= 2997 ? 0.8f : 0.1f;
        }

        Assert.Equal(0.8f, DehazeStep.EstimateAirlight(rgb, dark, 3000, 1).R, 1e-6f);
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(1, 9, 1)]
    [InlineData(70, 33, 1)]
    [InlineData(150, 40, 3)]
    [InlineData(17, 90, 8)]
    [InlineData(5, 4, 9)]
    public void Patch_minimum_matches_a_direct_search(int width, int height, int radius)
    {
        var random = new Random(3);
        var plane = new float[width * height];
        for (int i = 0; i < plane.Length; i++) plane[i] = random.NextSingle();
        float[] before = [.. plane];

        float[] min = DehazeStep.PatchMinimum(plane, width, height, radius);

        Assert.Equal(before, plane);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float expected = float.MaxValue;
                for (int v = Math.Max(0, y - radius); v <= Math.Min(height - 1, y + radius); v++)
                {
                    for (int u = Math.Max(0, x - radius); u <= Math.Min(width - 1, x + radius); u++)
                    {
                        expected = Math.Min(expected, plane[v * width + u]);
                    }
                }

                Assert.Equal(expected, min[y * width + x]);
            }
        }
    }

    [Fact]
    public void Dehaze_recovers_a_synthetic_haze()
    {
        var clear = TestImages.Checker(200, 200, 10, 40, 200);
        var hazy = new DecodedImage(200, 200,
            [.. clear.Pixels.Select(v => (byte)Math.Round(0.6 * v + 0.4 * 0.9 * 255, MidpointRounding.AwayFromZero))]);

        var recovered = Apply(100, hazy);

        Assert.True(MeanDistance(recovered, clear) < MeanDistance(hazy, clear),
            $"{MeanDistance(recovered, clear):0.00} vs {MeanDistance(hazy, clear):0.00}");
    }

    [Fact]
    public void Negative_moves_toward_airlight()
    {
        var image = TestImages.Checker(200, 200, 10, 40, 200);
        // The airlight is the light squares' grey.
        var airlight = TestImages.Solid(200, 200, 200, 200, 200);

        var hazed = Apply(-100, image);

        Assert.True(MeanDistance(hazed, airlight) < MeanDistance(image, airlight));
        // 40 + 0.6 * (200 - 40).
        Assert.InRange((int)hazed.Pixels[0], 135, 137);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(0, -100)]
    [InlineData(128, 100)]
    [InlineData(128, -100)]
    [InlineData(255, 100)]
    [InlineData(255, -100)]
    public void Uniform_image_has_no_nan_and_moves_at_most_the_expected_amount(byte value, int dehaze)
    {
        // A uniform image is its own airlight (but for the floor on black), so nothing moves it, except that
        // a negative amount lifts black towards the floor of 0.05.
        int expected = value == 0 && dehaze < 0 ? (int)Math.Round(0.6 * 0.05 * 255) : value;

        var output = Apply(dehaze, TestImages.Solid(64, 48, value, value, value));

        Assert.All(output.Pixels, p => Assert.InRange((int)p, expected - 1, expected + 1));
    }
}
