using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Effects;
using Mige.Codecs.Dng.Develop.Tone;
using Mige.Core;

namespace Mige.Tests.Develop.Post;

/// <summary>
/// Every post-render step on 16-bit images: the same picture as at 8 bits, with nothing on the way reduced to 8 bits.
/// The steps that read samples themselves are also compared with their formulas, in double.
/// </summary>
public sealed class SixteenBitStepTests
{
    public static TheoryData<string> Steps => PostStepCases.Names;

    /// <summary>Fails on a note, except the one the full-frame angled crop must give.</summary>
    private static DecodedImage Apply(string name, IPostRenderStep step, DecodedImage image)
    {
        var notes = new List<string>();
        var output = step.Apply(image, notes.Add);
        Assert.Equal(name == PostStepCases.FullFrameAngledCrop ? ["crop extends outside the rotated image; edges repeated"] : [], notes);
        return output;
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public void Widened_input_gives_the_8_bit_output(string name)
    {
        var step = PostStepCases.Create(name);
        foreach (var image in new[] { TestImages.ColourNoise(64, 48, seed: 1), TestImages.Noise(64, 48, 128, 60, seed: 2), MidTones() })
        {
            AssertSamePicture(Apply(name, step, image), Apply(name, step, TestImages.Widen(image)));
        }
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public void Input_detail_below_8_bits_reaches_the_output(string name)
    {
        var step = PostStepCases.Create(name);
        ushort[] codes = TestImages.Widen(MidTones()).Pixels16;
        // Both reduce to the same bytes, so a pass through 8 bits on the way in would give one output.
        DecodedImage Shifted(int by) => new(64, 48, [.. codes.Select(v => (ushort)(v + by))]);

        ushort[] low = Apply(name, step, Shifted(-50)).Pixels16, high = Apply(name, step, Shifted(50)).Pixels16;

        Assert.NotEqual(low, high);
        // Not only here and there: the difference of 100 comes through about as large as it went in.
        Assert.InRange(low.Zip(high, (a, b) => (double)Math.Abs(b - a)).Average(), 50, 200);
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public void Output_is_not_limited_to_8_bit_codes(string name)
    {
        const int width = 2048, height = 16;
        var ramp = new ushort[width * height * 3];
        for (int i = 0; i < ramp.Length; i++) ramp[i] = (ushort)Math.Round(65535.0 * (i / 3 % width) / (width - 1));

        ushort[] output = PostStepCases.Create(name).Apply(new DecodedImage(width, height, ramp), _ => { }).Pixels16;

        Assert.InRange(output.Distinct().Count(), 1001, 65536);
        // Black and white are multiples of 257 too, and a step may clip to them.
        Assert.InRange(output.Count(v => v % 257 == 0 && v is not (0 or 65535)), 0, output.Length / 10);
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public void Steps_do_not_mutate_16_bit_input(string name)
    {
        var image = TestImages.Widen(TestImages.ColourNoise(64, 48, seed: 1));
        ushort[] before = [.. image.Pixels16];

        var output = PostStepCases.Create(name).Apply(image, _ => { });

        Assert.Equal(before, image.Pixels16);
        Assert.NotEqual(before, output.Pixels16);
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public void Tiny_16_bit_images_pass_through_every_step(string name)
    {
        var step = PostStepCases.Create(name);
        foreach (var (w, h) in new[] { (1, 1), (2, 3), (8, 1) })
        {
            // PostStepContractTests checks the values of the 8-bit output.
            var image = TestImages.Solid(w, h, 200, 100, 50);
            AssertSamePicture(step.Apply(image, _ => { }), step.Apply(TestImages.Widen(image), _ => { }));
        }
    }

    [Fact]
    public void A_straight_crop_copies_the_16_bit_samples()
    {
        var image = AllCodes();

        var output = new CropStep(top: 0.25, left: 0.125, bottom: 0.75, right: 0.5).Apply(image, Assert.Fail);

        Assert.Equal((96, 128), (output.Width, output.Height));
        for (int i = 0; i < output.Pixels16.Length; i++)
        {
            int x = i / 3 % 96 + 32, y = i / 3 / 96 + 64;
            Assert.Equal(image.Pixels16[(y * 256 + x) * 3 + i % 3], output.Pixels16[i]);
        }
    }

    [Fact]
    public void An_angled_crop_interpolates_the_16_bit_samples()
    {
        // Planes, which bilinear sampling gives back exactly, so the output is their value at the turned position.
        const int size = 128;
        static double Plane(int c, double x, double y) => c switch
        {
            0 => 1000 + 37 * x + 11 * y,
            1 => 60000 - 200 * x - 150 * y,
            _ => 30000 + 3 * x - 5 * y,
        };
        var pixels = new ushort[size * size * 3];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (ushort)Plane(i % 3, i / 3 % size, i / 3 / size);

        var output = new CropStep(0.25, 0.25, 0.75, 0.75, 30).Apply(new DecodedImage(size, size, pixels), Assert.Fail);

        // The rectangle between the corners (32, 32) and (96, 96), its sides turned by 30 degrees.
        double cos = Math.Cos(Math.PI / 6), sin = Math.Sin(Math.PI / 6);
        int w = output.Width, h = output.Height;
        Assert.Equal(((int)Math.Floor(64 * cos + 64 * sin), (int)Math.Floor(64 * cos - 64 * sin)), (w, h));
        for (int i = 0; i < output.Pixels16.Length; i++)
        {
            double du = i / 3 % w + 0.5 - w / 2.0, dv = i / 3 / w + 0.5 - h / 2.0;
            double expected = Plane(i % 3, 63.5 + cos * du - sin * dv, 63.5 + sin * du + cos * dv);
            Assert.InRange(output.Pixels16[i] - expected, -0.501, 0.501);
        }
    }

    [Fact]
    public void Channel_curves_follow_the_spline_at_every_16_bit_code()
    {
        string[] points = ["0, 0", "64, 100", "192, 210", "255, 255"];
        var settings = Curves(points);
        var image = AllCodes();

        var output = ChannelCurveStep.TryCreate(settings, Assert.Fail)!.Apply(image, Assert.Fail);

        var curve = ToneCurvePanel.Point(settings, "ToneCurvePV2012Red", out _)!;
        for (int i = 0; i < image.Pixels16.Length; i++)
        {
            int code = image.Pixels16[i];
            int expected = i % 3 != 0 ? code : (int)Math.Round(65535 * curve(code / 65535.0), MidpointRounding.AwayFromZero);
            if (expected != output.Pixels16[i]) Assert.Fail($"channel {i % 3}, code {code}: {output.Pixels16[i]}, not {expected}");
        }
    }

    [Fact]
    public void A_curve_that_rounds_to_the_identity_at_8_bits_still_applies_at_16()
    {
        var step = ChannelCurveStep.TryCreate(Curves("0, 0", "128, 128.1", "255, 255"), Assert.Fail)!;
        var image8 = TestImages.Ramp(256);
        var image16 = TestImages.Widen(image8);

        Assert.Same(image8, step.Apply(image8, Assert.Fail));
        Assert.NotEqual(image16.Pixels16, step.Apply(image16, Assert.Fail).Pixels16);
    }

    [Fact]
    public void A_curve_that_rounds_to_the_identity_at_16_bits_returns_the_input()
    {
        var step = ChannelCurveStep.TryCreate(Curves("0, 0", "128, 128.0001", "255, 255"), Assert.Fail)!;
        var image = AllCodes();

        Assert.Same(image, step.Apply(image, Assert.Fail));
    }

    // The 16-bit tables are built by the first conversion that needs them; the others may arrive meanwhile.
    [Fact]
    public void Channel_curves_can_start_on_several_threads_at_once()
    {
        var step = PostStepCases.Create("channel curves");
        var image = AllCodes();
        var outputs = new ushort[4][];
        using var barrier = new Barrier(outputs.Length);
        var threads = Enumerable.Range(0, outputs.Length).Select(i => new Thread(() =>
        {
            barrier.SignalAndWait();
            outputs[i] = step.Apply(image, _ => { }).Pixels16;
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        ushort[] expected = PostStepCases.Create("channel curves").Apply(image, _ => { }).Pixels16;
        Assert.All(outputs, o => Assert.True(expected.AsSpan().SequenceEqual(o)));
    }

    // Luma, blur and mask from the 16-bit samples: through 8 bits the luma alone would move the output by hundreds.
    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void Sharpening_follows_the_formula_at_16_bits(int masking)
    {
        const int width = 64, height = 48;
        var random = new Random(5);
        var pixels = new ushort[width * height * 3];
        for (int i = 0; i < pixels.Length; i++)
        {
            // A soft slope with noise of about 2 of the 8-bit codes, and an edge.
            pixels[i] = (ushort)(20000 + 40 * (i / 3 % width) + 3000 * (i % 3) + random.Next(600) + (i / 3 % width > 40 ? 9000 : 0));
        }

        var step = SharpenStep.TryCreate(TestImages.Settings($"""
            crs:Sharpness="80" crs:SharpenDetail="40" crs:SharpenEdgeMasking="{masking}"
            """), DevelopTuning.Defaults, Assert.Fail)!;

        ushort[] output = step.Apply(new DecodedImage(width, height, pixels), Assert.Fail).Pixels16;

        var y = new float[width * height];
        for (int n = 0; n < y.Length; n++)
        {
            y[n] = (float)((0.299 * pixels[3 * n] + 0.587 * pixels[3 * n + 1] + 0.114 * pixels[3 * n + 2]) / 65535);
        }

        float[] blurred = GaussianBlur.Apply(y, width, height, step.Sigma), guide = GaussianBlur.Apply(y, width, height, 1);
        double threshold = DevelopTuning.Defaults["Detail.EdgeMaskScale"]
            * Math.Pow(masking / 100.0, DevelopTuning.Defaults["Detail.EdgeMaskPower"]);
        var masks = new List<double>();
        for (int n = 0; n < y.Length; n++)
        {
            int x = n % width, row = n / width;
            double mask = 1;
            if (masking > 0)
            {
                int l = Math.Max(x - 1, 0), r = Math.Min(x + 1, width - 1), u = Math.Max(row - 1, 0), v = Math.Min(row + 1, height - 1);
                double gx = ((double)guide[row * width + r] - guide[row * width + l]) / (r - l);
                double gy = ((double)guide[v * width + x] - guide[u * width + x]) / (v - u);
                double t = Math.Clamp(Math.Sqrt(gx * gx + gy * gy) / threshold - 0.5, 0, 1);
                mask = t * t * (3 - 2 * t);
                masks.Add(mask);
            }

            double d = (double)y[n] - blurred[n], k = d / DevelopTuning.Defaults["Detail.HaloKnee"];
            double change = 65535 * step.Amount * d * (0.4 + 0.6 / (1 + k * k)) * mask;
            for (int c = 0; c < 3; c++)
            {
                Assert.InRange(output[3 * n + c] - Math.Clamp(pixels[3 * n + c] + change, 0, 65535), -1, 1);
            }
        }

        // The mask was partly open somewhere, or its values were not tested.
        if (masking > 0) Assert.Contains(masks, m => m is > 0.1 and < 0.9);
    }

    [Theory]
    [InlineData(1, -60)]
    [InlineData(1, 60)]
    [InlineData(2, -60)]
    [InlineData(2, 60)]
    [InlineData(3, -60)]
    [InlineData(3, 60)]
    public void The_vignette_follows_the_formula_at_every_16_bit_code(int style, int amount)
    {
        // Starting at the centre, with next to no feather, the mask is 1 at every pixel of an even-sized image.
        var tuning = DevelopTuning.Defaults.With("Effects.VignetteMidpointBase", 0).With("Effects.VignetteFeatherMin", 0.001);
        var step = VignetteStep.TryCreate(TestImages.Settings($"""
            crs:PostCropVignetteAmount="{amount}" crs:PostCropVignetteStyle="{style}" crs:PostCropVignetteMidpoint="0"
            crs:PostCropVignetteFeather="0" crs:PostCropVignetteHighlightContrast="80"
            """), tuning, [])!;
        var image = AllCodes();

        ushort[] output = step.Apply(image, Assert.Fail).Pixels16;

        for (int i = 0; i < output.Length; i += 3)
        {
            double[] unit = [.. image.Pixels16.AsSpan(i, 3).ToArray().Select(v => v / 65535.0)];
            double[] expected;
            if (style == 3)
            {
                double opacity = Math.Abs(amount) / 100.0 * tuning["Effects.VignettePaintStrength"];
                expected = [.. unit.Select(v => v + ((amount < 0 ? 0 : 1) - v) * opacity)];
            }
            else
            {
                double[] linear = [.. unit.Select(v => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4))];
                double gain = Math.Pow(2, tuning["Effects.VignetteStops"] * amount / 100);
                if (style == 1)
                {
                    double knee = tuning["Effects.VignetteHighlightKnee"];
                    double luminance = 0.2126 * linear[0] + 0.7152 * linear[1] + 0.0722 * linear[2];
                    double t = Math.Clamp((luminance - knee) / (1 - knee), 0, 1);
                    gain += (1 - gain) * 0.8 * t * t * (3 - 2 * t);
                }

                double scale = style == 2 ? Math.Max(1, linear.Max() * gain) : 1;
                expected = [.. linear.Select(v => Math.Min(v * gain / scale, 1))
                    .Select(v => v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055)];
            }

            for (int c = 0; c < 3; c++)
            {
                double difference = output[i + c] - 65535 * expected[c];
                if (Math.Abs(difference) > 1) Assert.Fail($"input {string.Join(' ', unit)}, channel {c}: off by {difference}");
            }
        }
    }

    // Where the vignette starts it changes next to nothing, so encoding must give back each code.
    [Fact]
    public void The_vignette_is_seamless_where_it_starts()
    {
        var step = VignetteStep.TryCreate(TestImages.Settings("""crs:PostCropVignetteAmount="-60" """),
            DevelopTuning.Defaults.With("Effects.VignetteStops", 0), [])!;
        var image = AllCodes();

        Assert.True(image.Pixels16.AsSpan().SequenceEqual(step.Apply(image, Assert.Fail).Pixels16));
    }

    // Coloured, so that colour noise reduction has work to do, and away from black and white, so that nothing clips.
    private static DecodedImage MidTones() => new(64, 48,
        [.. TestImages.ColourNoise(64, 48, seed: 1).Pixels.Select(v => (byte)(100 + v / 5))]);

    // Half a code of 8-bit rounding: this also keeps round(output16 / 257) within 1 of the 8-bit output.
    private static void AssertSamePicture(DecodedImage expected, DecodedImage actual)
    {
        Assert.Equal((expected.Width, expected.Height, 16), (actual.Width, actual.Height, actual.BitDepth));
        actual.Validate();
        Assert.InRange(expected.Pixels.Zip(actual.Pixels16, (a, b) => Math.Abs(a - b / 257.0)).Max(), 0, 0.51);
    }

    private static DevelopSettings Curves(params string[] redPoints) => DevelopSettings.Parse(System.Text.Encoding.UTF8.GetBytes($"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/">
        <crs:ToneCurvePV2012Red><rdf:Seq>{string.Concat(redPoints.Select(p => $"<rdf:li>{p}</rdf:li>"))}</rdf:Seq></crs:ToneCurvePV2012Red>
        </rdf:Description></rdf:RDF></x:xmpmeta>
        """));

    private static DecodedImage AllCodes() => TestImages.AllCodes16();
}
