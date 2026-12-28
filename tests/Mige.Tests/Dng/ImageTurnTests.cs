using System.Runtime.InteropServices;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;

namespace Mige.Tests.Dng;

/// <summary><see cref="ImageTurn"/> against the method it replaces, dngSharp's <see cref="OrientedImage.Rotate"/>.</summary>
public sealed class ImageTurnTests
{
    // Around the block size of 64, with odd and prime sides.
    public static TheoryData<int, int> Sizes => new()
    {
        { 1, 1 }, { 1, 2 }, { 2, 1 }, { 1, 131 }, { 131, 1 }, { 5, 3 }, { 63, 65 }, { 64, 64 }, { 65, 63 }, { 64, 128 },
        { 127, 61 }, { 129, 67 }, { 200, 33 }, { 257, 193 },
    };

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Every_orientation_matches_dngSharp_at_both_depths(int width, int height)
    {
        var bytes = new byte[width * height * 3];
        var words = new ushort[bytes.Length];
        var random = new Random(width * 1000 + height);
        random.NextBytes(bytes);
        random.NextBytes(MemoryMarshal.AsBytes(words.AsSpan()));

        // Adobe's codes 0 to 7, and 8, which is not valid and leaves the image as it is.
        for (uint adobe = 0; adobe <= DngOrientation.Unknown; adobe++)
        {
            var orientation = DngOrientation.FromAdobe(adobe);
            var expected8 = OrientedImage.Rotate(bytes, width, height, 3, orientation);
            var actual8 = ImageTurn.Turn(bytes, width, height, orientation);
            Assert.Equal((expected8.Width, expected8.Height), (actual8.Width, actual8.Height));
            Assert.True(expected8.Pixels.AsSpan().SequenceEqual(actual8.Pixels), $"8 bits, orientation {adobe}");

            // dngSharp turns bytes only: a 16-bit pixel is 6 one-byte planes to it.
            var expected16 = OrientedImage.Rotate(MemoryMarshal.AsBytes(words.AsSpan()), width, height, 6, orientation);
            var actual16 = ImageTurn.Turn(words, width, height, orientation);
            Assert.Equal((expected16.Width, expected16.Height), (actual16.Width, actual16.Height));
            Assert.True(expected16.Pixels.AsSpan().SequenceEqual(MemoryMarshal.AsBytes(actual16.Pixels.AsSpan())), $"16 bits, orientation {adobe}");
        }
    }

    // The largest image an array of 16-bit or 8-bit RGB holds has 715 million pixels. Its positions must fit an int,
    // which they did not in bytes, above 357 million pixels of 6 bytes. Checked without the 4 GB such an image takes.
    [Theory]
    [InlineData(37837, 18917)]
    [InlineData(18917, 37837)]
    [InlineData(715_827_861, 1)]
    public void Positions_in_the_largest_image_do_not_overflow(int width, int height)
    {
        Assert.InRange((long)width * height * 3, Array.MaxLength - 200_000L, Array.MaxLength);
        for (uint adobe = 0; adobe < DngOrientation.Unknown; adobe++)
        {
            var o = DngOrientation.FromAdobe(adobe);
            var source = ImageTurn.Source.For(width, height, o);
            int right = (o.FlipD ? height : width) - 1, bottom = (o.FlipD ? width : height) - 1;
            foreach (var (x, y) in new[] { (0, 0), (right, 0), (0, bottom), (right, bottom) })
            {
                var (column, row) = o.FlipD ? (y, x) : (x, y);
                long expected = (long)(o.FlipV ? height - 1 - row : row) * width + (o.FlipH ? width - 1 - column : column);
                Assert.Equal(expected, source.At(x, y));
            }
        }
    }

    [Fact]
    public void A_wrong_size_is_refused()
    {
        var normal = DngOrientation.FromAdobe(DngOrientation.Normal);
        Assert.Throws<ArgumentException>(() => ImageTurn.Turn(new byte[11], 2, 2, normal));
        Assert.Throws<ArgumentException>(() => ImageTurn.Turn(new byte[0], 0, 2, normal));
    }
}
