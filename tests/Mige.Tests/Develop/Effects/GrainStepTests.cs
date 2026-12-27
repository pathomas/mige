using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Effects;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;
using Mige.Tests.Develop.Post;

namespace Mige.Tests.Develop.Effects;

public sealed class GrainStepTests
{
    private static GrainStep? Create(string crs, List<string>? notes = null, string? name = "a.dng") =>
        GrainStep.TryCreate(TestImages.Settings(crs), DevelopTuning.Defaults, name, notes ?? []);

    private static DecodedImage Apply(string crs, DecodedImage image, string? name = "a.dng")
    {
        var step = Create(crs, name: name);
        Assert.NotNull(step);
        return step.Apply(image, _ => { });
    }

    // The mean absolute difference of horizontal neighbours.
    private static double Roughness(DecodedImage image)
    {
        long sum = 0;
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 1; x < image.Width; x++)
            {
                int i = (y * image.Width + x) * 3;
                sum += Math.Abs(image.Pixels[i] - image.Pixels[i - 3]);
            }
        }

        return (double)sum / ((image.Width - 1) * image.Height);
    }

    [Theory]
    [InlineData("")]
    [InlineData("crs:GrainAmount=\"0\" crs:GrainSize=\"50\"")]
    public void Zero_amount_is_null(string crs)
    {
        var notes = new List<string>();

        Assert.Null(Create(crs, notes));
        Assert.Empty(notes);
    }

    [Fact]
    public void Amount_that_is_not_a_number_is_noted()
    {
        var notes = new List<string>();

        Assert.Null(Create("""crs:GrainAmount="abc" """, notes));
        Assert.Equal(["grain not applied: GrainAmount 'abc' is not a number"], notes);
    }

    [Fact]
    public void Modifiers_are_clamped_or_replaced_with_a_note()
    {
        var notes = new List<string>();

        Assert.NotNull(Create("""crs:GrainAmount="40" crs:GrainSize="-5" crs:GrainFrequency="abc" """, notes));
        Assert.Equal(["GrainSize -5 clamped to 0", "grain: GrainFrequency 'abc' is not a number; using 50"], notes);
    }

    [Fact]
    public void Same_name_same_grain_and_different_name_different_grain()
    {
        const string crs = """crs:GrainAmount="50" """;
        var image = TestImages.Solid(64, 48, 128, 128, 128);

        var first = Apply(crs, image, "a.dng");

        Assert.Equal(first.Pixels, Apply(crs, image, "a.dng").Pixels);
        Assert.NotEqual(first.Pixels, Apply(crs, image, "b.dng").Pixels);
    }

    // Offers the current scope arrays full of NaN; it holds two of them.
    private static float[][] HoldNaN(int length)
    {
        var held = Enumerable.Range(0, 8).Select(_ => PlaneScratch.Rent(length)).ToArray();
        foreach (float[] array in held)
        {
            Array.Fill(array, float.NaN);
            PlaneScratch.Return(array);
        }

        return held;
    }

    // A lent plane read before it is written would carry a NaN into the output.
    [Fact]
    public void Lent_planes_that_hold_nan_change_nothing()
    {
        const string crs = """crs:GrainAmount="80" crs:GrainSize="60" crs:GrainFrequency="40" """;
        var image = TestImages.Solid(320, 200, 90, 128, 160);
        byte[] unscoped = Apply(crs, image).Pixels;

        using var scratch = PlaneScratch.Enter();
        float[][] held = HoldNaN(320 * 200);

        Assert.Equal(unscoped, Apply(crs, image).Pixels);
        // The noise, and the source of the blur while it is lent. GaussianBlurTests covers the blur's rows.
        Assert.Equal(2, held.Count(a => !a.Any(float.IsNaN)));
    }

    [Fact]
    public void The_delta_plane_is_lent()
    {
        using var scratch = PlaneScratch.Enter();
        HoldNaN(64 * 48);

        Apply("""crs:GrainAmount="50" """, TestImages.Solid(64, 48, 0, 0, 0));

        // The delta is the last plane returned, so the next one rented; on black it is 0 everywhere.
        Assert.All(PlaneScratch.Rent(64 * 48), d => Assert.Equal(0f, d));
    }

    [Fact]
    public void Seed_is_fixed()
    {
        // FNV-1a, 32 bit, over the bytes of the lower-case name.
        uint expected = 2166136261;
        foreach (byte b in "img_0001.dng"u8) expected = unchecked((expected ^ b) * 16777619);

        Assert.Equal(expected, GrainStep.Seed("IMG_0001.dng"));
        Assert.Equal(expected, GrainStep.Seed("img_0001.DNG"));
        Assert.Equal(0u, GrainStep.Seed(null));
    }

    [Fact]
    public void Mean_is_preserved()
    {
        var output = Apply("""crs:GrainAmount="50" """, TestImages.Solid(512, 512, 128, 128, 128));

        Assert.InRange(output.Pixels.Average(p => (double)p), 127.5, 128.5);
        Assert.Contains(output.Pixels, p => p != 128);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(255)]
    public void Black_and_white_are_untouched(byte value)
    {
        var image = TestImages.Solid(64, 48, value, value, value);

        Assert.Equal(image.Pixels, Apply("""crs:GrainAmount="100" """, image).Pixels);
    }

    [Fact]
    public void Larger_size_is_smoother()
    {
        // Wide, so that the scaled sigma is above its floor.
        var image = TestImages.Solid(2048, 64, 128, 128, 128);

        double fine = Roughness(Apply("""crs:GrainAmount="50" crs:GrainSize="0" """, image));
        double coarse = Roughness(Apply("""crs:GrainAmount="50" crs:GrainSize="100" """, image));

        Assert.True(coarse < fine, $"size 100: {coarse}, size 0: {fine}");
    }

    [Fact]
    public void Higher_roughness_is_rougher()
    {
        var image = TestImages.Solid(2048, 64, 128, 128, 128);

        double smooth = Roughness(Apply("""crs:GrainAmount="50" crs:GrainSize="100" crs:GrainFrequency="0" """, image));
        double rough = Roughness(Apply("""crs:GrainAmount="50" crs:GrainSize="100" crs:GrainFrequency="100" """, image));

        Assert.True(rough > smooth, $"roughness 100: {rough}, roughness 0: {smooth}");
    }
}
