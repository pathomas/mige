namespace Mige.Core;

/// <summary>
/// Thrown when <see cref="ImageConverter"/> cannot complete a conversion —
/// e.g. no decoder/encoder is registered for the input/output format.
/// </summary>
public sealed class MigeConversionException : Exception
{
    public MigeConversionException(string message)
        : base(message)
    {
    }

    public MigeConversionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
