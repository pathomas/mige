using Mige.Core;

namespace Mige.Tests.Support;

public readonly record struct DiffStats(double Mean, int P99, int Max, double FractionOver2);

public static class ImageDiff
{
    public static DiffStats Compare(DecodedImage a, DecodedImage b)
    {
        if (a.Width != b.Width || a.Height != b.Height)
            throw new ArgumentException($"Image sizes differ: {a.Width}x{a.Height} vs {b.Width}x{b.Height}.");

        var pa = a.Pixels;
        var pb = b.Pixels;
        if (pa.Length != pb.Length)
            throw new ArgumentException($"Pixel buffer lengths differ: {pa.Length} vs {pb.Length}.");
        var n = pa.Length;
        var hist = new long[256];
        long sum = 0, over2 = 0;
        var max = 0;
        for (var i = 0; i < n; i++)
        {
            var d = Math.Abs(pa[i] - pb[i]);
            hist[d]++;
            sum += d;
            if (d > 2) over2++;
            if (d > max) max = d;
        }
        if (n == 0) return new DiffStats(0, 0, 0, 0);

        // Smallest difference d such that at least 99% of samples are <= d.
        var target = (long)Math.Ceiling(n * 0.99);
        long cum = 0;
        var p99 = 0;
        for (var d = 0; d < 256; d++)
        {
            cum += hist[d];
            if (cum >= target) { p99 = d; break; }
        }
        return new DiffStats((double)sum / n, p99, max, (double)over2 / n);
    }
}
