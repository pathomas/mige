namespace Mige.Codecs.Jpegli;

/// <summary>
/// Thrown when the <c>cjpegli</c> executable (from
/// <see href="https://github.com/google/jpegli">google/jpegli</see>) cannot
/// be located, or exits with a failure when invoked.
/// </summary>
public sealed class JpegliNotAvailableException(string message) : Exception(message);
