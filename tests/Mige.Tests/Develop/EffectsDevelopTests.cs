using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Effects;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;
using Mige.Tests.Develop.Post;
using Mige.Tests.Support;

namespace Mige.Tests.Develop;

/// <summary>The M9 effects through the decoder, with a sidecar next to a copy of a golden sample.</summary>
public sealed class EffectsDevelopTests : IDisposable
{
    private const string Sample = "21_orientation_1";

    private readonly string _dir = Directory.CreateTempSubdirectory("mige-effects-").FullName;
    private int _copies;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private DecodedImage Decode(string crsAttributes, List<string>? notes = null) =>
        Decode(Decoder(notes), Copy(crsAttributes));

    private static DngImageDecoder Decoder(List<string>? notes = null, IRenderBackend? backend = null) =>
        new(backend, notes is null ? null : notes.Add, new(ApplyXmpDevelop: true, LookDirectories: []));

    private static DecodedImage Decode(DngImageDecoder decoder, string path)
    {
        using var stream = File.OpenRead(path);
        return decoder.Decode(stream, new DecodeContext(path));
    }

    // A copy of the sample, named as given, with a sidecar next to it.
    private string Copy(string crsAttributes, string name = Sample)
    {
        string folder = Path.Combine(_dir, (_copies++).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name + ".dng");
        File.Copy(GoldenData.SamplePath(Sample), path);
        File.WriteAllText(Path.ChangeExtension(path, ".xmp"), $"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {crsAttributes}/>
             </rdf:RDF>
            </x:xmpmeta>
            """);
        return path;
    }

    private static DevelopPlan Plan(string crsAttributes, IReadOnlyDictionary<string, string>? overrides = null)
    {
        using var file = File.OpenRead(GoldenData.SamplePath(Sample));
        using var stream = new DngStream(file, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
        var negative = DngRenderer.Prepare(stream, DngContainer.Parse(stream), DngImageDecoder.CreateCodecRegistry());
        var settings = TestImages.Settings(crsAttributes);
        if (overrides is not null) settings = settings.With(overrides);
        return DevelopRenderer.Plan(negative, settings, new(ApplyXmpDevelop: true, Overrides: overrides, LookDirectories: []));
    }

    [GoldenFact]
    public void Vignette_is_applied_and_not_reported()
    {
        const string vignette = """crs:PostCropVignetteAmount="-50" """;
        var notes = new List<string>();

        Assert.NotEqual(Decode("").Pixels, Decode(vignette, notes).Pixels);
        Assert.Empty(notes);
        Assert.Empty(Plan(vignette).Unapplied);
    }

    [GoldenFact]
    public void Vignette_override_is_not_reported()
    {
        var overrides = new Dictionary<string, string> { ["PostCropVignetteAmount"] = "-50" };

        var plan = Plan("", overrides);

        Assert.Empty(plan.Unapplied);
        Assert.IsType<VignetteStep>(Assert.Single(plan.PostSteps));
    }

    [GoldenFact]
    public void Unknown_style_keeps_the_amount_reported()
    {
        var plan = Plan("""crs:PostCropVignetteAmount="-50" crs:PostCropVignetteStyle="4" """);

        Assert.Equal(["PostCropVignetteAmount"], plan.Unapplied);
        Assert.Contains("post-crop vignette not applied: unknown style 4", plan.Notes);
        Assert.Empty(plan.PostSteps);
    }

    [GoldenFact]
    public void Vignette_centre_is_the_crop_centre()
    {
        const string crop = """crs:HasCrop="True" crs:CropTop="0.1" crs:CropLeft="0.4" crs:CropBottom="0.7" crs:CropRight="0.95" """;
        var plain = Decode(crop);
        // Paint overlay scales the gamma values, so the share taken from a pixel is the mask itself.
        var dark = Decode(crop + """ crs:PostCropVignetteAmount="-100" crs:PostCropVignetteStyle="3" """);

        // The share of the light taken from a patch at the middle of a side edge.
        double Taken(int x)
        {
            double before = 0, after = 0;
            for (int y = plain.Height / 2 - 4; y <= plain.Height / 2 + 4; y++)
            {
                for (int i = (y * plain.Width + x) * 3, end = i + 3; i < end; i++)
                {
                    before += plain.Pixels[i];
                    after += dark.Pixels[i];
                }
            }

            return 1 - after / before;
        }

        double left = Taken(0), right = Taken(plain.Width - 1);
        Assert.True(left > 0.3);
        Assert.InRange((left - right) * 255, -2, 2);
    }

    [GoldenFact]
    public void Vignette_modifier_overrides_are_applied_with_the_step()
    {
        var overrides = new Dictionary<string, string>
        {
            ["PostCropVignetteAmount"] = "-50",
            ["PostCropVignetteMidpoint"] = "30",
            ["PostCropVignetteFeather"] = "80",
            ["PostCropVignetteRoundness"] = "20",
            ["PostCropVignetteStyle"] = "2",
            ["PostCropVignetteHighlightContrast"] = "40",
        };

        Assert.Empty(Plan("", overrides).Unapplied);
    }

    [GoldenFact]
    public void Modifier_overrides_without_their_step_are_reported()
    {
        var overrides = new Dictionary<string, string> { ["PostCropVignetteStyle"] = "2", ["GrainSize"] = "60" };

        Assert.Equal(["GrainSize", "PostCropVignetteStyle"], Plan("", overrides).Unapplied);
    }

    [GoldenFact]
    public void Modifier_overrides_at_their_defaults_are_not_reported()
    {
        var overrides = new Dictionary<string, string>
        {
            ["PostCropVignetteStyle"] = "1",
            ["PostCropVignetteRoundness"] = "0",
            ["PostCropVignetteHighlightContrast"] = "0",
            ["GrainSize"] = "25",
            ["GrainFrequency"] = "50",
        };

        Assert.Empty(Plan("", overrides).Unapplied);
    }

    [GoldenFact]
    public void Grain_is_applied_and_not_reported()
    {
        var overrides = new Dictionary<string, string>
        {
            ["GrainAmount"] = "40", ["GrainSize"] = "60", ["GrainFrequency"] = "70",
        };

        var plan = Plan("", overrides);

        Assert.Empty(plan.Unapplied);
        Assert.IsType<GrainStep>(Assert.Single(plan.PostSteps));
    }

    private const string Grain = """crs:GrainAmount="40" """;

    [GoldenFact]
    public void Grain_is_identical_across_runs_and_backends()
    {
        var notes = new List<string>();
        string first = Copy(Grain, "first"), second = Copy(Grain, "second");

        var alone = Decode(Decoder(notes), first);

        Assert.Empty(notes);
        Assert.NotEqual(Decode("").Pixels, alone.Pixels);
        Assert.Equal(alone.Pixels, Decode(Decoder(), first).Pixels);

        // A batch: one decoder, two files.
        var batch = Decoder();
        var batchFirst = Decode(batch, first);
        var batchSecond = Decode(batch, second);
        Assert.Equal(alone.Pixels, batchFirst.Pixels);
        Assert.Equal(Decode(Decoder(), second).Pixels, batchSecond.Pixels);

        // The files differ in their names only.
        Assert.NotEqual(batchFirst.Pixels, batchSecond.Pixels);
    }

    [GpuTheory]
    [InlineData(Sample)]
    public void Grain_on_the_gpu_render_matches_the_cpu(string sample)
    {
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");
        string path = Copy(Grain, sample);
        var notes = new List<string>();

        var stats = ImageDiff.Compare(Decode(Decoder(notes, gpu), path), Decode(Decoder(), path));

        // No note, so the GPU render did not fall back to the CPU.
        Assert.Empty(notes);
        // 2 codes of parity and 1 of rounding.
        Assert.True(stats.Max <= 3, $"{sample}: GPU vs CPU max {stats.Max}, mean {stats.Mean:0.000}");
    }

    [GoldenFact]
    public void Post_steps_follow_PostStepOrder()
    {
        var plan = Plan("""
            crs:GrainAmount="30" crs:PostCropVignetteAmount="-50" crs:Sharpness="40"
            crs:HasCrop="True" crs:CropTop="0.1" crs:CropLeft="0.1" crs:CropBottom="0.9" crs:CropRight="0.9"
            """);

        Assert.Equal([typeof(CropStep), typeof(SharpenStep), typeof(VignetteStep), typeof(GrainStep)],
            plan.PostSteps.Select(s => s.GetType()));
    }
}
