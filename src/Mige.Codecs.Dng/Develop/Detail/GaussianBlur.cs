using System.Numerics;
using Mige.Codecs.Dng.Develop.Post;

namespace Mige.Codecs.Dng.Develop.Detail;

/// <summary>Separable Gaussian blur of a float plane (row-major, width × height).</summary>
public static class GaussianBlur
{
    /// <summary>
    /// <paramref name="input"/> blurred with a kernel of half-width ceil(3σ), edge values replicated beyond the
    /// borders. A <paramref name="sigma"/> of 0 or less returns a copy.
    /// </summary>
    public static float[] Apply(ReadOnlySpan<float> input, int width, int height, double sigma)
    {
        Plane.CheckLength(input.Length, width, height, nameof(input));
        if (!double.IsFinite(sigma))
        {
            throw new ArgumentOutOfRangeException(nameof(sigma), sigma, "must be finite");
        }

        if (sigma <= 0 || input.Length == 0) return input.ToArray();

        float[] kernel = Kernel(sigma);
        int half = kernel.Length / 2;
        // source and rows stay here, so they are lent; every element of each is written before it is read.
        float[] source = PlaneScratch.Rent(input.Length);
        input.CopyTo(source);
        // Both passes work on a vector of neighbouring pixels at a time, with the same float operations in the
        // same order as one pixel at a time. That keeps a Debug build within the time budget too.
        int lanes = Vector<float>.Count;
        var rows = PlaneScratch.Rent(source.Length);
        Parallel.For(0, height, y =>
        {
            int row = y * width;
            // Between the borders every tap is inside the row and needs no clamp.
            int first = Math.Min(half, width), last = Math.Max(first, width - half);
            for (int x = 0; x < first; x++) Clamped(x);
            int inside = first;
            for (; inside <= last - lanes; inside += lanes)
            {
                Vector<float> sum = Vector<float>.Zero;
                for (int k = 0, n = row + inside - half; k < kernel.Length; k++, n++) sum += new Vector<float>(source, n) * kernel[k];
                sum.CopyTo(rows, row + inside);
            }

            for (int x = inside; x < last; x++)
            {
                float sum = 0;
                for (int k = 0, n = row + x - half; k < kernel.Length; k++, n++) sum += kernel[k] * source[n];
                rows[row + x] = sum;
            }

            for (int x = last; x < width; x++) Clamped(x);

            void Clamped(int x)
            {
                float sum = 0;
                for (int k = -half; k <= half; k++) sum += kernel[k + half] * source[row + Math.Clamp(x + k, 0, width - 1)];
                rows[row + x] = sum;
            }
        });

        var result = new float[source.Length];
        Parallel.For(0, height, y =>
        {
            for (int k = -half; k <= half; k++)
            {
                float weight = kernel[k + half];
                int from = Math.Clamp(y + k, 0, height - 1) * width;
                int n = y * width, end = n + width;
                for (; n <= end - lanes; n += lanes, from += lanes)
                {
                    (new Vector<float>(result, n) + new Vector<float>(rows, from) * weight).CopyTo(result, n);
                }

                for (; n < end; n++, from++) result[n] += weight * rows[from];
            }
        });
        PlaneScratch.Return(source);
        PlaneScratch.Return(rows);
        return result;
    }

    private static float[] Kernel(double sigma)
    {
        int half = checked((int)Math.Ceiling(3 * sigma));
        var weights = new double[checked(2 * half + 1)];
        for (int k = -half; k <= half; k++) weights[k + half] = Math.Exp(-(double)k * k / (2 * sigma * sigma));
        double total = weights.Sum();
        return Array.ConvertAll(weights, w => (float)(w / total));
    }
}
