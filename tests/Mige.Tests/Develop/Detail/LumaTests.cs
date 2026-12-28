using Mige.Codecs.Dng.Develop.Detail;
using Mige.Core;

namespace Mige.Tests.Develop.Detail;

public class LumaTests
{
    [Fact]
    public void Split_then_join_is_exact()
    {
        var pixels = new byte[64 * 48 * 3];
        new Random(7).NextBytes(pixels);
        var image = new DecodedImage(64, 48, (byte[])pixels.Clone());

        var (y, cb, cr) = Luma.Split(image);
        DecodedImage joined = Luma.Join(64, 48, y, cb, cr, 8);

        Assert.Equal((64, 48), (joined.Width, joined.Height));
        Assert.Equal(pixels, joined.Pixels);
        Assert.Equal(pixels, image.Pixels);
        Assert.NotSame(image.Pixels, joined.Pixels);
    }

    [Fact]
    public void Grey_has_zero_chroma()
    {
        var (y, cb, cr) = Luma.Split(new DecodedImage(1, 1, [77, 77, 77]));

        Assert.Equal(77 / 255.0, y[0], 1e-6);
        Assert.Equal(0, cb[0], 1e-6);
        Assert.Equal(0, cr[0], 1e-6);
    }

    [Fact]
    public void Primaries_use_the_BT601_weights()
    {
        var image = new DecodedImage(3, 1, [255, 0, 0, 0, 255, 0, 0, 0, 255]);

        var (y, cb, cr) = Luma.Split(image);

        Assert.Equal([0.299f, 0.587f, 0.114f], y);
        Assert.Equal([-0.168736f, -0.331264f, 0.5f], cb);
        Assert.Equal([0.5f, -0.418688f, -0.081312f], cr);
        Assert.Equal(y, Luma.Y(image));
    }

    [Fact]
    public void Join_clamps_out_of_range_values()
    {
        DecodedImage joined = Luma.Join(2, 1, [1.5f, -0.5f], [0f, 0f], [0f, 0f], 8);

        Assert.Equal([255, 255, 255, 0, 0, 0], joined.Pixels);
    }

    [Fact]
    public void Join_rejects_planes_of_the_wrong_size()
    {
        Assert.Throws<ArgumentException>(() => Luma.Join(2, 1, new float[2], new float[1], new float[2], 8));
    }
}
