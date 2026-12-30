using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Post;

namespace Mige.Tests.Develop.Detail;

/// <summary><see cref="GuidedFilter"/> against <see cref="ReferenceGuidedFilter"/>, bit for bit.</summary>
[Collection(TimingCollection.Name)] // One test takes the thread pool's threads, so nothing may run beside it.
public sealed class GuidedFilterBitTests
{
    private static readonly int[] Radii = [1, 2, 3, 7, 8, 30, 64, 100, 257, 600];

    // Widths around the vector sizes and the powers of two, with the strip width the filter picks on this machine; and
    // images narrower, lower or smaller than the radius.
    [Theory]
    [InlineData(1, 1), InlineData(1, 9), InlineData(9, 1), InlineData(2, 5), InlineData(3, 3), InlineData(4, 7)]
    [InlineData(7, 8), InlineData(8, 7), InlineData(9, 9), InlineData(15, 4), InlineData(16, 33), InlineData(17, 5)]
    [InlineData(63, 20), InlineData(64, 20), InlineData(65, 20), InlineData(127, 70), InlineData(129, 70)]
    [InlineData(255, 9), InlineData(257, 9), InlineData(511, 11), InlineData(512, 11), InlineData(513, 11)]
    [InlineData(1023, 10), InlineData(1025, 10), InlineData(1543, 40), InlineData(8300, 9), InlineData(40, 1300), InlineData(1301, 1250)]
    public void The_same_bits_for_every_size_and_radius(int width, int height)
    {
        foreach (var content in Enum.GetValues<Content>())
        {
            // The largest image takes one kind and three radii only, to keep the test short.
            bool large = width * height > 1_000_000;
            if (large && content != Content.Noise) continue;
            foreach (int radius in large ? [1, 64, 600] : Radii) AssertSame(content, width, height, radius, 0.004f);
        }
    }

    [Theory, InlineData(1e-9f), InlineData(0.01f), InlineData(1e6f)]
    public void The_same_bits_for_every_epsilon(float epsilon)
    {
        foreach (var content in Enum.GetValues<Content>()) AssertSame(content, 133, 41, 5, epsilon);
    }

    // The filter picks its strip from the number of threads, so here it is given: whole and partial strips, a last
    // strip narrower than a vector, and an image narrower than one strip, on every machine.
    [Theory, InlineData(64), InlineData(256), InlineData(512)]
    public void The_same_bits_for_every_strip_width(int strip)
    {
        foreach (var content in Enum.GetValues<Content>())
        foreach (int width in new[] { strip - 1, strip, strip + 3, 2 * strip, 2 * strip + 17 })
        foreach (int radius in new[] { 1, 9, 600 })
        {
            AssertSame(content, width, 24, radius, 0.004f, strip);
        }
    }

    // With the pool's threads taken, the calling thread does the work alone, or nearly: the pool adds threads slowly.
    [Fact]
    public void The_same_bits_with_few_threads()
    {
        using var release = new ManualResetEventSlim();
        int blockers = Environment.ProcessorCount;
        using var started = new CountdownEvent(blockers);
        for (int k = 0; k < blockers; k++)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                started.Signal();
                release.Wait();
            }, null);
        }

        try
        {
            Assert.True(started.Wait(TimeSpan.FromSeconds(60)), "the pool did not start the blocking work");
            foreach (var content in Enum.GetValues<Content>()) AssertSame(content, 1100, 90, 30, 0.004f);
        }
        finally
        {
            release.Set();
        }
    }

    // Lent planes hold what their last user left: nothing may be read before it is written.
    [Fact]
    public void The_same_bits_with_lent_planes_full_of_NaN()
    {
        const int width = 131, height = 37;
        using var scope = PlaneScratch.Enter();
        for (int run = 0; run < 3; run++)
        {
            float[][] planes = [PlaneScratch.Rent(width * height), PlaneScratch.Rent(width * height)];
            foreach (float[] plane in planes)
            {
                Array.Fill(plane, float.NaN);
                PlaneScratch.Return(plane);
            }

            AssertSame(Content.Noise, width, height, 4, 0.004f);
        }
    }

    public enum Content { Noise, Flat, Wide, NotFinite }

    private static void AssertSame(Content content, int width, int height, int radius, float epsilon, int? strip = null)
    {
        string what = $"{content}, {width} x {height}, radius {radius}, epsilon {epsilon}, strip {strip?.ToString() ?? "picked"}";
        var random = new Random(width * 10_000 + height);
        float[] guide = Plane(content, random, width * height);
        float[] first = Plane(content, random, width * height), second = Plane(content, random, width * height);
        float[] guideBefore = (float[])guide.Clone(), firstBefore = (float[])first.Clone();

        float[] expectedFirst = ReferenceGuidedFilter.Apply(guide, first, width, height, radius, epsilon);
        float[] expectedSecond = ReferenceGuidedFilter.Apply(guide, second, width, height, radius, epsilon);
        float[] expectedSelf = ReferenceGuidedFilter.Apply(guide, guide, width, height, radius, epsilon);

        AssertBits(expectedFirst, Apply(first), what);
        AssertBits(expectedSelf, Apply(guide), what + ", own guide");
        AssertBits(expectedSelf, Weighted(0), what + ", edge weight 0");
        AssertBits(ReferenceGuidedFilter.ApplyWeighted(guide, width, height, radius, epsilon, 0.6), Weighted(0.6),
            what + ", edge weight 0.6");
        AssertBits(firstBefore, first, what + ": the input changed");

        // Last, since the results replace the pair's inputs.
        if (strip is { } given) GuidedFilter.ApplyPairInPlace(guide, first, second, width, height, radius, epsilon, given);
        else GuidedFilter.ApplyPairInPlace(guide, first, second, width, height, radius, epsilon);
        AssertBits(expectedFirst, first, what + ", first of two");
        AssertBits(expectedSecond, second, what + ", second of two");
        AssertBits(guideBefore, guide, what + ": the guide changed");

        float[] Apply(float[] input) => strip is { } columns
            ? GuidedFilter.Apply(guide, input, width, height, radius, epsilon, columns)
            : GuidedFilter.Apply(guide, input, width, height, radius, epsilon);

        float[] Weighted(double edgeWeight) => strip is { } columns
            ? GuidedFilter.ApplyWeighted(guide, width, height, radius, epsilon, edgeWeight, columns)
            : GuidedFilter.ApplyWeighted(guide, width, height, radius, epsilon, edgeWeight);
    }

    // The same bits, so -0 is not 0; but any NaN will do for a NaN, as its payload depends on the order in which the
    // compiler puts the operands of an addition.
    private static void AssertBits(float[] expected, float[] actual, string what)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int n = 0; n < expected.Length; n++)
        {
            bool same = BitConverter.SingleToInt32Bits(expected[n]) == BitConverter.SingleToInt32Bits(actual[n])
                || (float.IsNaN(expected[n]) && float.IsNaN(actual[n]));
            if (!same) Assert.Fail($"{what}: {actual[n]:R} instead of {expected[n]:R} at {n}");
        }
    }

    private static float[] Plane(Content content, Random random, int length)
    {
        var plane = new float[length];
        switch (content)
        {
            case Content.Noise:
                for (int n = 0; n < length; n++) plane[n] = random.NextSingle();
                break;
            case Content.Flat:
                // One value, where rounding can take the variance below 0, with a step in the middle.
                float low = random.NextSingle(), high = random.NextSingle();
                for (int n = 0; n < length; n++) plane[n] = n < length / 2 ? low : high;
                break;
            case Content.Wide:
                float[] wide = [-0.25f, 1.5f, -0f, 0f, float.Epsilon, -3e-39f, 1e-20f, 40f, -1000f, 1e18f];
                for (int n = 0; n < length; n++) plane[n] = random.Next(4) == 0 ? wide[random.Next(wide.Length)] : random.NextSingle();
                break;
            case Content.NotFinite:
                // Rare, and in the last part only: a running sum never recovers from one, so the first values stay finite.
                float[] special = [float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.MaxValue];
                for (int n = 0; n < length; n++) plane[n] = random.NextSingle();
                for (int k = 0; k < 1 + length / 5000; k++) plane[random.Next(length * 2 / 3, length)] = special[random.Next(special.Length)];
                break;
        }

        return plane;
    }
}
