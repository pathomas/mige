namespace Mige.Tests.Develop.Detail;

/// <summary>
/// The guided filter as it was before issue #15, in plain scalar code on one thread: a pass over the whole plane for
/// each step, and every intermediate value stored as a float. <c>GuidedFilter</c> must give the same bits, so do not
/// change the arithmetic here, nor the order of the sums.
/// </summary>
internal static class ReferenceGuidedFilter
{
    public static float[] Apply(float[] guide, float[] input, int width, int height, int radius, float epsilon)
    {
        if (radius == 0 || input.Length == 0) return (float[])input.Clone();
        radius = Math.Min(radius, Math.Max(width, height));

        float[] meanI = Box(guide, width, height, radius);
        float[] corrI = Box(Product(guide, guide), width, height, radius);
        float[] meanP = Box(input, width, height, radius);
        float[] corrIp = Box(Product(guide, input), width, height, radius);

        float[] a = new float[input.Length], b = new float[input.Length];
        for (int n = 0; n < a.Length; n++)
        {
            double mean = meanI[n];
            double variance = Math.Max(0, corrI[n] - mean * mean);
            double slope = (corrIp[n] - mean * meanP[n]) / (variance + epsilon);
            b[n] = (float)(meanP[n] - slope * mean);
            a[n] = (float)slope;
        }

        a = Box(a, width, height, radius);
        b = Box(b, width, height, radius);
        for (int n = 0; n < a.Length; n++) a[n] = a[n] * guide[n] + b[n];
        return a;
    }

    /// <summary>The same plain form of <c>GuidedFilter.ApplyWeighted</c>.</summary>
    public static float[] ApplyWeighted(float[] plane, int width, int height, int radius, float epsilon, double edgeWeight)
    {
        if (radius == 0 || plane.Length == 0) return (float[])plane.Clone();
        radius = Math.Min(radius, Math.Max(width, height));

        float[] mean = Box(plane, width, height, radius);
        float[] corr = Box(Product(plane, plane), width, height, radius);
        var variance = new double[plane.Length];
        double total = 0;
        for (int y = 0; y < height; y++)
        {
            double row = 0;
            for (int n = y * width; n < (y + 1) * width; n++)
            {
                variance[n] = Math.Max(0, corr[n] - (double)mean[n] * mean[n]);
                row += variance[n];
            }

            total += row;
        }

        double meanVariance = total / plane.Length;
        float[] a = new float[plane.Length], b = new float[plane.Length];
        for (int n = 0; n < a.Length; n++)
        {
            double weighted = meanVariance == 0 ? 0 : variance[n] * Math.Pow(variance[n] / meanVariance, edgeWeight);
            double slope = weighted / (weighted + epsilon);
            a[n] = (float)slope;
            b[n] = (float)(mean[n] - slope * mean[n]);
        }

        a = Box(a, width, height, radius);
        b = Box(b, width, height, radius);
        for (int n = 0; n < a.Length; n++) a[n] = a[n] * plane[n] + b[n];
        return a;
    }

    private static float[] Product(float[] x, float[] y)
    {
        var result = new float[x.Length];
        for (int n = 0; n < x.Length; n++) result[n] = x[n] * y[n];
        return result;
    }

    // The mean of each value's window, clipped to the image: along the rows, then down the columns.
    private static float[] Box(float[] plane, int width, int height, int radius)
    {
        var rows = new float[plane.Length];
        for (int y = 0; y < height; y++) Line(plane, rows, y * width, 1, width, radius);
        var result = new float[plane.Length];
        for (int x = 0; x < width; x++) Line(rows, result, x, width, height, radius);
        return result;
    }

    // One row or column: a running sum in double, to which one value is added before one is taken away.
    private static void Line(float[] source, float[] target, int start, int step, int length, int radius)
    {
        double sum = 0;
        for (int k = 0; k < Math.Min(radius, length); k++) sum += source[start + k * step];
        for (int k = 0; k < length; k++)
        {
            if (k + radius < length) sum += source[start + (k + radius) * step];
            if (k - radius - 1 >= 0) sum -= source[start + (k - radius - 1) * step];
            int count = Math.Min(length - 1, k + radius) - Math.Max(0, k - radius) + 1;
            target[start + k * step] = (float)(sum / count);
        }
    }
}
