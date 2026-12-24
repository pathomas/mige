using Mige.Codecs.Dng.Develop.Detail;

namespace Mige.Tests.Develop.Detail;

public class GaussianBlurTests
{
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
