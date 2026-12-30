using System.Text.Json;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Common;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Core;
using Mige.DevelopFit;
using Mige.Tests.Support;

namespace Mige.Tests.DevelopFit;

public sealed class RunnerTests : IDisposable
{
    // The sweeps and fits below rely on Tone.* coefficients changing nothing: none of the samples used
    // has a tone slider in its XMP, and no test sets one. Keep it that way.
    private const string Plain = "21_orientation_1";
    private const string Rotated = "21_orientation_6";
    private const string Masked = "17_synthetic_rgbtables_weighted";
    private const string HardMasked = "23_synthetic_rgbtables_oddmask"; // has no proxy

    private const string Header =
        "Name,Group,Status,MeanDeltaE,P99DeltaE,MeanAbs,DetailRatio,Width,Height,Hdr,RefColorSpace,Proxy,Tuning,Overrides,Reason";

    private readonly string _root = Directory.CreateTempSubdirectory("mige-runner-").FullName;
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public RunnerTests() => Directory.CreateDirectory(Set);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Set => Path.Combine(_root, "set");

    private string Out => Path.Combine(_root, "out");

    // A copy of a sample with a sidecar holding only a ProcessVersion: a file Camera Raw processed with nothing
    // changed, so it gets no Camera Raw defaults and its group is "none".
    private static void Processed(string sample, string dng)
    {
        File.Copy(GoldenData.SamplePath(sample), dng);
        File.WriteAllText(Path.ChangeExtension(dng, ".xmp"), """
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:ProcessVersion="15.4"/>
             </rdf:RDF>
            </x:xmpmeta>
            """);
    }

    // A sample and, as its "Camera Raw JPEG", its own plain render, so the expected errors are small.
    private void Case(string name, string sample)
    {
        Processed(sample, Path.Combine(Set, name + ".dng"));
        ReferenceJpeg(name);
    }

    // The case's own render with its sidecar as it is now, as its reference.
    private void ReferenceJpeg(string name)
    {
        string dng = Path.Combine(Set, name + ".dng");
        using var stream = File.OpenRead(dng);
        var decoder = new DngImageDecoder(null, options: new DngDecodeOptions(ApplyXmpDevelop: true));
        var image = decoder.Decode(stream, new DecodeContext(dng));
        File.WriteAllBytes(Path.ChangeExtension(dng, ".jpg"), new JpegImageEncoder().Encode(image, new EncodeOptions(Quality: 100)));
    }

    private DecodedImage Reference(string name)
    {
        using var stream = File.OpenRead(Path.Combine(Set, name + ".jpg"));
        return new CommonImageDecoder().Decode(stream);
    }

    private void ThreeCases()
    {
        Case("a", Plain);
        Case("b", Rotated);
        Case("c", Masked);
    }

    private int Run(RunnerSettings? settings, params string[] extra) =>
        Runner.Run([Set, "--out", Out, "--gpu", "off", .. extra], _output, _error, settings);

    private int Run(params string[] extra) => Run(settings: null, extra);

    private string Text(string file) => File.ReadAllText(Path.Combine(Out, file));

    // The rows of a CSV without quoted fields, by column name.
    private List<Dictionary<string, string>> Csv(string file)
    {
        string[] lines = File.ReadAllLines(Path.Combine(Out, file));
        string[] names = lines[0].Split(',');
        return lines.Skip(1)
            .Select(line => names.Zip(line.Split(',')).ToDictionary(p => p.First, p => p.Second))
            .ToList();
    }

    private static double Number(string text) => double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    [GoldenFact]
    public void Plain_run_writes_one_row_per_case_and_a_summary()
    {
        ThreeCases();
        File.Copy(Path.Combine(Set, "a.dng"), Path.Combine(Set, "unpaired.dng"));
        File.Copy(Path.Combine(Set, "a.xmp"), Path.Combine(Set, "unpaired.xmp"));
        File.Copy(Path.Combine(Set, "a.jpg"), Path.Combine(Set, "lonely.jpg"));

        Assert.Equal(0, Run("--save-renders"));

        Assert.Equal(Header, File.ReadLines(Path.Combine(Out, "results.csv")).First());
        var rows = Csv("results.csv");
        Assert.Equal(["a", "b", "c", "unpaired"], rows.Select(r => r["Name"]));
        Assert.Equal(["Compared", "Compared", "Compared", "NoReference"], rows.Select(r => r["Status"]));
        Assert.All(rows.Take(3), r =>
        {
            Assert.InRange(Number(r["MeanDeltaE"]), 0, 3);
            Assert.Equal("sRGB", r["RefColorSpace"]);
            Assert.Equal("False", r["Hdr"]);
            Assert.Equal("", r["Proxy"]);
            Assert.Equal("", r["Tuning"]);
        });
        Assert.True(File.Exists(Path.Combine(Out, "renders", "a.png")));

        string summary = Text("summary.md");
        Assert.Contains("--save-renders", summary);
        Assert.Contains("Commit: ", summary);
        Assert.Contains("| all | 3 |", summary);
        Assert.Contains("| none | 3 |", summary);
        Assert.Contains("no reference: unpaired", summary);
        Assert.Contains("orphan JPEG: lonely.jpg", summary);
    }

    [GoldenFact]
    public void Excluded_cases_and_sidecar_notes_are_reported()
    {
        Case("a", Plain);
        Case("b", Plain);
        Case("c", Plain);
        File.WriteAllText(Path.Combine(Set, "a.xmp"), "<not xml");
        File.WriteAllText(Path.Combine(Set, "b.xmp"), """
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:ProcessVersion="15.4">
               <crs:RemoveAreas><rdf:Seq><rdf:li><rdf:Description crs:What="Correction"/></rdf:li></rdf:Seq></crs:RemoveAreas>
              </rdf:Description>
             </rdf:RDF>
            </x:xmpmeta>
            """);

        Assert.Equal(0, Run());

        string csv = Text("results.csv");
        Assert.Contains("sidecar 'a.xmp' ignored", csv);
        Assert.Contains("excluded: local adjustments: RemoveAreas", csv);
        string summary = Text("summary.md");
        Assert.Contains("| all | 2 |", summary);
        Assert.Contains("- b: local adjustments: RemoveAreas", summary);
        Assert.Contains("- a: sidecar 'a.xmp' ignored", summary);
    }

    [GoldenFact]
    public void Settings_that_were_not_applied_are_reported()
    {
        Case("a", Plain);
        Case("b", Plain);
        File.WriteAllText(Path.Combine(Set, "b.xmp"), """
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:ProcessVersion="15.4"
               crs:LensProfileEnable="1" crs:NoSuchSlider="3"/>
             </rdf:RDF>
            </x:xmpmeta>
            """);

        Assert.Equal(0, Run());

        var rows = Csv("results.csv");
        Assert.Equal("", rows[0]["Reason"]);
        Assert.Equal("not applied: LensProfileEnable; unrecognised: NoSuchSlider", rows[1]["Reason"]);
        string summary = Text("summary.md").ReplaceLineEndings("\n");
        Assert.Contains("## Not applied\n\n- LensProfileEnable: 1 file\n", summary);
        Assert.Contains("| all | 2 |", summary); // reported, not excluded

        // A sweep records the same.
        Assert.Equal(0, Run("--sweep", "Tone.ContrastStrength=0.5:0.5:1"));
        Assert.Equal("not applied: LensProfileEnable; unrecognised: NoSuchSlider", Csv("results.csv")[1]["Reason"]);
        Assert.Contains("- LensProfileEnable: 1 file", Text("summary.md"));
    }

    [Theory]
    [InlineData("--tune", "Tone.Nope=1")]
    [InlineData("--sweep", "Tone.Nope=0:1:0.5")]
    [InlineData("--fit", "Tone.ContrastStrength,Tone.Nope")]
    public void Unknown_tune_name_is_a_usage_error(string option, string value)
    {
        Assert.Equal(2, Run(option, value));

        Assert.Contains("Tone.Nope", _error.ToString());
        Assert.Contains("Tone.ContrastStrength", _error.ToString());
        Assert.False(Directory.Exists(Out));
    }

    [Theory]
    [InlineData("--tune Tone.ContrastStrength=3")]
    [InlineData("--tune Tone.ContrastStrength")]
    [InlineData("--sweep Tone.ContrastStrength=0:1:0")]
    [InlineData("--sweep Tone.ContrastStrength=-2:1:0.5")]
    [InlineData("--sweep Tone.ContrastStrength=0:1:0.5 --fit Tone.ContrastStrength")]
    [InlineData("--proxy 2")]
    [InlineData("--objective detail")]
    [InlineData("--fit Tone.ContrastStrength --proxy 0")]
    [InlineData("--limit 0")]
    [InlineData("--keep-duplicates")]
    [InlineData("--resume x")]
    [InlineData("--gpu maybe")]
    [InlineData("--bogus")]
    public void Bad_arguments_are_a_usage_error(string arguments)
    {
        Assert.Equal(2, Run(arguments.Split(' ')));

        Assert.StartsWith("error: ", _error.ToString());
        Assert.False(Directory.Exists(Out));
    }

    [GoldenFact]
    public void Failed_file_is_a_row_not_a_crash()
    {
        Case("a", Plain);
        Case("b", Plain);
        string broken = Path.Combine(Set, "b.dng");
        File.WriteAllBytes(broken, File.ReadAllBytes(broken)[..200]);

        Assert.Equal(0, Run());

        var rows = File.ReadAllLines(Path.Combine(Out, "results.csv"));
        Assert.Equal(3, rows.Length);
        Assert.StartsWith("a,none,Compared,", rows[1]);
        Assert.StartsWith("b,none,Failed,,,,,", rows[2]);
        Assert.Contains("- b: ", Text("summary.md"));

        Assert.Equal(1, Run("--strict"));
    }

    [GoldenFact]
    public void Sweep_writes_one_row_per_value()
    {
        ThreeCases();

        Assert.Equal(0, Run("--sweep", "Tone.ContrastStrength=0:2:0.5"));

        var rows = Csv("sweep-Tone.ContrastStrength.csv");
        Assert.Equal(["0", "0.5", "1", "1.5", "2"], rows.Select(r => r["Value"]));
        Assert.All(rows, r => Assert.Equal("3", r["Files"]));
        Assert.Single(rows.Select(r => r["MeanDeltaE"]).Distinct());
        Assert.All(Csv("results.csv"), r => Assert.Equal("exact", r["Proxy"]));
    }

    [GoldenFact]
    public void Fit_reports_a_reproducible_tune_line()
    {
        ThreeCases();

        Assert.Equal(0, Run("--fit", "Tone.ContrastStrength", "--iterations", "1"));

        string fit = Text("fit.md");
        Assert.Contains("--tune Tone.ContrastStrength=0.36068", fit);
        Assert.Contains("Pass 1", fit);
        var rows = Csv("results.csv"); // the full-size run with the fitted values
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal("Tone.ContrastStrength=0.36068", r["Tuning"]));
        Assert.All(rows, r => Assert.Equal("exact", r["Proxy"]));
    }

    private static ImageComparison Row(double deltaE, double detailRatio) =>
        new("Compared", deltaE, 0, 0, detailRatio, 1, 1, null);

    [Fact]
    public void Detail_objective_is_the_mean_abs_log_ratio() =>
        Assert.Equal(Math.Log(2), Runner.DetailObjective([Row(2, 0.5), Row(2, 2)], 2), 12);

    [Fact]
    public void Detail_objective_skips_nan_and_zero_ratios()
    {
        ImageComparison[] rows = [Row(2, 0.5), Row(2, double.NaN), Row(2, 0), Row(2, double.PositiveInfinity)];

        Assert.Equal(Math.Log(2), Runner.DetailObjective(rows, 2), 12);
        // With no ratio left there is nothing to prefer a candidate by.
        Assert.Equal(double.PositiveInfinity, Runner.DetailObjective([Row(2, double.NaN)], 2));
    }

    [Fact]
    public void Detail_objective_guard_rejects_worse_delta_e()
    {
        Assert.Equal(double.PositiveInfinity, Runner.DetailObjective([Row(2.02, 0.5), Row(2.10, 0.5)], 2.00));
        Assert.Equal(Math.Log(2), Runner.DetailObjective([Row(2.00, 0.5), Row(2.08, 0.5)], 2.00), 12);
    }

    [Fact]
    public void Unknown_objective_is_a_usage_error()
    {
        Assert.Equal(2, Run("--fit", "Tone.ContrastStrength", "--objective", "sharpness"));

        Assert.Contains("sharpness", _error.ToString());
        Assert.Contains("deltae, detail", _error.ToString());
        Assert.False(Directory.Exists(Out));
    }

    [GoldenTheory]
    [InlineData(null, "Objective: deltae")]
    [InlineData("detail", "Objective: detail")]
    public void Fit_md_names_the_objective(string? objective, string expected)
    {
        Case("a", Plain);

        Assert.Equal(0, Run(["--fit", "Tone.ContrastStrength", "--iterations", "1",
            .. objective is null ? Array.Empty<string>() : ["--objective", objective]]));

        var lines = File.ReadAllLines(Path.Combine(Out, "fit.md"));
        Assert.Contains(lines, line => line.StartsWith(expected, StringComparison.Ordinal));
        foreach (string pass in new[] { "Start: ", "Pass 1: " })
        {
            string line = Assert.Single(lines, l => l.StartsWith(pass, StringComparison.Ordinal));
            Assert.Matches(@"; objective [0-9.]+; MeanDeltaE [0-9.]+$", line);
        }
    }

    [GoldenFact]
    public void Unsupported_proxy_renders_full_size_and_is_reported()
    {
        Case("a", Plain);
        Case("h", HardMasked);

        Assert.Equal(0, Run("--fit", "Tone.ContrastStrength", "--iterations", "1"));

        var rows = File.ReadAllLines(Path.Combine(Out, "results.csv"));
        Assert.Contains(",exact,", rows[1]);
        Assert.Contains("full:RGB tables use the semantic mask", rows[2]);
        Assert.Contains("## Proxy fallbacks", Text("summary.md"));
        Assert.Contains("- h: RGB tables use the semantic mask", Text("summary.md"));
    }

    [GoldenFact]
    public void Proxy_failing_the_check_renders_full_size_and_is_reported()
    {
        Case("c", Masked); // its proxy is about 0.16 from the downscaled full render

        Assert.Equal(0, Run(new RunnerSettings { ProxyErrorLimit = 0.01 }, "--sweep", "Tone.ContrastStrength=0.5:0.5:1"));

        var row = Assert.Single(Csv("results.csv"));
        Assert.StartsWith("full:proxy mean dE 0.", row["Proxy"]);
        Assert.Contains("- c: proxy mean dE 0.", Text("summary.md"));
        // Rendered at full size, not a quarter of it.
        int full = int.Parse(row["Width"]);
        File.Delete(Path.Combine(Out, "results.csv"));
        Assert.Equal(0, Run("--sweep", "Tone.ContrastStrength=0.5:0.5:1"));
        Assert.Equal(full / 4, int.Parse(Assert.Single(Csv("results.csv"))["Width"]));
    }

    // At factor 4 the crop origin falls inside a proxy pixel on one axis: down the image for Plain and Rotated
    // (1 row to the next proxy pixel), across it for Masked (3 columns). The other axis starts on a proxy pixel.
    [GoldenTheory]
    [InlineData(Plain)]
    [InlineData(Rotated)]
    [InlineData(Masked)]
    public void A_cropped_proxy_is_aligned_with_its_reference(string sample)
    {
        Case("a", sample);
        var full = Reference("a");
        // After Case, which writes a sidecar of its own.
        Sidecar("a", "crs:HasCrop=\"True\" crs:CropTop=\"0.11\" crs:CropLeft=\"0.13\" "
            + "crs:CropBottom=\"0.87\" crs:CropRight=\"0.9\"");
        ReferenceJpeg("a");
        var cropped = Reference("a");
        Assert.InRange(cropped.Width, 1, full.Width - 1);
        Assert.InRange(cropped.Height, 1, full.Height - 1);

        Assert.Equal(0, Run("--sweep", "Tone.ContrastStrength=0.5:0.5:1"));

        var row = Assert.Single(Csv("results.csv"));
        Assert.Equal("exact", row["Proxy"]);
        Assert.InRange(Number(row["MeanDeltaE"]), 0, 0.6);
    }

    [GoldenFact]
    public void Too_much_memory_is_a_usage_error()
    {
        Case("a", Plain);

        Assert.Equal(2, Run(new RunnerSettings { MemoryBudgetBytes = 100 }, "--fit", "Tone.ContrastStrength"));

        Assert.Contains("--limit", _error.ToString());
        Assert.Contains("--proxy", _error.ToString());
    }

    [Fact]
    public void Runtime_config_conserves_memory()
    {
        string config = Path.ChangeExtension(typeof(Runner).Assembly.Location, ".runtimeconfig.json");
        using var json = JsonDocument.Parse(File.ReadAllText(config));

        var value = json.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties")
            .GetProperty("System.GC.ConserveMemory");

        Assert.Equal(7, value.GetInt32());
    }

    private static PreparedNegative Prepare(string sample)
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(sample));
        return DngDevelop.Prepare(stream);
    }

    [GoldenFact]
    public void Held_bytes_count_stage3_masks_and_reference()
    {
        var negative = Prepare(Plain);
        var reference = new DecodedImage(10, 10, new byte[300]);
        Assert.Null(negative.Mask);
        Assert.Empty(negative.SemanticMasks);

        var bounds = negative.Stage3.Bounds;
        Assert.Equal((long)bounds.W * bounds.H * 3 * 4 + 300, HeldCases.HeldBytes(negative, reference));

        var area = new DngRect(0, 0, 4, 5);
        Assert.Equal(20, HeldCases.ImageBytes(new SimpleImage(area, 1, PixelType.UInt8)));
        Assert.Equal(40, HeldCases.ImageBytes(new SimpleImage(area, 1, PixelType.UInt16)));
    }

    // --proxy 1 holds the case at full size: Stage 3 alone fits this budget, Stage 3 and reference do not.
    [GoldenFact]
    public void Budget_counts_the_reference()
    {
        Case("a", Plain);
        var bounds = Prepare(Plain).Stage3.Bounds;
        var settings = new RunnerSettings
        {
            MemoryBudgetBytes = (long)bounds.W * bounds.H * 3 * sizeof(float) + 1,
            StreamFullSize = false, // a streamed case would hold only its JPEG
        };

        Assert.Equal(2, Run(settings, "--proxy", "1", "--fit", "Tone.ContrastStrength", "--iterations", "1"));

        Assert.Contains("the prepared cases need more than", _error.ToString());
    }

    [GoldenFact]
    public void Held_bytes_count_semantic_masks()
    {
        var negative = Prepare(Masked);
        var reference = new DecodedImage(10, 10, new byte[300]);
        Assert.NotEmpty(negative.SemanticMasks);

        long masks = (negative.Mask is { } mask ? HeldCases.ImageBytes(mask) : 0)
            + negative.SemanticMasks.Sum(m => HeldCases.ImageBytes(m.Image));
        Assert.Equal(HeldCases.ImageBytes(negative.Stage3) + masks + 300, HeldCases.HeldBytes(negative, reference));
    }

    // The one-case set of Proxy_failing_the_check_renders_full_size_and_is_reported: the case falls back to full size.
    private static RunnerSettings FullSize(bool stream, Action<string>? beforeEvaluate = null) =>
        new() { ProxyErrorLimit = 0.01, StreamFullSize = stream, BeforeEvaluate = beforeEvaluate };

    private int RunInto(string folder, RunnerSettings settings, params string[] extra) =>
        Runner.Run([Set, "--out", folder, "--gpu", "off", .. extra], _output, _error, settings);

    // The lines of a report that do not name its out folder (the command line).
    private static string[] Comparable(string folder, string file) =>
        [.. File.ReadAllLines(Path.Combine(folder, file)).Where(line => !line.Contains(folder, StringComparison.OrdinalIgnoreCase))];

    [GoldenFact]
    public void Streamed_cases_score_as_held_ones()
    {
        Case("c", Masked);
        string streamed = Path.Combine(_root, "streamed"), held = Path.Combine(_root, "held");
        int renders = 0;
        string[] sweep = ["--sweep", "Tone.ContrastStrength=0.5:1:0.5", "--tone-report"]; // two values

        Assert.Equal(0, RunInto(streamed, FullSize(stream: true, _ => renders++), sweep));
        Assert.Equal(0, RunInto(held, FullSize(stream: false), sweep));

        Assert.StartsWith("full:proxy mean dE 0.", Assert.Single(Csv("../streamed/results.csv"))["Proxy"]);
        foreach (string file in new[] { "sweep-Tone.ContrastStrength.csv", "results.csv", "tone.md" })
        {
            Assert.Equal(Comparable(held, file), Comparable(streamed, file));
        }

        Assert.Equal(2, renders); // once per value
    }

    [GoldenFact]
    public void A_streamed_case_is_budgeted_by_its_jpeg()
    {
        Case("c", Masked);
        var negative = Prepare(Masked);
        var reference = ColorMetrics.LoadJpeg(Path.Combine(Set, "c.jpg"), out _);
        long budget = HeldCases.HeldBytes(negative, reference) - 1;
        string[] sweep = ["--sweep", "Tone.ContrastStrength=0.5:0.5:1"];

        Assert.Equal(0, Run(FullSize(stream: true) with { MemoryBudgetBytes = budget }, sweep));
        Assert.Equal(2, Run(FullSize(stream: false) with { MemoryBudgetBytes = budget }, sweep));
        Assert.Contains("the prepared cases need more than", _error.ToString());
    }

    // A cropped case has the most to go wrong: its proxy is uncropped, unsharpened and cut, its streamed form is not.
    [GoldenFact]
    public void A_streamed_case_keeps_its_own_crop_and_sharpening()
    {
        Case("c", Masked);
        Sidecar("c", "crs:Sharpness=\"40\" crs:HasCrop=\"True\" crs:CropTop=\"0.25\" crs:CropLeft=\"0.25\" "
            + "crs:CropBottom=\"0.75\" crs:CropRight=\"0.75\"");
        ReferenceJpeg("c");
        var item = Assert.Single(Mige.DevelopFit.ReferenceSet.Scan(Set));
        var options = RunnerOptions.Parse([Set, "--out", Out, "--sweep", "Tone.ContrastStrength=0.5:0.5:1"]);
        var render = Runner.RenderOptions(options, DevelopTuning.Defaults);
        var renderer = new CaseRenderer(gpu: null, _error);

        var proxy = new HeldCases(options, new RunnerSettings { ProxyErrorLimit = 100 }, renderer)
            .PrepareCase(item, item.JpegPath!, render, render).Held!;
        Assert.True(proxy is { ReferenceJpeg: null, Crop: not null, Uncropped: true, Unsharpened: true });
        Assert.Equal("0", proxy.Settings.GetString("Sharpness"));

        var cases = new HeldCases(options, new RunnerSettings { ProxyErrorLimit = 0 }, renderer);
        var streamed = cases.PrepareCase(item, item.JpegPath!, render, render).Held!;
        Assert.True(streamed is { ReferenceJpeg: not null, Crop: null, Uncropped: false, Unsharpened: false });
        Assert.Equal("40", streamed.Settings.GetString("Sharpness"));
        var (image, reference) = cases.RenderHeld(streamed, render);
        Assert.Equal((reference.Width, reference.Height), (image.Width, image.Height));

#if DEBUG
        // The test host turns a failed Debug.Assert into an exception.
        foreach (var broken in new[]
        {
            streamed with { Crop = proxy.Crop }, streamed with { Uncropped = true }, streamed with { Unsharpened = true },
        })
        {
            var failure = Assert.ThrowsAny<Exception>(() => cases.RenderHeld(broken, render));
            Assert.Contains("a streamed case renders at full size", failure.Message);
        }
#endif
    }

    [GoldenFact]
    public void A_half_proxy_scores_close_to_a_float_one()
    {
        Case("a", Plain);
        string half = Path.Combine(_root, "half"), single = Path.Combine(_root, "float");
        string[] sweep = ["--sweep", "Tone.ContrastStrength=0.5:0.5:1"];

        Assert.Equal(0, RunInto(half, new RunnerSettings { HalfProxyStage3 = true }, sweep));
        Assert.Equal(0, RunInto(single, new RunnerSettings { HalfProxyStage3 = false }, sweep));

        Assert.Equal("exact", Assert.Single(Csv("../half/results.csv"))["Proxy"]);
        Assert.Equal("exact", Assert.Single(Csv("../float/results.csv"))["Proxy"]);
        double halfScore = Number(Assert.Single(Csv("../half/sweep-Tone.ContrastStrength.csv"))["MeanDeltaE"]);
        double floatScore = Number(Assert.Single(Csv("../float/sweep-Tone.ContrastStrength.csv"))["MeanDeltaE"]);
        // The plan's bound was 0.001. This case's proxy is 24x16 pixels: a Half sample moves a render by at most one
        // code (A_half_stage3_renders_within_one_code), and each pixel that flips moves the mean by about 1/384 of
        // its ΔE, so the two scores differ by 0.0043. The reference set's figure is measured in the commit.
        Assert.InRange(Math.Abs(halfScore - floatScore), 0, 0.01);
    }

    [GoldenFact]
    public void A_half_proxy_is_budgeted_at_two_bytes()
    {
        Case("a", Plain);
        PreparedNegative proxy = ProxyNegative.Downscale(Prepare(Plain), 4);
        var reference = ProxyNegative.DownscaleReference(ColorMetrics.LoadJpeg(Path.Combine(Set, "a.jpg"), out _), 4);
        Half[] samples = ProxyNegative.ToHalf(proxy.Stage3)!;
        long asFloat = HeldCases.HeldBytes(proxy, reference);
        long asHalf = HeldCases.HeldBytes(proxy, reference, samples);
        Assert.Equal(asFloat - HeldCases.ImageBytes(proxy.Stage3) / 2, asHalf);
        var budget = new RunnerSettings { MemoryBudgetBytes = (asHalf + asFloat) / 2 };
        string[] sweep = ["--sweep", "Tone.ContrastStrength=0.5:0.5:1"];

        Assert.Equal(0, Run(budget with { HalfProxyStage3 = true }, sweep));
        Assert.Equal(2, Run(budget with { HalfProxyStage3 = false }, sweep));
        Assert.Contains("the prepared cases need more than", _error.ToString());
    }

    [GoldenFact]
    public void A_streamed_case_that_cannot_be_read_fails_its_candidate()
    {
        Case("c", Masked);
        string dng = Path.Combine(Set, "c.dng");
        var settings = FullSize(stream: true, _ => File.Delete(dng)); // the file is gone in the middle of the fit

        // The fit goes on and finishes: a case failure is not the run's.
        Assert.Equal(0, Run(settings, "--fit", "Tone.ContrastStrength", "--iterations", "1"));

        Assert.Contains("c failed with ", _error.ToString());
        Assert.NotEmpty(ScoreRows(Out));
        Assert.All(ScoreRows(Out), row =>
        {
            string[] cells = row.Split(',');
            Assert.Equal("False", cells[3]); // complete
            Assert.Equal("Infinity", cells[1]); // objective
        });
        // The closing full-size run cannot read the file either: the case is a Failed row.
        Assert.Equal("Failed", Assert.Single(Csv("results.csv"))["Status"]);
    }

    [GoldenFact]
    public void Limit_is_deterministic()
    {
        foreach (string name in new[] { "e", "a", "c", "b", "d" })
        {
            Processed(Plain, Path.Combine(Set, name + ".dng"));
        }

        Assert.Equal(0, Run("--limit", "2"));
        var first = Csv("results.csv").Select(r => r["Name"]).ToList();
        Assert.Equal(0, Run("--limit", "2"));

        Assert.Equal(["a", "c"], first);
        Assert.Equal(first, Csv("results.csv").Select(r => r["Name"]));
    }

    [GoldenFact]
    public void Files_and_group_select_cases()
    {
        Case("a", Plain);
        Case("b", Plain);

        Assert.Equal(0, Run("--files", "b*", "--group", "none"));

        Assert.Equal(["b"], Csv("results.csv").Select(r => r["Name"]));
        Assert.Equal(2, Run("--group", "Exposure2012"));
        Assert.Contains("none", _error.ToString());
    }

    private void Sidecar(string name, string attributes) =>
        File.WriteAllText(Path.Combine(Set, name + ".xmp"), $"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:ProcessVersion="15.4" {attributes}/>
             </rdf:RDF>
            </x:xmpmeta>
            """);

    private void Copies(params string[] names)
    {
        foreach (string name in names) Processed(Plain, Path.Combine(Set, name + ".dng"));
    }

    private IEnumerable<string> Names() => Csv("results.csv").Select(r => r["Name"]);

    [GoldenFact]
    public void Group_contains_selects_before_the_limit()
    {
        Copies("a", "b", "c", "d", "e");
        Sidecar("b", "crs:Contrast2012=\"10\"");
        Sidecar("c", "crs:Contrast2012=\"10\"");
        Sidecar("e", "crs:Contrast2012=\"10\" crs:Exposure2012=\"0.5\"");

        Assert.Equal(0, Run("--group-contains", "Contrast2012", "--limit", "1"));

        Assert.Equal(["b", "e"], Names());
        Assert.Equal(2, Run("--group-contains", "Contrast"));
        Assert.Contains("Contrast2012", _error.ToString());
    }

    [GoldenFact]
    public void Sdr_only_selects_before_the_limit()
    {
        Copies("a", "b", "c");
        MakeHdr(Path.Combine(Set, "b.dng"));

        Assert.Equal(0, Run("--sdr-only", "--limit", "2"));

        Assert.Equal(["a", "c"], Names());
        Assert.All(Csv("results.csv"), r => Assert.Equal("False", r["Hdr"]));
        Assert.Equal(0, Run("--files", "b*"));
        Assert.Equal("True", Assert.Single(Csv("results.csv"))["Hdr"]);
    }

    // Turns the Make entry of IFD 0 of a little-endian DNG into ProfileDynamicRange = HDR, with its value at the end.
    private static void MakeHdr(string path)
    {
        const ushort Make = 271, ProfileDynamicRange = 0xCD47, Undefined = 7;
        var bytes = File.ReadAllBytes(path).ToList();
        Assert.Equal((byte)'I', bytes[0]);
        var data = bytes.ToArray();
        int ifd = BitConverter.ToInt32(data, 4);
        int entry = Enumerable.Range(0, BitConverter.ToUInt16(data, ifd))
            .Select(i => ifd + 2 + 12 * i)
            .Single(at => BitConverter.ToUInt16(data, at) == Make);
        BitConverter.GetBytes(ProfileDynamicRange).CopyTo(data, entry);
        BitConverter.GetBytes(Undefined).CopyTo(data, entry + 2);
        BitConverter.GetBytes(8).CopyTo(data, entry + 4);
        BitConverter.GetBytes(data.Length).CopyTo(data, entry + 8);
        // Version 1, range 1 (HDR), hint_max 0.
        File.WriteAllBytes(path, [.. data, 1, 0, 1, 0, 0, 0, 0, 0]);
    }

    [GoldenFact]
    public void Exclude_setting_drops_cases_before_the_limit()
    {
        Copies("a", "b", "c", "d", "e");
        Sidecar("a", "crs:LensProfileEnable=\"1\"");
        Sidecar("b", "crs:Sharpness=\"40\"");
        Sidecar("c", "crs:LensProfileEnable=\"0\"");

        Assert.Equal(0, Run("--exclude-setting", "LensProfileEnable", "--exclude-setting", "Sharpness", "--limit", "2"));

        Assert.Equal(["c", "d"], Names());
    }

    [GoldenFact]
    public void Exclude_name_leaves_out_matching_cases()
    {
        Copies("A", "B-Enhanced-NR", "C-other");

        Assert.Equal(0, Run("--exclude-name", "enhanced-nr", "--exclude-name", "OTHER"));

        Assert.Equal(["A"], Names());
        Assert.Contains("--exclude-name left out 2 of 3 cases", _output.ToString());
    }

    [GoldenFact]
    public void Exclude_name_that_leaves_no_case_is_a_usage_error()
    {
        Copies("A");

        Assert.Equal(2, Run("--exclude-name", "a"));

        Assert.Contains("error: --exclude-name left no case", _error.ToString());
        Assert.False(Directory.Exists(Out));
    }

    // A case that rendered when it was prepared cannot be made to fail from outside: the hook stands in.
    [GoldenFact]
    public void Detail_fit_with_a_failing_start_is_a_usage_error()
    {
        Case("a", Plain);
        var settings = new RunnerSettings { BeforeEvaluate = _ => throw new InvalidOperationException("boom") };

        Assert.Equal(2, Run(settings, "--fit", "Tone.ContrastStrength", "--objective", "detail"));

        Assert.Contains("error: cannot fit: a case failed at the starting values", _error.ToString());
        Assert.False(File.Exists(Path.Combine(Out, "fit.md")));
    }

    [GoldenFact]
    public void Set_reaches_the_render()
    {
        Case("a", Plain);
        Assert.Equal(0, Run());
        var plain = Assert.Single(Csv("results.csv"));
        Assert.Equal("", plain["Overrides"]);

        Assert.Equal(0, Run("--set", "Exposure2012=1"));

        var row = Assert.Single(Csv("results.csv"));
        Assert.NotEqual(plain["MeanDeltaE"], row["MeanDeltaE"]);
        Assert.Equal("Exposure2012=1", row["Overrides"]);
        Assert.Contains("--set Exposure2012=1", Text("summary.md"));
    }

    [GoldenFact]
    public void Set_white_balance_reaches_the_plan_and_the_sweep()
    {
        Case("a", Plain);

        Assert.Equal(0, Run("--set", "Temperature=4000", "--set", "Tint=10", "--sweep", "Tone.ContrastStrength=0.5:0.5:1"));

        var row = Assert.Single(Csv("results.csv"));
        Assert.Equal("Temperature=4000;Tint=10", row["Overrides"]);
        Assert.Equal("", row["Reason"]); // Temperature and Tint without WhiteBalance mean Custom, and are applied
        Assert.Equal("exact", row["Proxy"]);
    }

    // A proxy is cut straight, which would drop the angle.
    [GoldenFact]
    public void An_angled_crop_renders_full_size_and_is_reported()
    {
        Case("a", Plain);
        string[] crop = ["--set", "HasCrop=True", "--set", "CropTop=0.11", "--set", "CropLeft=0.13",
            "--set", "CropBottom=0.87", "--set", "CropRight=0.9", "--set", "CropAngle=5"];
        CroppedReference("a", crop);

        Assert.Equal(0, Run([.. crop, "--sweep", "Tone.ContrastStrength=0.5:0.5:1"]));

        Assert.Equal("full:angled crop", Assert.Single(Csv("results.csv"))["Proxy"]);
        Assert.Contains("- a: angled crop", Text("summary.md"));
    }

    // Makes the case's reference its cropped render, and returns that render's width.
    private int CroppedReference(string name, string[] crop)
    {
        Assert.Equal(0, Run([.. crop, "--save-renders"]));
        int width = int.Parse(Assert.Single(Csv("results.csv"))["Width"]);
        using var render = SkiaSharp.SKBitmap.Decode(Path.Combine(Out, "renders", name + ".png"));
        using var jpeg = render.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 100);
        File.WriteAllBytes(Path.Combine(Set, name + ".jpg"), jpeg.ToArray());
        return width;
    }

    // The proxy is rendered uncropped and cut afterwards: an override must not crop it a second time.
    [GoldenFact]
    public void A_crop_given_with_set_is_aligned_on_a_proxy()
    {
        Case("a", Plain);
        string[] crop = ["--set", "HasCrop=True", "--set", "CropTop=0.11", "--set", "CropLeft=0.13",
            "--set", "CropBottom=0.87", "--set", "CropRight=0.9"];

        int width = CroppedReference("a", crop);

        Assert.Equal(0, Run([.. crop, "--sweep", "Tone.ContrastStrength=0.5:0.5:1"]));

        var row = Assert.Single(Csv("results.csv"));
        Assert.Equal("exact", row["Proxy"]);
        Assert.InRange(int.Parse(row["Width"]), width / 4 - 2, width / 4);
        Assert.InRange(Number(row["MeanDeltaE"]), 0, 0.6);
    }

    [Theory]
    [InlineData("--set", "Exposure=1", "Exposure")]
    [InlineData("--set", "exposure2012=1", "exposure2012")]
    [InlineData("--set", "Exposure2012", "Name=")]
    [InlineData("--where", "WhiteBalance", "Name=")]
    public void Unknown_set_name_is_a_usage_error(string option, string value, string expected)
    {
        Assert.Equal(2, Run(option, value));

        Assert.Contains(expected, _error.ToString());
        Assert.False(Directory.Exists(Out));
    }

    // As mige --set: a value that does not parse would render the file with 0 in its place.
    [Theory]
    [InlineData("Exposure2012=O.5", "expects a number")]
    [InlineData("Exposure2012=0,5", "expects a number")]
    [InlineData("SharpenRadius=", "expects a number")]
    [InlineData("HasCrop=1", "True or False")]
    [InlineData("WhiteBalance=", "expects a value")]
    [InlineData("ConvertToGrayscale=1", "True or False")]
    [InlineData("Dehaze=-101", "from -100 to 100")]
    [InlineData("PostCropVignetteStyle=4", "from 1 to 3")]
    [InlineData("LookTable=x", "unknown setting")]
    public void Bad_set_value_is_a_usage_error(string assignment, string expected)
    {
        Assert.Equal(2, Run("--set", assignment));

        Assert.Contains(expected, _error.ToString());
        Assert.False(Directory.Exists(Out));
    }

    [GoldenFact]
    public void Set_takes_the_names_and_values_of_mige()
    {
        Case("a", Plain);

        Assert.Equal(0, Run("--set", "SharpenRadius=1.5", "--set", "SharpenDetail=30", "--set", "SharpenEdgeMasking=10",
            "--set", "ColorNoiseReductionDetail=40", "--set", "ColorNoiseReductionSmoothness=60",
            "--set", "HasCrop=false", "--set", "WhiteBalance=as shot"));

        // The values are written as mige normalises them.
        Assert.Equal(
            "ColorNoiseReductionDetail=40;ColorNoiseReductionSmoothness=60;HasCrop=False;"
            + "SharpenDetail=30;SharpenEdgeMasking=10;SharpenRadius=1.5;WhiteBalance=As Shot",
            Assert.Single(Csv("results.csv"))["Overrides"]);
    }

    [GoldenFact]
    public void Where_selects_by_setting_value()
    {
        Copies("a", "b", "c");
        Sidecar("b", "crs:WhiteBalance=\"Daylight\"");

        Assert.Equal(0, Run("--where", "WhiteBalance=daylight"));

        Assert.Equal(["b"], Names());
    }

    [GoldenFact]
    public void Where_sees_set_values_and_all_must_hold_before_the_limit()
    {
        Copies("a", "b", "c", "d");
        Sidecar("b", "crs:WhiteBalance=\" Daylight \"");
        Sidecar("c", "crs:WhiteBalance=\"Daylight\" crs:Sharpness=\"40\"");
        Sidecar("d", "crs:WhiteBalance=\"Daylight\" crs:Sharpness=\"40\"");

        Assert.Equal(0, Run("--where", "WhiteBalance=Daylight", "--where", "Sharpness=40", "--limit", "1"));
        Assert.Equal(["c"], Names());

        Assert.Equal(0, Run("--set", "WhiteBalance=Shade", "--where", "WhiteBalance=shade"));
        Assert.Equal(["a", "b", "c", "d"], Names());

        Assert.Equal(2, Run("--where", "WhiteBalance=Cloudy"));
        Assert.Contains("--where left no case", _error.ToString());
    }

    private string[] Log(string folder) => File.ReadAllLines(Path.Combine(folder, "progress.log"));

    // The scores.csv rows, after the identity, its parts and the column names.
    private static string[] ScoreRows(string folder) =>
        [.. File.ReadAllLines(Path.Combine(folder, "scores.csv")).SkipWhile(line => line.StartsWith('#')).Skip(1)];

    // The "# part" lines of scores.csv's header.
    private static string[] IdentityParts(string folder) =>
        [.. File.ReadLines(Path.Combine(folder, "scores.csv")).Skip(1).TakeWhile(line => line.StartsWith("# part ", StringComparison.Ordinal))];

    private static string TuneLine(string folder) =>
        File.ReadAllLines(Path.Combine(folder, "fit.md")).Single(l => l.TrimStart().StartsWith("--tune ", StringComparison.Ordinal)).Trim();

    [GoldenFact]
    public void Fit_writes_progress_scores_and_dashboard()
    {
        ThreeCases();
        int renders = 0;

        Assert.Equal(0, Run(new RunnerSettings { BeforeEvaluate = _ => renders++ }, "--fit", "Tone.ContrastStrength", "--iterations", "1"));

        var log = Log(Out);
        Assert.Equal(3, log.Count(l => l.Contains(" prepared [", StringComparison.Ordinal)));
        Assert.Contains(log, l => l.Contains(" prepared [1/3] a: Compared MeanDeltaE ", StringComparison.Ordinal));
        var scored = log.Where(l => l.Contains(" scored pass ", StringComparison.Ordinal)).ToList();
        Assert.All(scored, l => Assert.Matches(@" scored pass [01] Tone\.ContrastStrength=[0-9.E-]+: objective [0-9.]+, MeanDeltaE [0-9.]+, "
            + @"[0-9.]+ s, computed$", l));
        Assert.Equal(scored.Count, scored.Distinct().Count());
        Assert.Equal(renders, 3 * scored.Count); // one scored line per distinct candidate, each rendered once per case
        Assert.Contains(log, l => l.Contains(" pass 1 ended ", StringComparison.Ordinal));
        Assert.Contains(" finished: ", log[^1]);

        Assert.StartsWith("# identity ", File.ReadLines(Path.Combine(Out, "scores.csv")).First());
        var parts = IdentityParts(Out);
        Assert.Contains("# part case a", parts);
        Assert.Contains("# part backend CPU", parts);
        Assert.Contains("# part fit Tone.ContrastStrength", parts);
        // A proxy's Stage 3 is held as float16 by default, and the part follows proxy-sharpening.
        Assert.Equal(Array.IndexOf(parts, "# part proxy-sharpening off") + 1, Array.IndexOf(parts, "# part proxy-stage3 half"));
        // The commit without "-dirty": an edited doc must not refuse a resume; the assemblies' MVIDs name the code.
        Assert.DoesNotContain("-dirty", Assert.Single(parts, p => p.StartsWith("# part commit ", StringComparison.Ordinal)));
        Assert.Contains(parts, p => p.StartsWith("# part assembly Mige.Codecs.Dng ", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(Out, "scores.csv.tmp")));
        var rows = ScoreRows(Out);
        Assert.Equal(scored.Count, rows.Length);
        Assert.Equal(rows.Length, rows.Select(r => r.Split(',')[0]).Distinct().Count());

        string html = Text("dashboard.html");
        Assert.Contains("http-equiv=\"refresh\"", html);
        Assert.Contains("<svg", html);
        Assert.Contains(TuneLine(Out)["--tune ".Length..], html); // the best values
        Assert.Contains("finished", html);
        Assert.DoesNotContain("http://", html);
        Assert.DoesNotContain("https://", html);
        Assert.False(File.Exists(Path.Combine(Out, "dashboard.html.tmp")));
    }

    [GoldenFact]
    public void Plain_run_writes_progress_and_dashboard()
    {
        Case("a&b", Plain);

        Assert.Equal(0, Run());

        Assert.Contains(Log(Out), l => l.Contains(" rendered [1/1] a&b: Compared ", StringComparison.Ordinal));
        string html = Text("dashboard.html");
        Assert.Contains("a&amp;b", html);
        Assert.DoesNotContain("a&b", html);
        Assert.Contains("finished", html);
    }

    [GoldenFact]
    public void Resume_skips_scored_candidates()
    {
        ThreeCases();
        Assert.Equal(0, Run("--fit", "Tone.ContrastStrength", "--iterations", "1"));
        string first = Path.Combine(_root, "first");
        Directory.Move(Out, first);
        int renders = 0;

        Assert.Equal(0, Run(new RunnerSettings { BeforeEvaluate = _ => renders++ },
            "--fit", "Tone.ContrastStrength", "--iterations", "1", "--resume", first));

        Assert.Equal(0, renders);
        Assert.Equal(TuneLine(first), TuneLine(Out));
        var scored = Log(Out).Where(l => l.Contains(" scored ", StringComparison.Ordinal)).ToList();
        Assert.Equal(ScoreRows(first).Length, scored.Count);
        Assert.All(scored, l => Assert.EndsWith(", cached", l));
        // The new file carries the old scores, so that it can be resumed from in turn.
        Assert.Equal(File.ReadAllLines(Path.Combine(first, "scores.csv")), File.ReadAllLines(Path.Combine(Out, "scores.csv")));

        // Resuming into the same folder, with one more pass: only the new candidates are rendered.
        renders = 0;
        Assert.Equal(0, Run(new RunnerSettings { BeforeEvaluate = _ => renders++ },
            "--fit", "Tone.ContrastStrength", "--iterations", "2", "--resume", Out));
        int fresh = Log(Out).Count(l => l.EndsWith(", computed", StringComparison.Ordinal));
        Assert.Equal(3 * fresh, renders);
        Assert.Equal(ScoreRows(first).Length + fresh, ScoreRows(Out).Length);
    }

    [GoldenTheory]
    [InlineData("--proxy", "2", "options")]
    [InlineData("--files", "a*", "cases")]
    [InlineData("--tune", "Tone.ContrastStrength=0.5", "options")]
    [InlineData("--keep-duplicates", null, "options")]
    public void Resume_with_other_options_is_a_usage_error(string option, string? value, string differs)
    {
        ThreeCases();
        Assert.Equal(0, Run("--fit", "Tone.ContrastStrength", "--iterations", "1"));
        string first = Path.Combine(_root, "first");
        Directory.Move(Out, first);

        Assert.Equal(2, Run(["--fit", "Tone.ContrastStrength", "--resume", first, option, .. value is null ? Array.Empty<string>() : [value]]));

        Assert.Contains($"error: --resume: {first} was scored with different {differs}{Environment.NewLine}", _error.ToString());
        Assert.False(Directory.Exists(Out)); // refused before preparing, and before writing anything
    }

    [Fact]
    public void Render_mode_flags_parse()
    {
        var on = RunnerOptions.Parse(["set", "--out", "o", "--linear-negative-exposure", "--recover-highlights"]);
        Assert.True(on.LinearNegativeExposure);
        Assert.True(on.RecoverHighlights);

        var off = RunnerOptions.Parse(["set", "--out", "o"]);
        Assert.False(off.LinearNegativeExposure);
        Assert.False(off.RecoverHighlights);
    }

    [GoldenFact]
    public void Render_mode_flags_reach_the_decode_options()
    {
        var render = Runner.RenderOptions(
            RunnerOptions.Parse([Set, "--out", Out, "--linear-negative-exposure"]), DevelopTuning.Defaults);
        Assert.True(render.LinearNegativeExposure);
        Assert.False(render.RecoverHighlights);

        render = Runner.RenderOptions(
            RunnerOptions.Parse([Set, "--out", Out, "--recover-highlights"]), DevelopTuning.Defaults);
        Assert.False(render.LinearNegativeExposure);
        Assert.True(render.RecoverHighlights);

        // And the run renders with them. A positive exposure: a negative one switches both modes on by itself.
        Case("a", Plain);
        Assert.Equal(0, Run("--set", "Exposure2012=1"));
        string native = Assert.Single(Csv("results.csv"))["MeanDeltaE"];

        Assert.Equal(0, Run("--set", "Exposure2012=1", "--recover-highlights"));

        Assert.NotEqual(native, Assert.Single(Csv("results.csv"))["MeanDeltaE"]);
    }

    [GoldenFact]
    public void Linear_negative_exposure_renders_as_share_one()
    {
        Case("a", Plain);
        string[] Metrics(params string[] extra)
        {
            Assert.Equal(0, Run(["--set", "Exposure2012=-1.5", .. extra]));
            var row = Assert.Single(Csv("results.csv"));
            Assert.Equal("Compared", row["Status"]);
            return [row["MeanDeltaE"], row["P99DeltaE"], row["MeanAbs"], row["DetailRatio"]];
        }

        string[] split = Metrics(), linear = Metrics("--linear-negative-exposure");

        Assert.NotEqual(split[0], linear[0]);
        Assert.Equal(Metrics("--tune", "Tone.NegativeExposureLinearShare=1"), linear);
    }

    [GoldenTheory]
    [InlineData("--linear-negative-exposure")]
    [InlineData("--recover-highlights")]
    public void Resume_refuses_a_different_render_mode(string flag)
    {
        ThreeCases();
        Assert.Equal(0, Run("--fit", "Tone.ContrastStrength", "--iterations", "1"));
        string first = Path.Combine(_root, "first");
        Directory.Move(Out, first);

        var refused = Run("--fit", "Tone.ContrastStrength", "--resume", first, flag);

        Assert.Equal(2, refused);
        Assert.Contains($"error: --resume: {first} was scored with different render{Environment.NewLine}", _error.ToString());
    }

    [GoldenFact]
    public void Identity_without_render_flags_has_no_render_part()
    {
        ThreeCases();

        Assert.Equal(0, Run("--fit", "Tone.ContrastStrength", "--iterations", "1"));
        Assert.DoesNotContain(IdentityParts(Out), p => p.StartsWith("# part render ", StringComparison.Ordinal));

        string flagged = Path.Combine(_root, "flagged");
        Directory.Move(Out, flagged);
        Assert.Equal(0, Run("--fit", "Tone.ContrastStrength", "--iterations", "1",
            "--linear-negative-exposure", "--recover-highlights"));
        Assert.Equal(["# part render linear-negative-exposure", "# part render recover-highlights"],
            IdentityParts(Out).Where(p => p.StartsWith("# part render ", StringComparison.Ordinal)));
    }

    // A candidate's key holds only the overrides: scores made under other defaults or ranges must not be reused.
    [GoldenTheory]
    [InlineData("Default")]
    [InlineData("Max")]
    public void Resume_after_a_tuning_registry_change_is_a_usage_error(string field)
    {
        ThreeCases();
        Assert.Equal(0, Run("--fit", "Tone.ContrastStrength", "--iterations", "1"));
        string first = Path.Combine(_root, "first");
        Directory.Move(Out, first);
        var changed = DevelopTuning.Known
            .Select((p, i) => i != 0 ? p : field == "Default" ? p with { Default = (p.Default + p.Max) / 2 } : p with { Max = p.Max + 1 })
            .ToList();

        Assert.Equal(2, Run(new RunnerSettings { IdentityTuning = changed }, "--fit", "Tone.ContrastStrength", "--resume", first));

        Assert.Contains($"error: --resume: {first} was scored with different tuning{Environment.NewLine}", _error.ToString());
    }

    [Theory]
    [InlineData(new[] { "case a", "proxy 4" }, new[] { "case b", "proxy 2" }, "cases, options")]
    [InlineData(new[] { "known A default 1", "backend CPU" }, new[] { "known A default 2", "backend GPU" }, "tuning, backend")]
    [InlineData(new[] { "assembly X 1", "commit abc" }, new[] { "assembly X 1", "commit abd" }, "assemblies")]
    [InlineData(new[] { "look-dir C:\\a" }, new string[0], "look dirs")]
    [InlineData(new string[0], new[] { "case a" }, "cases or options")] // a file that lists no parts
    [InlineData(new[] { "case a" }, new[] { "case a" }, "cases or options")] // the hash differs, the parts do not
    public void A_refused_resume_names_the_groups_that_differ(string[] stored, string[] current, string expected) =>
        Assert.Equal(expected, ScoresFile.Differences(stored, current));

    [Theory]
    [InlineData("--fit Tone.ContrastStrength", false)]
    [InlineData("--sweep Tone.ContrastStrength=0.5:0.5:1", false)]
    [InlineData("--fit Detail.SharpenGain", true)]
    [InlineData("--sweep Detail.HaloKnee=0.03:0.04:0.01", true)]
    [InlineData("--objective detail --fit Tone.ContrastStrength", true)]
    public void Proxies_sharpen_only_for_detail_runs(string arguments, bool sharpen) =>
        Assert.Equal(sharpen, HeldCases.ProxiesSharpen(RunnerOptions.Parse(["set", "--out", "o", .. arguments.Split(' ')])));

    // The MeanDeltaE column of a one-value sweep on the one-case set, with Sharpness set to `sharpness`.
    private string[] SweepWithSharpness(string sweep, string sharpness, RunnerSettings? settings = null)
    {
        Assert.Equal(0, Run(settings, "--sweep", sweep, "--set", $"Sharpness={sharpness}"));
        Assert.Equal("exact", Assert.Single(Csv("results.csv"))["Proxy"]);
        return [.. Csv($"sweep-{sweep[..sweep.IndexOf('=')]}.csv").Select(r => r["MeanDeltaE"])];
    }

    [GoldenFact]
    public void A_proxy_ignores_sharpness_outside_detail_runs()
    {
        Case("a", Plain);

        Assert.Equal(
            SweepWithSharpness("Tone.ContrastStrength=0.5:0.5:1", "150"),
            SweepWithSharpness("Tone.ContrastStrength=0.5:0.5:1", "0"));
    }

    // The file's own Sharpness, with no --set: only the proxy's settings can take it out.
    private string[] SweepWithSidecarSharpness(string sharpness)
    {
        File.WriteAllText(Path.Combine(Set, "a.xmp"), $"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/"
               crs:ProcessVersion="11.0" crs:Sharpness="{sharpness}"/>
             </rdf:RDF>
            </x:xmpmeta>
            """);
        Assert.Equal(0, Run("--sweep", "Tone.ContrastStrength=0.5:0.5:1"));
        var row = Assert.Single(Csv("results.csv"));
        Assert.Equal("exact", row["Proxy"]);
        Assert.Equal("", row["Reason"]); // the sidecar was read
        return [.. Csv("sweep-Tone.ContrastStrength.csv").Select(r => r["MeanDeltaE"])];
    }

    [GoldenFact]
    public void A_proxy_ignores_the_files_sharpness_outside_detail_runs()
    {
        Case("a", Plain);

        Assert.Equal(SweepWithSidecarSharpness("150"), SweepWithSidecarSharpness("0"));
    }

    [GoldenFact]
    public void A_proxy_sharpens_in_detail_runs()
    {
        Case("a", Plain);
        // A sharpened proxy fails the check against the downscaled full render (about 5 at Sharpness 150), so the
        // limit is raised to keep the case a proxy in both runs: else the difference would be the full-size render's.
        var lenient = new RunnerSettings { ProxyErrorLimit = 100 };

        Assert.NotEqual(
            SweepWithSharpness("Detail.SharpenGain=2:2:4", "150", lenient),
            SweepWithSharpness("Detail.SharpenGain=2:2:4", "0", lenient));
    }

    [GoldenFact]
    public void Resume_refuses_scores_from_before_proxy_sharpening()
    {
        ThreeCases();
        Assert.Equal(0, Run("--fit", "Tone.ContrastStrength", "--iterations", "1"));
        Assert.Contains("# part proxy-sharpening off", IdentityParts(Out));
        string first = Path.Combine(_root, "first");
        Directory.Move(Out, first);
        // As a build without the part wrote it: its parts without it, and the identity over those.
        string path = Path.Combine(first, "scores.csv");
        var lines = File.ReadAllLines(path).Where(l => l != "# part proxy-sharpening off").ToList();
        var parts = lines.Skip(1).TakeWhile(l => l.StartsWith("# part ", StringComparison.Ordinal)).Select(l => l["# part ".Length..]);
        lines[0] = "# identity " + ScoresFile.Identity(parts);
        File.WriteAllLines(path, lines);

        Assert.Equal(2, Run("--fit", "Tone.ContrastStrength", "--iterations", "1", "--resume", first));

        Assert.Contains($"error: --resume: {first} was scored with different options{Environment.NewLine}", _error.ToString());
        Assert.False(Directory.Exists(Out));
    }

    [GoldenFact]
    public void Resume_refuses_a_different_proxy_stage3()
    {
        ThreeCases();
        Assert.Equal(0, Run(new RunnerSettings { HalfProxyStage3 = false }, "--fit", "Tone.ContrastStrength", "--iterations", "1"));
        string first = Path.Combine(_root, "first");
        Directory.Move(Out, first);

        Assert.Equal(2, Run("--fit", "Tone.ContrastStrength", "--iterations", "1", "--resume", first));

        Assert.Contains("# part proxy-stage3 float", IdentityParts(first));
        Assert.Contains($"error: --resume: {first} was scored with different options{Environment.NewLine}", _error.ToString());
        Assert.False(Directory.Exists(Out));
    }

    // A one-pass fit of one case, moved out of --out: the folder to resume from.
    private string ScoredFolder(params string[] extra)
    {
        Case("a", Plain);
        Assert.Equal(0, Run(["--fit", "Tone.ContrastStrength", "--iterations", "1", .. extra]));
        string first = Path.Combine(_root, "first");
        Directory.Move(Out, first);
        return first;
    }

    // Another device or another build cannot be had in a test, so the stored part is changed, and the identity with it.
    [GoldenTheory]
    [InlineData("backend CPU", "backend CUDA Some GPU", "backend")]
    [InlineData("assembly Mige.Codecs.Dng ", "assembly Mige.Codecs.Dng 00000000-0000-0000-0000-000000000000", "assemblies")]
    public void Resume_refuses_another_backend_or_build(string part, string stored, string differs)
    {
        string first = ScoredFolder();
        string path = Path.Combine(first, "scores.csv");
        string[] lines = File.ReadAllLines(path);
        int at = Array.FindIndex(lines, l => l.StartsWith("# part " + part, StringComparison.Ordinal));
        Assert.True(at > 0, $"no part '{part}'");
        lines[at] = "# part " + stored;
        lines[0] = "# identity " + ScoresFile.Identity(
            lines.Where(l => l.StartsWith("# part ", StringComparison.Ordinal)).Select(l => l["# part ".Length..]));
        File.WriteAllLines(path, lines);

        Assert.Equal(2, Run("--fit", "Tone.ContrastStrength", "--iterations", "1", "--resume", first));

        Assert.Contains($"error: --resume: {first} was scored with different {differs}{Environment.NewLine}", _error.ToString());
        Assert.False(Directory.Exists(Out));
    }

    [GoldenFact]
    public void Resume_refuses_another_look_dir()
    {
        string looks = Directory.CreateDirectory(Path.Combine(_root, "looks")).FullName;
        string others = Directory.CreateDirectory(Path.Combine(_root, "others")).FullName;
        string first = ScoredFolder("--look-dir", looks);

        Assert.Equal(2, Run("--fit", "Tone.ContrastStrength", "--iterations", "1", "--look-dir", others, "--resume", first));

        Assert.Contains($"error: --resume: {first} was scored with different look dirs{Environment.NewLine}", _error.ToString());
        Assert.False(Directory.Exists(Out));
    }

    // Only the last row can be cut short by a crash; a damaged row before it is refused, never used or skipped.
    [GoldenTheory]
    [InlineData("cut")]
    [InlineData("joined")]
    [InlineData("key")]
    [InlineData("nan")]
    [InlineData("negative")]
    [InlineData("incomplete")]
    public void Resume_refuses_a_damaged_middle_row(string damage)
    {
        string first = ScoredFolder();
        string path = Path.Combine(first, "scores.csv");
        var lines = File.ReadAllLines(path).ToList();
        int at = lines.Count - 3;
        Assert.StartsWith("Tone.ContrastStrength=", lines[at - 1]);
        string[] fields = lines[at].Split(',');
        Assert.Equal(5, fields.Length);
        switch (damage)
        {
            case "cut": lines[at] = $"{fields[0]},{fields[1]}"; break;
            case "joined": // cut, and the line end lost with the rest
                lines[at] = $"{fields[0]},{fields[1]}{lines[at + 1]}";
                lines.RemoveAt(at + 1);
                break;
            case "key": lines[at] = string.Join(',', ["Tone.Contra", .. fields[1..]]); break;
            case "nan": lines[at] = string.Join(',', [fields[0], "NaN", .. fields[2..]]); break;
            case "negative": lines[at] = string.Join(',', [fields[0], "-" + fields[1], .. fields[2..]]); break;
            case "incomplete": lines[at] = string.Join(',', [.. fields[..3], "False", fields[4]]); break;
        }

        File.WriteAllLines(path, lines);

        Assert.Equal(2, Run("--fit", "Tone.ContrastStrength", "--iterations", "1", "--resume", first));

        Assert.Contains($"error: --resume: {path} line {at + 1} is not a score row{Environment.NewLine}", _error.ToString());
        Assert.False(Directory.Exists(Out));
    }

    // What a fit writes for a candidate without a usable score is not damage: the detail guard refused it, a case
    // failed, or none rendered. Each is read back, before, between and after ordinary rows.
    [Fact]
    public void Scores_with_an_infinite_objective_load_as_written()
    {
        var written = new (string Key, ScoreEntry Score)[]
        {
            ("Tone.ContrastStrength=0.1", new(double.PositiveInfinity, 3.5, true, 1.25)),
            ("Tone.ContrastStrength=0.2", new(0.5, 3.25, true, 1.5)),
            ("Tone.ContrastStrength=0.3", new(double.PositiveInfinity, 3.5, false, 1.75)),
            ("Tone.ContrastStrength=0.4", new(double.PositiveInfinity, double.NaN, false, 0)),
            ("Tone.ContrastStrength=0.5", new(0.25, 3.125, true, 2)),
            ("Tone.ContrastStrength=0.6", new(double.PositiveInfinity, double.NaN, false, 0.5)),
        };
        string[] parts = ["case a"];
        string identity = ScoresFile.Identity(parts);
        string path = Path.Combine(_root, ScoresFile.FileName);
        using (var scores = ScoresFile.Create(path, identity, parts, written.Take(1).ToDictionary(w => w.Key, w => w.Score)))
        {
            foreach (var (key, score) in written.Skip(1)) ScoresFile.Append(scores, key, score);
        }

        string[] lines = File.ReadAllLines(path);
        Assert.Contains(lines, l => l.Contains(",Infinity,3.5,True,", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains(",Infinity,3.5,False,", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains(",Infinity,NaN,False,", StringComparison.Ordinal));
        Assert.Equal(written.ToDictionary(w => w.Key, w => w.Score), ScoresFile.Load(_root, identity, parts));
    }

    [GoldenFact]
    public void Fit_into_a_folder_with_scores_needs_resume()
    {
        Case("a", Plain);
        Assert.Equal(0, Run("--fit", "Tone.ContrastStrength", "--iterations", "1"));
        string[] scores = File.ReadAllLines(Path.Combine(Out, "scores.csv"));
        string[] log = Log(Out);
        string dashboard = Text("dashboard.html");

        Assert.Equal(2, Run("--fit", "Tone.ContrastStrength", "--iterations", "1"));

        Assert.Contains($"already holds scores: add --resume {Out}", _error.ToString());
        Assert.Equal(scores, File.ReadAllLines(Path.Combine(Out, "scores.csv")));
        Assert.Equal(log, Log(Out)); // refused before progress.log and dashboard.html are replaced
        Assert.Equal(dashboard, Text("dashboard.html"));
    }

    [GoldenFact]
    public void Resume_from_another_folder_into_one_with_scores_is_refused()
    {
        Case("a", Plain);
        Assert.Equal(0, Run("--fit", "Tone.ContrastStrength", "--iterations", "1"));
        string first = Path.Combine(_root, "first");
        Directory.Move(Out, first);
        Assert.Equal(0, Run("--fit", "Tone.ContrastStrength", "--iterations", "1"));
        string[] scores = File.ReadAllLines(Path.Combine(Out, "scores.csv"));

        Assert.Equal(2, Run("--fit", "Tone.ContrastStrength", "--iterations", "1", "--resume", first));

        Assert.Contains($"{Path.Combine(Out, "scores.csv")} already holds scores, which --resume {first} would replace", _error.ToString());
        Assert.Equal(scores, File.ReadAllLines(Path.Combine(Out, "scores.csv")));
        // The same folder spelled another way is a resume into it, not a replacement.
        Assert.Equal(0, Run("--fit", "Tone.ContrastStrength", "--iterations", "1", "--resume", Out + Path.DirectorySeparatorChar));
        Assert.Equal(scores, File.ReadAllLines(Path.Combine(Out, "scores.csv")));
    }

    // A crash can cut the last row short: that candidate alone is scored again.
    [GoldenFact]
    public void Resume_rescores_a_torn_last_row()
    {
        ThreeCases();
        Assert.Equal(0, Run("--fit", "Tone.ContrastStrength", "--iterations", "1"));
        string path = Path.Combine(Out, "scores.csv");
        string[] lines = File.ReadAllLines(path);
        string torn = lines[^1];
        File.WriteAllText(path, string.Join("\n", lines[..^1]) + "\n" + torn[..(torn.Length / 2)]);
        int renders = 0;

        Assert.Equal(0, Run(new RunnerSettings { BeforeEvaluate = _ => renders++ },
            "--fit", "Tone.ContrastStrength", "--iterations", "1", "--resume", Out));

        Assert.Equal(3, renders);
        string key = torn.Split(',')[0];
        Assert.Single(Log(Out), l => l.EndsWith(", computed", StringComparison.Ordinal));
        Assert.Contains(Log(Out), l => l.Contains($" {key.Replace(';', ',')}: ", StringComparison.Ordinal) && l.EndsWith(", computed"));
        string[] after = File.ReadAllLines(path);
        Assert.Equal(lines[..^1], after[..^1]);
        Assert.StartsWith(key + ",", after[^1]);
        Assert.Equal(lines.Length, after.Length);
    }

    [GoldenFact]
    public void Resume_without_scores_is_a_usage_error()
    {
        Case("a", Plain);
        string empty = Directory.CreateDirectory(Path.Combine(_root, "empty")).FullName;

        Assert.Equal(2, Run("--fit", "Tone.ContrastStrength", "--resume", empty));
        Assert.Contains($"error: --resume: no scores.csv in {empty}", _error.ToString());

        Assert.Equal(2, Run("--resume", empty));
        Assert.Contains("error: --resume needs --fit", _error.ToString());
    }

    [GoldenFact]
    public void Duplicate_cases_are_scored_once()
    {
        Case("a", Plain);
        Case("b", Plain);
        Case("c", Rotated);
        var rendered = new List<string>();
        var settings = new RunnerSettings { BeforeEvaluate = rendered.Add };

        Assert.Equal(0, Run(settings, "--fit", "Tone.ContrastStrength", "--iterations", "1"));

        Assert.DoesNotContain("b", rendered);
        Assert.Contains("a", rendered);
        Assert.Contains(Log(Out), l => l.EndsWith(" duplicate b: duplicate of a", StringComparison.Ordinal));
        Assert.Contains("- b: duplicate of a", Text("fit.md"));
        Assert.Contains("Cases: 2.", Text("fit.md"));
        Assert.Contains("duplicate of a", Text("dashboard.html"));
        Assert.Equal(["a", "b", "c"], Names()); // the full-size run still renders every case...
        Assert.Equal("excluded: duplicate of a", Csv("results.csv")[1]["Reason"]); // ...but leaves b out of the means
        Assert.Contains("| all | 2 |", Text("summary.md"));

        rendered.Clear();
        Directory.Delete(Out, recursive: true);
        Assert.Equal(0, Run(settings, "--fit", "Tone.ContrastStrength", "--iterations", "1", "--keep-duplicates"));

        Assert.Contains("b", rendered);
        Assert.Equal(rendered.Count(n => n == "a"), rendered.Count(n => n == "b"));
        Assert.DoesNotContain("duplicate of", Text("fit.md"));
    }

    [GoldenFact]
    public void Duplicate_cases_are_swept_once()
    {
        Case("a", Plain);
        Case("b", Plain);

        Assert.Equal(0, Run("--sweep", "Tone.ContrastStrength=0.5:0.5:1"));

        Assert.Equal("1", Assert.Single(Csv("sweep-Tone.ContrastStrength.csv"))["Files"]);
        Assert.Contains("| all | 1 |", Text("summary.md"));
        Assert.Contains(Log(Out), l => l.EndsWith(" duplicate b: duplicate of a", StringComparison.Ordinal));
        Assert.Contains(Log(Out), l => l.Contains(" scored sweep Tone.ContrastStrength=0.5: ", StringComparison.Ordinal));
    }

    // Running out of memory is not a case failure: it ends the run, which the dashboard must show.
    [GoldenFact]
    public void Failed_run_marks_the_dashboard_failed()
    {
        Case("a", Plain);
        var settings = new RunnerSettings { BeforeEvaluate = _ => throw new OutOfMemoryException("out of memory <test>") };

        Assert.Throws<OutOfMemoryException>(() => Run(settings, "--fit", "Tone.ContrastStrength"));

        string html = Text("dashboard.html");
        Assert.Contains("failed", html);
        Assert.Contains("out of memory &lt;test&gt;", html);
        Assert.Contains(" prepared [1/1] a: ", string.Join('\n', Log(Out)));
        Assert.EndsWith(" failed: out of memory <test>", Log(Out)[^1]);
    }

    // An exception whose message cannot be read makes recording the failure throw.
    private sealed class UnreadableException : OutOfMemoryException
    {
        public override string Message => throw new InvalidOperationException("message unreadable");
    }

    [GoldenFact]
    public void A_failure_to_record_the_failure_does_not_mask_it()
    {
        Case("a", Plain);
        var settings = new RunnerSettings { BeforeEvaluate = _ => throw new UnreadableException() };

        Assert.Throws<UnreadableException>(() => Run(settings, "--fit", "Tone.ContrastStrength"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("results")]
    public void Out_inside_set_is_refused(string below)
    {
        string inside = Path.Combine(Set, below);

        Assert.Equal(2, Runner.Run([Set, "--out", inside, "--gpu", "off"], _output, _error));

        Assert.Contains("inside the set folder", _error.ToString());
        Assert.Empty(Directory.EnumerateFileSystemEntries(Set));
    }

    private const string ToneColumns = "CoarseDeltaE,BlockFactor,LumaShift,ContrastRatio,Q10,Q20,Q30,Q40,Q50,Q60,Q70,Q80,Q90";

    private static readonly string[] ToneNames = ToneColumns.Split(',');

    [GoldenFact]
    public void Tone_report_adds_columns_only_when_asked()
    {
        Case("a", Plain);

        Assert.Equal(0, Run());
        Assert.Equal(Header, File.ReadLines(Path.Combine(Out, "results.csv")).First());
        Assert.False(File.Exists(Path.Combine(Out, "tone.md")));

        Assert.Equal(0, Run("--tone-report"));
        Assert.Equal(Header + "," + ToneColumns, File.ReadLines(Path.Combine(Out, "results.csv")).First());
        var row = Assert.Single(Csv("results.csv"));
        Assert.Equal("1", row["BlockFactor"]); // the sample is under 300 px
        Assert.Equal(9, ToneNames.Skip(4).Count(n => row[n].Length > 0));
        Assert.True(File.Exists(Path.Combine(Out, "tone.md")));

        // A sweep reports tone too, at the last value swept.
        File.Delete(Path.Combine(Out, "tone.md"));
        Assert.Equal(0, Run("--sweep", "Tone.ContrastStrength=0:1:0.5", "--tone-report"));
        Assert.Equal(Header + "," + ToneColumns, File.ReadLines(Path.Combine(Out, "results.csv")).First());
        Assert.Contains("Tone.ContrastStrength=1", Text("tone.md"));
        Assert.Contains("| all | 1 |", Text("tone.md"));
    }

    [GoldenFact]
    public void Skipped_case_has_empty_tone_cells()
    {
        Case("a", Plain);
        File.Copy(Path.Combine(Set, "a.dng"), Path.Combine(Set, "unpaired.dng"));
        File.Copy(Path.Combine(Set, "a.xmp"), Path.Combine(Set, "unpaired.xmp"));

        Assert.Equal(0, Run("--tone-report"));

        var rows = Csv("results.csv");
        Assert.Equal(["Compared", "NoReference"], rows.Select(r => r["Status"]));
        Assert.All(ToneNames, n => Assert.NotEqual("", rows[0][n]));
        Assert.All(ToneNames, n => Assert.Equal("", rows[1][n]));
        Assert.Equal(13, ToneNames.Length);
    }

    [Fact]
    public void Tone_report_with_fit_is_a_usage_error()
    {
        Assert.Equal(2, Run("--fit", "Tone.ContrastStrength", "--tone-report"));

        Assert.Contains("error: --tone-report: only a plain run or a sweep can report tone", _error.ToString());
        Assert.False(Directory.Exists(Out));
    }

    [GoldenFact]
    public void Tone_report_groups_cases()
    {
        Case("a", Plain);
        Case("b", Plain);
        Case("c", Plain);
        Case("d", Plain);
        Sidecar("b", "crs:Contrast2012=\"10\"");
        Sidecar("c", "crs:LensProfileEnable=\"1\"");
        MakeHdr(Path.Combine(Set, "d.dng"));

        Assert.Equal(0, Run("--tone-report"));

        var lines = Text("tone.md").ReplaceLineEndings("\n").Split('\n');
        Assert.Contains("| Group | Files | MeanDeltaE | CoarseDeltaE | LumaShift | ContrastRatio | Q10 | Q20 | Q30 | Q40 | Q50 | Q60 "
            + "| Q70 | Q80 | Q90 |", lines);
        string[] groups =
            ["all", "tone sliders", "no tone sliders", "LensProfileEnable", "no LensProfileEnable", "Hdr", "not Hdr", "no HDREditMode"];
        int[] files = [4, 1, 3, 1, 3, 1, 3, 4];
        var table = lines.Where(l => l.StartsWith("| ", StringComparison.Ordinal) && !l.StartsWith("| Group ", StringComparison.Ordinal))
            .Select(l => l.Trim('|').Split('|').Select(c => c.Trim()).ToArray())
            .ToList();
        Assert.Equal(groups, table.Select(r => r[0]));
        Assert.Equal(files.Select(f => f.ToString(System.Globalization.CultureInfo.InvariantCulture)), table.Select(r => r[1]));
        Assert.All(table, r =>
        {
            Assert.Equal(15, r.Length);
            Assert.All(r.Skip(2), cell => Assert.NotEqual("", cell));
        });

        // The effective settings decide: with --set every case has a tone slider, and a group with no case has no row.
        Assert.Equal(0, Run("--tone-report", "--set", "Exposure2012=0.5"));
        string tone = Text("tone.md");
        Assert.Contains("| tone sliders | 4 |", tone);
        Assert.DoesNotContain("| no tone sliders |", tone);
    }

    [GoldenFact]
    public void Tone_report_has_hdr_edit_groups()
    {
        Case("a", Plain);
        Case("b", Plain);
        Sidecar("b", "crs:HDREditMode=\"1\"");

        Assert.Equal(0, Run("--tone-report"));

        string tone = Text("tone.md");
        Assert.Contains("| HDREditMode | 1 |", tone);
        Assert.Contains("| no HDREditMode | 1 |", tone);

        // The --set overrides are on top.
        Assert.Equal(0, Run("--tone-report", "--set", "HDREditMode=0"));
        tone = Text("tone.md");
        Assert.DoesNotContain("| HDREditMode |", tone);
        Assert.Contains("| no HDREditMode | 2 |", tone);
    }

    private string BaseFolder(params string[] lines)
    {
        string folder = Directory.CreateDirectory(Path.Combine(_root, "base")).FullName;
        if (lines.Length > 0) File.WriteAllLines(Path.Combine(folder, "results.csv"), lines);
        return folder;
    }

    [Fact]
    public void Compare_needs_results_csv()
    {
        // Not a DNG: preparing it would fail as a row, and the run would return 0.
        File.WriteAllText(Path.Combine(Set, "a.dng"), "not a dng");
        string empty = BaseFolder();

        Assert.Equal(2, Run("--compare", empty));

        Assert.Contains($"error: --compare: no results.csv in {empty}", _error.ToString());
        Assert.False(Directory.Exists(Out));
    }

    [Fact]
    public void Compare_needs_the_named_columns()
    {
        File.WriteAllText(Path.Combine(Set, "a.dng"), "not a dng");
        string folder = BaseFolder("Name,Status", "a,Compared");

        Assert.Equal(2, Run("--compare", folder));

        Assert.Contains("MeanDeltaE", _error.ToString());
        Assert.False(Directory.Exists(Out));
    }

    [GoldenFact]
    public void Compare_uses_files_compared_in_both()
    {
        ThreeCases();
        Sidecar("a", "crs:HDREditMode=\"1\"");
        // By column name, in another order; a quoted field with commas and quotes; z is not in the run.
        string folder = BaseFolder(
            "Reason,MeanDeltaE,Name,Status",
            "\"not applied: A, B \"\"c\"\"\",9,a,Compared",
            ",,b,Failed",
            ",9,c,Compared",
            ",9,z,Compared");

        Assert.Equal(0, Run("--compare", folder));

        string compare = Text("compare.md");
        Assert.Contains("Compared in both runs: 2 files (aggregated in this run)", compare);
        Assert.Contains("Compared in the base but not in this run: 1 files", compare);
        Assert.Contains("- z", compare);
        Assert.DoesNotContain("- b", compare); // not Compared in the base
        Assert.Contains("--compare", compare);
        Assert.Contains(Path.GetFullPath(folder), compare);
        Assert.Contains(Path.GetFullPath(Out), compare);
        Assert.Contains("| Group | Files | MeanBefore | MeanAfter | MeanChange | MedianChange | Worse | Better | Unchanged "
            + "| WorstName | WorstChange | BestName | BestChange | OutsideChanged | Pass |", compare);
        Assert.Contains("| all | 2 | 9 |", compare);
        Assert.Contains("| HDREditMode | 1 |", compare);
        Assert.Contains("| no HDREditMode | 1 |", compare);
        Assert.Contains("| no tone sliders | 2 |", compare);
        Assert.DoesNotContain("| tone sliders |", compare);
        Assert.EndsWith("| pass |", compare.ReplaceLineEndings("\n").Split('\n').Single(l => l.StartsWith("| all |", StringComparison.Ordinal)));
    }

    [GoldenFact]
    public void Compare_leaves_out_files_the_run_does_not_aggregate()
    {
        Case("a", Plain);
        Case("x", Plain);
        Sidecar("a", "crs:Contrast2012=\"10\"");
        File.WriteAllText(Path.Combine(Set, "x.xmp"), """
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:ProcessVersion="15.4">
               <crs:RemoveAreas><rdf:Seq><rdf:li><rdf:Description crs:What="Correction"/></rdf:li></rdf:Seq></crs:RemoveAreas>
              </rdf:Description>
             </rdf:RDF>
            </x:xmpmeta>
            """);
        File.WriteAllText(Path.Combine(Set, "f.dng"), "not a dng");
        File.Copy(Path.Combine(Set, "a.jpg"), Path.Combine(Set, "f.jpg"));
        // Were x counted, it would be a changed file outside the tone sliders.
        string folder = BaseFolder("Name,Status,MeanDeltaE", "a,Compared,9", "x,Compared,9", "f,Compared,9");

        Assert.Equal(0, Run("--compare", folder));

        Assert.Equal("Compared", Csv("results.csv").Single(r => r["Name"] == "x")["Status"]);
        string compare = Text("compare.md").ReplaceLineEndings("\n");
        Assert.Contains("Compared in both runs: 1 files (aggregated in this run)\n", compare);
        // f failed in this run; x is compared, though not aggregated.
        Assert.Contains("Compared in the base but not in this run: 1 files\n\n- f\n", compare);
        string tone = compare.Split('\n').Single(l => l.StartsWith("| tone sliders |", StringComparison.Ordinal));
        Assert.EndsWith("| 0 | pass |", tone); // OutsideChanged, Pass
        Assert.DoesNotContain("## Changed outside the group", compare);
    }

    // The base may be --out itself: it is read before this run replaces it.
    [GoldenFact]
    public void Compare_reads_the_base_before_overwriting_it()
    {
        Case("a", Plain);
        Assert.Equal(0, Run());
        Assert.False(File.Exists(Path.Combine(Out, "compare.md")));

        Assert.Equal(0, Run("--set", "Exposure2012=1", "--compare", Out));

        string all = Text("compare.md").ReplaceLineEndings("\n").Split('\n')
            .Single(l => l.StartsWith("| all |", StringComparison.Ordinal));
        Assert.Contains("| 1 | 0 | 0 | a |", all); // Worse, Better, Unchanged
        Assert.EndsWith("| fail |", all);
    }

    [Theory]
    [InlineData("--sweep", "Tone.ContrastStrength=0:1:0.5")]
    [InlineData("--fit", "Tone.ContrastStrength")]
    public void Compare_is_refused_with_sweep_or_fit(string option, string value)
    {
        Assert.Equal(2, Run("--compare", BaseFolder("Name,Status,MeanDeltaE"), option, value));

        Assert.Contains("error: --compare: only a plain run can be compared", _error.ToString());
        Assert.False(Directory.Exists(Out));
    }

    [Fact]
    public void Memory_budget_option_reaches_the_runner()
    {
        var lowered = new RunnerSettings { MemoryBudgetBytes = 100 };
        var sixteen = RunnerOptions.Parse(["set", "--out", "o", "--memory-budget", "16"]);
        Assert.Equal(16, sixteen.MemoryBudgetGb);
        Assert.Equal(16L << 30, Runner.Limits(sixteen, lowered).MemoryBudgetBytes);

        var none = RunnerOptions.Parse(["set", "--out", "o"]);
        Assert.Null(none.MemoryBudgetGb);
        Assert.Equal(100, Runner.Limits(none, lowered).MemoryBudgetBytes);
        Assert.Equal(8L << 30, Runner.Limits(none, new RunnerSettings()).MemoryBudgetBytes);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("NaN")]
    [InlineData("lots")]
    public void Memory_budget_must_be_a_positive_number(string value)
    {
        Assert.Equal(2, Run("--memory-budget", value));

        Assert.Contains("error: --memory-budget", _error.ToString());
        Assert.False(Directory.Exists(Out));
    }

    [GoldenFact]
    public void Memory_budget_applies_to_a_fit_and_is_named_when_exceeded()
    {
        Case("a", Plain);

        Assert.Equal(2, Run("--fit", "Tone.ContrastStrength", "--memory-budget", "0.0000001"));
        Assert.Contains("--memory-budget", _error.ToString().Split('\n')[0]);

        Assert.Equal(0, Run(new RunnerSettings { MemoryBudgetBytes = 100 },
            "--fit", "Tone.ContrastStrength", "--iterations", "1", "--memory-budget", "1"));
    }
}
