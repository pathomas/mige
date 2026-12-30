using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using Mige.Codecs.Dng;

namespace Mige.Tests.Dng;

public class HdrRollOffTests
{
    /// <summary>Rolls off pixels of three channels each, one per row, and gives them back.</summary>
    private static float[][] Apply(params float[][] pixels)
    {
        var image = new SimpleImage(new DngRect(0, 0, pixels.Length, 1), 3, PixelType.Float32);
        int At(int row, int plane) => (int)(image.Buffer.OffsetBytes(row, 0, (uint)plane) / sizeof(float));
        for (int y = 0; y < pixels.Length; y++)
        for (int c = 0; c < 3; c++) image.Buffer.AsTypedSpan<float>()[At(y, c)] = pixels[y][c];

        Assert.Same(image, HdrRollOff.Apply(image));

        return [.. pixels.Select((_, y) => Enumerable.Range(0, 3).Select(c => image.Buffer.AsTypedSpan<float>()[At(y, c)]).ToArray())];
    }

    [Fact]
    public void Black_stays_black() => Assert.All(Apply([0, 0, 0], [0, 0, 0]), p => Assert.Equal([0, 0, 0], p));

    [Fact]
    public void A_negative_channel_is_scaled_with_the_others()
    {
        var result = Apply([4, 2, -1], [0.5f, 0.2f, -0.1f], [-1, -2, -3]);

        Assert.Equal([1, 0.5f, -0.25f], result[0].Select(v => MathF.Round(v, 5)));
        Assert.Equal([0.5f, 0.2f, -0.1f], result[1]);
        Assert.Equal([-1, -2, -3], result[2]);
    }

    // Were infinity the peak, the 4 would end at 0.99, and nothing of the picture would be white.
    [Fact]
    public void Infinity_is_not_the_peak()
    {
        var result = Apply([4, 4, 4], [float.PositiveInfinity, 1, 1], [0.5f, 0.5f, 0.5f]);

        Assert.All(result[0], v => Assert.Equal(1, v, 1e-6));
        Assert.Equal([float.PositiveInfinity, 1, 1], result[1]); // white after the encoding
        Assert.Equal([0.5f, 0.5f, 0.5f], result[2]);
    }

    [Fact]
    public void Not_a_number_stays_in_its_pixel()
    {
        var result = Apply([float.NaN, 9, 1], [4, 4, 4], [2, 1, 1], [float.NaN, float.NaN, float.NaN]);

        Assert.Equal([float.NaN, 9, 1], result[0]);
        Assert.All(result[1..3].SelectMany(p => p), v => Assert.InRange(v, 0.4f, 1));
        Assert.All(result[3], v => Assert.Equal(float.NaN, v));
    }
}
