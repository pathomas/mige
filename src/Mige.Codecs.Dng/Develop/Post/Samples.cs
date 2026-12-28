using System.Runtime.CompilerServices;
using Mige.Core;

namespace Mige.Codecs.Dng.Develop.Post;

/// <summary>
/// How a pixel loop reads and writes samples of one depth: <see cref="Sample8"/> or <see cref="Sample16"/>. A helper
/// picks by <see cref="DecodedImage.BitDepth"/> once and calls a method generic over both the sample and this type.
/// Both are structs, so the JIT compiles one body per depth, with these members as direct calls it can inline.
/// </summary>
/// <remarks>"Unit" values are 0..1 for the codes 0..<see cref="Max"/>.</remarks>
internal interface ISample<T> where T : unmanaged
{
    /// <summary>The highest code, which is white.</summary>
    static abstract int Max { get; }

    /// <summary>The sample's code, 0..<see cref="Max"/>.</summary>
    static abstract int ToCode(T sample);

    static abstract float ToUnit(T sample);

    static abstract double ToUnitDouble(T sample);

    /// <summary>Clamped to 0..1 and rounded to the nearest code, half away from zero (NaN gives 0).</summary>
    static abstract T FromUnit(float unit);

    /// <inheritdoc cref="FromUnit(float)"/>
    static abstract T FromUnit(double unit);

    /// <summary>The sample with this code, which must be in 0..<see cref="Max"/>: it is not clamped.</summary>
    static abstract T FromCode(int code);

    /// <summary>The image that holds <paramref name="samples"/>, without a copy.</summary>
    static abstract DecodedImage Image(int width, int height, T[] samples);
}

// The float or double type and the rounding of each expression here are part of the 8-bit output. EightBitOutputTests
// pins the input side (ToUnit and ToUnitDouble, by the bits of the planes), SamplesTests the output side: it compares
// FromUnit with the old expressions next to every rounding boundary, which few pixels of a real image come near.
internal readonly struct Sample8 : ISample<byte>
{
    public static int Max => 255;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ToCode(byte sample) => sample;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ToUnit(byte sample) => sample / 255f;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ToUnitDouble(byte sample) => sample / 255.0;

    // Math.Round(Math.Clamp(v, 0, 1) * 255.0, MidpointRounding.AwayFromZero) as a byte, without the calls, which
    // a Debug build does not inline: v * 255.0 is exact in double, so adding 0.5 and truncating rounds the same.
    // Checked against that expression for every one of the 2^32 float values.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte FromUnit(float unit)
    {
        float clamped = unit < 0f ? 0f : unit > 1f ? 1f : unit; // NaN stays NaN, and the conversion makes it 0
        return (byte)(int)(clamped * 255.0 + 0.5);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte FromUnit(double unit) =>
        (byte)Math.Clamp(Math.Round(unit * 255, MidpointRounding.AwayFromZero), 0, 255);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte FromCode(int code) => (byte)code;

    public static DecodedImage Image(int width, int height, byte[] samples) => new(width, height, samples);
}

internal readonly struct Sample16 : ISample<ushort>
{
    public static int Max => 65535;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ToCode(ushort sample) => sample;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ToUnit(ushort sample) => sample / 65535f;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ToUnitDouble(ushort sample) => sample / 65535.0;

    // As Sample8: a float times 65535 is exact in double too.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort FromUnit(float unit)
    {
        float clamped = unit < 0f ? 0f : unit > 1f ? 1f : unit;
        return (ushort)(int)(clamped * 65535.0 + 0.5);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort FromUnit(double unit) =>
        (ushort)Math.Clamp(Math.Round(unit * 65535, MidpointRounding.AwayFromZero), 0, 65535);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort FromCode(int code) => (ushort)code;

    public static DecodedImage Image(int width, int height, ushort[] samples) => new(width, height, samples);
}
