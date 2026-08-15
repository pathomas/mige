namespace Mige.Codecs.LibRaw;

/// <summary>
/// Thrown when the <c>dcraw_emu</c> executable (from
/// <see href="https://www.libraw.org/">LibRaw</see>) cannot be located, or
/// exits with a failure when invoked.
/// </summary>
public sealed class LibRawNotAvailableException(string message) : Exception(message);
