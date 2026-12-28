using Mige.Codecs.Common;
using Mige.Core;
using SkiaSharp;

namespace Mige.Tests.Codecs;

/// <summary>A turned photo is decoded upright, as every viewer shows it.</summary>
public sealed class ExifOrientationTests
{
    // Stored: red and green on top, blue and white below. The corners are as the EXIF standard defines each value.
    public static TheoryData<string, int, string> Orientations
    {
        get
        {
            var data = new TheoryData<string, int, string>();
            foreach (string format in new[] { "jpg", "webp" })
            {
                data.Add(format, 1, "RG/BW");
                data.Add(format, 2, "GR/WB");
                data.Add(format, 3, "WB/GR");
                data.Add(format, 4, "BW/RG");
                data.Add(format, 5, "RB/GW");
                data.Add(format, 6, "BR/WG");
                data.Add(format, 7, "WG/BR");
                data.Add(format, 8, "GW/RB");
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Orientations))]
    public void The_orientation_is_applied(string format, int orientation, string corners)
    {
        foreach (var (width, height) in new[] { (37, 21), (20, 32) })
        {
            byte[] file = OrientedImages.Create(format, width, height, orientation);

            DecodedImage image = new CommonImageDecoder().Decode(new MemoryStream(file));

            image.Validate();
            Assert.Equal(orientation >= 5 ? (height, width) : (width, height), (image.Width, image.Height));
            Assert.Equal(corners, OrientedImages.Corners(image));
            // Every pixel, against the stored image turned step by step: no JPEG loss, both are the same decode.
            Assert.Equal(Turned(Plain(file), orientation).Pixels, image.Pixels);
        }
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public void An_image_without_an_orientation_keeps_its_bytes(SKEncodedImageFormat format)
    {
        byte[] file = OrientedImages.Encode(37, 21, format);
        DecodedImage image = SkiaImageReader.DecodeToRgb24(new MemoryStream(file));

        Assert.Equal((37, 21), (image.Width, image.Height));
        Assert.Equal(Plain(file).Pixels, image.Pixels);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void An_orientation_outside_1_to_8_is_ignored(int orientation)
    {
        byte[] file = OrientedImages.Create("jpg", 37, 21, orientation);

        Assert.Equal(Plain(file).Pixels, SkiaImageReader.DecodeToRgb24(new MemoryStream(file)).Pixels);
    }

    [Fact]
    public void A_stream_that_cannot_seek_is_turned_too()
    {
        byte[] file = OrientedImages.Create("jpg", 37, 21, 6);

        DecodedImage image = SkiaImageReader.DecodeToRgb24(new ForwardOnly(file));

        Assert.Equal("BR/WG", OrientedImages.Corners(image));
    }

    // What the reader returned before it knew of orientations: the pixels as they are stored.
    internal static DecodedImage Plain(byte[] file)
    {
        using var decoded = SKBitmap.Decode(new MemoryStream(file));
        using var rgba = new SKBitmap(new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        using (var canvas = new SKCanvas(rgba)) canvas.DrawBitmap(decoded, 0, 0, new SKSamplingOptions(), paint: null);
        return new DecodedImage(decoded.Width, decoded.Height, [.. rgba.Bytes.Where((_, i) => i % 4 != 3)]);
    }

    internal static DecodedImage Turned(DecodedImage image, int orientation)
    {
        if (orientation >= 5) image = Map(image, image.Height, image.Width, (x, y) => (y, x)); // rows become columns
        int w = image.Width, h = image.Height;
        if (orientation is 2 or 3 or 6 or 7) image = Map(image, w, h, (x, y) => (w - 1 - x, y)); // left to right
        if (orientation is 3 or 4 or 7 or 8) image = Map(image, w, h, (x, y) => (x, h - 1 - y)); // top to bottom
        return image;
    }

    private static DecodedImage Map(DecodedImage image, int width, int height, Func<int, int, (int X, int Y)> from)
    {
        var pixels = new List<byte>();
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                var (sx, sy) = from(x, y);
                pixels.AddRange(image.Pixels.AsSpan((sy * image.Width + sx) * 3, 3));
            }
        }

        return new DecodedImage(width, height, [.. pixels]);
    }

    internal sealed class ForwardOnly(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }
}
