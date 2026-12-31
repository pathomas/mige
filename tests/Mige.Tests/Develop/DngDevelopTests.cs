using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Develop;

public sealed class DngDevelopTests
{
    private static DecodedImage DecodeWith(DngImageDecoder decoder, string sample) => SampleDecoder.Decode(decoder, sample);

    [GoldenTheory]
    [InlineData("21_orientation_6")]
    [InlineData("16_synthetic_rgbtables_background")]
    public void Render_equals_the_decoder(string sample)
    {
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []);
        var viaDecoder = DecodeWith(new DngImageDecoder(null, _ => { }, options), sample);
        using var s = File.OpenRead(GoldenData.SamplePath(sample));
        var n = DngDevelop.Prepare(s);
        var viaApi = DngDevelop.Render(n, XmpSidecar.ReadSettings(GoldenData.SamplePath(sample), n.Xmp, _ => { }), options, null, _ => { });
        Assert.Equal(viaDecoder.Width, viaApi.Width);
        Assert.Equal(viaDecoder.Pixels, viaApi.Pixels);
    }

    [GoldenFact]
    public void Render_applies_the_overrides_to_unmerged_settings()
    {
        const string sample = "21_orientation_6";
        var options = new DngDecodeOptions(
            Overrides: new Dictionary<string, string> { ["Exposure2012"] = "+1" }, LookDirectories: []);
        var viaDecoder = DecodeWith(new DngImageDecoder(null, _ => { }, options), sample);
        using var s = File.OpenRead(GoldenData.SamplePath(sample));
        var n = DngDevelop.Prepare(s);

        var viaApi = DngDevelop.Render(n, XmpSidecar.ReadSettings(GoldenData.SamplePath(sample), n.Xmp, _ => { }), options, null, _ => { });

        Assert.Equal(viaDecoder.Width, viaApi.Width);
        Assert.Equal(viaDecoder.Pixels, viaApi.Pixels);
        // Both sides could drop the overrides alike, so they must also change the render.
        var without = DngDevelop.Render(
            n, XmpSidecar.ReadSettings(GoldenData.SamplePath(sample), n.Xmp, _ => { }), options with { Overrides = new Dictionary<string, string>() }, null, _ => { });
        Assert.NotEqual(without.Pixels, viaApi.Pixels);
    }

    [Fact]
    public void Effective_tuning_is_the_given_one_or_the_defaults()
    {
        var tuning = DevelopTuning.Defaults.With("Tone.ContrastStrength", 1);
        Assert.Same(tuning, new DngDecodeOptions(Tuning: tuning).EffectiveTuning);
        Assert.Same(DevelopTuning.Defaults, DngDecodeOptions.Default.EffectiveTuning);
    }

    [GoldenFact]
    public void A_failing_backend_is_noted_with_the_shared_marker()
    {
        using var s = File.OpenRead(GoldenData.SamplePath("21_orientation_6"));
        var n = DngDevelop.Prepare(s);
        var notes = new List<string>();

        DngDevelop.Render(n, DevelopSettings.Empty, DngDecodeOptions.Default, new ThrowingBackend(), notes.Add);

        Assert.Contains(notes, note => note.Contains(DngDevelop.GpuFallbackMarker, StringComparison.Ordinal));
    }

    private sealed class ThrowingBackend : IRenderBackend
    {
        public string Name => "throwing";

        public bool CanRender(PreparedNegative prepared, RenderSettings settings) => true;

        public byte[] RenderRgb8(PreparedNegative prepared, RenderSettings settings) => throw new InvalidOperationException("no memory");

        public ushort[] RenderRgb16(PreparedNegative prepared, RenderSettings settings) => throw new InvalidOperationException("no memory");

        public SimpleImage RenderLinear(PreparedNegative prepared, RenderSettings settings) => throw new InvalidOperationException("no memory");
    }

    [GoldenFact]
    public void One_prepared_negative_renders_twice_identically()
    {
        using var s = File.OpenRead(GoldenData.SamplePath("21_orientation_6"));
        var n = DngDevelop.Prepare(s);
        var stage3 = n.Stage3;
        byte[] before = stage3.Buffer.Memory.ToArray();
        var settings = DevelopSettings.Parse(n.Xmp.Span).With(new Dictionary<string, string> { ["Exposure2012"] = "+0.5" });
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []);

        var first = DngDevelop.Render(n, settings, options, null, _ => { });
        var second = DngDevelop.Render(n, settings, options, null, _ => { });

        Assert.Equal(first.Width, second.Width);
        Assert.Equal(first.Pixels, second.Pixels);
        Assert.Same(stage3, n.Stage3);
        Assert.Equal(before, n.Stage3.Buffer.Memory.ToArray());
    }

    [Fact]
    public void Prepare_of_a_file_that_is_not_a_dng_throws_a_conversion_exception()
    {
        using var s = new MemoryStream([(byte)'I', (byte)'I', 42, 0, 1, 2, 3]);
        Assert.Throws<MigeConversionException>(() => DngDevelop.Prepare(s));
    }
}
