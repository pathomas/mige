using Mige.Codecs.Dng.Develop.Color;

namespace Mige.Tests.Develop.Color;

public sealed class HueBandsTests
{
    [Fact]
    public void Weights_sum_to_one_everywhere()
    {
        for (int i = 0; i < 1440; i++)
        {
            var w = HueBands.Weights(i * 0.5); // 0 to 719.5, so it wraps once
            Assert.Equal(8, w.Length);
            Assert.All(w, x => Assert.True(x >= 0));
            Assert.True(Math.Abs(w.Sum() - 1) < 1e-12, $"hue {i * 0.5}: sum {w.Sum()}");
        }
    }

    [Fact]
    public void Centre_belongs_to_its_band()
    {
        for (int k = 0; k < HueBands.Centres.Count; k++)
        {
            Assert.Equal(1, HueBands.Weights(HueBands.Centres[k])[k], 12);
        }

        Assert.Equal(1, HueBands.Weights(240)[5], 12);
        Assert.Equal("Blue", HueBands.Names[5]);
    }

    [Fact]
    public void Halfway_is_shared()
    {
        var w = HueBands.Weights(15);

        Assert.Equal(0.5, w[0], 12);
        Assert.Equal(0.5, w[1], 12);
    }

    [Fact]
    public void Negative_hues_wrap() => Assert.Equal(HueBands.Weights(330), HueBands.Weights(-30));

    [Fact]
    public void Weights_are_continuous_across_the_seam()
    {
        var below = HueBands.Weights(359.999);
        var above = HueBands.Weights(0.001);

        for (int k = 0; k < 8; k++) Assert.True(Math.Abs(below[k] - above[k]) < 1e-4, $"band {k}");
    }
}
