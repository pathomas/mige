using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Effects;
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

    private DecodedImage Decode(string crsAttributes, List<string>? notes = null)
    {
        string folder = Path.Combine(_dir, (_copies++).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, Sample + ".dng");
        File.Copy(GoldenData.SamplePath(Sample), path);
        File.WriteAllText(Path.ChangeExtension(path, ".xmp"), $"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {crsAttributes}/>
             </rdf:RDF>
            </x:xmpmeta>
            """);
        using var stream = File.OpenRead(path);
        var decoder = new DngImageDecoder(null, notes is null ? null : notes.Add, new(ApplyXmpDevelop: true, LookDirectories: []));
        return decoder.Decode(stream, new DecodeContext(path));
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
    public void Post_steps_follow_PostStepOrder()
    {
        var plan = Plan("""
            crs:PostCropVignetteAmount="-50" crs:Sharpness="40"
            crs:HasCrop="True" crs:CropTop="0.1" crs:CropLeft="0.1" crs:CropBottom="0.9" crs:CropRight="0.9"
            """);

        Assert.Equal([typeof(CropStep), typeof(SharpenStep), typeof(VignetteStep)],
            plan.PostSteps.Select(s => s.GetType()));
    }
}
