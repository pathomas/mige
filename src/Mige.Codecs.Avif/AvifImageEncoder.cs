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
/// The PNG says nothing about the colour space. One that is not sRGB goes to
/// <c>avifenc</c> as an option: the codes of Display P3 and Rec.2020, or the
/// ICC profile of a space that has no codes.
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
        string? iccPath = image.ColorSpace is RgbColorSpace.AdobeRgb or RgbColorSpace.ProPhotoRgb
            ? Path.Combine(Path.GetTempPath(), $"mige-avif-{Guid.NewGuid():N}.icc")
            : null;
        try
        {
            if (iccPath is not null) File.WriteAllBytes(iccPath, IccProfile.For(image.ColorSpace));
            File.WriteAllBytes(pngPath, PngEncoder.EncodeTemporary(image));
            RunAvifenc(avifenc, Arguments(pngPath, avifPath, options, image.BitDepth, image.ColorSpace, iccPath));
            return File.ReadAllBytes(avifPath);
        }
        finally
        {
            TryDelete(pngPath);
            TryDelete(avifPath);
            if (iccPath is not null) TryDelete(iccPath);
        }
    }

    /// <summary>The avifenc command line for a temporary PNG of <paramref name="imageBitDepth"/> bits per sample.</summary>
    /// <param name="iccPath">The file with the profile of a space that has no codes; else null.</param>
    internal static IReadOnlyList<string> Arguments(
        string pngPath, string avifPath, EncodeOptions options, int imageBitDepth,
        RgbColorSpace space = RgbColorSpace.Srgb, string? iccPath = null)
    {
        string quality = Math.Clamp(options.Quality, 0, 100).ToString();
        List<string> arguments = ["--qcolor", quality, "--qalpha", quality];
        if (imageBitDepth > 8) arguments.AddRange(["--depth", "12"]);

        // Primaries, curve and matrix. 6 (BT.601) is the matrix that avifenc uses for sRGB too. With a profile it writes
        // 2/2/6: the primaries and the curve are then unspecified, so nothing contradicts the profile.
        if (iccPath is not null) arguments.AddRange(["--icc", iccPath]);
        else if (space == RgbColorSpace.DisplayP3) arguments.AddRange(["--cicp", "12/13/6"]);
        else if (space == RgbColorSpace.Rec2020) arguments.AddRange(["--cicp", "9/1/6"]);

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
