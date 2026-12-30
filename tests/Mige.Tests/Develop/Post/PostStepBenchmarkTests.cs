using System.Diagnostics;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Effects;
using Mige.Codecs.Dng.Develop.Local;
using Mige.Core;
using Mige.Tests.Develop.Detail;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Develop.Post;

// A reference-set fact on a synthetic image, as DetailPerformanceTests: it runs where the set is (the machine
// the budget is stated for) and skips on CI, whose runners have no stable clock.
[Collection(TimingCollection.Name)]
public sealed class PostStepBenchmarkTests(ITestOutputHelper output)
{
    // Every M9 post step, active at ±50, in DevelopRenderer.PostStepOrder order.
    private static IPostRenderStep[] Steps()
    {
        var settings = TestImages.Settings("""
            crs:LuminanceSmoothing="50" crs:Dehaze="+50" crs:Clarity2012="+50" crs:Texture="+50"
            crs:Highlights2012="-50" crs:Shadows2012="+50"
            crs:SplitToningShadowHue="240" crs:SplitToningShadowSaturation="50"
            crs:SplitToningHighlightHue="60" crs:SplitToningHighlightSaturation="50"
            crs:ColorGradeMidtoneHue="120" crs:ColorGradeMidtoneSat="50" crs:ColorGradeGlobalLum="+50"
            crs:PostCropVignetteAmount="-50" crs:GrainAmount="50"
            """);
        var tuning = DevelopTuning.Defaults.With("Local.ToneBlend", 1).With("Local.ToneEdgeWeight", 1);
        IPostRenderStep?[] steps =
        [
            LuminanceNoiseStep.TryCreate(settings, tuning, []),
            DehazeStep.TryCreate(settings, tuning, []),
            LocalContrastStep.TryCreate(settings, tuning, []),
            LocalToneStep.TryCreate(settings, tuning),
            ColorGradeStep.TryCreate(settings, tuning, []),
            VignetteStep.TryCreate(settings, tuning, []),
            GrainStep.TryCreate(settings, tuning, "benchmark.dng", []),
        ];
        Assert.All(steps, s => Assert.NotNull(s));
        var order = DevelopRenderer.PostStepOrder.ToList();
        Assert.True(steps.Select(s => order.IndexOf(s!.GetType())).SequenceEqual(
            steps.Select(s => order.IndexOf(s!.GetType())).Order()), "not in PostStepOrder order");
        return steps!;
    }

    [ReferenceSetFact(canBeRequired: true), Trait("Category", "Slow")]
    public void All_M9_steps_on_24MP_under_4_s()
    {
        ReferenceSet.RequireRoot(); // a gate that asks for this test must not pass without running it
        IPostRenderStep[] steps = Steps();
        DecodedImage Run(DecodedImage image, double[]? times)
        {
            for (int k = 0; k < steps.Length; k++)
            {
                var watch = Stopwatch.StartNew();
                image = steps[k].Apply(image, _ => { });
                if (times is not null) times[k] = watch.Elapsed.TotalSeconds;
            }

            return image;
        }

        Run(TestImages.Noise(256, 256, 128, 30, seed: 1), null); // warm-up
        DecodedImage large = TestImages.Noise(6000, 4000, 128, 30, seed: 1);

        var totals = new double[3];
        var perStep = new double[3][];
        for (int i = 0; i < totals.Length; i++)
        {
            perStep[i] = new double[steps.Length];
            var watch = Stopwatch.StartNew();
            Run(large, perStep[i]);
            totals[i] = watch.Elapsed.TotalSeconds;
        }

        double median = totals.Order().ElementAt(1);
        for (int k = 0; k < steps.Length; k++)
        {
            output.WriteLine($"{steps[k].Name}: {string.Join(", ", perStep.Select(t => t[k].ToString("0.000")))} s");
        }

        string all = string.Join(", ", totals.Select(t => t.ToString("0.000")));
        output.WriteLine($"all M9 steps on 24 MP: {all} s, median {median:0.000} s");
        TimingCollection.AssertBudget(median < 4, $"{all} s");
    }
}
