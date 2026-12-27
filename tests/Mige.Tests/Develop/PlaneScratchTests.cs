using System.Runtime.ExceptionServices;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Effects;
using Mige.Codecs.Dng.Develop.Local;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;
using Mige.Tests.Develop.Detail;
using Mige.Tests.Develop.Post;
using Xunit.Abstractions;

namespace Mige.Tests.Develop;

// In the timing collection, which runs alone: the allocation test counts the bytes of every thread.
[Collection(TimingCollection.Name)]
public sealed class PlaneScratchTests(ITestOutputHelper output)
{
    [Fact]
    public void Rent_gives_exact_lengths_and_reuses_returned_arrays()
    {
        using var scratch = PlaneScratch.Enter();
        float[] first = PlaneScratch.Rent(10);
        Assert.Equal(10, first.Length);
        PlaneScratch.Return(first);

        Assert.Same(first, PlaneScratch.Rent(10));
        float[] other = PlaneScratch.Rent(11);
        Assert.Equal(11, other.Length);
        Assert.NotSame(first, other);
    }

    [Fact]
    public void Rent_without_a_scope_allocates()
    {
        float[] first = PlaneScratch.Rent(10);
        PlaneScratch.Return(first);

        Assert.NotSame(first, PlaneScratch.Rent(10));
    }

    [Fact]
    public void Returning_twice_throws()
    {
        using var scratch = PlaneScratch.Enter();
        float[] array = PlaneScratch.Rent(10);
        PlaneScratch.Return(array);

        Assert.Throws<InvalidOperationException>(() => PlaneScratch.Return(array));
    }

    [Fact]
    public void A_scope_holds_at_most_two_idle_planes()
    {
        using var scratch = PlaneScratch.Enter();
        float[][] planes = [PlaneScratch.Rent(10), PlaneScratch.Rent(10), PlaneScratch.Rent(10)];
        foreach (float[] plane in planes) PlaneScratch.Return(plane);

        float[][] again = [PlaneScratch.Rent(10), PlaneScratch.Rent(10), PlaneScratch.Rent(10)];

        Assert.Same(planes[1], again[0]);
        Assert.Same(planes[0], again[1]);
        Assert.DoesNotContain(planes, p => ReferenceEquals(p, again[2])); // the third was dropped

        // Lent planes do not count: with both out, the scope has room for two again.
        PlaneScratch.Return(again[2]);
        Assert.Same(again[2], PlaneScratch.Rent(10));
    }

    [Fact]
    public void A_dropped_plane_returned_again_is_held_once()
    {
        using var scratch = PlaneScratch.Enter();
        float[][] planes = [PlaneScratch.Rent(10), PlaneScratch.Rent(10), PlaneScratch.Rent(10)];
        foreach (float[] plane in planes) PlaneScratch.Return(plane); // the third is dropped
        PlaneScratch.Rent(10);
        PlaneScratch.Rent(10);

        PlaneScratch.Return(planes[2]);

        Assert.Same(planes[2], PlaneScratch.Rent(10));
        Assert.NotSame(planes[2], PlaneScratch.Rent(10));
    }

    [Fact]
    public void The_limit_counts_planes_of_every_length()
    {
        using var scratch = PlaneScratch.Enter();
        float[][] planes = [PlaneScratch.Rent(10), PlaneScratch.Rent(11), PlaneScratch.Rent(12)];
        foreach (float[] plane in planes) PlaneScratch.Return(plane);

        Assert.NotSame(planes[2], PlaneScratch.Rent(12));
        Assert.Same(planes[1], PlaneScratch.Rent(11));
        Assert.Same(planes[0], PlaneScratch.Rent(10));
    }

    [Fact]
    public void Scopes_nest()
    {
        using var outer = PlaneScratch.Enter();
        float[] inInner;
        using (PlaneScratch.Enter())
        {
            inInner = PlaneScratch.Rent(10);
            PlaneScratch.Return(inInner);
            Assert.Same(inInner, PlaneScratch.Rent(10));
            PlaneScratch.Return(inInner);
        }

        Assert.NotSame(inInner, PlaneScratch.Rent(10));
        float[] inOuter = PlaneScratch.Rent(12);
        PlaneScratch.Return(inOuter);
        Assert.Same(inOuter, PlaneScratch.Rent(12));
    }

    // Runs the test body on a thread of its own, so that a scope a failed test leaves open ends with the thread.
    private static void OnOwnThread(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() => failure = Record.Exception(body));
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Throw(failure);
    }

    // Rents and returns an array: the same one each time while one open scope is current, a new one without a scope.
    private static float[] Lend()
    {
        float[] array = PlaneScratch.Rent(10);
        PlaneScratch.Return(array);
        return array;
    }

    [Fact]
    public void Disposing_in_order_restores_each_outer_scope() => OnOwnThread(() =>
    {
        var outer = PlaneScratch.Enter();
        float[] inOuter = Lend();
        var inner = PlaneScratch.Enter();
        Assert.NotSame(inOuter, Lend());

        inner.Dispose();
        Assert.Same(inOuter, Lend());

        outer.Dispose();
        Assert.NotSame(Lend(), Lend()); // no scope
    });

    [Fact]
    public void Disposing_out_of_order_throws_and_changes_nothing() => OnOwnThread(() =>
    {
        var outer = PlaneScratch.Enter();
        float[] inOuter = Lend();
        var inner = PlaneScratch.Enter();
        float[] inInner = Lend();

        Assert.Throws<InvalidOperationException>(outer.Dispose);
        Assert.Same(inInner, Lend());

        // In order, both still close.
        inner.Dispose();
        Assert.Same(inOuter, Lend());
        outer.Dispose();
        Assert.NotSame(Lend(), Lend());
    });

    [Fact]
    public void Disposing_on_another_thread_throws() => OnOwnThread(() =>
    {
        var scope = PlaneScratch.Enter();
        float[] array = Lend();

        OnOwnThread(() => Assert.Throws<InvalidOperationException>(scope.Dispose));

        Assert.Same(array, Lend());
        scope.Dispose();
    });

    [Fact]
    public void Disposing_twice_is_harmless() => OnOwnThread(() =>
    {
        var outer = PlaneScratch.Enter();
        float[] inOuter = Lend();
        var inner = PlaneScratch.Enter();
        inner.Dispose();

        inner.Dispose(); // the outer scope is current now
        Assert.Same(inOuter, Lend());

        outer.Dispose();
        outer.Dispose();
        inner.Dispose();
        Assert.NotSame(Lend(), Lend());
    });

    [Fact]
    public void A_rent_on_another_thread_allocates()
    {
        using var scratch = PlaneScratch.Enter();
        float[] array = PlaneScratch.Rent(10);
        PlaneScratch.Return(array);

        float[]? elsewhere = null;
        var thread = new Thread(() => elsewhere = PlaneScratch.Rent(10));
        thread.Start();
        thread.Join();

        Assert.NotSame(array, elsewhere);
        Assert.Same(array, PlaneScratch.Rent(10));
    }

    [Fact]
    public void Lent_planes_change_no_render()
    {
        IPostRenderStep[] steps = Steps();
        DecodedImage image = Image(480, 320);

        byte[] unscoped = Unscoped(steps, image).Pixels;
        byte[] scoped = DngDevelop.ApplyPostSteps(image, steps, _ => { }).Pixels;
        Assert.Equal(unscoped, scoped);

        // Twice in one scope: a lent array that leaked into a result would be overwritten by the second render.
        using var scratch = PlaneScratch.Enter();
        DecodedImage first = DngDevelop.ApplyPostSteps(image, steps, _ => { });
        DecodedImage second = DngDevelop.ApplyPostSteps(image, steps, _ => { });
        Assert.Equal(unscoped, first.Pixels);
        Assert.Equal(unscoped, second.Pixels);
    }

    [Fact]
    public void Lent_planes_allocate_less()
    {
        IPostRenderStep[] steps = Steps();
        DecodedImage image = Image(1200, 800);

        long Measure(Func<DecodedImage> render)
        {
            render(); // warm-up
            long before = GC.GetTotalAllocatedBytes(precise: true);
            render();
            return GC.GetTotalAllocatedBytes(precise: true) - before;
        }

        long unscoped = Measure(() => Unscoped(steps, image));
        long scoped = Measure(() => DngDevelop.ApplyPostSteps(image, steps, _ => { }));

        output.WriteLine($"unscoped {unscoped:N0} bytes, scoped {scoped:N0} bytes ({100.0 * scoped / unscoped:0.0}%)");
        Assert.True(scoped <= 0.7 * unscoped, $"scoped {scoped:N0} bytes is more than 70% of unscoped {unscoped:N0}");
    }

    private static DecodedImage Unscoped(IPostRenderStep[] steps, DecodedImage image)
    {
        foreach (var step in steps) image = step.Apply(image, _ => { });
        return image;
    }

    // Every step that lends planes, in PostStepOrder order, with each lending path taken: Dehaze removes haze
    // (a guided filter with a separate guide), Texture boosts above its floor, Sharpen masks edges.
    private static IPostRenderStep[] Steps()
    {
        var settings = TestImages.Settings("""
            crs:ColorNoiseReduction="50" crs:LuminanceSmoothing="50" crs:Dehaze="+50"
            crs:Clarity2012="+50" crs:Texture="+50" crs:Highlights2012="-50" crs:Shadows2012="+50"
            crs:Sharpness="60" crs:SharpenRadius="1.5" crs:SharpenEdgeMasking="30"
            crs:GrainAmount="50"
            """);
        var tuning = DevelopTuning.Defaults.With("Local.ToneBlend", 1);
        IPostRenderStep?[] steps =
        [
            ColorNoiseStep.TryCreate(settings, tuning, frameMaxSide: 6000, _ => { }),
            LuminanceNoiseStep.TryCreate(settings, tuning, []),
            DehazeStep.TryCreate(settings, tuning, []),
            LocalContrastStep.TryCreate(settings, tuning, []),
            LocalToneStep.TryCreate(settings, tuning),
            SharpenStep.TryCreate(settings, tuning, _ => { }),
            GrainStep.TryCreate(settings, tuning, "a.dng", []),
        ];
        Assert.All(steps, s => Assert.NotNull(s));
        return steps!;
    }

    // Colour noise over grey squares and a ramp, so that every filter has edges and chroma to work on.
    private static DecodedImage Image(int w, int h)
    {
        var random = new Random(5);
        var pixels = new byte[w * h * 3];
        for (int y = 0, i = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                double grey = ((x / 40 + y / 40) % 2 == 0 ? 70 : 170) + 40.0 * x / w;
                for (int c = 0; c < 3; c++, i++)
                {
                    pixels[i] = (byte)Math.Clamp(Math.Round(grey + random.Next(-25, 26)), 0, 255);
                }
            }
        }

        return new DecodedImage(w, h, pixels);
    }
}
