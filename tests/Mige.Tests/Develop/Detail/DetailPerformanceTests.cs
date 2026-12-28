using System.Diagnostics;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Core;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Develop.Detail;

/// <summary>Timed tests run alone, after the parallel collections.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimingCollection
{
    public const string Name = "timing";

    /// <summary>
    /// Fails when a time budget is not met, in a Release build only: the budgets are for the code users run, and
    /// unoptimised code comes too close to them to pass every time. A Debug run still prints its times.
    /// </summary>
    public static void AssertBudget(bool met, string times)
    {
#if !DEBUG
        Assert.True(met, times);
#endif
    }
}

// A reference-set fact on a synthetic image: it runs where the set is (the machine the budget is stated
// for) and skips on CI, whose runners have no stable clock.
[Collection(TimingCollection.Name)]
public class DetailPerformanceTests(ITestOutputHelper output)
{
    [ReferenceSetFact(canBeRequired: true), Trait("Category", "Slow")]
    public void Both_steps_on_24_megapixels_take_under_one_and_a_half_seconds()
    {
        ReferenceSet.RequireRoot(); // a gate that asks for this test must not pass without running it
        var settings = DevelopSettings.Empty.With(new Dictionary<string, string>
        {
            ["Sharpness"] = "40", ["ColorNoiseReduction"] = "25",
        });
        var noise = ColorNoiseStep.TryCreate(settings, DevelopTuning.Defaults, 6000, Assert.Fail)!;
        var sharpen = SharpenStep.TryCreate(settings, DevelopTuning.Defaults, Assert.Fail)!;
        DecodedImage Run(DecodedImage image) => sharpen.Apply(noise.Apply(image, Assert.Fail), Assert.Fail);

        Run(Noise(256, 256)); // warm-up
        DecodedImage large = Noise(6000, 4000);

        // The best of three: one sample also times the garbage collector and whatever else the machine is
        // doing, which alone moves a Debug run by half a second.
        var seconds = new double[3];
        for (int i = 0; i < seconds.Length; i++)
        {
            var watch = Stopwatch.StartNew();
            Run(large);
            seconds[i] = watch.Elapsed.TotalSeconds;
        }

        string times = string.Join(", ", seconds.Select(t => t.ToString("0.000")));
        output.WriteLine($"both steps on 24 MP: {times} s");
        TimingCollection.AssertBudget(seconds.Min() < 1.5, $"{times} s");
    }

    private static DecodedImage Noise(int width, int height)
    {
        var pixels = new byte[width * height * 3];
        new Random(11).NextBytes(pixels);
        return new DecodedImage(width, height, pixels);
    }
}
