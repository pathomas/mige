using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using Mige.Codecs.Dng.Develop.Post;

namespace Mige.Codecs.Dng.Develop.Detail;

/// <summary>He et al.'s guided filter on float planes (row-major, width × height).</summary>
/// <remarks>
/// A box mean is a pass along the rows, then one down the columns. To read and write the planes less often, each pass
/// takes two planes at once, and the arithmetic between two box means is done row by row inside the passes: the
/// products i·p before the row means, the slope and the last step after the column means. Every intermediate value is
/// still rounded to float, and every sum adds in the same order, as if each step had a pass of its own; that keeps the
/// result the same to the bit (<c>ReferenceGuidedFilter</c> in the tests is that plain form).
/// </remarks>
public static class GuidedFilter
{
    // The most and the fewest columns handed to one worker of the vertical pass: see StripWidth.
    private const int MaxStrip = 512, MinStrip = 64;

    // For the methods that work on a row or a part of one: optimised from the first call. The runtime would otherwise
    // start them unoptimised, and a command that converts one photo would spend much of its filter in that code.
    private const MethodImplOptions Kernel = MethodImplOptions.AggressiveOptimization;

    /// <summary>
    /// <paramref name="input"/> smoothed while keeping the edges of <paramref name="guide"/>, in a new array. Windows
    /// are squares of side 2·<paramref name="radius"/>+1, clipped to the image; the cost does not depend on the
    /// radius. <paramref name="epsilon"/> is the regulariser (a luma variance); larger smooths more edges. With the
    /// same array as guide and input, two of the six box means are not needed.
    /// </summary>
    public static float[] Apply(float[] guide, float[] input, int width, int height, int radius, float epsilon) =>
        Apply(guide, input, width, height, radius, epsilon, StripWidth(width));

    // strip: the columns handed to one worker of the vertical pass, which the tests set. It changes no bit.
    internal static float[] Apply(float[] guide, float[] input, int width, int height, int radius, float epsilon, int strip)
    {
        Check(guide.Length, input.Length, width, height, radius, epsilon);
        if (radius == 0 || input.Length == 0) return (float[])input.Clone();
        radius = ClampRadius(radius, width, height);

        // a becomes the result, so it is not lent.
        var a = GC.AllocateUninitializedArray<float>(input.Length);
        var b = PlaneScratch.Rent(input.Length);
        var rows1 = PlaneScratch.Rent(input.Length);
        var rows2 = PlaneScratch.Rent(input.Length);
        if (ReferenceEquals(guide, input))
        {
            // mean_p is mean_I and corr_Ip is corr_I.
            RowMeansWithProduct(guide, guide, rows1, rows2, width, height, radius);
            ColumnMeans(rows1, rows2, width, height, radius, strip, (n, meanI, corrI) =>
                Slopes(meanI, corrI, meanI, corrI, epsilon, a.AsSpan(n, meanI.Length), b.AsSpan(n, meanI.Length)));
        }
        else
        {
            var meanI = PlaneScratch.Rent(input.Length);
            var corrI = PlaneScratch.Rent(input.Length);
            GuideMeans(guide, meanI, corrI, rows1, rows2, width, height, radius, strip);
            InputSlopes(guide, input, meanI, corrI, a, b, rows1, rows2, width, height, radius, epsilon, strip);
            PlaneScratch.Return(meanI);
            PlaneScratch.Return(corrI);
        }

        Join(guide, a, b, a, rows1, rows2, width, height, radius, strip);
        PlaneScratch.Return(b);
        PlaneScratch.Return(rows1);
        PlaneScratch.Return(rows2);
        return a;
    }

    /// <summary>
    /// <paramref name="plane"/> smoothed with itself as the guide, in a new array, with a regulariser per window:
    /// <paramref name="epsilon"/> divided by (the window's variance over the mean variance of all windows) to the power
    /// <paramref name="edgeWeight"/>. So a window on a strong edge is smoothed less and a flat one more. At 0 the result
    /// has the bits of <see cref="Apply(float[], float[], int, int, int, float)"/>.
    /// </summary>
    /// <remarks>
    /// A variant of the weighted guided filter of Li et al. (2015), not that filter. Theirs takes the variance of the
    /// 3 × 3 window around each pixel, here it is that of the filter's own window, which is there already; theirs is the
    /// mean of the ratios to every pixel's variance, here it is the ratio to the mean variance; theirs adds a small
    /// constant to the variances, here nothing is added (see <c>WeightedSlopes</c>); and theirs has no exponent.
    /// </remarks>
    internal static float[] ApplyWeighted(float[] plane, int width, int height, int radius, float epsilon, double edgeWeight) =>
        ApplyWeighted(plane, width, height, radius, epsilon, edgeWeight, StripWidth(width));

    // strip: as for Apply.
    internal static float[] ApplyWeighted(float[] plane, int width, int height, int radius, float epsilon,
        double edgeWeight, int strip)
    {
        Check(plane.Length, plane.Length, width, height, radius, epsilon);
        if (!(edgeWeight >= 0) || !double.IsFinite(edgeWeight))
        {
            throw new ArgumentOutOfRangeException(nameof(edgeWeight), edgeWeight, "must be 0 or more and finite");
        }

        if (edgeWeight == 0 || radius == 0 || plane.Length == 0)
        {
            return Apply(plane, plane, width, height, radius, epsilon, strip);
        }

        radius = ClampRadius(radius, width, height);

        // a becomes the result, so it is not lent. a and b hold mean_I and corr_I until the slopes take their place.
        var a = GC.AllocateUninitializedArray<float>(plane.Length);
        var b = PlaneScratch.Rent(plane.Length);
        var rows1 = PlaneScratch.Rent(plane.Length);
        var rows2 = PlaneScratch.Rent(plane.Length);
        GuideMeans(plane, a, b, rows1, rows2, width, height, radius, strip);
        double meanVariance = MeanVariance(a, b, width, height);
        Parallel.For(0, height, y =>
            WeightedSlopes(a.AsSpan(y * width, width), b.AsSpan(y * width, width), epsilon, meanVariance, edgeWeight));
        Join(plane, a, b, a, rows1, rows2, width, height, radius, strip);
        PlaneScratch.Return(b);
        PlaneScratch.Return(rows1);
        PlaneScratch.Return(rows2);
        return a;
    }

    /// <summary>
    /// The filter applied to two inputs with one guide, whose mean and variance are then computed once. To spare
    /// memory on large images each result takes the place of its input; the guide is only read. So the three must be
    /// different arrays.
    /// </summary>
    /// <exception cref="ArgumentException">Two of the three are the same array.</exception>
    internal static void ApplyPairInPlace(float[] guide, float[] first, float[] second, int width, int height,
        int radius, float epsilon) =>
        ApplyPairInPlace(guide, first, second, width, height, radius, epsilon, StripWidth(width));

    // strip: as for Apply.
    internal static void ApplyPairInPlace(float[] guide, float[] first, float[] second, int width, int height,
        int radius, float epsilon, int strip)
    {
        if (ReferenceEquals(guide, first) || ReferenceEquals(guide, second) || ReferenceEquals(first, second))
        {
            throw new ArgumentException("the guide and the two inputs must be different arrays");
        }

        Check(guide.Length, first.Length, width, height, radius, epsilon);
        Plane.CheckLength(second.Length, width, height, nameof(second));
        if (radius == 0 || first.Length == 0) return;
        radius = ClampRadius(radius, width, height);

        var meanI = PlaneScratch.Rent(guide.Length);
        var corrI = PlaneScratch.Rent(guide.Length);
        var a = PlaneScratch.Rent(guide.Length);
        var rows1 = PlaneScratch.Rent(guide.Length);
        var rows2 = PlaneScratch.Rent(guide.Length);
        GuideMeans(guide, meanI, corrI, rows1, rows2, width, height, radius, strip);
        foreach (float[] plane in (ReadOnlySpan<float[]>)[first, second])
        {
            // The input is not read after its row means, so b and then the result take its place.
            InputSlopes(guide, plane, meanI, corrI, a, plane, rows1, rows2, width, height, radius, epsilon, strip);
            Join(guide, a, plane, plane, rows1, rows2, width, height, radius, strip);
        }

        PlaneScratch.Return(meanI);
        PlaneScratch.Return(corrI);
        PlaneScratch.Return(a);
        PlaneScratch.Return(rows1);
        PlaneScratch.Return(rows2);
    }

    private static void Check(int guide, int input, int width, int height, int radius, float epsilon)
    {
        Plane.CheckLength(guide, width, height, nameof(guide));
        Plane.CheckLength(input, width, height, nameof(input));
        ArgumentOutOfRangeException.ThrowIfNegative(radius);
        if (!(epsilon > 0) || !float.IsFinite(epsilon))
        {
            throw new ArgumentOutOfRangeException(nameof(epsilon), epsilon, "must be positive and finite");
        }
    }

    // A wider window than the image covers nothing more, and this keeps x + radius from overflowing.
    private static int ClampRadius(int radius, int width, int height) => Math.Min(radius, Math.Max(width, height));

    // mean_I and corr_I: the box means of i and of i·i.
    private static void GuideMeans(float[] i, float[] meanI, float[] corrI, float[] rows1, float[] rows2,
        int width, int height, int radius, int strip)
    {
        RowMeansWithProduct(i, i, rows1, rows2, width, height, radius);
        ColumnMeans(rows1, rows2, width, height, radius, strip, (n, mean, corr) =>
        {
            mean.CopyTo(meanI.AsSpan(n));
            corr.CopyTo(corrI.AsSpan(n));
        });
    }

    // a and b of the input p. b may be p itself.
    private static void InputSlopes(float[] i, float[] p, float[] meanI, float[] corrI, float[] a, float[] b,
        float[] rows1, float[] rows2, int width, int height, int radius, float epsilon, int strip)
    {
        RowMeansWithProduct(i, p, rows1, rows2, width, height, radius);
        ColumnMeans(rows1, rows2, width, height, radius, strip, (n, meanP, corrIp) =>
        {
            int length = meanP.Length;
            Slopes(meanI.AsSpan(n, length), corrI.AsSpan(n, length), meanP, corrIp, epsilon,
                a.AsSpan(n, length), b.AsSpan(n, length));
        });
    }

    // The result: the box mean of a, times i, plus the box mean of b. It may take the place of a or of b.
    private static void Join(float[] i, float[] a, float[] b, float[] result, float[] rows1, float[] rows2,
        int width, int height, int radius, int strip)
    {
        Parallel.For(0, height, y =>
            RowMeans(a.AsSpan(y * width, width), b.AsSpan(y * width, width),
                rows1.AsSpan(y * width, width), rows2.AsSpan(y * width, width), radius));
        ColumnMeans(rows1, rows2, width, height, radius, strip, (n, meanA, meanB) =>
            MultiplyAdd(meanA, i.AsSpan(n, meanA.Length), meanB, result.AsSpan(n, meanA.Length)));
    }

    // a·i + b, rounded after the product and after the sum.
    [MethodImpl(Kernel)]
    private static void MultiplyAdd(ReadOnlySpan<float> a, ReadOnlySpan<float> i, ReadOnlySpan<float> b, Span<float> result)
    {
        int n = 0;
        for (; n <= result.Length - Vector<float>.Count; n += Vector<float>.Count)
        {
            (new Vector<float>(a[n..]) * new Vector<float>(i[n..]) + new Vector<float>(b[n..])).CopyTo(result[n..]);
        }

        for (; n < result.Length; n++) result[n] = a[n] * i[n] + b[n];
    }

    // The line p = a·i + b that fits each window best, in double.
    [MethodImpl(Kernel)]
    private static void Slopes(ReadOnlySpan<float> meanI, ReadOnlySpan<float> corrI, ReadOnlySpan<float> meanP,
        ReadOnlySpan<float> corrIp, float epsilon, Span<float> a, Span<float> b)
    {
        int n = 0;
        for (; n <= a.Length - Vector<float>.Count; n += Vector<float>.Count)
        {
            Vector.Widen(new Vector<float>(meanI[n..]), out var meanLow, out var meanHigh);
            Vector.Widen(new Vector<float>(corrI[n..]), out var corrLow, out var corrHigh);
            Vector.Widen(new Vector<float>(meanP[n..]), out var meanPLow, out var meanPHigh);
            Vector.Widen(new Vector<float>(corrIp[n..]), out var corrIpLow, out var corrIpHigh);
            var slopeLow = Slope(meanLow, corrLow, meanPLow, corrIpLow, epsilon);
            var slopeHigh = Slope(meanHigh, corrHigh, meanPHigh, corrIpHigh, epsilon);
            Vector.Narrow(slopeLow, slopeHigh).CopyTo(a[n..]);
            Vector.Narrow(meanPLow - slopeLow * meanLow, meanPHigh - slopeHigh * meanHigh).CopyTo(b[n..]);
        }

        for (; n < a.Length; n++)
        {
            double mean = meanI[n];
            double variance = Math.Max(0, corrI[n] - mean * mean); // rounding can take it below 0
            double slope = (corrIp[n] - mean * meanP[n]) / (variance + epsilon);
            a[n] = (float)slope;
            b[n] = (float)(meanP[n] - slope * mean);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector<double> Slope(Vector<double> meanI, Vector<double> corrI, Vector<double> meanP,
        Vector<double> corrIp, double epsilon)
    {
        var variance = Vector.Max(Vector<double>.Zero, corrI - meanI * meanI);
        return (corrIp - meanI * meanP) / (variance + new Vector<double>(epsilon));
    }

    // The mean over the image of the windows' variances. Summed per row, then over the rows in their order, so that the
    // number of threads changes no bit.
    private static double MeanVariance(float[] meanI, float[] corrI, int width, int height)
    {
        var rows = new double[height];
        Parallel.For(0, height, y =>
            rows[y] = VarianceSum(meanI.AsSpan(y * width, width), corrI.AsSpan(y * width, width)));
        double sum = 0;
        foreach (double row in rows) sum += row;
        return sum / meanI.Length;
    }

    [MethodImpl(Kernel)]
    private static double VarianceSum(ReadOnlySpan<float> meanI, ReadOnlySpan<float> corrI)
    {
        double sum = 0;
        for (int n = 0; n < meanI.Length; n++) sum += Variance(meanI[n], corrI[n]);
        return sum;
    }

    // Slopes with the guide as the input and epsilon / (variance / meanVariance)^edgeWeight for epsilon. Numerator and
    // denominator are multiplied by the power, so a flat window has slope 0 and nothing divides by 0. In a flat image
    // (meanVariance 0) every window is flat. meanI is replaced by a, corrI by b.
    [MethodImpl(Kernel)]
    private static void WeightedSlopes(Span<float> meanI, Span<float> corrI, float epsilon, double meanVariance,
        double edgeWeight)
    {
        for (int n = 0; n < meanI.Length; n++)
        {
            double mean = meanI[n], variance = Variance(mean, corrI[n]);
            double weighted = meanVariance == 0 ? 0 : variance * Math.Pow(variance / meanVariance, edgeWeight);
            double slope = weighted / (weighted + epsilon);
            meanI[n] = (float)slope;
            corrI[n] = (float)(mean - slope * mean);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Variance(double mean, double corr) => Math.Max(0, corr - mean * mean); // rounding can take it below 0

    // The row means of p into rows1 and those of i·p into rows2.
    private static void RowMeansWithProduct(float[] i, float[] p, float[] rows1, float[] rows2,
        int width, int height, int radius)
    {
        // Each worker keeps its row of products for all the rows it is given.
        Parallel.For(0, height, () => new float[width], (y, _, product) =>
        {
            var input = p.AsSpan(y * width, width);
            Multiply(i.AsSpan(y * width, width), input, product);
            RowMeans(input, product, rows1.AsSpan(y * width, width), rows2.AsSpan(y * width, width), radius);
            return product;
        }, _ => { });
    }

    [MethodImpl(Kernel)]
    private static void Multiply(ReadOnlySpan<float> x, ReadOnlySpan<float> y, Span<float> product)
    {
        int n = 0;
        for (; n <= product.Length - Vector<float>.Count; n += Vector<float>.Count)
        {
            (new Vector<float>(x[n..]) * new Vector<float>(y[n..])).CopyTo(product[n..]);
        }

        for (; n < product.Length; n++) product[n] = x[n] * y[n];
    }

    // One row of two planes: the mean of each value's window, clipped to the row, from running sums in double. The two
    // sums share a vector: each addition waits for the one before, so a second sum beside the first costs little.
    [MethodImpl(Kernel)]
    private static void RowMeans(ReadOnlySpan<float> row1, ReadOnlySpan<float> row2, Span<float> means1,
        Span<float> means2, int radius)
    {
        int width = row1.Length;
        var sums = Vector128<double>.Zero;
        for (int x = 0, end = Math.Min(radius, width); x < end; x++) sums += Both(row1[x], row2[x]);

        // Between the borders the window is whole: one value enters, one leaves.
        int first = Math.Min(radius + 1, width), last = Math.Max(first, width - radius);
        sums = Clipped(sums, 0, first, row1, row2, means1, means2, radius);
        if (last > first)
        {
            var whole = Vector128.Create(2.0 * radius + 1);
            var to1 = means1[first..last];
            var to2 = means2[first..last];
            var enter1 = row1.Slice(first + radius, to1.Length);
            var enter2 = row2.Slice(first + radius, to1.Length);
            var leave1 = row1.Slice(first - radius - 1, to1.Length);
            var leave2 = row2.Slice(first - radius - 1, to1.Length);
            for (int k = 0; k < to1.Length; k++)
            {
                sums += Both(enter1[k], enter2[k]);
                sums -= Both(leave1[k], leave2[k]);
                var means = sums / whole;
                to1[k] = (float)means[0];
                to2[k] = (float)means[1];
            }
        }

        Clipped(sums, last, width, row1, row2, means1, means2, radius);
    }

    // RowMeans from x = from up to to, where the window can reach over either end of the row; returns the new sums.
    [MethodImpl(Kernel)]
    private static Vector128<double> Clipped(Vector128<double> sums, int from, int to, ReadOnlySpan<float> row1,
        ReadOnlySpan<float> row2, Span<float> means1, Span<float> means2, int radius)
    {
        int width = row1.Length;
        for (int x = from; x < to; x++)
        {
            if (x + radius < width) sums += Both(row1[x + radius], row2[x + radius]);
            if (x - radius - 1 >= 0) sums -= Both(row1[x - radius - 1], row2[x - radius - 1]);
            double count = Math.Min(width - 1, x + radius) - Math.Max(0, x - radius) + 1;
            means1[x] = (float)(sums[0] / count);
            means2[x] = (float)(sums[1] / count);
        }

        return sums;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<double> Both(double value1, double value2) => Vector128.Create(value1, value2);

    // Takes the column means of a part of a row, whose first value has index start in the plane.
    private delegate void UseMeans(int start, ReadOnlySpan<float> means1, ReadOnlySpan<float> means2);

    // The means down the columns of two planes of row means. A clipped window is a rectangle, so the mean of the row
    // means is its mean. Each worker takes a strip of columns, reads it row by row and hands each row's means to use.
    private static void ColumnMeans(float[] rows1, float[] rows2, int width, int height, int radius, int strip,
        UseMeans use)
    {
        Parallel.For(0, (width + strip - 1) / strip, s =>
        {
            int x0 = s * strip, columns = Math.Min(strip, width - x0);
            double[] sums1 = new double[columns], sums2 = new double[columns];
            float[] means1 = new float[columns], means2 = new float[columns];
            // Stands for a row outside the image. A sum is never -0, so adding or taking away 0 changes nothing.
            var none = new float[columns];
            ReadOnlySpan<float> Row(float[] rows, int y) => y >= 0 && y < height ? rows.AsSpan(y * width + x0, columns) : none;

            for (int y = 0; y < Math.Min(radius, height); y++)
            {
                MoveWindow(sums1, Row(rows1, y), none, 1, means1);
                MoveWindow(sums2, Row(rows2, y), none, 1, means2);
            }

            for (int y = 0; y < height; y++)
            {
                double count = Math.Min(height - 1, y + radius) - Math.Max(0, y - radius) + 1;
                MoveWindow(sums1, Row(rows1, y + radius), Row(rows1, y - radius - 1), count, means1);
                MoveWindow(sums2, Row(rows2, y + radius), Row(rows2, y - radius - 1), count, means2);
                use(y * width + x0, means1, means2);
            }
        });
    }

    // A worker reads its strip row by row, and memory likes long pieces of a row; but a small image must still give
    // every thread a strip. More than 512 columns gain nothing: the sums and rows in use then outgrow the L1 cache.
    // A multiple of 16, so that only the last strip has columns left over after the vectors.
    private static int StripWidth(int width) =>
        Math.Clamp(width / Environment.ProcessorCount, MinStrip, MaxStrip) & ~15;

    // One row enters the window of each column and one leaves: the new sums, and the sums divided by count.
    // Widening, the double operations and the narrowing round each lane exactly as the scalar code does.
    [MethodImpl(Kernel)]
    private static void MoveWindow(Span<double> sums, ReadOnlySpan<float> enter, ReadOnlySpan<float> leave, double count,
        Span<float> means)
    {
        int floats = Vector<float>.Count, doubles = Vector<double>.Count, x = 0;
        var divisor = new Vector<double>(count);
        for (; x <= sums.Length - floats; x += floats)
        {
            Vector.Widen(new Vector<float>(enter[x..]), out var enterLow, out var enterHigh);
            Vector.Widen(new Vector<float>(leave[x..]), out var leaveLow, out var leaveHigh);
            var low = new Vector<double>(sums[x..]) + enterLow - leaveLow;
            var high = new Vector<double>(sums[(x + doubles)..]) + enterHigh - leaveHigh;
            low.CopyTo(sums[x..]);
            high.CopyTo(sums[(x + doubles)..]);
            Vector.Narrow(low / divisor, high / divisor).CopyTo(means[x..]);
        }

        for (; x < sums.Length; x++)
        {
            double sum = sums[x] + enter[x] - leave[x];
            sums[x] = sum;
            means[x] = (float)(sum / count);
        }
    }
}
