using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Develop.Color;

public sealed class ColorDevelopTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mige-colour-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static PreparedNegative Prepare(string sample)
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(sample));
        return DngDevelop.Prepare(stream);
    }

    private static DevelopSettings Settings(params (string, string)[] values) =>
        DevelopSettings.Empty.With(values.ToDictionary(v => v.Item1, v => v.Item2));

    private static DevelopPlan Plan(PreparedNegative n, DevelopSettings settings) =>
        DevelopRenderer.Plan(n, settings, new(ApplyXmpDevelop: true, LookDirectories: []));

    private static string Sidecar(string attributes) => $"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {attributes}/>
        </rdf:RDF></x:xmpmeta>
        """;

    [GoldenFact]
    public void Colour_sliders_give_a_look_table_override_and_are_not_reported()
    {
        var plan = Plan(Prepare("01_jxl_linear_raw_integer"), Settings(("Vibrance", "+12"), ("Saturation", "-3")));

        Assert.NotNull(plan.Settings.ProfileOverride?.LookTable);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void Out_of_range_colour_value_is_noted()
    {
        var plan = Plan(Prepare("21_orientation_1"), Settings(("Saturation", "-150")));

        Assert.Equal("Saturation -150 clamped to -100", Assert.Single(plan.Notes));
    }

    [GoldenFact]
    public void All_zero_gives_no_override()
    {
        var plan = Plan(Prepare("21_orientation_1"), Settings(("Vibrance", "0"), ("Saturation", "0")));

        Assert.Null(plan.Settings.ProfileOverride);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void Override_to_zero_wins_over_xmp()
    {
        // DngDevelop.Render is where the overrides are put over the file's settings.
        var n = Prepare("21_orientation_1");
        var xmp = Settings(("Vibrance", "+10"));
        var notes = new List<string>();
        var options = new DngDecodeOptions(Overrides: new Dictionary<string, string> { ["Vibrance"] = "0" }, LookDirectories: []);

        var image = DngDevelop.Render(n, xmp, options, null, notes.Add);

        var plain = DngDevelop.Render(n, DevelopSettings.Empty, new(ApplyXmpDevelop: true, LookDirectories: []), null, note => Assert.Fail(note));
        Assert.Equal(plain.Pixels, image.Pixels);
        Assert.Empty(notes);
        var vivid = DngDevelop.Render(n, xmp, new(ApplyXmpDevelop: true, LookDirectories: []), null, note => Assert.Fail(note));
        Assert.NotEqual(plain.Pixels, vivid.Pixels); // premise: the file's Vibrance does something
    }

    [GoldenFact]
    public void Colour_and_tone_share_one_override()
    {
        var n = Prepare("21_orientation_1");
        var toneOnly = Plan(n, Settings(("Contrast2012", "+5"))).Settings.ProfileOverride!;

        var plan = Plan(n, Settings(("Contrast2012", "+5"), ("Vibrance", "+10")));

        var profile = plan.Settings.ProfileOverride!;
        Assert.Equal(toneOnly.ToneCurve!, profile.ToneCurve!);
        Assert.NotNull(profile.LookTable);
        Assert.Empty(plan.Unapplied);
    }

    [GoldenFact]
    public void No_profile_reports_and_notes()
    {
        var n = PreparedNegatives.WithProfile(Prepare("21_orientation_1"), null);

        var plan = Plan(n, Settings(("Vibrance", "+12"), ("Saturation", "-3")));

        Assert.Null(plan.Settings.ProfileOverride);
        Assert.Equal(["Vibrance", "Saturation"], plan.Unapplied);
        Assert.Equal("colour sliders not applied: no camera profile", Assert.Single(plan.Notes));
    }

    [GoldenFact]
    public void Hdr_profile_applies_colour()
    {
        var golden = Prepare("21_orientation_1");
        var hdr = golden.Profile!.CopyForEdit();
        hdr.DynamicRange = ProfileDynamicRange.HighDynamicRange;

        var plan = Plan(PreparedNegatives.WithProfile(golden, hdr), Settings(("Vibrance", "+12"), ("Saturation", "-3")));

        Assert.NotNull(plan.Settings.ProfileOverride?.LookTable);
        Assert.Empty(plan.Unapplied);
        Assert.Equal("colour sliders on an HDR profile: applied, but not checked against Camera Raw", Assert.Single(plan.Notes));
    }

    [GpuTheory]
    [InlineData("21_orientation_6")] // no look table
    [InlineData("01_jxl_linear_raw_integer")] // own 36x8x16 look table
    public void Gpu_accepts_and_matches_cpu_within_2_codes(string sample)
    {
        var n = Prepare(sample);
        // The reference-set medians.
        var settings = DevelopSettings.Parse(System.Text.Encoding.UTF8.GetBytes(Sidecar(
            """crs:Vibrance="+12" crs:Saturation="-3" crs:Contrast2012="+5" crs:Highlights2012="-60" crs:Shadows2012="+50" crs:Whites2012="+10" crs:Blacks2012="-30" """)));
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []);
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");

        // The GPU must accept this plan, or the comparison below would be CPU against CPU.
        var plan = DevelopRenderer.Plan(n, settings, options);
        Assert.NotNull(plan.Settings.ProfileOverride?.LookTable);
        Assert.NotNull(plan.Settings.ProfileOverride!.ToneCurve);
        Assert.True(gpu.CanRender(n, plan.Settings), "GPU backend declines the colour plan");

        // Any GPU failure note fails the test, so it cannot fall back to the CPU unnoticed.
        static void Note(string note)
        {
            if (note.Contains(DngDevelop.GpuFallbackMarker)) Assert.Fail(note);
        }

        var stats = ImageDiff.Compare(DngDevelop.Render(n, settings, options, gpu, Note), DngDevelop.Render(n, settings, options, null, Note));
        output.WriteLine($"{sample}: max {stats.Max}, mean {stats.Mean:0.00000}, p99 {stats.P99}");
        Assert.True(stats.Max <= 2, $"{sample}: GPU vs CPU max {stats.Max}, mean {stats.Mean:0.000}");
    }

    [GpuFact]
    public void Srgb_encoded_look_table_falls_back_to_cpu()
    {
        var golden = Prepare("21_orientation_1");
        var data = new float[90 * 16 * 3];
        for (int i = 0; i < data.Length; i += 3) (data[i + 1], data[i + 2]) = (1, 1);
        var profile = golden.Profile!.CopyForEdit();
        profile.LookTable = new HueSatMap(90, 16, 1, data) { ValueEncoding = ProfileTableEncoding.Srgb };
        var n = PreparedNegatives.WithProfile(golden, profile);
        var settings = Settings(("Vibrance", "+12"));
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []);
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");

        var plan = DevelopRenderer.Plan(n, settings, options);
        Assert.Equal(ProfileTableEncoding.Srgb, plan.Settings.ProfileOverride!.LookTable!.ValueEncoding);
        Assert.False(gpu.CanRender(n, plan.Settings));

        DecodedImage Render(IRenderBackend? backend) => DngDevelop.Render(n, settings, options, backend, note => Assert.Fail(note));
        Assert.Equal(Render(null).Pixels, Render(gpu).Pixels);
    }

    [GoldenFact]
    public void Decode_with_vibrance_differs_and_is_not_reported()
    {
        string path = Path.Combine(_dir, "21_orientation_1.dng");
        File.Copy(GoldenData.SamplePath("21_orientation_1"), path);
        var notes = new List<string>();
        DecodedImage Decode()
        {
            using var stream = File.OpenRead(path);
            var decoder = new DngImageDecoder(null, notes.Add, new(ApplyXmpDevelop: true));
            return decoder.Decode(stream, new DecodeContext(path));
        }

        var without = Decode();
        File.WriteAllText(Path.ChangeExtension(path, ".xmp"), Sidecar("""crs:Vibrance="+50" """));

        Assert.NotEqual(without.Pixels, Decode().Pixels);
        Assert.DoesNotContain(notes, note => note.Contains("Vibrance"));
    }
}
