using Mige.Codecs.Common;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Core;
using Mige.DevelopFit;
using Mige.Tests.Support;

namespace Mige.Tests.DevelopFit;

/// <summary>The comparison of <see cref="SliderShapeExportTests"/>, on a kit whose "exports" Mige rendered itself.</summary>
public sealed class SliderShapeTests : IDisposable
{
    private const int Width = 240, Height = 160;

    private readonly string _root = Directory.CreateTempSubdirectory("mige-slider-shape-").FullName;

    public SliderShapeTests()
    {
        string source = Path.Combine(_root, "base", "shot.dng");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        File.WriteAllBytes(source, SyntheticDng.LinearRaw(Width, Height, Picture()));
        Assert.Equal(0, ExportKit.Run([source, "--out", Kit], TextWriter.Null, TextWriter.Null));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Kit => Path.Combine(_root, "kit");

    private static IEnumerable<ExportKitCase> Sliders => ExportKitCases.All.Where(c => c.Settings.Count > 0);

    // Hazy colour ramps with blocks and fine noise on them: something for every slider of the kit to change.
    private static ushort[] Picture()
    {
        var random = new Random(11);
        var samples = new ushort[Width * Height * 3];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                double block = (x / 20 + y / 20) % 2 == 0 ? 0.75 : 1.15;
                double[] rgb = [0.10 + 0.30 * x / Width, 0.12 + 0.22 * y / Height, 0.34 - 0.20 * x / Width];
                for (int c = 0; c < 3; c++)
                {
                    double v = rgb[c] * block * (0.9 + 0.2 * random.NextDouble());
                    samples[(y * Width + x) * 3 + c] = (ushort)Math.Clamp(v * 65535, 0, 65535);
                }
            }
        }

        return samples;
    }

    private string Dng(ExportKitCase item) => Path.Combine(Kit, $"shot-{item.Name}.dng");

    private static ExportKitCase Named(string name) => ExportKitCases.All.Single(c => c.Name == name);

    private static ExportKitCase Base => Named(ExportKitCases.BaseName);

    // Mige's own render of the case as its Camera Raw export; without the case's settings when asked, and with
    // other settings on top (a Camera Raw whose picture of the file is not Mige's).
    private void Export(ExportKitCase item, bool withSettings = true, params (string Name, string Value)[] also)
    {
        string dng = Dng(item);
        using var stream = File.OpenRead(dng);
        var overrides = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!withSettings) foreach (var (name, value) in item.Neutral) overrides[name] = value;
        foreach (var (name, value) in also) overrides[name] = value;
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, Overrides: overrides.Count > 0 ? overrides : null);
        var image = new DngImageDecoder(null, options: options).Decode(stream, new DecodeContext(dng));
        File.WriteAllBytes(Path.ChangeExtension(dng, ".jpg"), new JpegImageEncoder().Encode(image, new EncodeOptions(Quality: 100)));
    }

    [Fact]
    public void Exports_that_have_the_sliders_effect_pass()
    {
        foreach (var item in ExportKitCases.All) Export(item);

        var results = SliderShape.Check(Kit);

        Assert.Equal(Sliders.Select(c => $"shot-{c.Name}").Order(StringComparer.Ordinal), results.Select(r => r.Name));
        Assert.All(results, r => Assert.True(r.Passed, r.ToString()));
        Assert.All(results, r => Assert.True(r.With < r.Without, r.ToString()));
    }

    [Fact]
    public void Exports_without_the_sliders_effect_fail()
    {
        Export(Base);
        foreach (var item in Sliders) Export(item, withSettings: false);

        var results = SliderShape.Check(Kit);

        Assert.Equal(Sliders.Count(), results.Count);
        Assert.All(results, r =>
        {
            Assert.False(r.Passed, r.ToString());
            if (r.Measure == SliderShape.MeanDeltaE)
            {
                // A crop that is not turned has another size than the turned one.
                Assert.Contains("size", r.Problem);
                return;
            }

            Assert.Null(r.Problem);
            Assert.True(r.With > r.Without, r.ToString());
        });
    }

    // Camera Raw's grain is not Mige's: pixel by pixel, a render with grain is further from such an export than one
    // without. The file name seeds Mige's grain, so the same case under another name stands in for Camera Raw.
    [Fact]
    public void A_grain_export_with_another_pattern_passes()
    {
        var grain = ExportKitCases.All.Single(c => c.Name == "grain100");
        Export(Base);
        string other = Path.Combine(_root, "other", "another-name.dng");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.Copy(Dng(grain), other);
        File.Copy(Path.ChangeExtension(Dng(grain), ".xmp"), Path.ChangeExtension(other, ".xmp"));
        using (var stream = File.OpenRead(other))
        {
            var image = new DngImageDecoder(null, options: new DngDecodeOptions(ApplyXmpDevelop: true)).Decode(stream, new DecodeContext(other));
            File.WriteAllBytes(Path.ChangeExtension(Dng(grain), ".jpg"), new JpegImageEncoder().Encode(image, new EncodeOptions(Quality: 100)));
        }

        var result = Assert.Single(SliderShape.Check(Kit));

        Assert.Equal(SliderShape.FineDetail, result.Measure);
        Assert.True(result.Passed, result.ToString());
    }

    // Camera Raw's picture of a file is not Mige's before any slider moves, on a real file by more than a slider
    // adds. Brighter and more contrasty exports stand in for that: the change is measured, so the cases still pass.
    [Theory]
    [InlineData("vibrance+100", SliderShape.Change)]
    [InlineData("dehaze+50", SliderShape.Change)]
    [InlineData("texture+50", SliderShape.FineDetail)]
    [InlineData("sharpen-mask0", SliderShape.FineDetail)]
    public void Exports_of_a_different_base_picture_pass(string name, string measure)
    {
        (string, string)[] other = [("Exposure2012", "0.4"), ("Contrast2012", "30")];
        Export(Base, withSettings: true, other);
        Export(Named(name), withSettings: true, other);

        var result = Assert.Single(SliderShape.Check(Kit));

        Assert.Equal(measure, result.Measure);
        Assert.True(result.Passed, result.ToString());
    }

    [Fact]
    public void A_case_without_the_export_of_its_base_is_a_problem()
    {
        Export(Named("dehaze+50"));
        Export(Named("angle+5"));

        var results = SliderShape.Check(Kit);

        Assert.Equal(2, results.Count);
        var dehaze = results.Single(r => r.Case == "dehaze+50");
        Assert.False(dehaze.Passed);
        Assert.Contains("shot-base.jpg", dehaze.Problem);
        // A crop angle is compared as a picture and needs no base.
        Assert.True(results.Single(r => r.Case == "angle+5").Passed);
    }

    [Fact]
    public void The_base_and_a_case_without_its_export_are_left_out()
    {
        Export(ExportKitCases.All.Single(c => c.Name == "base"));
        Export(ExportKitCases.All.Single(c => c.Name == "dehaze+50"));
        File.Copy(Dng(ExportKitCases.All[0]), Path.Combine(Kit, "something-else.dng"));
        File.Copy(Path.Combine(Kit, "shot-base.jpg"), Path.Combine(Kit, "something-else.jpg"));

        Assert.Equal(["shot-dehaze+50"], SliderShape.Check(Kit).Select(r => r.Name));
    }

    [Fact]
    public void The_shape_command_prints_the_cases_at_each_value_of_a_sweep()
    {
        Export(Base);
        Export(Named("vibrance+50"));
        Export(Named("grain50"));
        var output = new StringWriter();

        int code = Runner.Run(["shape", Kit, "--only", "vibrance", "--sweep", "Color.VibranceStrength=1,1.4"], output, TextWriter.Null);

        Assert.Equal(0, code);
        string[] lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(4, lines.Length);
        Assert.Equal("Color.VibranceStrength = 1", lines[0]);
        Assert.StartsWith("shot-vibrance+50: change difference", lines[1]);
        Assert.Equal("Color.VibranceStrength = 1.4", lines[2]);
        // The export was rendered at the defaults, so the default strength is the nearer of the two.
        Assert.EndsWith("(closer)", lines[3]);
    }

    [Theory]
    [InlineData]
    [InlineData("--tune", "No.Such=1")]
    [InlineData("--sweep", "Color.VibranceStrength=")]
    [InlineData("--sweep", "Color.VibranceStrength=abc")]
    [InlineData("--more")]
    public void The_shape_command_refuses_bad_arguments(params string[] rest)
    {
        var error = new StringWriter();
        string[] args = rest.Length == 0 ? ["shape"] : ["shape", Kit, .. rest];

        Assert.Equal(2, Runner.Run(args, TextWriter.Null, error));
        Assert.Contains("usage: DevelopFit shape", error.ToString());
    }

    [Fact]
    public void An_export_of_another_size_fails()
    {
        var angle = ExportKitCases.All.Single(c => c.Name == "angle+5");
        var grain = ExportKitCases.All.Single(c => c.Name == "grain50");
        Export(Base);
        Export(angle);
        Export(grain);
        // The uncropped frame for the angle, and the crop for the grain.
        File.Move(Path.ChangeExtension(Dng(angle), ".jpg"), Path.Combine(_root, "crop.jpg"));
        File.Move(Path.ChangeExtension(Dng(grain), ".jpg"), Path.ChangeExtension(Dng(angle), ".jpg"));
        File.Move(Path.Combine(_root, "crop.jpg"), Path.ChangeExtension(Dng(grain), ".jpg"));

        var results = SliderShape.Check(Kit);

        Assert.Equal(2, results.Count);
        Assert.All(results, r =>
        {
            Assert.False(r.Passed);
            Assert.Contains("size", r.Problem);
        });
    }

    [Fact]
    public void An_angle_export_two_pixels_off_is_compared()
    {
        var angle = ExportKitCases.All.Single(c => c.Name == "angle-10");
        Export(angle);
        string jpeg = Path.ChangeExtension(Dng(angle), ".jpg");
        var image = new CommonImageDecoder().Decode(new MemoryStream(File.ReadAllBytes(jpeg)));
        int width = image.Width - 2, height = image.Height - 2;
        var pixels = new byte[width * height * 3];
        for (int y = 0; y < height; y++) image.Pixels.AsSpan(y * image.Width * 3, width * 3).CopyTo(pixels.AsSpan(y * width * 3));
        File.WriteAllBytes(jpeg, new JpegImageEncoder().Encode(new DecodedImage(width, height, pixels), new EncodeOptions(Quality: 100)));

        var result = Assert.Single(SliderShape.Check(Kit));
        Assert.True(result.Passed, result.ToString());
    }

    [Fact]
    public void Settings_that_are_no_longer_the_cases_are_a_problem()
    {
        var item = ExportKitCases.All.Single(c => c.Name == "vibrance+50");
        Export(Base);
        Export(item);
        File.WriteAllBytes(Path.ChangeExtension(Dng(item), ".xmp"), ExportKitCases.Packet(ExportKitCases.All.Single(c => c.Name == "vibrance+100")));

        var result = Assert.Single(SliderShape.Check(Kit));
        Assert.False(result.Passed);
        Assert.Contains("Vibrance", result.Problem);
    }
}
