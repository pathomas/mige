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
/// mige does not build or bundle libavif. This encoder shells out to an
/// <c>avifenc</c> binary that must already be built/installed — see
/// <see cref="AvifEncLocator"/> for how it's located. <c>avifenc</c> doesn't
/// accept raw PPM input, so the <see cref="DecodedImage"/> is first encoded
/// to a temporary PNG (via <see cref="PngImageEncoder"/>, one of avifenc's
/// supported input formats) before being handed to <c>avifenc</c>.
/// </remarks>
public sealed class AvifImageEncoder : IImageEncoder
{
    private static readonly PngImageEncoder PngEncoder = new();

    public string Name => "Avif";

    public bool CanEncode(string format) => format.Equals("avif", StringComparison.OrdinalIgnoreCase);

    public byte[] Encode(DecodedImage image, EncodeOptions options)
    {
        image.Validate();

        string avifenc = AvifEncLocator.Resolve();

        string pngPath = Path.Combine(Path.GetTempPath(), $"mige-avif-{Guid.NewGuid():N}.png");
        string avifPath = Path.Combine(Path.GetTempPath(), $"mige-avif-{Guid.NewGuid():N}.avif");
        try
        {
            File.WriteAllBytes(pngPath, PngEncoder.Encode(image, options));
            RunAvifenc(avifenc, pngPath, avifPath, options);
            return File.ReadAllBytes(avifPath);
        }
        finally
        {
            TryDelete(pngPath);
            TryDelete(avifPath);
        }
    }

    private static void RunAvifenc(string avifencPath, string pngPath, string avifPath, EncodeOptions options)
    {
        int quality = Math.Clamp(options.Quality, 0, 100);

        var psi = new ProcessStartInfo(avifencPath)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("--qcolor");
        psi.ArgumentList.Add(quality.ToString());
        psi.ArgumentList.Add("--qalpha");
        psi.ArgumentList.Add(quality.ToString());
        psi.ArgumentList.Add(pngPath);
        psi.ArgumentList.Add(avifPath);

        using var process = Process.Start(psi)
            ?? throw new AvifNotAvailableException($"Failed to start '{avifencPath}'.");

        string stderr = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode != 0)
        {
            throw new AvifNotAvailableException(
                $"avifenc exited with code {process.ExitCode}: {stderr.Trim()}");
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
