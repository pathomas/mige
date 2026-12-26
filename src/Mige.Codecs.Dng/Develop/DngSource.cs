using System.Buffers.Binary;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Errors;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Tiff;

namespace Mige.Codecs.Dng.Develop;

/// <summary>Facts about a source DNG that the settings source needs, read from its container only.</summary>
public static class DngSource
{
    // TIFF SampleFormat 3: IEEE floating point.
    private const uint FloatingPoint = 3;

    /// <summary>
    /// True when the main image IFD (<see cref="DngContainer.MainIndex"/>) has <c>SampleFormat</c> 3, as a
    /// floating-point (HDR merge) DNG does. False when it has not, and when the file is missing or unreadable.
    /// </summary>
    public static bool IsFloatingPoint(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var stream = new DngStream(file, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
            return IsFloatingPoint(stream, DngContainer.Parse(stream));
        }
        // Only what a missing, unreadable or malformed file gives (end of stream is an IOException); a bug in the
        // caller or the parser surfaces instead of quietly making the file SDR.
        catch (Exception ex) when (IsUnreadable(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// The same test on a container already parsed from <paramref name="stream"/>, as the decoder has one: false when
    /// the tag cannot be read.
    /// </summary>
    public static bool IsFloatingPoint(DngStream stream, DngContainer container)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(container);
        try
        {
            if (container.MainIndex < 0 || container.MainIndex >= container.AllIfds.Count) return false;
            var entry = container.AllIfds[container.MainIndex].Find(DngTagCode.SampleFormat);
            return entry is not null && FirstValue(stream, entry, container.Header.BigEndian) == FloatingPoint;
        }
        catch (Exception ex) when (IsUnreadable(ex))
        {
            return false;
        }
    }

    private static bool IsUnreadable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or DngException;

    // SampleFormat has one value per sample (three in a linear raw DNG, which no longer fits inline); all
    // samples of a DNG share one format, so the first one is read.
    private static uint? FirstValue(DngStream stream, TiffIfdEntry entry, bool bigEndian)
    {
        if (entry.Count == 0) return null;
        if (entry.Count == 1 && entry.IsInline) return entry.GetScalarUInt(bigEndian);

        ReadOnlySpan<byte> bytes = (entry.IsInline ? entry.InlineValue : CameraProfileReader.ReadTagBytes(stream, entry)).Span;
        ulong size = entry.PayloadSize / entry.Count;
        return size switch
        {
            2 when bytes.Length >= 2 => bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes),
            4 when bytes.Length >= 4 => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes),
            _ => null,
        };
    }
}
