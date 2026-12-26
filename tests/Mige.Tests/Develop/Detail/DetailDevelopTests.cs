using System.Text;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Develop.Detail;

public sealed class DetailDevelopTests(ITestOutputHelper output) : IDisposable
{
    private const string Sample = "21_orientation_6";

    private const string Defaults = """
        crs:Sharpness="40" crs:SharpenRadius="+1.0" crs:SharpenDetail="25" crs:SharpenEdgeMasking="0"
        crs:ColorNoiseReduction="25" crs:ColorNoiseReductionDetail="50" crs:ColorNoiseReductionSmoothness="50"
        """;

    private static readonly string[] Names =
    [
        "Sharpness", "SharpenRadius", "SharpenDetail", "SharpenEdgeMasking",
        "ColorNoiseReduction", "ColorNoiseReductionDetail", "ColorNoiseReductionSmoothness",
    ];

    // The colour noise radius these tests were written for: on the small sample the fitted default rounds
    // to 0 pixels, which gives no step.
    private static readonly DevelopTuning Round = DevelopTuning.Defaults.With("Detail.ChromaRadius", 6);

    private static readonly Lazy<PreparedNegative> Negative = new(() =>
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(Sample));
        return DngDevelop.Prepare(stream);
    });

    private readonly string _dir = Directory.CreateTempSubdirectory("mige-detail-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Sidecar(string attributes) => $"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:ProcessVersion="15.4" {attributes}/>
        </rdf:RDF></x:xmpmeta>
        """;

    private static DevelopSettings Xmp(string attributes) => DevelopSettings.Parse(Encoding.UTF8.GetBytes(Sidecar(attributes)));

    private static DevelopPlan Plan(DevelopSettings settings) =>
        DevelopRenderer.Plan(Negative.Value, settings, new(ApplyXmpDevelop: true, LookDirectories: [], Tuning: Round));

    // Decodes a copy of the sample with a sidecar holding these attributes.
    private DecodedImage Decode(string attributes, List<string> notes, Dictionary<string, string>? overrides = null)
    {
        string path = Path.Combine(_dir, Sample + ".dng");
        if (!File.Exists(path)) File.Copy(GoldenData.SamplePath(Sample), path);
        File.WriteAllText(Path.ChangeExtension(path, ".xmp"), Sidecar(attributes));
        using var stream = File.OpenRead(path);
        var decoder = new DngImageDecoder(null, notes.Add, new(ApplyXmpDevelop: true, Overrides: overrides, LookDirectories: []));
        return decoder.Decode(stream, new DecodeContext(path));
    }

    [Fact]
    public void Every_post_step_type_is_in_PostStepOrder()
    {
        var types = typeof(IPostRenderStep).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(IPostRenderStep).IsAssignableFrom(t))
            .OrderBy(t => t.FullName)
            .ToList();

        Assert.NotEmpty(types);
        Assert.Equal(types, DevelopRenderer.PostStepOrder.OrderBy(t => t.FullName));
    }

    [GoldenFact]
    public void Post_steps_follow_PostStepOrder()
    {
        var plan = Plan(Xmp("""
            crs:HasCrop="True" crs:CropTop="0.1" crs:CropLeft="0.1" crs:CropBottom="0.9" crs:CropRight="0.9"
            crs:Sharpness="40" crs:ColorNoiseReduction="100"
            """));

        Assert.Equal([typeof(CropStep), typeof(ColorNoiseStep), typeof(SharpenStep)],
            plan.PostSteps.Select(s => s.GetType()));
    }

    [GoldenFact]
    public void Detail_settings_are_applied_not_reported()
    {
        var plan = Plan(Xmp(Defaults));

        Assert.Empty(plan.Unapplied.Intersect(Names));
        Assert.Empty(plan.Unrecognised.Intersect(Names));
    }

    [GoldenFact]
    public void Detail_overrides_are_not_reported()
    {
        var overrides = new Dictionary<string, string>
        {
            ["Sharpness"] = "60", ["SharpenRadius"] = "2", ["SharpenDetail"] = "30", ["SharpenEdgeMasking"] = "10",
            ["ColorNoiseReduction"] = "100", ["ColorNoiseReductionDetail"] = "60", ["ColorNoiseReductionSmoothness"] = "60",
        };

        // Both steps are made, so every modifier is applied.
        var plan = DevelopRenderer.Plan(Negative.Value, DevelopSettings.Empty.With(overrides), new(Overrides: overrides, Tuning: Round));
        Assert.Equal(2, plan.PostSteps.Count);

        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Unrecognised);
    }

    private static DevelopPlan PlanWithOverrides(string attributes, params (string Name, string Value)[] values)
    {
        var overrides = values.ToDictionary(v => v.Name, v => v.Value);
        return DevelopRenderer.Plan(Negative.Value, Xmp(attributes).With(overrides),
            new(ApplyXmpDevelop: true, Overrides: overrides, LookDirectories: [], Tuning: Round));
    }

    [GoldenFact]
    public void Set_SharpenRadius_without_sharpening_is_reported() =>
        Assert.Contains("SharpenRadius", PlanWithOverrides("""crs:Sharpness="0" """, ("SharpenRadius", "2")).Unapplied);

    [GoldenFact]
    public void Set_SharpenRadius_with_sharpening_is_applied() =>
        Assert.DoesNotContain("SharpenRadius", PlanWithOverrides("""crs:Sharpness="40" """, ("SharpenRadius", "2")).Unapplied);

    [GoldenFact]
    public void File_SharpenRadius_without_sharpening_is_not_reported() =>
        Assert.DoesNotContain("SharpenRadius", PlanWithOverrides("""crs:Sharpness="0" crs:SharpenRadius="2" """).Unapplied);

    [GoldenFact]
    public void Set_ColorNoiseReductionDetail_without_the_step_is_reported() =>
        Assert.Contains("ColorNoiseReductionDetail",
            PlanWithOverrides("""crs:ColorNoiseReduction="0" """, ("ColorNoiseReductionDetail", "80")).Unapplied);

    [GoldenFact]
    public void Detail_settings_do_not_change_render_settings() =>
        Assert.Equal(Plan(Xmp("")).Settings, Plan(Xmp(Defaults)).Settings);

    [GoldenFact]
    public void Bad_amounts_and_a_zero_radius_give_prefixed_notes()
    {
        var bad = Plan(Xmp("""crs:Sharpness="abc" crs:ColorNoiseReduction="abc" """));
        var small = Plan(Xmp("""crs:ColorNoiseReduction="1" """));
        var bounds = Negative.Value.Stage3.Bounds;

        Assert.Empty(bad.PostSteps);
        Assert.Equal(
            ["colour noise reduction: ColorNoiseReduction is not a number; not applied",
                "sharpening: Sharpness is not a number; not applied"],
            bad.Notes);
        Assert.Empty(small.PostSteps);
        Assert.Equal([$"colour noise reduction: radius rounds to 0 at {Math.Max(bounds.W, bounds.H)} px; not applied"],
            small.Notes);
    }

    [GoldenFact]
    public void Zero_detail_is_byte_identical_to_no_detail()
    {
        var notes = new List<string>();
        var without = Decode("""crs:Exposure2012="0" """, notes);

        var zero = Decode("""crs:Exposure2012="0" crs:Sharpness="0" crs:ColorNoiseReduction="0" """, notes);

        Assert.Equal(without.Pixels, zero.Pixels);
        Assert.Empty(notes);
    }

    [GoldenFact]
    public void Set_sharpness_zero_wins_over_xmp()
    {
        var overrides = new Dictionary<string, string> { ["Sharpness"] = "0" };
        var notes = new List<string>();
        var without = Decode("""crs:Exposure2012="0" """, notes);

        var overridden = Decode("""crs:Sharpness="40" """, notes, overrides);

        Assert.Equal(without.Pixels, overridden.Pixels);
        Assert.Empty(notes);
        var plan = DevelopRenderer.Plan(Negative.Value, Xmp("""crs:Sharpness="40" """).With(overrides), new(Overrides: overrides));
        Assert.Empty(plan.PostSteps);
        Assert.Empty(plan.Unapplied);
    }

    [GoldenFact]
    public void Sharpening_changes_the_decoded_image()
    {
        var notes = new List<string>();
        var without = Decode("""crs:Exposure2012="0" """, notes);

        var sharpened = Decode("""crs:Sharpness="40" """, notes);

        Assert.Equal((without.Width, without.Height), (sharpened.Width, sharpened.Height));
        Assert.NotEqual(without.Pixels, sharpened.Pixels);
        Assert.Empty(notes);
    }

    [GoldenFact]
    public void Bad_modifier_in_xmp_is_a_file_named_note()
    {
        var notes = new List<string>();

        var image = Decode("""crs:Sharpness="40" crs:SharpenRadius="abc" """, notes);

        image.Validate();
        Assert.Equal($"Dng decoder: {Sample}.dng: sharpening: SharpenRadius is not a number; using 1", Assert.Single(notes));
    }

    [GpuTheory]
    [InlineData(Sample)]
    public void Steps_run_after_the_gpu_render(string sample)
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(sample));
        var n = DngDevelop.Prepare(stream);
        var settings = Xmp("""crs:Sharpness="40" crs:ColorNoiseReduction="100" """);
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: [], Tuning: Round);
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");

        var plan = DevelopRenderer.Plan(n, settings, options);
        Assert.Equal(2, plan.PostSteps.Count);
        Assert.True(gpu.CanRender(n, plan.Settings), "GPU backend declines the plan");

        // Any GPU failure note fails the test, so it cannot fall back to the CPU unnoticed.
        static void Note(string note)
        {
            if (note.Contains(DngDevelop.GpuFallbackMarker)) Assert.Fail(note);
        }

        var stats = ImageDiff.Compare(DngDevelop.Render(n, settings, options, gpu, Note), DngDevelop.Render(n, settings, options, null, Note));
        output.WriteLine($"{sample}: max {stats.Max}, mean {stats.Mean:0.00000}, p99 {stats.P99}");
        // 2 codes of parity, amplified by sharpening at most by one.
        Assert.True(stats.Max <= 3, $"{sample}: GPU vs CPU max {stats.Max}, mean {stats.Mean:0.000}");
    }

    [ReferenceSetFact]
    public void No_reference_file_reports_sharpness_or_colour_noise_reduction()
    {
        int files = 0, sharpenBefore = 0, noiseBefore = 0, sharpenAfter = 0, noiseAfter = 0;
        var notes = new List<string>();
        // Not the 96 px sample: there the colour noise radius rounds to 0, which is a note.
        using var stream = File.OpenRead(GoldenData.SamplePath("01_jxl_linear_raw_integer"));
        var negative = DngDevelop.Prepare(stream);
        foreach (string path in Directory.GetFiles(ReferenceSet.Root!, "*.dng"))
        {
            var (settings, _) = ReferenceSet.EmbeddedXmp(path);
            var plan = DevelopRenderer.Plan(negative, settings, new(ApplyXmpDevelop: true, LookDirectories: []));
            files++;
            // Before these steps a file was reported when the setting was active.
            if (CameraRawDefaults.IsActive(settings, "Sharpness")) sharpenBefore++;
            if (CameraRawDefaults.IsActive(settings, "ColorNoiseReduction")) noiseBefore++;
            if (plan.Unapplied.Contains("Sharpness")) sharpenAfter++;
            if (plan.Unapplied.Contains("ColorNoiseReduction")) noiseAfter++;
            notes.AddRange(plan.Notes.Where(n => n.StartsWith("sharpening:", StringComparison.Ordinal)
                    || n.StartsWith("colour noise reduction:", StringComparison.Ordinal))
                .Select(n => $"{Path.GetFileName(path)}: {n}"));
        }

        output.WriteLine($"{files} files; Sharpness reported {sharpenBefore} -> {sharpenAfter}; "
            + $"ColorNoiseReduction reported {noiseBefore} -> {noiseAfter}; {notes.Count} detail notes");
        foreach (string note in notes) output.WriteLine(note);
        Assert.True(files > 0, "the reference set holds no DNG");
        Assert.Equal((0, 0), (sharpenAfter, noiseAfter));
        Assert.Empty(notes);
    }
}
