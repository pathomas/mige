using Mige.Core;

namespace Mige.Cli;

internal static class BitDepthOption
{
    /// <summary>
    /// Removes <c>--bit-depth 8|16</c> from <paramref name="args"/>.
    /// <paramref name="bitDepth"/> is 8 when it is absent.
    /// </summary>
    internal static bool TryExtract(ref string[] args, out int bitDepth, out string? error)
    {
        bitDepth = 8;
        error = null;
        var rest = new List<string>(args.Length);
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] != "--bit-depth")
            {
                rest.Add(args[i]);
                continue;
            }

            string? value = i + 1 < args.Length ? args[++i] : null;
            if (value is not ("8" or "16"))
            {
                error = "--bit-depth requires 8 or 16, e.g. --bit-depth 16";
                return false;
            }
            bitDepth = value == "16" ? 16 : 8;
        }

        args = [.. rest];
        return true;
    }

    /// <summary>
    /// Checks <paramref name="bitDepth"/> against what <paramref name="format"/> holds: false with a usage
    /// <paramref name="error"/> when that is only 8 bits, or true with a <paramref name="note"/> when it is
    /// between 8 and 16. An unknown format gives neither; the converter reports it.
    /// </summary>
    internal static bool Check(int bitDepth, string format, EncoderRegistry encoders, out string? error, out string? note)
    {
        error = note = null;
        if (bitDepth <= 8 || encoders.Resolve(format) is not { } encoder) return true;

        string name = format.ToLowerInvariant();
        int most = encoder.MaxBitDepth;
        if (most <= 8)
        {
            error = $"--bit-depth {bitDepth} needs a format that holds more than 8 bits ({string.Join(", ", DeepFormats(encoders))}), not {name}";
            return false;
        }

        if (most < bitDepth) note = $"{name} holds at most {most} bits per channel; writing at most {most}";
        return true;
    }

    /// <summary>The built-in formats that hold more than 8 bits.</summary>
    internal static IEnumerable<string> DeepFormats(EncoderRegistry encoders) =>
        Program.BuiltInFormats.Where(f => encoders.Resolve(f) is { MaxBitDepth: > 8 });
}
