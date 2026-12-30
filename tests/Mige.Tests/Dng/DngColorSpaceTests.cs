using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Common;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;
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
