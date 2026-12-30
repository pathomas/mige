namespace Mige.Core;

/// <summary>
/// A decoded, fully-rendered image ready for encoding: interleaved R, G, B
/// samples (no alpha), row-major, top-to-bottom, of either 8 or 16 bits. This
/// is the common currency between every <see cref="IImageDecoder"/> and every
/// <see cref="IImageEncoder"/> in Mige.
/// </summary>
/// <remarks>
/// <see cref="BitDepth"/> says which of <see cref="Pixels"/> and
/// <see cref="Pixels16"/> holds the samples; reading the other one throws, so
/// code that knows only 8 bits fails instead of losing precision silently.
/// Deconstructing reads <see cref="Pixels"/>, so it throws at 16 bits too. Two
/// images are equal when their size, colour space and <see cref="ColorSpaceNoted"/> are and they hold the same array instance.
/// </remarks>
/// <param name="Width">Image width in pixels.</param>
/// <param name="Height">Image height in pixels.</param>
/// <param name="Pixels">
/// The samples of an 8-bit image, one byte each. Must be exactly
/// <c>Width * Height * 3</c> long.
/// </param>
public sealed record DecodedImage(int Width, int Height, byte[] Pixels)
{
    // Exactly one is set, unless a caller passed a null byte array.
    private readonly byte[]? _pixels = Pixels;
    private readonly ushort[]? _pixels16;

    /// <summary>Creates a 16-bit image.</summary>
    /// <param name="width">Image width in pixels.</param>
    /// <param name="height">Image height in pixels.</param>
    /// <param name="pixels16">The samples, 0 to 65535. Must be exactly <c>width * height * 3</c> long.</param>
    public DecodedImage(int width, int height, ushort[] pixels16) : this(width, height, (byte[])null!) => Pixels16 = pixels16;

    /// <summary>Bits per sample: 8 or 16.</summary>
    public int BitDepth => _pixels16 is null ? 8 : 16;

    /// <summary>The colour space of the samples; sRGB unless a decoder says otherwise.</summary>
    public RgbColorSpace ColorSpace { get; init; } = RgbColorSpace.Srgb;

    /// <summary>
    /// Whether the decoder has given a note of its own that says why the image is not in the space asked for. Then
    /// <see cref="ImageConverter"/> gives none.
    /// </summary>
    public bool ColorSpaceNoted { get; init; }

    /// <summary>The samples of an 8-bit image. Setting it (<c>with</c>) makes the image 8-bit.</summary>
    /// <exception cref="InvalidOperationException">The image is 16-bit: use <see cref="Pixels16"/>.</exception>
    public byte[] Pixels
    {
        get => _pixels16 is null ? _pixels! : throw new InvalidOperationException("This image has 16 bits per sample: use Pixels16.");
        init => (_pixels, _pixels16) = (value, null);
    }

    /// <summary>The samples of a 16-bit image, 0 to 65535. Setting it (<c>with</c>) makes the image 16-bit.</summary>
    /// <exception cref="InvalidOperationException">The image is 8-bit: use <see cref="Pixels"/>.</exception>
    public ushort[] Pixels16
    {
        get => _pixels16 ?? throw new InvalidOperationException("This image has 8 bits per sample: use Pixels.");
        init => (_pixels, _pixels16) = (null, value ?? throw new ArgumentNullException(nameof(Pixels16)));
    }

    /// <summary>Validates that the samples match <see cref="Width"/>/<see cref="Height"/>.</summary>
    public void Validate()
    {
        if (Width <= 0) throw new ArgumentOutOfRangeException(nameof(Width), Width, "Width must be positive.");
        if (Height <= 0) throw new ArgumentOutOfRangeException(nameof(Height), Height, "Height must be positive.");

        long expected = (long)Width * Height * 3;
        if (_pixels16 is not null)
        {
            if (_pixels16.LongLength != expected)
            {
                throw new ArgumentException(
                    $"Pixels16 buffer length {_pixels16.LongLength} does not match {Width}x{Height} 16-bit RGB ({expected} samples).",
                    nameof(Pixels16));
            }
        }
        else if (Pixels.LongLength != expected)
        {
            throw new ArgumentException(
                $"Pixels buffer length {Pixels.LongLength} does not match {Width}x{Height} RGB24 ({expected} bytes).",
                nameof(Pixels));
        }
    }

    // By hand: the generated one reads both Pixels and Pixels16, and one of them always throws.
    public override string ToString() => $"DecodedImage {{ Width = {Width}, Height = {Height}, BitDepth = {BitDepth}, ColorSpace = {ColorSpace} }}";
}
