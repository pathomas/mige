using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Core;

namespace Mige.Tests.Develop.Detail;

public class ColorNoiseStepTests
{
    // Round coefficients, so that the expected values do not move with a fit of the defaults.
    private static readonly DevelopTuning Round = DevelopTuning.Defaults
        .With("Detail.ChromaRadius", 6).With("Detail.ChromaEpsilon", 0.0004);

    [Fact]
    public void Grey_image_is_unchanged()
    {
        const int w = 64, h = 48;
        var random = new Random(8);
        var pixels = new byte[w * h * 3];
        for (int n = 0; n < w * h; n++) pixels.AsSpan(3 * n, 3).Fill((byte)random.Next(256));

        DecodedImage result = Apply(Step(), new DecodedImage(w, h, pixels));

        Assert.Equal(pixels, result.Pixels);
    }

    [Fact]
    public void Chroma_noise_is_reduced_and_luma_kept()
    {
        DecodedImage input = ChromaNoise();

        DecodedImage result = Apply(Step(), input);

        var (y0, cb0, cr0) = Luma.Split(input);
        var (y1, cb1, cr1) = Luma.Split(result);
        Assert.True(Std(cb1) <= 0.5 * Std(cb0), $"Cb {Std(cb0)} -> {Std(cb1)}");
        Assert.True(Std(cr1) <= 0.5 * Std(cr0), $"Cr {Std(cr0)} -> {Std(cr1)}");
        for (int n = 0; n < y0.Length; n++) Assert.Equal(y0[n], y1[n], 1.0 / 255);
    }

    // Luma 88 against 188: two colours of about equal luma give the guide no edge to follow.
    [Fact]
    public void A_colour_edge_on_a_luma_edge_is_kept()
    {
        const int w = 64, h = 32;
        var pixels = new byte[w * h * 3];
        for (int n = 0; n < w * h; n++)
        {
            byte[] colour = n % w < w / 2 ? [200, 40, 40] : [120, 210, 250];
            colour.CopyTo(pixels, 3 * n);
        }

        DecodedImage result = Apply(Step(), new DecodedImage(w, h, pixels));

        for (int n = 0; n < w * h; n++)
        {
            int x = n % w;
            if (x >= w / 2 - 3 && x < w / 2 + 3) continue;
            for (int c = 0; c < 3; c++) Assert.InRange(result.Pixels[3 * n + c] - pixels[3 * n + c], -2, 2);
        }
    }

    [Fact]
    public void Larger_amount_smooths_more()
    {
        DecodedImage input = ChromaNoise();

        var (_, cb25, cr25) = Luma.Split(Apply(Step(("ColorNoiseReduction", "25")), input));
        var (_, cb50, cr50) = Luma.Split(Apply(Step(("ColorNoiseReduction", "50")), input));

        Assert.True(Std(cb50) < Std(cb25), $"Cb {Std(cb25)} -> {Std(cb50)}");
        Assert.True(Std(cr50) < Std(cr25), $"Cr {Std(cr25)} -> {Std(cr50)}");
    }

    [Theory, InlineData(6000, 9), InlineData(3000, 5), InlineData(600, 1)]
    public void Radius_scales_with_the_frame(int maxSide, int expected)
    {
        ColorNoiseStep? step = ColorNoiseStep.TryCreate(
            Settings(("ColorNoiseReduction", "25")), Round, maxSide, NoNote);

        Assert.Equal(expected, step!.Radius);
        Assert.Equal("colour noise reduction", step.Name);
    }

    [Fact]
    public void A_radius_that_rounds_to_zero_gives_no_step()
    {
        var notes = new List<string>();

        Assert.Null(ColorNoiseStep.TryCreate(
            Settings(("ColorNoiseReduction", "25")), Round, 300, notes.Add));

        Assert.Equal(["radius rounds to 0 at 300 px; not applied"], notes);
    }

    [Theory, InlineData("abc"), InlineData("NaN")]
    public void A_non_numeric_amount_gives_no_step_and_a_note(string amount)
    {
        var notes = new List<string>();

        Assert.Null(ColorNoiseStep.TryCreate(
            Settings(("ColorNoiseReduction", amount), ("ColorNoiseReductionDetail", "abc")),
            Round, 6000, notes.Add));

        Assert.Equal(["ColorNoiseReduction is not a number; not applied"], notes);
    }

    [Theory, InlineData(null), InlineData("0")]
    public void Zero_or_absent_amount_gives_no_step(string? amount)
    {
        DevelopSettings s = amount is null ? DevelopSettings.Empty : Settings(("ColorNoiseReduction", amount));
        // The modifiers of a step there is not are not worth a note.
        s = s.With(new Dictionary<string, string> { ["ColorNoiseReductionDetail"] = "abc" });

        Assert.Null(ColorNoiseStep.TryCreate(s, Round, 6000, NoNote));
    }

    [Theory]
    [InlineData("-5", null, "ColorNoiseReduction -5 clamped to 0")]
    [InlineData("150", 36, "ColorNoiseReduction 150 clamped to 100")]
    public void Out_of_range_amount_is_clamped_with_a_note(string amount, int? radius, string expected)
    {
        var notes = new List<string>();

        ColorNoiseStep? step = ColorNoiseStep.TryCreate(
            Settings(("ColorNoiseReduction", amount)), Round, 6000, notes.Add);

        Assert.Equal(radius, step?.Radius);
        Assert.Equal([expected], notes);
    }

    [Fact]
    public void Out_of_range_and_non_numeric_modifiers_note_and_continue()
    {
        var notes = new List<string>();

        ColorNoiseStep? step = ColorNoiseStep.TryCreate(
            Settings(("ColorNoiseReduction", "25"), ("ColorNoiseReductionDetail", "abc"),
                ("ColorNoiseReductionSmoothness", "150")),
            Round, 6000, notes.Add);

        Assert.Equal(
            ["ColorNoiseReductionDetail is not a number; using 50", "ColorNoiseReductionSmoothness 150 clamped to 100"],
            notes);
        Assert.Equal((float)Round["Detail.ChromaEpsilon"], step!.Epsilon);
        Assert.Equal(12, step.Radius); // smoothness 100
    }

    [Theory, InlineData("0", 2.0), InlineData("100", -2.0)]
    public void Higher_detail_lowers_epsilon(string detail, double stops)
    {
        ColorNoiseStep step = Step(("ColorNoiseReductionDetail", detail));

        Assert.Equal(Round["Detail.ChromaEpsilon"] * Math.Pow(2, stops), step.Epsilon, 1e-9);
    }

    [Theory, InlineData(1, 1), InlineData(2, 5), InlineData(3, 3)]
    public void Tiny_images_pass_through(int w, int h)
    {
        var image = new DecodedImage(w, h, Enumerable.Range(0, w * h * 3).Select(n => (byte)(n * 37)).ToArray());

        DecodedImage result = Apply(Step(), image);

        Assert.Equal((w, h), (result.Width, result.Height));
        result.Validate();
    }

    [Fact]
    public void Input_is_not_modified()
    {
        DecodedImage input = ChromaNoise();
        byte[] before = (byte[])input.Pixels.Clone();

        Apply(Step(), input);

        Assert.Equal(before, input.Pixels);
    }

    private static DevelopSettings Settings(params (string Name, string Value)[] values) =>
        DevelopSettings.Empty.With(values.ToDictionary(v => v.Name, v => v.Value));

    // The step for a 6000 px frame, at Camera Raw's default amount unless one is given.
    private static ColorNoiseStep Step(params (string Name, string Value)[] values)
    {
        DevelopSettings s = Settings(("ColorNoiseReduction", "25"))
            .With(values.ToDictionary(v => v.Name, v => v.Value));
        return ColorNoiseStep.TryCreate(s, Round, 6000, NoNote)!;
    }

    private static DecodedImage Apply(ColorNoiseStep step, DecodedImage image) => step.Apply(image, NoNote);

    private static void NoNote(string note) => Assert.Fail($"unexpected note: {note}");

    private static DecodedImage ChromaNoise()
    {
        const int w = 128, h = 96;
        var random = new Random(9);
        float[] y = Enumerable.Repeat(0.5f, w * h).ToArray();
        float[] cb = Enumerable.Range(0, w * h).Select(_ => 0.1f * random.NextSingle() - 0.05f).ToArray();
        float[] cr = Enumerable.Range(0, w * h).Select(_ => 0.1f * random.NextSingle() - 0.05f).ToArray();
        return Luma.Join(w, h, y, cb, cr, 8);
    }

    private static double Std(float[] values)
    {
        double mean = values.Average(v => (double)v);
        return Math.Sqrt(values.Average(v => (v - mean) * (v - mean)));
    }
}
