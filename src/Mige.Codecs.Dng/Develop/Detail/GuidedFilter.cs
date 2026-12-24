namespace Mige.Codecs.Dng.Develop.Detail;

/// <summary>He et al.'s guided filter on float planes (row-major, width × height).</summary>
public static class GuidedFilter
{
    // Columns handed to one worker of the vertical pass, so that it reads memory row by row.
    private const int Strip = 64;

    /// <summary>
    /// <paramref name="input"/> smoothed while keeping the edges of <paramref name="guide"/>. Windows are
    /// squares of side 2·<paramref name="radius"/>+1, clipped to the image; the cost does not depend on the
    /// radius. <paramref name="epsilon"/> is the guide variance below which the window is averaged.
    /// </summary>
    public static float[] Apply(ReadOnlySpan<float> guide, ReadOnlySpan<float> input, int width, int height,
        int radius, float epsilon)
    {
        Plane.CheckLength(guide.Length, width, height, nameof(guide));
        Plane.CheckLength(input.Length, width, height, nameof(input));
        ArgumentOutOfRangeException.ThrowIfNegative(radius);
        if (!(epsilon > 0) || !float.IsFinite(epsilon))
        {
            throw new ArgumentOutOfRangeException(nameof(epsilon), epsilon, "must be positive and finite");
        }

        if (radius == 0 || input.Length == 0) return input.ToArray();

        // A wider window than the image covers nothing more, and this keeps x + radius from overflowing.
        radius = Math.Min(radius, Math.Max(width, height));

        float[] i = guide.ToArray(), p = input.ToArray();
        var temp = new float[i.Length];
        var meanI = (float[])i.Clone();
        var corrI = new float[i.Length];
        var corrIp = new float[i.Length];
        Parallel.For(0, height, y =>
        {
            for (int n = y * width, end = n + width; n < end; n++)
            {
                corrI[n] = i[n] * i[n];
                corrIp[n] = i[n] * p[n];
            }
        });

        var meanP = p; // p is not read again, so its mean takes its buffer
        Box(meanI, temp, width, height, radius);
        Box(meanP, temp, width, height, radius);
        Box(corrI, temp, width, height, radius);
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

        Parallel.For(0, height, y =>
        {
            for (int n = y * width, end = n + width; n < end; n++) temp[n] = a[n] * i[n] + b[n];
        });
        return temp;
    }

    // Replaces each value by the mean of its clipped window: running sums in double along the rows, then
    // down the columns. A clipped window is a rectangle, so the mean of the row means is its mean.
    private static void Box(float[] plane, float[] temp, int width, int height, int radius)
    {
        Parallel.For(0, height, y =>
        {
            int row = y * width;
            double sum = 0;
            for (int x = 0; x < Math.Min(radius, width); x++) sum += plane[row + x];
            for (int x = 0; x < width; x++)
            {
                if (x + radius < width) sum += plane[row + x + radius];
                if (x - radius - 1 >= 0) sum -= plane[row + x - radius - 1];
                int count = Math.Min(width - 1, x + radius) - Math.Max(0, x - radius) + 1;
                temp[row + x] = (float)(sum / count);
            }
        });

        Parallel.For(0, (width + Strip - 1) / Strip, strip =>
        {
            int x0 = strip * Strip, columns = Math.Min(Strip, width - x0);
            Span<double> sums = stackalloc double[Strip];
            sums.Clear();
            for (int y = 0; y < Math.Min(radius, height); y++)
            {
                for (int x = 0; x < columns; x++) sums[x] += temp[y * width + x0 + x];
            }

            for (int y = 0; y < height; y++)
            {
                if (y + radius < height)
                {
                    int entering = (y + radius) * width + x0;
                    for (int x = 0; x < columns; x++) sums[x] += temp[entering + x];
                }

                if (y - radius - 1 >= 0)
                {
                    int leaving = (y - radius - 1) * width + x0;
                    for (int x = 0; x < columns; x++) sums[x] -= temp[leaving + x];
                }

                int count = Math.Min(height - 1, y + radius) - Math.Max(0, y - radius) + 1;
                for (int x = 0; x < columns; x++) plane[y * width + x0 + x] = (float)(sums[x] / count);
            }
        });
    }
}
