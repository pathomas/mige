namespace Mige.Core;

/// <summary>
/// A decoded, fully-rendered image ready for encoding: an 8-bit RGB24
/// (interleaved R, G, B, no alpha) pixel buffer, row-major, top-to-bottom.
/// This is the common currency between every <see cref="IImageDecoder"/> and
/// every <see cref="IImageEncoder"/> in Mige.
/// </summary>
/// <param name="Width">Image width in pixels.</param>
/// <param name="Height">Image height in pixels.</param>
/// <param name="Pixels">
/// Interleaved R, G, B bytes, row-major. Must be exactly
/// <c>Width * Height * 3</c> bytes long.
/// </param>
public sealed record DecodedImage(int Width, int Height, byte[] Pixels)
{
    /// <summary>Validates that <see cref="Pixels"/> matches <see cref="Width"/>/<see cref="Height"/>.</summary>
    public void Validate()
    {
        if (Width <= 0) throw new ArgumentOutOfRangeException(nameof(Width), Width, "Width must be positive.");
        if (Height <= 0) throw new ArgumentOutOfRangeException(nameof(Height), Height, "Height must be positive.");

        long expected = (long)Width * Height * 3;
        if (Pixels.LongLength != expected)
        {
            throw new ArgumentException(
                $"Pixels buffer length {Pixels.LongLength} does not match {Width}x{Height} RGB24 ({expected} bytes).",
                nameof(Pixels));
        }
    }
}
