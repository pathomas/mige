using System.Numerics;
using Mige.Codecs.Dng.Develop.Post;

namespace Mige.Codecs.Dng.Develop.Detail;

/// <summary>He et al.'s guided filter on float planes (row-major, width × height).</summary>
public static class GuidedFilter
{
    // The most and the fewest columns handed to one worker of the vertical pass: see StripWidth.
    private const int MaxStrip = 512, MinStrip = 64;

    /// <summary>
    /// <paramref name="input"/> smoothed while keeping the edges of <paramref name="guide"/>. Windows are
    /// squares of side 2·<paramref name="radius"/>+1, clipped to the image; the cost does not depend on the
    /// radius. <paramref name="epsilon"/> is the regulariser (a luma variance); larger smooths more edges.
    /// </summary>
    public static float[] Apply(ReadOnlySpan<float> guide, ReadOnlySpan<float> input, int width, int height,
        int radius, float epsilon)
    {
        Check(guide.Length, input.Length, width, height, radius, epsilon);
        if (radius == 0 || input.Length == 0) return input.ToArray();
        // The same memory: the guide's mean and variance are those of the input, so 2 of the 6 box filters go.
        if (guide == input) return FilterSelf(guide.ToArray(), width, height, radius, epsilon);

        // Filter returns neither copy (its result is a buffer of its own), so both are lent.
        float[] i = Lend(guide), p = Lend(input);
        float[] result = Filter(i, [p], width, height, radius, epsilon)[0];
        PlaneScratch.Return(i);
        PlaneScratch.Return(p);
        return result;
    }

    private static float[] Lend(ReadOnlySpan<float> plane)
    {
        float[] copy = PlaneScratch.Rent(plane.Length);
        plane.CopyTo(copy);
        return copy;
    }

    // Apply to two inputs with one guide, whose mean and variance are then computed once. Nothing is copied,
    // to spare memory on large images: the guide is only read, but first and second are used as work buffers,
    // so the caller must use only the returned arrays (at radius 0 they are first and second themselves).
    internal static (float[] First, float[] Second) ApplyPair(float[] guide, float[] first, float[] second,
        int width, int height, int radius, float epsilon)
    {
        Check(guide.Length, first.Length, width, height, radius, epsilon);
        Plane.CheckLength(second.Length, width, height, nameof(second));
        if (radius == 0 || first.Length == 0) return (first, second);

        var results = Filter(guide, [first, second], width, height, radius, epsilon);
        return (results[0], results[1]);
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

    // The guide is only read; the inputs' buffers are overwritten.
    private static float[][] Filter(float[] i, float[][] inputs, int width, int height, int radius, float epsilon)
    {
        // A wider window than the image covers nothing more, and this keeps x + radius from overflowing.
        radius = Math.Min(radius, Math.Max(width, height));

        // temp, meanI and corrI stay here, so they are lent; corrIp becomes a result.
        var temp = PlaneScratch.Rent(i.Length);
        var meanI = PlaneScratch.Rent(i.Length);
        Array.Copy(i, meanI, i.Length);
        var corrI = PlaneScratch.Rent(i.Length);
        Parallel.For(0, height, y =>
        {
            for (int n = y * width, end = n + width; n < end; n++) corrI[n] = i[n] * i[n];
        });
        Box(meanI, temp, width, height, radius);
        Box(corrI, temp, width, height, radius);

        var results = new float[inputs.Length][];
        for (int k = 0; k < inputs.Length; k++)
        {
            float[] p = inputs[k];
            var corrIp = GC.AllocateUninitializedArray<float>(i.Length);
            Parallel.For(0, height, y =>
            {
                for (int n = y * width, end = n + width; n < end; n++) corrIp[n] = i[n] * p[n];
            });

            var meanP = p; // p is not read again, so its mean takes its buffer
            Box(meanP, temp, width, height, radius);
            Box(corrIp, temp, width, height, radius);

            // a takes corr_Ip's buffer and b takes mean_p's.
            float[] a = corrIp, b = meanP;
            Parallel.For(0, height, y =>
            {
                for (int n = y * width, end = n + width; n < end; n++)
                {
                    double mean = meanI[n];
                    double variance = Math.Max(0, corrI[n] - mean * mean); // rounding can take it below 0
                    double slope = (corrIp[n] - mean * meanP[n]) / (variance + epsilon);
                    b[n] = (float)(meanP[n] - slope * mean);
                    a[n] = (float)slope;
                }
            });

            Box(a, temp, width, height, radius);
            Box(b, temp, width, height, radius);

            // The result takes a's buffer.
            Parallel.For(0, height, y =>
            {
                for (int n = y * width, end = n + width; n < end; n++) a[n] = a[n] * i[n] + b[n];
            });
            results[k] = a;
        }

        PlaneScratch.Return(temp);
        PlaneScratch.Return(meanI);
        PlaneScratch.Return(corrI);
        return results;
    }

    // Filter with the input as its own guide, with the same float operations in the same order, so the result
    // is the same to the bit: mean_p is mean_I and corr_Ip is corr_I. i is overwritten by the result.
    private static float[] FilterSelf(float[] i, int width, int height, int radius, float epsilon)
    {
        radius = Math.Min(radius, Math.Max(width, height));

        // Lent: the result is i itself, and a and b, in corr_I's and mean_I's buffers, are last read below.
        var temp = PlaneScratch.Rent(i.Length);
        var meanI = PlaneScratch.Rent(i.Length);
        var corrI = PlaneScratch.Rent(i.Length);
        Parallel.For(0, height, y =>
        {
            for (int n = y * width, end = n + width; n < end; n++)
            {
                float v = i[n];
                meanI[n] = v;
                corrI[n] = v * v;
            }
        });
        Box(meanI, temp, width, height, radius);
        Box(corrI, temp, width, height, radius);

        // a takes corr_I's buffer and b takes mean_I's; each value is read before it is overwritten.
        float[] a = corrI, b = meanI;
        Parallel.For(0, height, y =>
        {
            for (int n = y * width, end = n + width; n < end; n++)
            {
                double mean = meanI[n];
                double variance = Math.Max(0, corrI[n] - mean * mean);
                double slope = (corrI[n] - mean * meanI[n]) / (variance + epsilon);
                b[n] = (float)(meanI[n] - slope * mean);
                a[n] = (float)slope;
            }
        });

        Box(a, temp, width, height, radius);
        Box(b, temp, width, height, radius);

        Parallel.For(0, height, y =>
        {
            for (int n = y * width, end = n + width; n < end; n++) i[n] = a[n] * i[n] + b[n];
        });
        PlaneScratch.Return(temp);
        PlaneScratch.Return(meanI);
        PlaneScratch.Return(corrI);
        return i;
    }

    // Replaces each value by the mean of its clipped window: running sums in double along the rows, then
    // down the columns. A clipped window is a rectangle, so the mean of the row means is its mean.
    // The inner loops index arrays and call nothing, which keeps them fast in a Debug build too.
    private static void Box(float[] plane, float[] temp, int width, int height, int radius)
    {
        Parallel.For(0, height, y =>
        {
            int row = y * width;
            double sum = 0;
            for (int x = 0, end = Math.Min(radius, width); x < end; x++) sum += plane[row + x];

            // Between the borders the window is whole: one value enters, one leaves.
            int first = Math.Min(radius + 1, width), last = Math.Max(first, width - radius);
            for (int x = 0; x < first; x++) Step(x);
            double whole = 2 * radius + 1;
            for (int n = row + first, end = row + last; n < end; n++)
            {
                sum += plane[n + radius];
                sum -= plane[n - radius - 1];
                temp[n] = (float)(sum / whole);
            }

            for (int x = last; x < width; x++) Step(x);

            void Step(int x)
            {
                if (x + radius < width) sum += plane[row + x + radius];
                if (x - radius - 1 >= 0) sum -= plane[row + x - radius - 1];
                int count = Math.Min(width - 1, x + radius) - Math.Max(0, x - radius) + 1;
                temp[row + x] = (float)(sum / count);
            }
        });

        int stripWidth = StripWidth(width);
        Parallel.For(0, (width + stripWidth - 1) / stripWidth, strip =>
        {
            int x0 = strip * stripWidth, columns = Math.Min(stripWidth, width - x0);
            int floats = Vector<float>.Count, doubles = Vector<double>.Count;
            var sums = new double[columns];
            for (int y = 0; y < Math.Min(radius, height); y++)
            {
                for (int x = 0, n = y * width + x0; x < columns; x++, n++) sums[x] += temp[n];
            }

            for (int y = 0; y < height; y++)
            {
                double count = Math.Min(height - 1, y + radius) - Math.Max(0, y - radius) + 1;
                int n = y * width + x0;
                if (y + radius < height && y - radius - 1 >= 0)
                {
                    // One row enters and one leaves: one pass, with the same additions in the same order. A vector
                    // of neighbouring columns at a time: widening, the double operations and the narrowing round
                    // each lane exactly as the scalar code does.
                    int enter = n + radius * width, leave = n - (radius + 1) * width, x = 0;
                    var divisor = new Vector<double>(count);
                    for (; x <= columns - floats; x += floats)
                    {
                        Vector.Widen(new Vector<float>(temp, enter + x), out var enterLow, out var enterHigh);
                        Vector.Widen(new Vector<float>(temp, leave + x), out var leaveLow, out var leaveHigh);
                        var low = new Vector<double>(sums, x) + enterLow - leaveLow;
                        var high = new Vector<double>(sums, x + doubles) + enterHigh - leaveHigh;
                        low.CopyTo(sums, x);
                        high.CopyTo(sums, x + doubles);
                        Vector.Narrow(low / divisor, high / divisor).CopyTo(plane, n + x);
                    }

                    for (; x < columns; x++)
                    {
                        double sum = sums[x] + temp[enter + x] - temp[leave + x];
                        sums[x] = sum;
                        plane[n + x] = (float)(sum / count);
                    }

                    continue;
                }

                if (y + radius < height)
                {
                    for (int x = 0, m = (y + radius) * width + x0; x < columns; x++, m++) sums[x] += temp[m];
                }

                if (y - radius - 1 >= 0)
                {
                    for (int x = 0, m = (y - radius - 1) * width + x0; x < columns; x++, m++) sums[x] -= temp[m];
                }

                for (int x = 0; x < columns; x++) plane[n + x] = (float)(sums[x] / count);
            }
        });
    }

    // A worker reads its strip row by row, and memory likes long pieces of a row; but a small image must still give
    // every thread a strip. More than 512 columns gain nothing: the sums and rows in use then outgrow the L1 cache.
    // A multiple of 16, so that only the last strip has columns left over after the vectors.
    private static int StripWidth(int width) =>
        Math.Clamp(width / Environment.ProcessorCount, MinStrip, MaxStrip) & ~15;
}
