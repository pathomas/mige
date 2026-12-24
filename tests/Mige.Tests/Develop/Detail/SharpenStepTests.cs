using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Core;

namespace Mige.Tests.Develop.Detail;

public class SharpenStepTests
{
    // Round coefficients, so that the expected values do not move with a fit of the defaults.
    private static readonly DevelopTuning Round = DevelopTuning.Defaults
        .With("Detail.SharpenGain", 1).With("Detail.RadiusScale", 1).With("Detail.HaloKnee", 0.05);

    [Fact]
    public void Flat_image_is_unchanged()
    {
        const int w = 32, h = 24;
        DecodedImage input = Image(w, h, (_, _) => (120, 130, 140));

        DecodedImage result = Apply(Step(("Sharpness", "150"), ("SharpenEdgeMasking", "50")), input);

        Assert.Equal(input.Pixels, result.Pixels);
    }

    [Fact]
    public void A_blurred_edge_gets_steeper()
    {
        const int w = 64, h = 16;
        float[] edge = Enumerable.Range(0, w * h).Select(n => n % w < w / 2 ? 60f : 190f).ToArray();
        float[] soft = GaussianBlur.Apply(edge, w, h, 1.5);
        DecodedImage input = Image(w, h, (x, y) => Grey((int)MathF.Round(soft[y * w + x])));

        DecodedImage result = Apply(Step(), input);

        Assert.True(MaxGradient(result) > MaxGradient(input), $"{MaxGradient(input)} -> {MaxGradient(result)}");
    }

    [Fact]
    public void Neutral_stays_neutral()
    {
        const int w = 96, h = 64;
        var random = new Random(10);
        DecodedImage input = Image(w, h, (x, _) => Grey(Math.Clamp(x * 255 / (w - 1) + random.Next(-12, 13), 0, 255)));

        DecodedImage result = Apply(Step(("Sharpness", "100")), input);

        Assert.NotEqual(input.Pixels, result.Pixels);
        for (int n = 0; n < w * h; n++)
        {
            Assert.Equal(result.Pixels[3 * n], result.Pixels[3 * n + 1]);
            Assert.Equal(result.Pixels[3 * n], result.Pixels[3 * n + 2]);
        }
    }

    [Fact]
    public void Higher_detail_gives_more_overshoot()
    {
        DecodedImage input = Edge(50, 200);

        DecodedImage low = Apply(Step(("Sharpness", "100"), ("SharpenDetail", "0")), input);
        DecodedImage high = Apply(Step(("Sharpness", "100"), ("SharpenDetail", "100")), input);

        Assert.True(high.Pixels.Max() > low.Pixels.Max(), $"{low.Pixels.Max()} -> {high.Pixels.Max()}");
    }

    // A grey 128 half with +-2 noise beside a 40 to 220 edge. The join of the two halves is an edge too,
    // so the flat half is checked away from it.
    [Fact]
    public void Edge_masking_spares_flat_noise()
    {
        const int w = 96, h = 48, flat = w / 2 - 6;
        var random = new Random(11);
        DecodedImage input = Image(w, h, (x, _) =>
            Grey(x < w / 2 ? 128 + random.Next(-2, 3) : x < 3 * w / 4 ? 40 : 220));
        (string, string)[] strong = [("Sharpness", "150"), ("SharpenDetail", "100")];

        DecodedImage unmasked = Apply(Step(strong), input);
        DecodedImage masked = Apply(Step([.. strong, ("SharpenEdgeMasking", "100")]), input);

        int Change(DecodedImage result) => Enumerable.Range(0, w * h)
            .Where(n => n % w < flat)
            .Max(n => Math.Abs(result.Pixels[3 * n] - input.Pixels[3 * n]));
        Assert.True(Change(unmasked) > 1, $"unmasked {Change(unmasked)}");
        Assert.InRange(Change(masked), 0, 1);
        Assert.True(masked.Pixels.Max() > 220, $"bright side {masked.Pixels.Max()}");
    }

    // So small that the float threshold is 0: flat pixels would be 0 / 0, then black.
    [Theory, InlineData("1e-44"), InlineData("1e-60")]
    public void A_vanishing_edge_masking_is_no_mask(string masking)
    {
        DecodedImage input = Edge(50, 200);

        DecodedImage result = Apply(Step(("Sharpness", "100"), ("SharpenEdgeMasking", masking)), input);

        Assert.Equal(Apply(Step(("Sharpness", "100")), input).Pixels, result.Pixels);
    }

    [Fact]
    public void Extremes_clamp_and_do_not_wrap()
    {
        DecodedImage input = Edge(0, 255);

        DecodedImage result = Apply(Step(("Sharpness", "150"), ("SharpenDetail", "100")), input);

        Assert.Equal(input.Pixels, result.Pixels);
    }

    // One row, one hard edge: the values follow from the formula.
    [Fact]
    public void Halo_suppression_follows_the_formula()
    {
        DecodedImage input = Edge(50, 200);
        float[] y = Luma.Y(input);
        float[] blurred = GaussianBlur.Apply(y, input.Width, input.Height, 1.0);

        DecodedImage result = Apply(Step(("Sharpness", "100"), ("SharpenDetail", "25")), input);

        for (int n = 0; n < y.Length; n++)
        {
            double d = y[n] - blurred[n], u = d / Round["Detail.HaloKnee"];
            double expected = input.Pixels[3 * n] + 255 * d * (0.25 + 0.75 / (1 + u * u));
            Assert.Equal((byte)Math.Clamp(Math.Round(expected, MidpointRounding.AwayFromZero), 0, 255),
                result.Pixels[3 * n]);
        }
    }

    [Fact]
    public void Tuning_sets_amount_and_sigma()
    {
        SharpenStep step = Step();

        Assert.Equal("sharpening", step.Name);
        Assert.Equal(0.4, step.Amount, 1e-12);
        Assert.Equal(1.0, step.Sigma);

        SharpenStep tuned = SharpenStep.TryCreate(Settings(("Sharpness", "40"), ("SharpenRadius", "2")),
            Round.With("Detail.SharpenGain", 2).With("Detail.RadiusScale", 1.5), NoNote)!;

        Assert.Equal(0.8, tuned.Amount, 1e-12);
        Assert.Equal(3.0, tuned.Sigma, 1e-12);
    }

    [Theory, InlineData(null), InlineData("0")]
    public void Zero_or_absent_sharpness_gives_no_step(string? amount)
    {
        DevelopSettings s = amount is null ? DevelopSettings.Empty : Settings(("Sharpness", amount));
        // The modifiers of a step there is not are not worth a note.
        s = s.With(new Dictionary<string, string> { ["SharpenRadius"] = "abc" });

        Assert.Null(SharpenStep.TryCreate(s, Round, NoNote));
    }

    [Theory, InlineData("abc"), InlineData("NaN")]
    public void A_non_numeric_sharpness_gives_no_step_and_a_note(string amount)
    {
        var notes = new List<string>();

        Assert.Null(SharpenStep.TryCreate(
            Settings(("Sharpness", amount), ("SharpenRadius", "abc")), Round, notes.Add));

        Assert.Equal(["Sharpness is not a number; not applied"], notes);
    }

    [Theory]
    [InlineData("-5", null, "Sharpness -5 clamped to 0")]
    [InlineData("200", 1.5, "Sharpness 200 clamped to 150")]
    public void Out_of_range_sharpness_is_clamped_with_a_note(string amount, double? expectedAmount, string expected)
    {
        var notes = new List<string>();

        SharpenStep? step = SharpenStep.TryCreate(Settings(("Sharpness", amount)), Round, notes.Add);

        Assert.Equal(expectedAmount, step?.Amount);
        Assert.Equal([expected], notes);
    }

    [Theory]
    [InlineData("10", 3.0, "SharpenRadius 10 clamped to 3")]
    [InlineData("0.1", 0.5, "SharpenRadius 0.1 clamped to 0.5")]
    [InlineData("abc", 1.0, "SharpenRadius is not a number; using 1")]
    public void Out_of_range_radius_is_clamped_with_a_note(string radius, double sigma, string expected)
    {
        var notes = new List<string>();
        DevelopTuning tuning = Round.With("Detail.RadiusScale", 1.25);

        SharpenStep? step = SharpenStep.TryCreate(
            Settings(("Sharpness", "40"), ("SharpenRadius", radius)), tuning, notes.Add);

        Assert.Equal(sigma * 1.25, step!.Sigma, 1e-12);
        Assert.Equal([expected], notes);
    }

    [Fact]
    public void Out_of_range_and_non_numeric_modifiers_note_and_continue()
    {
        var notes = new List<string>();

        SharpenStep? step = SharpenStep.TryCreate(
            Settings(("Sharpness", "40"), ("SharpenDetail", "abc"), ("SharpenEdgeMasking", "150")),
            Round, notes.Add);

        Assert.NotNull(step);
        Assert.Equal(["SharpenDetail is not a number; using 25", "SharpenEdgeMasking 150 clamped to 100"], notes);
    }

    [Theory, InlineData(1, 1), InlineData(2, 5), InlineData(3, 3), InlineData(5, 1)]
    public void Tiny_images_pass_through(int w, int h)
    {
        var image = new DecodedImage(w, h, Enumerable.Range(0, w * h * 3).Select(n => (byte)(n * 37)).ToArray());

        DecodedImage result = Apply(Step(("Sharpness", "150"), ("SharpenEdgeMasking", "100")), image);

        Assert.Equal((w, h), (result.Width, result.Height));
        result.Validate();
    }

    [Fact]
    public void Input_is_not_modified()
    {
        DecodedImage input = Edge(50, 200);
        byte[] before = (byte[])input.Pixels.Clone();

        Apply(Step(), input);

        Assert.Equal(before, input.Pixels);
    }

    private static DevelopSettings Settings(params (string Name, string Value)[] values) =>
        DevelopSettings.Empty.With(values.ToDictionary(v => v.Name, v => v.Value));

    // The step at Camera Raw's default amount unless one is given.
    private static SharpenStep Step(params (string Name, string Value)[] values)
    {
        DevelopSettings s = Settings(("Sharpness", "40"))
            .With(values.ToDictionary(v => v.Name, v => v.Value));
        return SharpenStep.TryCreate(s, Round, NoNote)!;
    }

    private static DecodedImage Apply(SharpenStep step, DecodedImage image) => step.Apply(image, NoNote);

    private static void NoNote(string note) => Assert.Fail($"unexpected note: {note}");

    private static (int, int, int) Grey(int value) => (value, value, value);

    private static DecodedImage Image(int width, int height, Func<int, int, (int R, int G, int B)> colour)
    {
        var pixels = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                var (r, g, b) = colour(x, y);
                int at = 3 * (y * width + x);
                (pixels[at], pixels[at + 1], pixels[at + 2]) = ((byte)r, (byte)g, (byte)b);
            }
        }

        return new DecodedImage(width, height, pixels);
    }

    // A hard vertical edge in the middle of a grey image.
    private static DecodedImage Edge(int left, int right) => Image(32, 8, (x, _) => Grey(x < 16 ? left : right));

    private static int MaxGradient(DecodedImage image) => Enumerable.Range(0, image.Width * image.Height)
        .Where(n => n % image.Width < image.Width - 1)
        .Max(n => Math.Abs(image.Pixels[3 * n + 3] - image.Pixels[3 * n]));
}
