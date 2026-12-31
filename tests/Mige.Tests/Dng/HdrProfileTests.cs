using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Common;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Core;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Dng;

/// <summary>A DNG whose own profile is an HDR one gives a normal SDR picture.</summary>
public class HdrProfileTests(ITestOutputHelper output)
{
    private const string Note = "HDR profile: rendered as SDR, highlights above white rolled off";

    // Two stops: the brightest sample is 4 times white.
    private const int Stops = 2;

    /// <summary>One row of pixels, given in linear light with white at 1, up to 4.</summary>
    private static byte[] File(params (double R, double G, double B)[] pixels) => SyntheticDng.LinearRaw(pixels.Length, 1,
        [.. pixels.SelectMany(p => new[] { p.R, p.G, p.B }).Select(v => (ushort)Math.Round(v / 4 * 65535))], hdrStops: Stops);

    private static byte[] Greys(params double[] values) => File([.. values.Select(v => (v, v, v))]);

    private static double[] RampTo(double brightest) => [.. Enumerable.Range(0, 200).Select(i => i * brightest / 199)];

    private static PreparedNegative Prepare(byte[] file)
    {
        var n = DngDevelop.Prepare(new MemoryStream(file));
        Assert.True(DngRenderer.IsHdrOutput(n, new RenderSettings()));
        return n;
    }

    private static DecodedImage Render(PreparedNegative n, int bitDepth = 16, RgbColorSpace space = RgbColorSpace.Srgb) =>
        DngDevelop.Render(n, DevelopSettings.Empty, DngDecodeOptions.Default, null, _ => { }, bitDepth, space);

    /// <summary>The sample of the green channel of each pixel, in linear light.</summary>
    private static double[] Light(DecodedImage image) =>
        [.. image.Pixels16.Where((_, i) => i % 3 == 1).Select(v => RgbNumbers.Of(image.ColorSpace).Decode(v / 65535.0))];

    [Theory]
    [InlineData(RgbColorSpace.Srgb)]
    [InlineData(RgbColorSpace.DisplayP3)]
    [InlineData(RgbColorSpace.AdobeRgb)]
    [InlineData(RgbColorSpace.ProPhotoRgb)]
    [InlineData(RgbColorSpace.Rec2020)]
    public void Mid_grey_keeps_its_value(RgbColorSpace space)
    {
        var n = Prepare(Greys(0.18, 4));
        double expected = RgbNumbers.Of(space).Encode(0.18);

        var deep = Render(n, 16, space);
        var shallow = Render(n, 8, space);

        output.WriteLine($"{space}: {string.Join(' ', deep.Pixels16)}; {string.Join(' ', shallow.Pixels)}");
        Assert.All(deep.Pixels16[..3], v => Assert.InRange(v / 65535.0 - expected, -0.0005, 0.0005));
        Assert.All(shallow.Pixels[..3], v => Assert.Equal(Math.Round(255 * expected), v));
        Assert.All(shallow.Pixels[3..], v => Assert.InRange(v, 254, 255));
        Assert.Equal((space, space), (deep.ColorSpace, shallow.ColorSpace));
    }

    [Fact]
    public void Nothing_up_to_the_knee_changes_and_nothing_below_the_brightest_is_clipped()
    {
        var n = Prepare(Greys(RampTo(4)));
        var linear = DngRenderer.RenderLinear(n, new RenderSettings());
        ushort[] plain = DngRenderer.Quantize16(linear, null);
        byte[] plain8 = DngRenderer.Quantize8(linear, null);

        ushort[] deep = Render(n).Pixels16;
        byte[] shallow = Render(n, 8).Pixels;

        int knee = Array.FindIndex(RampTo(4), v => v > 0.799);
        Assert.Equal(plain[..(knee * 3)], deep[..(knee * 3)]);
        Assert.Equal(plain8[..(knee * 3)], shallow[..(knee * 3)]);
        ushort[] brightest = [.. deep.Chunk(3).Select(p => p.Max())];
        for (int i = 1; i < brightest.Length; i++) Assert.True(brightest[i] > brightest[i - 1], $"pixel {i}: {brightest[i - 1]}, {brightest[i]}");
        Assert.Equal(65535, deep[^3..].Max());
        Assert.All(deep[..^3], v => Assert.True(v < 65535));
    }

    [Fact]
    public void The_curve_has_no_corner_at_the_knee()
    {
        double[] light = Light(Render(Prepare(Greys(0.79, 0.8, 0.81, 1, 2, 4))));

        output.WriteLine(string.Join(' ', light.Select(v => v.ToString("0.0000"))));
        Assert.InRange((light[2] - light[1]) / (light[1] - light[0]), 0.9, 1);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.0)]
    public void A_picture_without_values_above_white_is_only_encoded(double brightest)
    {
        // Just below white, because the matrices make one channel of a grey a little brighter.
        var n = Prepare(Greys(RampTo(brightest * 0.999)));
        Assert.Equal(DngRenderer.Quantize16(DngRenderer.RenderLinear(n, new RenderSettings()), null), Render(n).Pixels16);
    }

    [Fact]
    public void Neutral_stays_neutral_and_the_channels_keep_their_ratio()
    {
        var n = Prepare(File((4, 4, 4), (3, 3, 3), (1.5, 1.5, 1.5), (3, 1.5, 0.75), (1.2, 0.6, 0.9), (0.9, 2, 1.4)));
        var linear = DngRenderer.RenderLinear(n, new RenderSettings());
        double In(int x, uint plane) => linear.Buffer.AsTypedSpan<float>()[(int)(linear.Buffer.OffsetBytes(0, x, plane) / sizeof(float))];

        double[] light = [.. Render(n).Pixels16.Select(v => Stage3Renderer.SrgbLinear(v / 65535.0))];

        for (int x = 0; x < 6; x++)
        {
            double[] before = [In(x, 0), In(x, 1), In(x, 2)], after = light[(3 * x)..(3 * x + 3)];
            output.WriteLine($"{string.Join(' ', before.Select(v => v.ToString("0.0000")))} -> {string.Join(' ', after.Select(v => v.ToString("0.0000")))}");
            for (int c = 0; c < 3; c++) Assert.InRange(after[c] / after.Max() - before[c] / before.Max(), -0.0002, 0.0002);
            if (x < 3) Assert.InRange(after.Max() - after.Min(), 0, 0.001);
        }
    }

    [Fact]
    public void One_hot_pixel_does_not_darken_the_rest()
    {
        double[] calm = [.. Light(Render(Prepare(Greys([.. RampTo(1), 1]))))];
        double[] hot = [.. Light(Render(Prepare(Greys([.. RampTo(1), 4]))))];

        for (int i = 0; i < calm.Length - 1; i++)
        {
            if (RampTo(1)[i] < 0.799) Assert.Equal(calm[i], hot[i]);
            else Assert.InRange(hot[i], 0.9 * calm[i], calm[i]); // however bright the pixel is
        }

        output.WriteLine($"white: {calm[^2]:0.000} without, {hot[^2]:0.000} with a pixel of 4 times white");
    }

    [Fact]
    public void A_transparent_part_becomes_white()
    {
        var n = Prepare(Greys(0.18, 0.18, 4));
        var mask = new SimpleImage(n.Stage3.Bounds, 1, PixelType.UInt8);
        new byte[] { 0, 255, 255 }.CopyTo(mask.Buffer.AsTypedSpan<byte>());
        n = PreparedNegatives.WithMask(n, mask);

        Assert.All(Render(n, 8).Pixels[..3], v => Assert.Equal(255, v));
        Assert.All(Render(n, 8).Pixels[3..6], v => Assert.Equal(118, v));
        Assert.All(Render(n).Pixels16[..3], v => Assert.Equal(65535, v));
    }

    /// <summary>
    /// A stand-in for the GPU that remembers what it was asked for. It renders as the CPU does, unless it has a
    /// <paramref name="failure"/> to throw or a <paramref name="linear"/> image to give.
    /// </summary>
    private sealed class FakeBackend(bool accepts = true, Exception? failure = null, SimpleImage? linear = null) : IRenderBackend
    {
        public readonly List<string> Calls = [];
        public string Name => "Fake";
        public bool CanRender(PreparedNegative n, RenderSettings s) => accepts;
        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s) => Call(nameof(RenderRgb8), () => DngRenderer.RenderRgb8(n, s));
        public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s) => Call(nameof(RenderRgb16), () => DngRenderer.RenderRgb16(n, s));
        public SimpleImage RenderLinear(PreparedNegative n, RenderSettings s) => Call(nameof(RenderLinear), () => linear ?? DngRenderer.RenderLinear(n, s));

        private T Call<T>(string name, Func<T> render)
        {
            Calls.Add(name);
            return failure is null ? render() : throw failure;
        }
    }

    private static Array Samples(DecodedImage image) => image.BitDepth == 16 ? image.Pixels16 : image.Pixels;

    public static TheoryData<int, RgbColorSpace> Outputs => new()
    {
        { 8, RgbColorSpace.Srgb },
        { 16, RgbColorSpace.Srgb },
        { 8, RgbColorSpace.DisplayP3 },
        { 8, RgbColorSpace.AdobeRgb }, // has its own curve, so rendered at 16 bits
        { 16, RgbColorSpace.ProPhotoRgb },
    };

    // The finished samples of a backend have lost everything above white.
    [Theory]
    [MemberData(nameof(Outputs))]
    public void The_backend_renders_linear_light(int bitDepth, RgbColorSpace space)
    {
        var n = Prepare(Greys(RampTo(4)));
        var backend = new FakeBackend();
        var notes = new List<string>();

        var image = DngDevelop.Render(n, DevelopSettings.Empty, DngDecodeOptions.Default, backend, notes.Add, bitDepth, space);

        Assert.Equal(["RenderLinear"], backend.Calls);
        Assert.Equal(Samples(Render(n, bitDepth, space)), Samples(image));
        Assert.Equal([Note], notes);
    }

    [Theory]
    [MemberData(nameof(Outputs))]
    public void The_backend_renders_an_sdr_profile_as_finished_samples(int bitDepth, RgbColorSpace space)
    {
        var n = DngDevelop.Prepare(new MemoryStream(SyntheticDng.LinearRaw(2, 1, [100, 2000, 30000, 65535, 40000, 5000])));
        var backend = new FakeBackend();

        DngDevelop.Render(n, DevelopSettings.Empty, DngDecodeOptions.Default, backend, Assert.Fail, bitDepth, space);

        Assert.Equal([bitDepth == 8 && !DngDevelop.HasOwnCurve(space) ? "RenderRgb8" : "RenderRgb16"], backend.Calls);
    }

    [Theory]
    [InlineData("declined", null)]
    [InlineData("broken", "Fake render failed, using the CPU: driver fault")]
    [InlineData("refused", "Fake render skipped, using the CPU: too large")]
    public void Without_the_backend_the_cpu_gives_the_same_picture(string kind, string? fallback)
    {
        Exception? failure = kind switch
        {
            "broken" => new InvalidOperationException("driver fault"),
            "refused" => new NotSupportedException("too large"),
            _ => null,
        };
        byte[] file = Greys(RampTo(4));
        foreach (var (bitDepth, space) in new[] { (8, RgbColorSpace.Srgb), (16, RgbColorSpace.Srgb), (8, RgbColorSpace.AdobeRgb) })
        {
            var backend = new FakeBackend(accepts: failure is not null, failure);
            var notes = new List<string>();
            var context = new DecodeContext(Path.Combine("no-such-folder", "a.dng"), bitDepth) { ColorSpace = space };

            var image = new DngImageDecoder(backend, notes.Add).Decode(new MemoryStream(file), context);

            Assert.Equal(failure is null ? [] : ["RenderLinear"], backend.Calls);
            Assert.Equal(Samples(Render(Prepare(file), bitDepth, space)), Samples(image));
            string[] expected = fallback is null ? [Note] : [Note, fallback];
            Assert.Equal(expected.Select(note => "Dng decoder: a.dng: " + note), notes);
        }
    }

    // RenderLinear leaves the mask out, so a masked picture shows that it is applied to the backend's image too.
    [Fact]
    public void The_transparency_mask_is_applied_to_the_image_of_the_backend()
    {
        var n = Prepare(Greys(1, 1, 4));
        var mask = new SimpleImage(n.Stage3.Bounds, 1, PixelType.UInt8);
        new byte[] { 0, 255, 255 }.CopyTo(mask.Buffer.AsTypedSpan<byte>());
        n = PreparedNegatives.WithMask(n, mask);
        DecodedImage OnBackend(int bitDepth)
        {
            var grey = new SimpleImage(n.Stage3.Bounds, 3, PixelType.Float32);
            grey.Buffer.AsTypedSpan<float>().Fill(0.18f);
            return DngDevelop.Render(n, DevelopSettings.Empty, DngDecodeOptions.Default, new FakeBackend(linear: grey), _ => { }, bitDepth);
        }

        Assert.Equal([255, 255, 255, 118, 118, 118, 118, 118, 118], OnBackend(8).Pixels);
        Assert.All(OnBackend(16).Pixels16[..3], v => Assert.Equal(65535, v));
        Assert.All(OnBackend(16).Pixels16[3..], v => Assert.InRange(v / 257.0, 117.5, 118.5));
    }

    private static List<string> DevelopNotes(DevelopSettings settings, params (string Name, string Value)[] overrides)
    {
        var notes = new List<string>();
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: [], Overrides: overrides.ToDictionary(o => o.Name, o => o.Value));
        DngDevelop.Render(Prepare(File((0.3, 0.1, 0.1), (4, 2, 1))), settings, options, null, notes.Add);
        Assert.Equal(Note, Assert.Single(notes, n => n == Note));
        notes.Remove(Note);
        return notes;
    }

    [Fact]
    public void Grayscale_and_the_mix_have_a_note() => Assert.Equal(
        ["grayscale and the B&W mix on an HDR profile: applied, but not checked against Camera Raw"],
        DevelopNotes(DevelopSettings.Empty, ("ConvertToGrayscale", "True"), ("GrayMixerRed", "20")));

    private static DevelopSettings Look(string curve) => DevelopSettings.Parse(System.Text.Encoding.UTF8.GetBytes($"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:ProcessVersion="15.4">
         <crs:Look><rdf:Description crs:Name="Test" crs:Amount="1"><crs:Parameters><rdf:Description>
          <crs:ToneCurvePV2012><rdf:Seq><rdf:li>0, 0</rdf:li><rdf:li>{curve}</rdf:li><rdf:li>255, 255</rdf:li></rdf:Seq></crs:ToneCurvePV2012>
         </rdf:Description></crs:Parameters></rdf:Description></crs:Look>
        </rdf:Description></rdf:RDF></x:xmpmeta>
        """));

    // dngSharp puts the curve of a look only after the tone curve of an SDR profile.
    [Theory]
    [InlineData("128, 160", true)]
    [InlineData("128, 128", false)] // does nothing anyway
    public void The_curve_of_a_look_has_a_note(string curve, bool noted) =>
        Assert.Equal(noted ? ["look 'Test': tone curve not applied: HDR profile"] : [], DevelopNotes(Look(curve)));

    // Camera Raw's defaults name Adobe Color, whose curve is in the installed presets. Installing them would not help.
    [Fact]
    public void A_curve_that_was_not_found_is_not_asked_for()
    {
        var defaults = XmpSidecar.ReadSettings(null, ReadOnlyMemory<byte>.Empty, floatingPoint: true, _ => { });

        var notes = DevelopNotes(defaults);

        Assert.DoesNotContain(notes, n => n.Contains("tone curve not found"));
        Assert.Single(notes, "look 'Adobe Color': tone curve not applied: HDR profile");
    }

    [Fact]
    public void Colour_sliders_and_hsl_have_a_note()
    {
        var notes = new List<string>();
        var options = new DngDecodeOptions(LookDirectories: [], Overrides: new Dictionary<string, string>
        {
            ["Saturation"] = "20", ["Vibrance"] = "10", ["HueAdjustmentRed"] = "30",
        });

        DngDevelop.Render(Prepare(File((0.3, 0.1, 0.1), (4, 2, 1))), DevelopSettings.Empty, options, null, notes.Add);

        Assert.Equal(
            [
                "HDR profile: rendered as SDR, highlights above white rolled off",
                "HSL on an HDR profile: applied, but not checked against Camera Raw",
                "colour sliders on an HDR profile: applied, but not checked against Camera Raw",
            ],
            notes.Order(StringComparer.Ordinal));
    }
}
