namespace Mige.Core;

/// <summary>
/// Thrown when <see cref="ImageConverter"/> cannot complete a conversion —
/// e.g. no decoder/encoder is registered for the input/output format.
/// </summary>
public sealed class MigeConversionException(string message) : Exception(message);
