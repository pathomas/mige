using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Common;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;
using Mige.Tests.Develop;
using Mige.Tests.Develop.Post;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Dng;

/// <summary>DNG renders in other colour spaces than sRGB.</summary>
public class DngColorSpaceTests(ITestOutputHelper output)
{
    public static TheoryData<RgbColorSpace> Others =>
        [RgbColorSpace.DisplayP3, RgbColorSpace.AdobeRgb, RgbColorSpace.ProPhotoRgb, RgbColorSpace.Rec2020];

    private static readonly string[] GoldenNames =
        ["04_PGTM2_per_profile", "12_ImageStats_WeightedAverage", "16_synthetic_rgbtables_background", "21_orientation_6"];

    public static TheoryData<string, RgbColorSpace> GoldenCases
    {
        get
        {
            var data = new TheoryData<string, RgbColorSpace>();
            foreach (string name in GoldenNames)
            foreach (RgbColorSpace space in Others) data.Add(name, space);
            return data;
        }
    }

    private static byte[] File(ushort orientation = 1)
    {
        var random = new Random(11);
        return SyntheticDng.LinearRaw(48, 32, [.. Enumerable.Range(0, 48 * 32 * 3).Select(_ => (ushort)random.Next(65536))], orientation);
    }

    private static PreparedNegative Synthetic() => DngDevelop.Prepare(new MemoryStream(File()));

    private static PreparedNegative Golden(string name)
    {
        using var file = System.IO.File.OpenRead(GoldenData.SamplePath(name));
        return DngDevelop.Prepare(file);
    }

    private static DecodedImage Render(PreparedNegative n, RgbColorSpace space, int bitDepth, DevelopSettings? settings = null, IRenderBackend? backend = null) =>
        DngDevelop.Render(n, settings ?? DevelopSettings.Empty,
            settings is null ? DngDecodeOptions.Default : new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []), backend,
            note => { if (note.Contains(DngDevelop.GpuFallbackMarker)) Assert.Fail(note); }, bitDepth, space);

    private static DecodedImage ToSrgb(DecodedImage image) =>
        ColorConversion.Convert(image, ColorConversion.Skia(image.ColorSpace), RgbColorSpace.Srgb);

    /// <summary>
    /// The largest difference between two 16-bit images, in codes of 255, on the pixels where no channel of
    /// <paramref name="reference"/> is clipped, with the 99th percentile and the share of pixels compared.
    /// </summary>
    private static (double Max, double P99, double Share) Inside(DecodedImage image, DecodedImage reference)
    {
        ushort[] a = image.Pixels16, b = reference.Pixels16;
        Assert.Equal(b.Length, a.Length);
        var differences = new List<double>();
        for (int i = 0; i < b.Length; i += 3)
        {
            if (b.AsSpan(i, 3).ContainsAny((ushort)0, (ushort)65535)) continue;
            for (int c = i; c < i + 3; c++) differences.Add(Math.Abs(a[c] - b[c]) / 257.0);
        }

        Assert.NotEmpty(differences);
        differences.Sort();
        return (differences[^1], differences[(int)(differences.Count * 0.99)], differences.Count / (double)b.Length);
    }

    private void AssertAgreesWithSrgb(string name, PreparedNegative n, RgbColorSpace space)
    {
        var image = Render(n, space, 16);
        Assert.Equal(space, image.ColorSpace);

        var (max, p99, share) = Inside(ToSrgb(image), Render(n, RgbColorSpace.Srgb, 16));

        output.WriteLine($"{name} {space}: max {max:0.000}, P99 {p99:0.000} codes of 255, {share:P1} of the pixels inside sRGB");
        Assert.True(share > 0.05, $"{share:P1} inside");
        Assert.True(max <= 2, $"max {max}");
    }

    [Theory, MemberData(nameof(Others))]
    public void Back_in_srgb_it_agrees_with_the_srgb_render(RgbColorSpace space) => AssertAgreesWithSrgb("synthetic", Synthetic(), space);

    [GoldenTheory, MemberData(nameof(GoldenCases))]
    public void Back_in_srgb_a_golden_sample_agrees_with_the_srgb_render(string name, RgbColorSpace space) =>
        AssertAgreesWithSrgb(name, Golden(name), space);

    [Theory, MemberData(nameof(Others))]
    public void Colours_outside_srgb_are_kept(RgbColorSpace space)
    {
        var n = Synthetic();
        var srgb = Render(n, RgbColorSpace.Srgb, 16);
        var detour = ColorConversion.Convert(srgb, ColorConversion.Skia(RgbColorSpace.Srgb), space);

        Assert.True(ImageDiff.Compare(Render(n, space, 16), detour).Max > 2000);
    }

    // The render has the curve of sRGB in every space; the last step gives it that of the space.
    [Theory, MemberData(nameof(Others))]
    public void Eight_and_16_bits_come_from_the_same_render_and_are_rounded_once(RgbColorSpace space)
    {
        var n = Synthetic();
        var plan = DngDevelop.Plan(n, DevelopSettings.Empty, DngDecodeOptions.Default);
        ushort[] rendered = DngRenderer.RenderRgb16(plan.Negative, plan.Settings with { ColorSpace = Enum.Parse<OutputColorSpace>(space.ToString()) });
        RgbNumbers srgb = RgbNumbers.Of(RgbColorSpace.Srgb), own = RgbNumbers.Of(space);
        int Expected(ushort v, int max) => (int)Math.Round(max * own.Encode(srgb.Decode(v / 65535.0)), MidpointRounding.AwayFromZero);

        Assert.Equal(rendered.Select(v => Expected(v, 65535)), Render(n, space, 16).Pixels16.Select(v => (int)v));
        if (space != RgbColorSpace.DisplayP3) // which has no curve to change, so dngSharp gives the 8 bits
        {
            Assert.Equal(rendered.Select(v => Expected(v, 255)), Render(n, space, 8).Pixels.Select(v => (int)v));
        }
    }

    private const string Strong = """
        crs:ProcessVersion="15.4" crs:Contrast2012="+60" crs:Highlights2012="-80" crs:Shadows2012="+80" crs:Clarity2012="+60" crs:Dehaze="+30" crs:Sharpness="60"
        crs:ColorNoiseReduction="25" crs:LuminanceSmoothing="30" crs:PostCropVignetteAmount="-40" crs:PostCropVignetteStyle="1"
        """;

    [Theory, MemberData(nameof(Others))]
    public void Develop_steps_see_the_curve_of_srgb(RgbColorSpace space)
    {
        var n = Synthetic();
        var settings = TestImages.Settings(Strong);
        var plan = DngDevelop.Plan(n, settings, new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []));
        Assert.NotEmpty(plan.PostSteps);
        var rendered = new DecodedImage(48, 32,
            DngRenderer.RenderRgb16(plan.Negative, plan.Settings with { ColorSpace = Enum.Parse<OutputColorSpace>(space.ToString()) }));
        var expected = ColorConversion.FromSrgbCurve(DngDevelop.ApplyPostSteps(rendered, plan.PostSteps, _ => { }), space, 16);

        foreach (int bitDepth in new[] { 8, 16 })
        {
            var image = Render(n, space, bitDepth, settings);
            Assert.Equal((space, bitDepth), (image.ColorSpace, image.BitDepth));
            if (bitDepth == 16) Assert.Equal(expected.Pixels16, image.Pixels16);
        }
    }

    [GoldenTheory, MemberData(nameof(Others))]
    public void Strong_develop_settings_look_nearly_the_same(RgbColorSpace space)
    {
        var n = Golden("12_ImageStats_WeightedAverage");
        var settings = TestImages.Settings(Strong);

        var (max, p99, share) = Inside(ToSrgb(Render(n, space, 16, settings)), Render(n, RgbColorSpace.Srgb, 16, settings));

        output.WriteLine($"{space}: max {max:0.00}, P99 {p99:0.00} codes of 255, {share:P1} of the pixels inside sRGB");
        Assert.True(p99 <= 12, $"P99 {p99}");
    }

    private const string Grading = """
        crs:ProcessVersion="15.4" crs:SplitToningShadowHue="220" crs:SplitToningShadowSaturation="40"
        crs:SplitToningHighlightHue="40" crs:SplitToningHighlightSaturation="40"
        """;

    // Without the conversion of the tints P99 is 2.4, 4.3, 23.5 and 10.6.
    [GoldenTheory]
    [InlineData(RgbColorSpace.DisplayP3, 1.5)]
    [InlineData(RgbColorSpace.AdobeRgb, 2.5)]
    [InlineData(RgbColorSpace.ProPhotoRgb, 8)] // which has a note
    [InlineData(RgbColorSpace.Rec2020, 4)]
    public void Colour_grading_looks_nearly_the_same(RgbColorSpace space, double limit)
    {
        var n = Golden("12_ImageStats_WeightedAverage");
        var settings = TestImages.Settings(Grading);

        var (max, p99, share) = Inside(ToSrgb(Render(n, space, 16, settings)), Render(n, RgbColorSpace.Srgb, 16, settings));

        output.WriteLine($"grading {space}: max {max:0.00}, P99 {p99:0.00} codes of 255, {share:P1} of the pixels inside sRGB");
        Assert.True(p99 <= limit, $"P99 {p99}");
    }

    // They act on the numbers of the space, which has a note. The limits, a little above what is measured, show a
    // wrong matrix or curve.
    [GoldenTheory]
    [InlineData(RgbColorSpace.DisplayP3, 10)]
    [InlineData(RgbColorSpace.AdobeRgb, 17)]
    [InlineData(RgbColorSpace.ProPhotoRgb, 48)]
    [InlineData(RgbColorSpace.Rec2020, 29)]
    public void Channel_curves_look_different_by_a_known_amount(RgbColorSpace space, double limit)
    {
        var n = Golden("12_ImageStats_WeightedAverage");
        var settings = Curves();

        var (max, p99, share) = Inside(ToSrgb(Render(n, space, 16, settings)), Render(n, RgbColorSpace.Srgb, 16, settings));

        output.WriteLine($"curves {space}: max {max:0.00}, P99 {p99:0.00} codes of 255, {share:P1} of the pixels inside sRGB");
        Assert.True(p99 <= limit, $"P99 {p99}");
    }

    // On grey the tint is all that there is, so nothing but its conversion counts.
    [Theory, MemberData(nameof(Others))]
    public void The_tint_of_a_mid_grey_is_the_same_colour(RgbColorSpace space)
    {
        var n = DngDevelop.Prepare(new MemoryStream(SyntheticDng.LinearRaw(16, 16, [.. Enumerable.Repeat((ushort)8000, 16 * 16 * 3)])));
        var settings = TestImages.Settings("""crs:ProcessVersion="15.4" crs:ColorGradeGlobalHue="120" crs:ColorGradeGlobalSat="60" crs:ColorGradeGlobalLum="10" """);
        var srgb = Render(n, RgbColorSpace.Srgb, 16, settings);

        var (max, _, _) = Inside(ToSrgb(Render(n, space, 16, settings)), srgb);

        output.WriteLine($"{space}: sRGB {string.Join(' ', srgb.Pixels16[..3].Select(v => v / 257))}, max {max:0.00}");
        Assert.True(srgb.Pixels16[1] - srgb.Pixels16[0] > 20 * 257, "a visible tint");
        Assert.True(max <= 1, $"max {max}");
    }

    private static DevelopSettings Curves(string attributes = "") => ChannelCurveStepTests.Xmp("crs:ProcessVersion=\"15.4\" " + attributes,
        ("ToneCurvePV2012Red", ["0, 0", "128, 160", "255, 255"]), ("ToneCurvePV2012Blue", ["0, 0", "128, 100", "255, 255"]));

    [Theory]
    [InlineData(RgbColorSpace.Srgb, null)]
    [InlineData(RgbColorSpace.DisplayP3, "ToneCurvePV2012Red, ToneCurvePV2012Blue: fitted for sRGB, look different in Display P3")]
    [InlineData(RgbColorSpace.AdobeRgb, "ToneCurvePV2012Red, ToneCurvePV2012Blue, Dehaze: fitted for sRGB, look different in Adobe RGB")]
    [InlineData(RgbColorSpace.ProPhotoRgb, "ToneCurvePV2012Red, ToneCurvePV2012Blue, Dehaze: fitted for sRGB, look different in ProPhoto RGB")]
    [InlineData(RgbColorSpace.Rec2020, "ToneCurvePV2012Red, ToneCurvePV2012Blue, Dehaze: fitted for sRGB, look different in Rec.2020")]
    public void Settings_that_look_different_in_another_space_are_noted_once(RgbColorSpace space, string? expected)
    {
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []);
        var notes = new List<string>();

        DngDevelop.Render(Synthetic(), Curves("crs:Dehaze=\"20\""), options, null, notes.Add, 16, space);

        Assert.Equal(expected is null ? [] : [expected], notes.Where(n => n.Contains("fitted for sRGB")));
    }

    [Fact]
    public void Colour_grading_is_noted_in_prophoto()
    {
        var notes = new List<string>();
        DngDevelop.Render(Synthetic(), TestImages.Settings(Grading), new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []), null, notes.Add, 16, RgbColorSpace.ProPhotoRgb);
        Assert.Single(notes, "colour grading: fitted for sRGB, look different in ProPhoto RGB");
    }

    [Theory]
    [InlineData(RgbColorSpace.Rec2020, Grading)]
    [InlineData(RgbColorSpace.ProPhotoRgb, "crs:ColorGradeGlobalLum=\"10\"")] // no tint
    [InlineData(RgbColorSpace.DisplayP3, "crs:Dehaze=\"20\"")]
    [InlineData(RgbColorSpace.ProPhotoRgb, "crs:Clarity2012=\"20\" crs:Sharpness=\"40\"")]
    public void Other_settings_have_no_such_note(RgbColorSpace space, string settings)
    {
        var notes = new List<string>();
        DngDevelop.Render(Synthetic(), TestImages.Settings(settings), new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []), null, notes.Add, 16, space);
        Assert.DoesNotContain(notes, n => n.Contains("fitted for sRGB"));
    }

    private sealed class Broken : IRenderBackend
    {
        public string Name => "Fake";
        public bool CanRender(PreparedNegative n, RenderSettings s) => true;
        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s) => throw new InvalidOperationException("driver fault");
        public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s) => throw new InvalidOperationException("driver fault");
        public SimpleImage RenderLinear(PreparedNegative n, RenderSettings s) => throw new InvalidOperationException("driver fault");
    }

    [Theory]
    [InlineData(RgbColorSpace.DisplayP3, 8)]
    [InlineData(RgbColorSpace.DisplayP3, 16)]
    [InlineData(RgbColorSpace.AdobeRgb, 8)]
    [InlineData(RgbColorSpace.AdobeRgb, 16)]
    public void After_a_broken_backend_the_cpu_renders_into_the_same_space(RgbColorSpace space, int bitDepth)
    {
        var notes = new List<string>();
        DecodedImage Decode(DngImageDecoder decoder) => decoder.Decode(new MemoryStream(File()), new DecodeContext(null, bitDepth, space));

        var image = Decode(new DngImageDecoder(new Broken(), notes.Add));

        var cpu = Decode(new DngImageDecoder());
        Assert.Equal((space, bitDepth), (image.ColorSpace, image.BitDepth));
        if (bitDepth == 16) Assert.Equal(cpu.Pixels16, image.Pixels16);
        else Assert.Equal(cpu.Pixels, image.Pixels);
        Assert.Equal("Dng decoder: Fake render failed, using the CPU: driver fault", Assert.Single(notes));
    }

    [GpuTheory, MemberData(nameof(GoldenCases))]
    public void Gpu_render_equals_the_cpu_render(string name, RgbColorSpace space)
    {
        var n = Golden(name);
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");
        var plan = DngDevelop.Plan(n, DevelopSettings.Empty, DngDecodeOptions.Default);
        Assert.True(gpu.CanRender(plan.Negative, plan.Settings), "GPU backend declines the file");

        var eight = ImageDiff.Compare(Render(n, space, 8, backend: gpu), Render(n, space, 8));
        var sixteen = ImageDiff.Compare(Render(n, space, 16, backend: gpu), Render(n, space, 16));

        output.WriteLine($"{name} {space}: 8 bits max {eight.Max}, 16 bits max {sixteen.Max}, P99 {sixteen.P99}");
        Assert.True(eight.Max <= 2, $"8 bits: max {eight.Max}");
        // One code of the render at black is 134 codes in Adobe RGB, whose curve has no straight start.
        Assert.True(sixteen.Max <= (space == RgbColorSpace.AdobeRgb ? 150 : 16), $"16 bits: max {sixteen.Max}");
    }

    /// <summary>The CPU render, as a backend that notes what it is asked for.</summary>
    private sealed class Recording : IRenderBackend
    {
        public readonly List<(int BitDepth, OutputColorSpace Space)> Renders = [];
        public string Name => "Fake";
        public bool CanRender(PreparedNegative n, RenderSettings s) => true;

        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s)
        {
            Renders.Add((8, s.ColorSpace));
            return DngRenderer.RenderRgb8(n, s);
        }

        public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s)
        {
            Renders.Add((16, s.ColorSpace));
            return DngRenderer.RenderRgb16(n, s);
        }

        public SimpleImage RenderLinear(PreparedNegative n, RenderSettings s) => DngRenderer.RenderLinear(n, s);
    }

    [Theory]
    [InlineData(null, 8, 8, OutputColorSpace.Srgb)]
    [InlineData(RgbColorSpace.Srgb, 8, 8, OutputColorSpace.Srgb)]
    [InlineData(RgbColorSpace.Srgb, 16, 16, OutputColorSpace.Srgb)]
    [InlineData(RgbColorSpace.DisplayP3, 8, 8, OutputColorSpace.DisplayP3)]
    [InlineData(RgbColorSpace.DisplayP3, 16, 16, OutputColorSpace.DisplayP3)]
    [InlineData(RgbColorSpace.AdobeRgb, 8, 16, OutputColorSpace.AdobeRgb)]
    [InlineData(RgbColorSpace.ProPhotoRgb, 8, 16, OutputColorSpace.ProPhotoRgb)]
    [InlineData(RgbColorSpace.Rec2020, 8, 16, OutputColorSpace.Rec2020)]
    public void The_decoder_renders_into_the_space_that_is_wanted(RgbColorSpace? wanted, int bitDepth, int rendered, OutputColorSpace space)
    {
        var backend = new Recording();
        var decoder = new DngImageDecoder(backend, Assert.Fail);

        var image = decoder.Decode(new MemoryStream(File(orientation: 6)), new DecodeContext(null, bitDepth, wanted));

        Assert.Equal([(rendered, space)], backend.Renders);
        Assert.Equal((wanted ?? RgbColorSpace.Srgb, bitDepth, 32, 48), (image.ColorSpace, image.BitDepth, image.Width, image.Height));
        image.Validate();
    }

    // An 8-bit image in Adobe RGB comes from a 16-bit render, which the limit must count like any other.
    [Fact]
    public void The_device_memory_of_a_render_does_not_depend_on_the_space()
    {
        var n = Synthetic();
        long expected = 48 * 32 * 6 * sizeof(float);
        Assert.All(Enum.GetValues<OutputColorSpace>(),
            space => Assert.Equal(expected, DeviceMemoryLimit.RequiredBytes(n, new RenderSettings(space))));
    }
}
