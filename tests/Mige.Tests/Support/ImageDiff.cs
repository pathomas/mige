using System.Numerics;
using Mige.Core;

namespace Mige.Tests.Support;

/// <summary>Differences between two images, in codes of their bit depth.</summary>
public readonly record struct DiffStats(double Mean, int P99, int Max, double FractionOver2);

public static class ImageDiff
{
    public static DiffStats Compare(DecodedImage a, DecodedImage b)
    {
        if (a.Width != b.Width || a.Height != b.Height)
            throw new ArgumentException($"Image sizes differ: {a.Width}x{a.Height} vs {b.Width}x{b.Height}.");

        return a.BitDepth == 16 ? Compare(a.Pixels16, b.Pixels16) : Compare(a.Pixels, b.Pixels);
    }

    private static DiffStats Compare<T>(T[] pa, T[] pb) where T : struct, IBinaryInteger<T>, IMinMaxValue<T>
    {
        if (pa.Length != pb.Length)
            throw new ArgumentException($"Pixel buffer lengths differ: {pa.Length} vs {pb.Length}.");
        var n = pa.Length;
        var hist = new long[int.CreateChecked(T.MaxValue) + 1];
        long sum = 0, over2 = 0;
        var max = 0;
        for (var i = 0; i < n; i++)
        {
            var d = Math.Abs(int.CreateTruncating(pa[i]) - int.CreateTruncating(pb[i]));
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
        for (var d = 0; d < hist.Length; d++)
        {
            cum += hist[d];
            if (cum >= target) { p99 = d; break; }
        }
        return new DiffStats((double)sum / n, p99, max, (double)over2 / n);
    }
}
