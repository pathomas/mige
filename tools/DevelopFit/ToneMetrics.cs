using Mige.Core;

namespace Mige.DevelopFit;

/// <summary>
/// Tone differences between a render and its reference that do not need the two to line up pixel for pixel.
/// </summary>
/// <param name="CoarseDeltaE">Mean CIEDE2000 between the two images averaged over blocks of <paramref name="BlockFactor"/> pixels.</param>
/// <param name="BlockFactor">The side of a block: <c>max(1, round(max(W, H) / 200))</c>.</param>
/// <param name="LumaShift">Mean L* of the render minus mean L* of the reference.</param>
/// <param name="ContrastRatio">Standard deviation of the render's L* over the reference's; NaN for a flat reference.</param>
/// <param name="QuantileShift">
/// Nine entries: entry i is the render's L* at quantile (i+1)/10 minus the reference's, read from histograms of 0.1.
/// </param>
public sealed record ToneComparison(double CoarseDeltaE, int BlockFactor, double LumaShift, double ContrastRatio, double[] QuantileShift);

public static class ToneMetrics
{
    private const int Bins = 1000;          // over [0, 100] L*
    private const double BinWidth = 0.1;
    private const int Quantiles = 9;

    /// <summary>
    /// Compares the top-left overlap, as <see cref="ColorMetrics.Compare"/> does; call it only when that
    /// returned "Compared".
    /// </summary>
    public static ToneComparison Compare(DecodedImage render, DecodedImage reference)
    {
        render.Validate();
        reference.Validate();
        if (Math.Abs(render.Width - reference.Width) > 1 || Math.Abs(render.Height - reference.Height) > 1)
        {
            throw new ArgumentException(
                $"size {render.Width}x{render.Height} vs {reference.Width}x{reference.Height}: compare only what ColorMetrics compared");
        }

        int width = Math.Min(render.Width, reference.Width);
        int height = Math.Min(render.Height, reference.Height);
        int k = Math.Max(1, (int)Math.Round(Math.Max(width, height) / 200.0));

        // Each image's L* is summed as its offset from the image's first pixel, so that a flat image has exactly no
        // spread. Sums are kept per row and added in order, so the result does not depend on threading.
        double renderOrigin = L(render.Pixels, 0), referenceOrigin = L(reference.Pixels, 0);
        var renderSum = new double[height];
        var renderSquares = new double[height];
        var referenceSum = new double[height];
        var referenceSquares = new double[height];
        var renderHistogram = new long[Bins];
        var referenceHistogram = new long[Bins];

        Parallel.For(
            0,
            height,
            () => (Render: new long[Bins], Reference: new long[Bins]),
            (y, _, local) =>
            {
                int p = y * render.Width * 3, q = y * reference.Width * 3;
                for (int x = 0; x < width; x++, p += 3, q += 3)
                {
                    double a = L(render.Pixels, p), b = L(reference.Pixels, q);
                    double da = a - renderOrigin, db = b - referenceOrigin;
                    renderSum[y] += da;
                    renderSquares[y] += da * da;
                    referenceSum[y] += db;
                    referenceSquares[y] += db * db;
                    local.Render[Bin(a)]++;
                    local.Reference[Bin(b)]++;
                }

                return local;
            },
            local =>
            {
                lock (renderHistogram)
                {
                    for (int i = 0; i < Bins; i++)
                    {
                        renderHistogram[i] += local.Render[i];
                        referenceHistogram[i] += local.Reference[i];
                    }
                }
            });

        long pixels = (long)width * height;
        double renderMean = renderSum.Sum() / pixels, referenceMean = referenceSum.Sum() / pixels;
        double renderSpread = StandardDeviation(renderSquares.Sum() / pixels, renderMean);
        double referenceSpread = StandardDeviation(referenceSquares.Sum() / pixels, referenceMean);

        var shifts = new double[Quantiles];
        for (int i = 0; i < Quantiles; i++)
        {
            shifts[i] = Quantile(renderHistogram, pixels, i + 1) - Quantile(referenceHistogram, pixels, i + 1);
        }

        return new ToneComparison(
            CoarseDeltaE(render, reference, width, height, k),
            k,
            renderOrigin + renderMean - (referenceOrigin + referenceMean),
            referenceSpread < 1e-9 ? double.NaN : renderSpread / referenceSpread,
            shifts);
    }

    // The mean ΔE2000 between the k×k block averages (each channel rounded to the nearest code); a partial last row
    // or column of blocks is dropped. NaN when no whole block fits.
    private static double CoarseDeltaE(DecodedImage render, DecodedImage reference, int width, int height, int k)
    {
        int columns = width / k, rows = height / k;
        if (columns == 0 || rows == 0) return double.NaN;

        var deltaE = new double[rows];
        Parallel.For(0, rows, by =>
        {
            for (int bx = 0; bx < columns; bx++)
            {
                var (r1, g1, b1) = BlockAverage(render, bx * k, by * k, k);
                var (r2, g2, b2) = BlockAverage(reference, bx * k, by * k, k);
                if (r1 != r2 || g1 != g2 || b1 != b2)
                {
                    deltaE[by] += ColorMetrics.DeltaE2000(ColorMetrics.SrgbToLab(r1, g1, b1), ColorMetrics.SrgbToLab(r2, g2, b2));
                }
            }
        });

        return deltaE.Sum() / ((long)columns * rows);
    }

    private static (byte R, byte G, byte B) BlockAverage(DecodedImage image, int left, int top, int k)
    {
        long r = 0, g = 0, b = 0;
        for (int y = top; y < top + k; y++)
        {
            int i = (y * image.Width + left) * 3;
            for (int x = 0; x < k; x++, i += 3)
            {
                r += image.Pixels[i];
                g += image.Pixels[i + 1];
                b += image.Pixels[i + 2];
            }
        }

        long n = (long)k * k;
        return ((byte)((2 * r + n) / (2 * n)), (byte)((2 * g + n) / (2 * n)), (byte)((2 * b + n) / (2 * n)));
    }

    private static double L(byte[] pixels, int i) => ColorMetrics.SrgbToLab(pixels[i], pixels[i + 1], pixels[i + 2]).L;

    private static int Bin(double l) => Math.Clamp((int)(l / BinWidth), 0, Bins - 1);

    // Population standard deviation from the mean square and mean of the offsets; rounding cannot make it negative.
    private static double StandardDeviation(double meanSquare, double mean) => Math.Sqrt(Math.Max(0, meanSquare - mean * mean));

    // The lower edge of the bin where the running count first reaches tenths/10 of the total.
    private static double Quantile(long[] histogram, long total, int tenths)
    {
        long seen = 0;
        for (int i = 0; i < histogram.Length; i++)
        {
            seen += histogram[i];
            if (seen * 10 >= total * tenths) return i * BinWidth;
        }

        return (histogram.Length - 1) * BinWidth;
    }
}
