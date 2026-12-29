using Mige.Codecs.Dng.Develop.Detail;

namespace Mige.Tests.Develop.Detail;

public class GuidedFilterTests
{
    // 150 wide: the vertical pass runs in several strips (of at least 64 columns), the last one partial.
    [Theory, InlineData(37, 23), InlineData(150, 23)]
    public void Matches_the_naive_definition(int w, int h)
    {
        const int r = 3;
        const float eps = 0.01f;
        var random = new Random(6);
        float[] guide = Noise(random, w * h), input = Noise(random, w * h);

        double[] i = ToDouble(guide), p = ToDouble(input);
        double[] meanI = Box(i, w, h, r), meanP = Box(p, w, h, r);
        double[] corrI = Box(i.Select(v => v * v).ToArray(), w, h, r);
        double[] corrIp = Box(i.Zip(p, (x, y) => x * y).ToArray(), w, h, r);
        double[] a = Enumerable.Range(0, w * h)
            .Select(n => (corrIp[n] - meanI[n] * meanP[n]) / (corrI[n] - meanI[n] * meanI[n] + eps)).ToArray();
        double[] b = Enumerable.Range(0, w * h).Select(n => meanP[n] - a[n] * meanI[n]).ToArray();
        double[] meanA = Box(a, w, h, r), meanB = Box(b, w, h, r);

        float[] q = GuidedFilter.Apply(guide, input, w, h, r, eps);

        for (int n = 0; n < w * h; n++)
        {
            Assert.Equal(meanA[n] * i[n] + meanB[n], q[n], 1e-4);
        }
    }

    [Theory, InlineData(0), InlineData(3), InlineData(100)]
    public void ApplyPairInPlace_equals_two_Apply_calls(int radius)
    {
        const int w = 150, h = 23;
        const float eps = 0.01f;
        var random = new Random(7);
        float[] guide = Noise(random, w * h), first = Noise(random, w * h), second = Noise(random, w * h);
        float[] before = (float[])guide.Clone();
        float[] expectedFirst = GuidedFilter.Apply(guide, first, w, h, radius, eps);
        float[] expectedSecond = GuidedFilter.Apply(guide, second, w, h, radius, eps);

        GuidedFilter.ApplyPairInPlace(guide, first, second, w, h, radius, eps);

        Assert.Equal(expectedFirst, first);
        Assert.Equal(expectedSecond, second);
        Assert.Equal(before, guide);
    }

    // The self-guided path (guide and input the same memory) drops two box filters; it must give the bits
    // the general path gives with a copy of the input as guide.
    [Theory, InlineData(37, 23, 3), InlineData(150, 23, 5), InlineData(150, 23, 100), InlineData(1, 1, 2)]
    public void Self_guided_path_matches_the_general_path_to_the_bit(int w, int h, int radius)
    {
        const float eps = 0.004f;
        float[] input = Noise(new Random(8), w * h);
        float[] before = (float[])input.Clone();

        float[] general = GuidedFilter.Apply((float[])input.Clone(), input, w, h, radius, eps);
        float[] self = GuidedFilter.Apply(input, input, w, h, radius, eps);

        Assert.Equal(general.Select(BitConverter.SingleToInt32Bits), self.Select(BitConverter.SingleToInt32Bits));
        Assert.Equal(before, input);
    }

    [Fact]
    public void Constant_input_is_returned()
    {
        const int w = 31, h = 17;
        float[] input = Enumerable.Repeat(0.3f, w * h).ToArray();

        float[] q = GuidedFilter.Apply(Noise(new Random(1), w * h), input, w, h, 4, 0.01f);

        Assert.All(q, v => Assert.Equal(0.3, v, 1e-6));
    }

    [Fact]
    public void Large_epsilon_tends_to_the_box_mean()
    {
        // a -> 0 and b -> box(p), so q = box(b) is the box mean taken twice.
        const int w = 29, h = 19, r = 3;
        var random = new Random(2);
        float[] guide = Noise(random, w * h), input = Noise(random, w * h);
        double[] expected = Box(Box(ToDouble(input), w, h, r), w, h, r);

        float[] q = GuidedFilter.Apply(guide, input, w, h, r, 1e6f);

        for (int n = 0; n < w * h; n++) Assert.Equal(expected[n], q[n], 1e-4);
    }

    [Fact]
    public void Self_guided_edge_is_kept_with_small_epsilon()
    {
        const int w = 40, h = 10;
        float[] step = Enumerable.Range(0, w * h).Select(n => n % w >= 20 ? 1f : 0f).ToArray();

        float[] q = GuidedFilter.Apply(step, step, w, h, 4, 1e-6f);

        for (int n = 0; n < w * h; n++) Assert.Equal(step[n], q[n], 0.01);
    }

    [Theory, InlineData(1, 1), InlineData(2, 5), InlineData(10, 10)]
    public void Small_images_and_huge_radii_are_fine(int w, int h)
    {
        var random = new Random(3);
        float[] guide = Noise(random, w * h), input = Noise(random, w * h);

        foreach (int radius in new[] { 100, int.MaxValue })
        {
            float[] q = GuidedFilter.Apply(guide, input, w, h, radius, 0.01f);

            Assert.Equal(w * h, q.Length);
            Assert.All(q, v => Assert.True(float.IsFinite(v)));
        }
    }

    [Fact]
    public void Radius_zero_is_a_copy()
    {
        float[] input = Noise(new Random(4), 12);

        float[] q = GuidedFilter.Apply(input, input, 4, 3, 0, 0.01f);

        Assert.Equal(input, q);
        Assert.NotSame(input, q);
    }

    [Fact]
    public void Bad_arguments_throw()
    {
        float[] four = new float[4], three = new float[3];

        Assert.Throws<ArgumentException>(() => GuidedFilter.Apply(three, four, 2, 2, 1, 0.01f));
        Assert.Throws<ArgumentException>(() => GuidedFilter.Apply(four, three, 2, 2, 1, 0.01f));
        Assert.Throws<ArgumentOutOfRangeException>(() => GuidedFilter.Apply(four, four, 2, 2, -1, 0.01f));
        foreach (float eps in new[] { 0f, -1f, float.NaN, float.PositiveInfinity })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => GuidedFilter.Apply(four, four, 2, 2, 1, eps));
        }

        foreach (double weight in new[] { -0.1, double.NaN, double.PositiveInfinity })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => GuidedFilter.ApplyWeighted(four, 2, 2, 1, 0.01f, weight));
        }
    }

    // In place, a shared array would be overwritten while it is still needed.
    [Theory, InlineData(0), InlineData(1)]
    public void ApplyPairInPlace_refuses_arrays_that_are_the_same(int radius)
    {
        float[] x = [1, 2, 3, 4], y = [5, 6, 7, 8];

        Assert.Throws<ArgumentException>(() => GuidedFilter.ApplyPairInPlace(x, x, y, 2, 2, radius, 0.01f));
        Assert.Throws<ArgumentException>(() => GuidedFilter.ApplyPairInPlace(x, y, x, 2, 2, radius, 0.01f));
        Assert.Throws<ArgumentException>(() => GuidedFilter.ApplyPairInPlace(x, y, y, 2, 2, radius, 0.01f));
        Assert.Equal([1, 2, 3, 4], x);
        Assert.Equal([5, 6, 7, 8], y);
    }

    private static float[] Noise(Random random, int length) =>
        Enumerable.Range(0, length).Select(_ => random.NextSingle()).ToArray();

    private static double[] ToDouble(float[] values) => values.Select(v => (double)v).ToArray();

    // The definition: the mean over the square window clipped to the image.
    private static double[] Box(double[] source, int w, int h, int r)
    {
        var result = new double[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                double sum = 0;
                int count = 0;
                for (int v = Math.Max(0, y - r); v <= Math.Min(h - 1, y + r); v++)
                {
                    for (int u = Math.Max(0, x - r); u <= Math.Min(w - 1, x + r); u++)
                    {
                        sum += source[v * w + u];
                        count++;
                    }
                }

                result[y * w + x] = sum / count;
            }
        }

        return result;
    }
}
