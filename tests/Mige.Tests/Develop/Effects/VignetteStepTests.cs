using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Effects;
using Mige.Core;
using Mige.Tests.Develop.Post;

namespace Mige.Tests.Develop.Effects;

public sealed class VignetteStepTests
{
    private static VignetteStep? Create(string attributes, List<string> notes) =>
        VignetteStep.TryCreate(TestImages.Settings(attributes), DevelopTuning.Defaults, notes);

    private static DecodedImage Apply(DecodedImage image, string attributes)
    {
        var notes = new List<string>();
        var step = Create(attributes, notes);
        Assert.NotNull(step);
        Assert.Empty(notes);
        return step.Apply(image, notes.Add);
    }

    private static DecodedImage Grey(int w, int h, byte v = 128) => TestImages.Solid(w, h, v, v, v);

    private static (int R, int G, int B) At(DecodedImage image, int x, int y)
    {
        int i = (y * image.Width + x) * 3;
        return (image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("crs:PostCropVignetteAmount=\"0\"")]
    [InlineData("crs:PostCropVignetteAmount=\"0\" crs:PostCropVignetteStyle=\"4\"")]
    public void Zero_amount_is_null(string attributes)
    {
        var notes = new List<string>();
        Assert.Null(Create(attributes, notes));
        Assert.Empty(notes);
    }

    [Fact]
    public void Negative_amount_darkens_corners_not_centre()
    {
        var output = Apply(Grey(600, 400), """crs:PostCropVignetteAmount="-50" """);
        Assert.True(At(output, 0, 0).R < 128);
        Assert.True(At(output, 599, 399).R < 128);
        Assert.Equal((128, 128, 128), At(output, 300, 200));
    }

    [Fact]
    public void Positive_amount_brightens_corners()
    {
        var output = Apply(Grey(600, 400), """crs:PostCropVignetteAmount="+50" """);
        Assert.True(At(output, 0, 0).R > 128);
        Assert.Equal((128, 128, 128), At(output, 300, 200));
    }

    [Fact]
    public void Higher_midpoint_leaves_more_untouched()
    {
        int Changed(int midpoint) => Apply(Grey(300, 200),
            $"""crs:PostCropVignetteAmount="-50" crs:PostCropVignetteMidpoint="{midpoint}" """).Pixels.Count(p => p != 128);

        Assert.True(Changed(100) < Changed(0));
    }

    [Fact]
    public void Roundness_100_is_circular()
    {
        var output = Apply(Grey(600, 300), """
            crs:PostCropVignetteAmount="-100" crs:PostCropVignetteMidpoint="0" crs:PostCropVignetteRoundness="+100"
            """);
        int right = At(output, 440, 150).R, down = At(output, 300, 290).R;
        Assert.True(right < 128);
        Assert.InRange(right - down, -1, 1);
    }

    [Fact]
    public void Roundness_minus_100_darkens_edges_more_evenly()
    {
        int Difference(int roundness)
        {
            var output = Apply(Grey(600, 400),
                $"""crs:PostCropVignetteAmount="-100" crs:PostCropVignetteRoundness="{roundness}" """);
            return At(output, 599, 200).R - At(output, 599, 399).R;
        }

        Assert.True(Difference(-100) < Difference(0));
    }

    [Fact]
    public void Feather_0_is_a_hard_edge()
    {
        var output = Apply(Grey(200, 200), """crs:PostCropVignetteAmount="-100" crs:PostCropVignetteFeather="0" """);
        int full = At(output, 199, 100).R;
        var ray = Enumerable.Range(100, 100).Select(x => At(output, x, 100).R).ToList();
        Assert.True(full < 128);
        Assert.Equal(128, ray[0]);
        Assert.InRange(ray.Count(v => v != 128 && v != full), 0, 2);
    }

    [Fact]
    public void Style_1_protects_highlights()
    {
        int Change(int contrast) => 250 - At(Apply(Grey(300, 200, 250),
            $"""crs:PostCropVignetteAmount="-100" crs:PostCropVignetteHighlightContrast="{contrast}" """), 0, 0).R;

        Assert.True(Change(100) < Change(0));
    }

    [Fact]
    public void Style_2_keeps_hue_when_brightening_a_saturated_corner()
    {
        var output = Apply(TestImages.Solid(300, 200, 200, 60, 40),
            """crs:PostCropVignetteAmount="+100" crs:PostCropVignetteStyle="2" """);
        var (r, g, b) = At(output, 0, 0);
        Assert.Equal(255, r);
        Assert.True(g > 60);
        // Red is the largest channel before and after: hue = 60 (g - b) / (max - min).
        Assert.InRange(60.0 * (g - b) / (r - b) - 60.0 * (60 - 40) / (200 - 40), -2, 2);
    }

    [Fact]
    public void Style_3_moves_toward_white()
    {
        var output = Apply(TestImages.Solid(300, 200, 200, 60, 40),
            """crs:PostCropVignetteAmount="+100" crs:PostCropVignetteStyle="3" """);
        Assert.Equal((255, 255, 255), At(output, 0, 0));
        Assert.Equal((200, 60, 40), At(output, 150, 100));
    }

    [Fact]
    public void Style_3_moves_toward_black()
    {
        var output = Apply(TestImages.Solid(300, 200, 200, 60, 40),
            """crs:PostCropVignetteAmount="-100" crs:PostCropVignetteStyle="3" """);
        Assert.Equal((0, 0, 0), At(output, 0, 0));
    }

    [Theory]
    [InlineData("4")]
    [InlineData("1.5")]
    [InlineData("paint")]
    public void Unknown_style_is_reported(string style)
    {
        var notes = new List<string>();
        Assert.Null(Create($"""crs:PostCropVignetteAmount="-50" crs:PostCropVignetteStyle="{style}" """, notes));
        Assert.Equal($"post-crop vignette not applied: unknown style {style}", Assert.Single(notes));
    }

    [Fact]
    public void An_amount_that_is_not_a_number_is_noted()
    {
        var notes = new List<string>();
        Assert.Null(Create("""crs:PostCropVignetteAmount="abc" """, notes));
        Assert.Equal("post-crop vignette not applied: PostCropVignetteAmount 'abc' is not a number", Assert.Single(notes));
    }

    [Fact]
    public void Values_outside_the_range_are_clamped_with_notes()
    {
        var notes = new List<string>();
        Assert.NotNull(Create("""
            crs:PostCropVignetteAmount="500" crs:PostCropVignetteMidpoint="-5" crs:PostCropVignetteFeather="abc"
            """, notes));
        Assert.Equal(
            [
                "PostCropVignetteAmount 500 clamped to 100",
                "PostCropVignetteMidpoint -5 clamped to 0",
                "post-crop vignette: PostCropVignetteFeather 'abc' is not a number; using 50",
            ], notes);
    }

    [Fact]
    public void Encode_matches_EncodeDirect_on_a_dense_sample()
    {
        const int Count = 1 << 20;
        var even = Enumerable.Range(0, Count).Select(i => i / (float)(Count - 1));
        var edges = VignetteStep.EncodeThresholds!.SelectMany(t => new[] { MathF.BitDecrement(t), t, MathF.BitIncrement(t) });
        foreach (float f in even.Concat(edges))
        {
            Assert.Equal(VignetteStep.EncodeDirect(f), VignetteStep.Encode(f));
        }
    }

    // Null would mean Encode has fallen back to EncodeDirect and its powers.
    [Fact]
    public void Thresholds_pass_their_check()
    {
        Assert.NotNull(VignetteStep.EncodeThresholds);
        Assert.Equal(255, VignetteStep.EncodeThresholds.Length);
        Assert.True(VignetteStep.PassesCheck(VignetteStep.EncodeThresholds));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(60)]
    [InlineData(-60)]
    public void A_moved_threshold_fails_the_check(int ulps)
    {
        float[] thresholds = [.. VignetteStep.EncodeThresholds!];
        thresholds[100] = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(thresholds[100]) + ulps);
        Assert.False(VignetteStep.PassesCheck(thresholds));
    }

    [Fact]
    public void Swapped_thresholds_fail_the_check()
    {
        float[] thresholds = [.. VignetteStep.EncodeThresholds!];
        (thresholds[100], thresholds[101]) = (thresholds[101], thresholds[100]);
        Assert.False(VignetteStep.PassesCheck(thresholds));
    }

    [Theory]
    [InlineData(double.NaN, 0)]
    [InlineData(double.NegativeInfinity, 0)]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 255)]
    [InlineData(2, 255)]
    [InlineData(double.PositiveInfinity, 255)]
    public void Encode_handles_the_ends(double linear, byte expected) => Assert.Equal(expected, VignetteStep.Encode(linear));
}
