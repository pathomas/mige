using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Effects;
using Mige.Codecs.Dng.Develop.Local;

namespace Mige.Tests.Develop.Post;

/// <summary>What every post-render step holds to.</summary>
public sealed class PostStepContractTests
{
    // Every step under an active setting; a new step is added here.
    private static readonly Dictionary<string, Func<IPostRenderStep?>> Factories = new()
    {
        ["vignette, highlight priority"] = () => Vignette(1),
        ["vignette, colour priority"] = () => Vignette(2),
        ["vignette, paint overlay"] = () => Vignette(3),
        ["grain"] = () => GrainStep.TryCreate(TestImages.Settings("""crs:GrainAmount="60" """), DevelopTuning.Defaults,
            "a.dng", []),
        ["luminance noise reduction"] = () => LuminanceNoiseStep.TryCreate(TestImages.Settings("""
            crs:LuminanceSmoothing="60"
            """), DevelopTuning.Defaults, []),
        ["dehaze"] = () => Dehaze(70),
        ["dehaze, negative"] = () => Dehaze(-70),
        ["clarity and texture"] = () => LocalContrastStep.TryCreate(TestImages.Settings("""
            crs:Clarity2012="+80" crs:Texture="+60"
            """), DevelopTuning.Defaults, []),
        ["local highlights and shadows"] = () => LocalToneStep.TryCreate(TestImages.Settings("""
            crs:Shadows2012="+80" crs:Highlights2012="-60"
            """), DevelopTuning.Defaults.With("Local.ToneBlend", 1)),
        ["colour grading"] = () => ColorGradeStep.TryCreate(TestImages.Settings("""
            crs:SplitToningShadowHue="240" crs:SplitToningShadowSaturation="80" crs:ColorGradeGlobalLum="+20"
            """), DevelopTuning.Defaults, []),
    };

    public static TheoryData<string> Steps => new(Factories.Keys);

    private static DehazeStep? Dehaze(int amount) =>
        DehazeStep.TryCreate(TestImages.Settings($"""crs:Dehaze="{amount}" """), DevelopTuning.Defaults, []);

    private static VignetteStep? Vignette(int style) => VignetteStep.TryCreate(TestImages.Settings($"""
        crs:PostCropVignetteAmount="-60" crs:PostCropVignetteStyle="{style}" crs:PostCropVignetteMidpoint="0"
        crs:PostCropVignetteRoundness="-30" crs:PostCropVignetteHighlightContrast="50"
        """), DevelopTuning.Defaults, []);

    [Theory]
    [MemberData(nameof(Steps))]
    public void Steps_do_not_mutate_input(string name)
    {
        var step = Factories[name]();
        Assert.NotNull(step);
        var image = TestImages.Noise(64, 48, 128, 60, seed: 1);
        byte[] before = [.. image.Pixels];

        var output = step.Apply(image, _ => { });

        Assert.Equal(before, image.Pixels);
        Assert.NotEqual(before, output.Pixels);
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public void Tiny_images_pass_through_every_step(string name)
    {
        var step = Factories[name]();
        Assert.NotNull(step);
        // A NaN in a step's float planes becomes 0 in the bytes, so the values are checked, not only the size.
        // Every step but the vignette and grain is uniform on a solid image, whatever its size, so a tiny image
        // must give what a larger one gives at its centre.
        bool uniform = !name.StartsWith("vignette", StringComparison.Ordinal) && name != "grain";
        var reference = step.Apply(TestImages.Solid(32, 32, 200, 100, 50), _ => { });
        int centre = (16 * 32 + 16) * 3;
        // A NaN at every size would make the reference 0 too; no step takes 200, 100, 50 to black.
        Assert.True(reference.Pixels[centre] > 0 || reference.Pixels[centre + 1] > 0 || reference.Pixels[centre + 2] > 0,
            $"{name}: a 32x32 solid image gives black");
        foreach (var (w, h) in new[] { (1, 1), (2, 3), (8, 1) })
        {
            var output = step.Apply(TestImages.Solid(w, h, 200, 100, 50), _ => { });

            Assert.Equal((w, h), (output.Width, output.Height));
            output.Validate();
            if (step is LocalToneStep local)
            {
                // One step's float output, before the bytes hide a NaN as 0.
                Assert.DoesNotContain(local.LumaChange(TestImages.Solid(w, h, 200, 100, 50)), v => double.IsNaN(v));
            }

            for (int i = 0; i < output.Pixels.Length; i++)
            {
                int c = i % 3;
                int value = output.Pixels[i];
                if (uniform)
                {
                    int expected = reference.Pixels[centre + c];
                    Assert.True(Math.Abs(value - expected) <= 2, $"{w}x{h} byte {i}: {value}, a solid image gives {expected}");
                }
                else
                {
                    // Vignette and grain darken or vary, but nowhere near to 0 from 200, 100, 50.
                    int input = c == 0 ? 200 : c == 1 ? 100 : 50;
                    Assert.True(value >= input / 4, $"{w}x{h} byte {i}: {value} from {input}");
                }
            }
        }
    }
}
