namespace Mige.Codecs.Heif;

/// <summary>
/// Thrown when the <c>heif-dec</c> executable (from
/// <see href="https://github.com/strukturag/libheif">libheif</see>) cannot
/// be located, or exits with a failure when invoked.
/// </summary>
public sealed class HeifNotAvailableException(string message) : Exception(message);
