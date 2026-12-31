using System.Globalization;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.DevelopFit;
using Mige.Tests.Support;

namespace Mige.Tests.DevelopFit;

public sealed class ExportKitTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mige-export-kit-").FullName;
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Kit => Path.Combine(_root, "kit");

    private string Base(string name = "shot", bool bigTiff = false)
    {
        string folder = Path.Combine(_root, "base");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name + ".dng");
        var random = new Random(3);
        File.WriteAllBytes(path, SyntheticDng.LinearRaw(24, 16,
            [.. Enumerable.Range(0, 24 * 16 * 3).Select(_ => (ushort)random.Next(65536))], bigTiff: bigTiff));
        return path;
    }

    private int Run(params string[] args) => ExportKit.Run(args, _output, _error);

    [Fact]
    public void Writes_a_copy_and_a_sidecar_per_case_and_the_steps()
    {
        string source = Base();
        byte[] before = File.ReadAllBytes(source);

        Assert.Equal(0, Run(source, "--out", Kit));

        Assert.Equal("", _error.ToString());
        var expected = ExportKitCases.All.SelectMany(c => new[] { $"shot-{c.Name}.dng", $"shot-{c.Name}.xmp" }).Append("README.txt");
        Assert.Equal(expected.Order(StringComparer.Ordinal), Directory.GetFiles(Kit).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(before, File.ReadAllBytes(source));
        Assert.Equal(["shot.dng"], Directory.GetFiles(Path.GetDirectoryName(source)!).Select(Path.GetFileName));

        string steps = File.ReadAllText(Path.Combine(Kit, "README.txt"));
        Assert.Contains("MIGE_DEVELOP_EXPORTS", steps);
        Assert.Contains("sRGB", steps);
        Assert.Contains(Path.GetFullPath(Kit), _output.ToString());
    }

    [Fact]
    public void The_cases_are_those_of_the_design()
    {
        Assert.Equal(
        [
            "base", "vibrance+50", "vibrance+100", "sharpen-mask0", "sharpen-mask50", "sharpen-mask100",
            "grain25", "grain50", "grain100", "texture-50", "texture+50", "texture+100",
            "dehaze-50", "dehaze+25", "dehaze+50", "dehaze+100", "angle+5", "angle-10",
        ], ExportKitCases.All.Select(c => c.Name));

        Assert.Empty(ExportKitCases.All[0].Settings);
        Assert.All(ExportKitCases.All.Skip(1), c => Assert.NotEmpty(c.Settings));
        var sharpen = ExportKitCases.All.Single(c => c.Name == "sharpen-mask50").Settings;
        Assert.Equal(("100", "50"), (sharpen["Sharpness"], sharpen["SharpenEdgeMasking"]));
        var grain = ExportKitCases.All.Single(c => c.Name == "grain25").Settings;
        Assert.Equal(("25", "25", "50"), (grain["GrainAmount"], grain["GrainSize"], grain["GrainFrequency"]));
        var angle = ExportKitCases.All.Single(c => c.Name == "angle-10").Settings;
        Assert.Equal(("True", "0.25", "0.25", "0.75", "0.75", "-10"),
            (angle["HasCrop"], angle["CropTop"], angle["CropLeft"], angle["CropBottom"], angle["CropRight"], angle["CropAngle"]));
    }

    [Fact]
    public void Every_copy_holds_exactly_its_cases_settings_embedded_and_in_the_sidecar()
    {
        Assert.Equal(0, Run(Base(), "--out", Kit));

        foreach (var item in ExportKitCases.All)
        {
            string dng = Path.Combine(Kit, $"shot-{item.Name}.dng");
            string sidecar = Path.ChangeExtension(dng, ".xmp");
            var negative = CaseRenderer.PrepareNegative(dng);
            Assert.Equal(File.ReadAllBytes(sidecar), negative.Xmp.ToArray());

            // The sidecar first, as the decoder reads it, then the copy alone.
            foreach (bool withSidecar in new[] { true, false })
            {
                if (!withSidecar) File.Delete(sidecar);
                var notes = new List<string>();
                var settings = XmpSidecar.ReadSettings(dng, negative.Xmp, notes.Add);

                Assert.Empty(notes);
                Assert.NotNull(settings.GetString("ProcessVersion"));
                Assert.Equal("True", settings.GetString("HasSettings"));
                Assert.Equal("As Shot", settings.GetString("WhiteBalance"));
                Assert.Null(settings.GetString("Temperature"));
                Assert.Null(settings.GetString("Tint"));
                Assert.False(settings.Structured.ContainsKey("Look"));
                Assert.All(item.Settings, p => Assert.Equal(p.Value, settings.GetString(p.Key)));

                foreach (string name in CameraRawDefaults.KnownSliders.Except(item.Settings.Keys).Except(["Temperature", "Tint"]))
                {
                    Assert.True(settings.TryGetDouble(name, out double value), name);
                    Assert.Equal(CameraRawDefaults.Defaults[name], value);
                    // Camera Raw's defaults of these two are real processing, which IsActive counts.
                    if (name is not ("Sharpness" or "ColorNoiseReduction"))
                    {
                        Assert.False(CameraRawDefaults.IsActive(settings, name), $"{item.Name}: {name} is active");
                    }
                }

                Assert.All(CameraRawDefaults.OtherChecks, name => Assert.False(CameraRawDefaults.IsActive(settings, name), name));

                var plan = DevelopRenderer.Plan(negative, settings, new DngDecodeOptions(ApplyXmpDevelop: true));
                Assert.Empty(plan.Unapplied);
                Assert.Empty(plan.Unrecognised);
            }
        }
    }

    [Fact]
    public void Numbers_are_written_with_the_invariant_culture()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            string packet = System.Text.Encoding.UTF8.GetString(ExportKitCases.Packet(ExportKitCases.All.Single(c => c.Name == "angle+5")));
            Assert.Contains("crs:CropTop=\"0.25\"", packet);
            Assert.DoesNotContain("0,", packet);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void An_existing_file_is_not_overwritten()
    {
        string source = Base();
        Directory.CreateDirectory(Kit);
        string taken = Path.Combine(Kit, "shot-grain50.xmp");
        File.WriteAllText(taken, "mine");
        string steps = Path.Combine(Kit, "README.txt");
        File.WriteAllText(steps, "my notes");

        Assert.Equal(1, Run(source, "--out", Kit));

        Assert.Equal("mine", File.ReadAllText(taken));
        Assert.Equal("my notes", File.ReadAllText(steps));
        Assert.False(File.Exists(Path.Combine(Kit, "shot-grain50.dng")));
        Assert.True(File.Exists(Path.Combine(Kit, "shot-grain100.dng")));
        Assert.Contains("shot-grain50", _error.ToString());
        Assert.Contains("not overwritten", _error.ToString());

        // A second run writes nothing and changes nothing.
        byte[] written = File.ReadAllBytes(Path.Combine(Kit, "shot-base.dng"));
        Assert.Equal(1, Run(source, "--out", Kit));
        Assert.Equal(written, File.ReadAllBytes(Path.Combine(Kit, "shot-base.dng")));
    }

    [Fact]
    public void Out_beside_a_base_is_refused_before_anything_is_written()
    {
        string first = Base("a");
        string second = Path.Combine(_root, "other", "b.dng");
        Directory.CreateDirectory(Path.GetDirectoryName(second)!);
        File.Copy(first, second);

        Assert.Equal(2, Run(first, second, "--out", Path.Combine(_root, "other") + Path.DirectorySeparatorChar));

        Assert.Contains("--out", _error.ToString());
        Assert.Contains(ExportKit.Usage, _error.ToString());
        Assert.Equal(["b.dng"], Directory.GetFiles(Path.Combine(_root, "other")).Select(Path.GetFileName));
        Assert.False(Directory.Exists(Kit));
    }

    [Fact]
    public void A_base_that_cannot_be_used_is_reported_and_the_next_is_done()
    {
        string big = Base("big", bigTiff: true);
        string missing = Path.Combine(_root, "base", "missing.dng");
        string good = Base("good");

        Assert.Equal(1, Run(big, missing, good, "--out", Kit));

        string errors = _error.ToString();
        Assert.Contains("big.dng", errors);
        Assert.Contains("BigTIFF", errors);
        Assert.Contains("missing.dng", errors);
        Assert.Empty(Directory.GetFiles(Kit, "big-*"));
        Assert.Equal(ExportKitCases.All.Count * 2, Directory.GetFiles(Kit, "good-*").Length);
    }

    [Theory]
    [InlineData]
    [InlineData("--out", "x")]
    [InlineData("a.dng")]
    [InlineData("a.dng", "--out")]
    [InlineData("a.dng", "--out", "x", "--nope")]
    public void A_wrong_command_line_is_a_usage_error(params string[] args)
    {
        Assert.Equal(2, Run(args));
        Assert.Contains(ExportKit.Usage, _error.ToString());
    }

    [Fact]
    public void The_runner_passes_export_kit_on()
    {
        string source = Base();
        Assert.Equal(0, Runner.Run(["export-kit", source, "--out", Kit], _output, _error));
        Assert.True(File.Exists(Path.Combine(Kit, "shot-base.dng")));
        Assert.Contains("export-kit", RunnerOptions.Usage);
    }
}
