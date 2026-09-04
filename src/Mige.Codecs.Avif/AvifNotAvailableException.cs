namespace Mige.Codecs.Avif;

/// <summary>
/// Thrown when the <c>avifenc</c> executable (from
/// <see href="https://github.com/AOMediaCodec/libavif">AOMediaCodec/libavif</see>)
/// cannot be located, or exits with a failure when invoked.
/// </summary>
public sealed class AvifNotAvailableException(string message) : Exception(message);
