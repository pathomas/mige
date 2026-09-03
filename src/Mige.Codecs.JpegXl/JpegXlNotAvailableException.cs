namespace Mige.Codecs.JpegXl;

/// <summary>
/// Thrown when the <c>cjxl</c> executable cannot be located or fails.
/// </summary>
public sealed class JpegXlNotAvailableException(string message) : Exception(message);
