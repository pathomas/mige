using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Post;

namespace Mige.Tests.Develop.Detail;

public class GaussianBlurTests
{
    // A lent plane read before it is written would carry a NaN into the result.
    [Fact]
    public void Lent_planes_that_hold_nan_change_nothing()
    {
        const int Width = 65, Height = 40;
        float[] input = Enumerable.Range(0, Width * Height).Select(i => i * 37 % 101 / 100f).ToArray();
        float[] unscoped = GaussianBlur.Apply(input, Width, Height, 2);

        using var scratch = PlaneScratch.Enter();
        float[][] held = [PlaneScratch.Rent(input.Length), PlaneScratch.Rent(input.Length)];
        foreach (float[] array in held)
        {
            Array.Fill(array, float.NaN);
            PlaneScratch.Return(array);
        }

        Assert.Equal(unscoped, GaussianBlur.Apply(input, Width, Height, 2));
        Assert.All(held, a => Assert.DoesNotContain(a, float.IsNaN)); // both were used: the source and the rows
    }

    [Fact]
    public void Gaussian_keeps_a_constant_and_an_impulse_sums_to_one()
    {
        const int size = 21;
        float[] constant = Enumerable.Repeat(0.5f, size * size).ToArray();
        Assert.All(GaussianBlur.Apply(constant, size, size, 1.5), v => Assert.Equal(0.5, v, 1e-6));

        var impulse = new float[size * size];
        impulse[10 * size + 10] = 1;

        float[] blurred = GaussianBlur.Apply(impulse, size, size, 1.5);

        Assert.Equal(1, blurred.Sum(v => (double)v), 1e-5);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float v = blurred[y * size + x];
                Assert.Equal(v, blurred[y * size + (size - 1 - x)], 1e-7);
                Assert.Equal(v, blurred[(size - 1 - y) * size + x], 1e-7);
                Assert.Equal(v, blurred[x * size + y], 1e-7);
            }
        }

        // Half-width ceil(3 * 1.5) = 5, with the Gaussian's ratio between neighbours.
        Assert.True(blurred[10 * size + 15] > 0);
        Assert.Equal(0f, blurred[10 * size + 16]);
        Assert.Equal(Math.Exp(-1 / (2 * 1.5 * 1.5)), blurred[10 * size + 11] / blurred[10 * size + 10], 1e-6);
    }

    [Fact]
    public void Borders_replicate_the_edge()
    {
        // A ramp along x only: every row is the same, and the first value mixes with copies of itself.
        float[] ramp = [0, 1, 2, 0, 1, 2];
        double w1 = Math.Exp(-0.5), w2 = Math.Exp(-2), w3 = Math.Exp(-4.5), sum = 1 + 2 * (w1 + w2 + w3);

        float[] blurred = GaussianBlur.Apply(ramp, 3, 2, 1);

        Assert.Equal((w1 + 2 * (w2 + w3)) / sum, blurred[0], 1e-6);
        Assert.Equal(blurred[..3], blurred[3..]);
    }

    // The blur works on vectors of pixels with a remainder, so widths around the vector length matter.
    [Theory, InlineData(1), InlineData(7), InlineData(8), InlineData(9), InlineData(16), InlineData(37)]
    public void Matches_a_pixel_by_pixel_blur_bit_for_bit(int width)
    {
        const int height = 11, half = 6;
        const double sigma = 1.73;
        var random = new Random(3);
        float[] input = Enumerable.Range(0, width * height).Select(_ => random.NextSingle()).ToArray();
        double[] weights = Enumerable.Range(-half, 2 * half + 1).Select(k => Math.Exp(-k * k / (2 * sigma * sigma))).ToArray();
        float[] kernel = weights.Select(w => (float)(w / weights.Sum())).ToArray();

        float[] Pass(float[] source, Func<int, int, int, int> index)
        {
            var result = new float[source.Length];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float sum = 0;
                    for (int k = -half; k <= half; k++) sum += kernel[k + half] * source[index(x, y, k)];
                    result[y * width + x] = sum;
                }
            }

            return result;
        }

        float[] rows = Pass(input, (x, y, k) => y * width + Math.Clamp(x + k, 0, width - 1));
        float[] expected = Pass(rows, (x, y, k) => Math.Clamp(y + k, 0, height - 1) * width + x);

        Assert.Equal(expected, GaussianBlur.Apply(input, width, height, sigma));
    }

    [Fact]
    public void Non_positive_sigma_is_a_copy()
    {
        float[] input = [1, 2, 3, 4];

        foreach (double sigma in new[] { 0.0, -1.0 })
        {
            float[] result = GaussianBlur.Apply(input, 2, 2, sigma);
            Assert.Equal(input, result);
            Assert.NotSame(input, result);
        }
    }

    [Theory, InlineData(1, 1), InlineData(2, 5)]
    public void Small_images_and_wide_kernels_are_fine(int w, int h)
    {
        float[] input = Enumerable.Repeat(0.25f, w * h).ToArray();

        float[] result = GaussianBlur.Apply(input, w, h, 50);

        Assert.Equal(w * h, result.Length);
        Assert.All(result, v => Assert.Equal(0.25, v, 1e-6));
    }

    [Fact]
    public void Bad_arguments_throw()
    {
        Assert.Throws<ArgumentException>(() => GaussianBlur.Apply(new float[3], 2, 2, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => GaussianBlur.Apply(new float[4], 2, 2, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => GaussianBlur.Apply(new float[4], 2, 2, double.PositiveInfinity));
    }
}
