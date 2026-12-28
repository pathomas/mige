using System.Runtime.InteropServices;
using DngSharp.Dng.Sdk.Primitives;

namespace Mige.Codecs.Dng;

/// <summary>
/// Turns an interleaved RGB image upright for its orientation, with the same result as dngSharp's
/// <c>OrientedImage.Rotate</c>. That method copies pixel by pixel on one thread, in bytes; this one works on whole
/// pixels of either depth, in parallel, and in square blocks, because a quarter turn reads a new row for every pixel.
/// </summary>
internal static class ImageTurn
{
    private const int Block = 64;

    /// <summary>
    /// The turned samples with their width and height. An orientation that is not valid leaves the image as it is.
    /// </summary>
    public static (T[] Pixels, int Width, int Height) Turn<T>(T[] pixels, int width, int height, DngOrientation orientation)
        where T : unmanaged
    {
        if (width <= 0 || height <= 0) throw new ArgumentException("Width and height must be positive.");
        if (pixels.Length != (long)width * height * 3)
        {
            throw new ArgumentException($"The image has {pixels.Length} samples; {width} x {height} x 3 needs {(long)width * height * 3}.", nameof(pixels));
        }

        var source = Source.For(width, height, orientation);
        var (turnedWidth, turnedHeight) = orientation is { IsValid: true, FlipD: true } ? (height, width) : (width, height);
        var turned = new T[pixels.Length];
        Parallel.For(0, (turnedHeight - 1) / Block + 1, band =>
        {
            var from = MemoryMarshal.Cast<T, Rgb<T>>(pixels);
            var to = MemoryMarshal.Cast<T, Rgb<T>>(turned.AsSpan());
            int top = band * Block, bottom = Math.Min(top + Block, turnedHeight);
            for (int left = 0; left < turnedWidth; left += Block)
            {
                int count = Math.Min(Block, turnedWidth - left);
                for (int y = top; y < bottom; y++)
                {
                    var row = to.Slice(y * turnedWidth + left, count);
                    int at = source.At(left, y);
                    if (source.StepX == 1)
                    {
                        from.Slice(at, count).CopyTo(row);
                        continue;
                    }

                    for (int x = 0; x < row.Length; x++, at += source.StepX) row[x] = from[at];
                }
            }
        });

        return (turned, turnedWidth, turnedHeight);
    }

    private readonly record struct Rgb<T>(T R, T G, T B) where T : unmanaged;

    /// <summary>
    /// Where the turned image's pixels lie in the stored one, counted in pixels, so that an int holds every position
    /// an array can have: the first pixel, and the distance to the next in a turned row and in a turned column.
    /// </summary>
    internal readonly record struct Source(int First, int StepX, int StepY)
    {
        public static Source For(int width, int height, DngOrientation orientation)
        {
            if (!orientation.IsValid) return new(0, 1, width);
            int first = (orientation.FlipH ? width - 1 : 0) + (orientation.FlipV ? (height - 1) * width : 0);
            int column = orientation.FlipH ? -1 : 1, row = orientation.FlipV ? -width : width;
            return orientation.FlipD ? new(first, row, column) : new(first, column, row);
        }

        public int At(int x, int y) => First + x * StepX + y * StepY;
    }
}
