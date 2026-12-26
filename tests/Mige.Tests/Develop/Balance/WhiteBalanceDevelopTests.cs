using System.Globalization;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Balance;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Develop.Balance;

public sealed class WhiteBalanceDevelopTests : IDisposable
{
    private const string Sample = "21_orientation_6";

    private static readonly Lazy<PreparedNegative> s_negative = new(() => Prepare(GoldenData.SamplePath(Sample)));

    private readonly string _dir = Directory.CreateTempSubdirectory("mige-wb-").FullName;
    private int _copies;

    private static PreparedNegative N => s_negative.Value;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    public static TheoryData<string> PresetNames => [.. WhiteBalanceResolver.Presets];

    private static PreparedNegative Prepare(string path)
    {
        using var stream = File.OpenRead(path);
        return DngDevelop.Prepare(stream);
    }

    private static Dictionary<string, string> Map(params (string Name, string Value)[] values) =>
        values.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal);

    private static DevelopSettings Settings(params (string Name, string Value)[] values) =>
        DevelopSettings.Empty.With(Map(values));

    private static DevelopPlan Plan(DevelopSettings settings, PreparedNegative? negative = null, DevelopTuning? tuning = null) =>
        DevelopRenderer.Plan(negative ?? N, settings, new(ApplyXmpDevelop: true, LookDirectories: [], Tuning: tuning));

    // As the decoder does: the overrides are applied on top of the file's settings and also passed in the options.
    private static DevelopPlan PlanWithOverrides(DevelopSettings file, PreparedNegative negative, params (string, string)[] overrides)
    {
        var o = Map(overrides);
        return DevelopRenderer.Plan(negative, file.With(o), new(Overrides: o, LookDirectories: []));
    }

    private static DevelopSettings Custom(string kelvin, string tint) =>
        Settings(("WhiteBalance", "Custom"), ("Temperature", kelvin), ("Tint", tint));

    private static byte[] Render(DevelopPlan plan) => DngRenderer.RenderRgb8(plan.Negative, plan.Settings);

    [GoldenTheory]
    [InlineData("As Shot")]
    [InlineData(" as shot ")]
    public void As_shot_keeps_the_same_negative(string asShot)
    {
        // Stored values next to As Shot are not an edit.
        var plan = Plan(Settings(("WhiteBalance", asShot), ("Temperature", "5200"), ("Tint", "3")));

        Assert.Same(N, plan.Negative);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void No_setting_keeps_the_same_negative()
    {
        var plan = Plan(DevelopSettings.Empty);

        Assert.Same(N, plan.Negative);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void Custom_applies_gains_and_is_not_reported()
    {
        var plan = Plan(Custom("4000", "10"));

        Assert.NotSame(N, plan.Negative);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void The_source_negative_is_not_changed()
    {
        byte[] before = N.Stage3.Buffer.AsByteSpan().ToArray();

        Plan(Custom("4000", "0"));

        Assert.Equal(before, N.Stage3.Buffer.AsByteSpan().ToArray());
    }

    [GoldenTheory]
    [MemberData(nameof(PresetNames))]
    public void Preset_renders_as_custom_at_its_tuning_values(string preset)
    {
        var tuning = DevelopTuning.Defaults;
        string Number(string name) => tuning[name].ToString("R", CultureInfo.InvariantCulture);

        var asPreset = Plan(Settings(("WhiteBalance", preset)));
        var asCustom = Plan(Custom(Number($"WhiteBalance.{preset}Kelvin"), Number($"WhiteBalance.{preset}Tint")));

        Assert.Empty(asPreset.Unapplied);
        Assert.Equal(Render(asCustom), Render(asPreset));
    }

    [GoldenFact]
    public void Preset_follows_its_tuning()
    {
        var daylight = Settings(("WhiteBalance", "Daylight"));

        var tuned = Plan(daylight, tuning: DevelopTuning.Defaults.With("WhiteBalance.DaylightKelvin", 6500));

        Assert.NotEqual(Render(Plan(daylight)), Render(tuned));
    }

    [GoldenFact]
    public void A_higher_temperature_renders_warmer()
    {
        double RedOverBlue(string kelvin)
        {
            var image = Decode(Sidecar($"""crs:WhiteBalance="Custom" crs:Temperature="{kelvin}" crs:Tint="0" """));
            return Channel(image, 0) / Channel(image, 2);
        }

        Assert.True(RedOverBlue("8000") > RedOverBlue("4000"));
    }

    [GoldenFact]
    public void Positive_tint_renders_more_magenta()
    {
        double GreenOverRest(string tint)
        {
            var image = Decode(Sidecar($"""crs:WhiteBalance="Custom" crs:Temperature="5500" crs:Tint="{tint}" """));
            return Channel(image, 1) / ((Channel(image, 0) + Channel(image, 2)) / 2);
        }

        Assert.True(GreenOverRest("+60") < GreenOverRest("-60"));
    }

    [GoldenFact]
    public void Set_temperature_implies_custom_and_is_not_reported()
    {
        string tint = WhiteBalanceGains.AsShot(N.Profile!, N.Shared).Tint.ToString("R", CultureInfo.InvariantCulture);
        var notes = new List<string>();

        var overridden = Decode(Sidecar("""crs:WhiteBalance="As Shot" """), Map(("Temperature", "4500")), notes);
        var stored = Decode(Sidecar($"""crs:WhiteBalance="Custom" crs:Temperature="4500" crs:Tint="{tint}" """));

        Assert.Equal(stored.Pixels, overridden.Pixels);
        Assert.DoesNotContain(notes, n => n.Contains("not applied"));
    }

    // --set Tint implies Custom, which the stored text temperature stops: both are listed.
    [GoldenFact]
    public void Stored_text_temperature_under_an_implied_Custom_is_reported()
    {
        var plan = PlanWithOverrides(Settings(("WhiteBalance", "As Shot"), ("Temperature", "warm")), N, ("Tint", "10"));

        Assert.Contains("Temperature", plan.Unapplied);
        Assert.Contains("Tint", plan.Unapplied);
    }

    [GoldenFact]
    public void Explicit_as_shot_with_temperature_is_reported()
    {
        var plan = PlanWithOverrides(DevelopSettings.Empty, N, ("WhiteBalance", "As Shot"), ("Temperature", "4500"));

        Assert.Equal(["Temperature"], plan.Unapplied);
        Assert.Empty(plan.Notes);
        Assert.Same(N, plan.Negative);
    }

    [GoldenTheory]
    [InlineData("Temperature", "4500")]
    [InlineData("Tint", "25")]
    public void Set_temperature_or_tint_next_to_a_set_preset_is_reported(string name, string value)
    {
        var plan = PlanWithOverrides(DevelopSettings.Empty, N, ("WhiteBalance", "Daylight"), (name, value));

        Assert.Equal([name], plan.Unapplied);
        Assert.Empty(plan.Notes);
        Assert.Equal(Render(Plan(Settings(("WhiteBalance", "Daylight")))), Render(plan));
    }

    [GoldenFact]
    public void Set_temperature_over_a_stored_preset_implies_custom()
    {
        var plan = PlanWithOverrides(Settings(("WhiteBalance", "Daylight")), N, ("Temperature", "4500"));

        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void Auto_is_reported_with_its_note()
    {
        var plan = Plan(Settings(("WhiteBalance", "Auto")));

        Assert.Contains("WhiteBalance", plan.Unapplied);
        Assert.Equal("white balance Auto not applied (no auto white balance yet)", Assert.Single(plan.Notes));
        Assert.Same(N, plan.Negative);
    }

    [GoldenFact]
    public void Output_referred_reports_and_notes()
    {
        var negative = PreparedNegatives.WithProfile(N, N.Profile, outputReferred: true);

        var plan = PlanWithOverrides(DevelopSettings.Empty, negative, ("Temperature", "5000"));

        Assert.Equal(["Temperature"], plan.Unapplied);
        Assert.Equal("white balance not applied: output-referred file (Temperature and Tint are relative there)",
            Assert.Single(plan.Notes));
        Assert.Same(negative, plan.Negative);
    }

    [GoldenFact]
    public void An_unparseable_stored_value_is_noted_and_white_balance_reported()
    {
        var plan = Plan(Custom("warm", "3"));

        Assert.Equal(["Temperature", "Tint", "WhiteBalance"], plan.Unapplied);
        Assert.Equal("white balance not applied: Temperature 'warm' is not a number", Assert.Single(plan.Notes));
        Assert.Same(N, plan.Negative);
    }

    [GoldenTheory]
    [InlineData(null)]
    [InlineData("As Shot")]
    public void An_unparseable_stored_value_under_an_implied_custom_is_reported(string? stored)
    {
        var file = Settings(("Temperature", "warm"));
        if (stored is not null) file = file.With(Map(("WhiteBalance", stored)));

        var plan = PlanWithOverrides(file, N, ("Tint", "10"));

        Assert.Equal(["Temperature", "Tint"], plan.Unapplied);
        Assert.Equal("white balance not applied: Temperature 'warm' is not a number", Assert.Single(plan.Notes));
        Assert.Same(N, plan.Negative);
    }

    [GoldenFact]
    public void A_zero_tint_under_a_custom_that_cannot_be_applied_is_reported()
    {
        var negative = PreparedNegatives.WithProfile(N, N.Profile, outputReferred: true);

        var plan = Plan(Custom("6000", "0"), negative);

        Assert.Equal(["Temperature", "Tint", "WhiteBalance"], plan.Unapplied);
        Assert.Single(plan.Notes);
        Assert.Same(negative, plan.Negative);
    }

    [Theory]
    [InlineData("Temperature", "0")]
    [InlineData("Temperature", "5500")]
    [InlineData("Tint", "0")]
    public void Temperature_and_tint_have_no_do_nothing_value(string name, string value) =>
        Assert.False(CameraRawDefaults.IsDefaultValue(name, value));

    [Theory]
    [InlineData("As Shot")]
    [InlineData(" as shot ")]
    public void As_shot_is_matched_trimmed_and_in_any_case(string asShot)
    {
        var settings = Settings(("WhiteBalance", asShot), ("Temperature", "5200"), ("Tint", "3"));

        Assert.True(CameraRawDefaults.IsDefaultValue("WhiteBalance", asShot));
        Assert.False(CameraRawDefaults.IsActive(settings, "WhiteBalance"));
        Assert.False(CameraRawDefaults.IsActive(settings, "Temperature"));
        Assert.False(CameraRawDefaults.IsActive(settings, "Tint"));
    }

    [GpuTheory]
    [InlineData("21_orientation_6")]
    [InlineData("16_synthetic_rgbtables_background")]
    public void Gpu_renders_the_gains_like_the_cpu(string sample)
    {
        const string Attributes = """crs:WhiteBalance="Custom" crs:Temperature="3500" crs:Tint="+15" """;
        string path = Sidecar(Attributes, sample);
        var prepared = Prepare(path);
        Assert.True(WhiteBalanceResolver.CanApply(prepared, new RenderSettings(), out string? reason), reason);

        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []);
        var plan = DevelopRenderer.Plan(prepared, DevelopSettings.Parse(File.ReadAllBytes(Path.ChangeExtension(path, ".xmp"))), options);
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");
        Assert.NotSame(prepared, plan.Negative);
        Assert.True(gpu.CanRender(plan.Negative, plan.Settings), "GPU backend declines the white-balance plan");

        var notes = new List<string>();
        var onGpu = Run(new DngImageDecoder(gpu, notes.Add, options), path);
        var onCpu = Run(new DngImageDecoder(acceleratedBackend: null, diagnostics: null, options), path);

        Assert.DoesNotContain(notes, n => n.Contains("using the CPU"));
        var stats = ImageDiff.Compare(onGpu, onCpu);
        Assert.True(stats.Max <= 2, $"{sample}: GPU vs CPU max {stats.Max}, mean {stats.Mean:0.000}");
    }

    // A copy of the sample in its own folder under _dir, with a sidecar, so nothing lands next to the original.
    private string Sidecar(string crsAttributes, string sample = Sample)
    {
        string folder = Path.Combine(_dir, (_copies++).ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, sample + ".dng");
        File.Copy(GoldenData.SamplePath(sample), path);
        File.WriteAllText(Path.ChangeExtension(path, ".xmp"), $"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:ProcessVersion="15.4" {crsAttributes}/>
             </rdf:RDF>
            </x:xmpmeta>
            """);
        return path;
    }

    private static DecodedImage Run(DngImageDecoder decoder, string path)
    {
        using var stream = File.OpenRead(path);
        return decoder.Decode(stream, new DecodeContext(path));
    }

    private static DecodedImage Decode(string path, Dictionary<string, string>? overrides = null, List<string>? notes = null)
    {
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: [], Overrides: overrides);
        return Run(new DngImageDecoder(acceleratedBackend: null, notes is null ? null : notes.Add, options), path);
    }

    // The mean of one channel of an interleaved image.
    private static double Channel(DecodedImage image, int channel)
    {
        int step = image.Pixels.Length / (image.Width * image.Height);
        double sum = 0;
        for (int i = channel; i < image.Pixels.Length; i += step) sum += image.Pixels[i];
        return sum / (image.Width * image.Height);
    }
}
