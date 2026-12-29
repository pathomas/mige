using System.Diagnostics;
using Mige.Codecs.Common;
using Mige.Core;

namespace Mige.Codecs.Avif;

/// <summary>
/// Encodes a <see cref="DecodedImage"/> to AVIF using
/// <see href="https://github.com/AOMediaCodec/libavif">AOMediaCodec/libavif</see>'s
/// <c>avifenc</c> encoder (AV1 Image File Format), backed by the libaom AV1
/// encoder. Claims the <c>"avif"</c> output format token.
/// </summary>
/// <remarks>
/// The repo holds no libavif source or binary. This encoder shells out to an
/// <c>avifenc</c> program: the one a release archive carries, or one built or
/// installed separately — see
/// <see cref="AvifEncLocator"/> for how it's located. <c>avifenc</c> doesn't
/// accept raw PPM input, so the <see cref="DecodedImage"/> is first encoded
/// to a temporary PNG (via <see cref="PngImageEncoder"/>, one of avifenc's
/// supported input formats, here hardly compressed) before being handed to <c>avifenc</c>. A 16-bit
/// image gives a 16-bit PNG, which is written at 12 bits, AVIF's limit.
/// </remarks>
public sealed class AvifImageEncoder : IImageEncoder
{
    private static readonly PngImageEncoder PngEncoder = new();

    public string Name => "Avif";

    public bool CanEncode(string format) => format.Equals("avif", StringComparison.OrdinalIgnoreCase);

    public int MaxBitDepth => 12;

    public byte[] Encode(DecodedImage image, EncodeOptions options)
    {
        image.Validate();

        string avifenc = AvifEncLocator.Resolve();

        string pngPath = Path.Combine(Path.GetTempPath(), $"mige-avif-{Guid.NewGuid():N}.png");
        string avifPath = Path.Combine(Path.GetTempPath(), $"mige-avif-{Guid.NewGuid():N}.avif");
        try
        {
            File.WriteAllBytes(pngPath, PngEncoder.EncodeTemporary(image));
            RunAvifenc(avifenc, Arguments(pngPath, avifPath, options, image.BitDepth));
            return File.ReadAllBytes(avifPath);
        }
        finally
        {
            TryDelete(pngPath);
            TryDelete(avifPath);
        }
    }

    /// <summary>The avifenc command line for a temporary PNG of <paramref name="imageBitDepth"/> bits per sample.</summary>
    internal static IReadOnlyList<string> Arguments(string pngPath, string avifPath, EncodeOptions options, int imageBitDepth)
    {
        string quality = Math.Clamp(options.Quality, 0, 100).ToString();
        List<string> arguments = ["--qcolor", quality, "--qalpha", quality];
        if (imageBitDepth > 8) arguments.AddRange(["--depth", "12"]);
        arguments.AddRange([pngPath, avifPath]);
        return arguments;
    }

    private static void RunAvifenc(string avifencPath, IReadOnlyList<string> arguments)
    {
        var psi = new ProcessStartInfo(avifencPath);
        foreach (string argument in arguments) psi.ArgumentList.Add(argument);

        var (exitCode, _, stderr) = ExternalTool.Run(psi, message => new AvifNotAvailableException(message));

        if (exitCode != 0)
        {
            throw new AvifNotAvailableException(
                $"avifenc exited with code {exitCode}: {stderr.Trim()}");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
            // Best-effort temp-file cleanup.
        }
    }
}
