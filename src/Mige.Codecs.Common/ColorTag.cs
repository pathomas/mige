using System.Buffers.Binary;
using System.IO.Compression;
using Mige.Core;
using SkiaSharp;

namespace Mige.Codecs.Common;

/// <summary>Finds what a JPEG, PNG or WebP file says about the colour space of its numbers.</summary>
/// <remarks>
/// Not with Skia's codec: it gives sRGB for a file without a profile and for one whose profile it cannot use, and it
/// does not know the <c>cICP</c> chunk of a PNG.
/// </remarks>
internal static class ColorTag
{
    /// <summary>A profile longer than this is not read. The largest usual ones, for printers, have a few megabytes.</summary>
    internal const int MaxProfile = 16 << 20;

    /// <summary>
    /// The colour space, or null when the file says nothing (also when it is of another format or cut off before the
    /// image). When it says something that cannot be used, <c>Problem</c> is the reason. The stream stays where it was.
    /// </summary>
    /// <param name="stream">Must be able to seek.</param>
    /// <param name="tables">Whether the file has a good ICC profile with tables, which Skia may use itself.</param>
    public static (SKColorSpace? Space, string? Problem) Read(Stream stream, out bool tables)
    {
        long origin = stream.Position;
        tables = false;
        try
        {
            Span<byte> start = stackalloc byte[12];
            start = start[..stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false)];
            if (start.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
            {
                stream.Position = origin + 2;
                return (ReadJpeg(stream), null);
            }

            if (start.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]))
            {
                stream.Position = origin + 8;
                return (ReadPng(stream, ref tables), null);
            }

            return start.StartsWith("RIFF"u8) && start.EndsWith("WEBP"u8) ? (ReadWebP(stream), null) : default;
        }
        catch (InvalidDataException ex)
        {
            tables |= ex.Message == ColorConversion.TableProfile;
            return (null, ex.Message);
        }
        finally
        {
            stream.Position = origin;
        }
    }

    /// <summary>The profile is in APP2 segments, in pieces with a number and their count, before the first scan.</summary>
    private static SKColorSpace? ReadJpeg(Stream stream)
    {
        int components = 3;
        var pieces = new List<byte[]>(); // each with its number and the count in front
        Span<byte> two = stackalloc byte[2];
        while (NextMarker(stream) is var marker and not (-1 or 0xD9 or 0xDA)) // the end, EOI or SOS
        {
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7)) continue; // these have no length
            if (stream.ReadAtLeast(two, 2, throwOnEndOfStream: false) < 2) break;
            int length = BinaryPrimitives.ReadUInt16BigEndian(two) - 2;
            if (length < 0) break;
            long next = stream.Position + length;
            // The frame header: depth, height, width and the number of components.
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC) && length >= 6) components = ReadBytes(stream, 6)[5];
            if (marker == 0xE2 && length >= 14 && pieces.Count <= byte.MaxValue) // one too many is enough to refuse them
            {
                byte[] data = ReadBytes(stream, length);
                if (data.AsSpan().StartsWith("ICC_PROFILE\0"u8)) pieces.Add(data[12..]);
            }

            stream.Position = next;
        }

        if (pieces.Count == 0) return null;
        pieces.Sort((a, b) => a[0].CompareTo(b[0]));
        for (int i = 0; i < pieces.Count; i++)
        {
            if (pieces[i][0] != i + 1 || pieces[i][1] != pieces.Count) throw Damaged();
        }

        if (components == 4) throw new InvalidDataException("the image is a CMYK one");
        return ColorConversion.ReadIcc([.. pieces.SelectMany(p => p[2..])], grey: components == 1);
    }

    /// <summary>The next marker, after any fill bytes, or -1 at the end of the file.</summary>
    private static int NextMarker(Stream stream)
    {
        int value;
        do
        {
            while ((value = stream.ReadByte()) is not (0xFF or -1)) { }
            while (value == 0xFF) value = stream.ReadByte();
        }
        while (value == 0);
        return value;
    }

    /// <summary>
    /// By precedence: <c>cICP</c>, <c>iCCP</c>, <c>sRGB</c>, and <c>gAMA</c> with <c>cHRM</c>; either of the last two
    /// alone says too little. The first of them that is there decides, also when it cannot be used; only <c>cICP</c>
    /// codes that mige does not know leave it to the others.
    /// </summary>
    private static SKColorSpace? ReadPng(Stream stream, ref bool tables)
    {
        byte[]? header = null, cicp = null, icc = null, srgb = null, gamma = null, chroma = null;
        Span<byte> head = stackalloc byte[8];
        while (stream.ReadAtLeast(head, 8, throwOnEndOfStream: false) == 8
            && !head[4..].SequenceEqual("IDAT"u8) && !head[4..].SequenceEqual("IEND"u8))
        {
            long length = BinaryPrimitives.ReadUInt32BigEndian(head);
            if (length + 4 > stream.Length - stream.Position) break;
            long next = stream.Position + length + 4;
            if (head[4..].SequenceEqual("IHDR"u8)) header ??= ReadBytes(stream, length);
            else if (head[4..].SequenceEqual("cICP"u8)) cicp ??= ReadBytes(stream, length);
            else if (head[4..].SequenceEqual("iCCP"u8)) icc ??= ReadBytes(stream, length);
            else if (head[4..].SequenceEqual("sRGB"u8)) srgb ??= [];
            else if (head[4..].SequenceEqual("gAMA"u8)) gamma ??= ReadBytes(stream, length);
            else if (head[4..].SequenceEqual("cHRM"u8)) chroma ??= ReadBytes(stream, length);
            stream.Position = next;
        }

        bool grey = header is [.., 0 or 4, _, _, _];
        if (cicp is not null)
        {
            // Primaries, curve, matrix (0: the numbers are RGB) and 1 for the full range.
            SKColorSpace? space = cicp is [_, _, 0, 1] ? ColorConversion.FromCicp(cicp[0], cicp[1]) : null;
            if (space is not null)
            {
                tables = icc is not null && HasTables(icc, grey);
                return space;
            }
        }

        if (icc is not null) return ColorConversion.ReadIcc(Unpack(icc), grey);
        if (srgb is not null) return ColorConversion.Skia(RgbColorSpace.Srgb);
        if (gamma is not null && chroma is not null) return FromGamma(gamma, chroma);
        return cicp is null ? null : throw new InvalidDataException($"mige does not know the cICP codes {string.Join('/', cicp.Take(4))}");
    }

    private static bool HasTables(byte[] iccp, bool grey)
    {
        try
        {
            ColorConversion.ReadIcc(Unpack(iccp), grey);
            return false;
        }
        catch (InvalidDataException ex)
        {
            return ex.Message == ColorConversion.TableProfile;
        }
    }

    /// <summary>
    /// The profile in an <c>iCCP</c> chunk, after a name of 1 to 79 characters that ends in a zero, and the compression
    /// method, 0.
    /// </summary>
    private static byte[] Unpack(byte[] chunk)
    {
        int name = Array.IndexOf(chunk, (byte)0);
        if (name is < 1 or > 79 || name + 1 >= chunk.Length || chunk[name + 1] != 0) throw Damaged();
        using var zlib = new ZLibStream(new MemoryStream(chunk, name + 2, chunk.Length - name - 2), CompressionMode.Decompress);
        var profile = new MemoryStream();
        var buffer = new byte[4096];
        try
        {
            for (int read; profile.Length <= MaxProfile && (read = zlib.Read(buffer)) > 0;) profile.Write(buffer, 0, read);
        }
        // zlib's own exception is an IOException that is not public, and the texts speak of archive entries.
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw Damaged();
        }

        return profile.Length <= MaxProfile ? profile.ToArray() : throw TooLarge();
    }

    /// <summary>The values are multiplied by 100000: 1/gamma, and x and y of white, red, green and blue.</summary>
    private static SKColorSpace FromGamma(byte[] gamma, byte[] chroma)
    {
        if (gamma.Length != 4 || chroma.Length != 32 || At(gamma, 0) == 0) throw Damaged();
        if (IsSrgb(gamma, chroma)) return ColorConversion.Skia(RgbColorSpace.Srgb);
        // The usual whites, from tungsten light to blue sky, are well inside this.
        if (At(chroma, 0) is not (>= 0.2f and <= 0.6f) || At(chroma, 1) is not (>= 0.2f and <= 0.6f)) throw Damaged();
        var primaries = new SKColorSpacePrimaries(
            At(chroma, 2), At(chroma, 3), At(chroma, 4), At(chroma, 5), At(chroma, 6), At(chroma, 7), At(chroma, 0), At(chroma, 1));
        if (!primaries.ToColorSpaceXyz(out SKColorSpaceXyz toXyz)) throw Damaged();
        return SKColorSpace.CreateRgb(new SKColorSpaceTransferFn(1 / At(gamma, 0), 1, 0, 0, 0, 0, 0), toXyz) ?? throw Damaged();

        static float At(byte[] data, int index) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4 * index)) / 100000f;
    }

    /// <summary>Whether these are the numbers that the PNG standard gives to writers of sRGB, as programs round them.</summary>
    private static bool IsSrgb(byte[] gamma, byte[] chroma)
    {
        ReadOnlySpan<uint> srgb = [31270, 32900, 64000, 33000, 30000, 60000, 15000, 6000];
        for (int i = 0; i < srgb.Length; i++)
        {
            if (Math.Abs((long)BinaryPrimitives.ReadUInt32BigEndian(chroma.AsSpan(4 * i)) - srgb[i]) > 100) return false;
        }

        return Math.Abs((long)BinaryPrimitives.ReadUInt32BigEndian(gamma) - 45455) <= 50;
    }

    /// <summary>The profile is the <c>ICCP</c> chunk, which comes before the image.</summary>
    private static SKColorSpace? ReadWebP(Stream stream)
    {
        bool announced = false;
        Span<byte> head = stackalloc byte[8];
        while (stream.ReadAtLeast(head, 8, throwOnEndOfStream: false) == 8)
        {
            long length = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
            if (head[..4].SequenceEqual("ICCP"u8))
            {
                // Skia ignores it without the flag.
                if (!announced) throw new InvalidDataException("the header of the file does not mention it");
                return ColorConversion.ReadIcc(ReadBytes(stream, length), grey: false);
            }

            if (head[..4].SequenceEqual("VP8 "u8) || head[..4].SequenceEqual("VP8L"u8) || head[..4].SequenceEqual("ANMF"u8)) break;
            if (length > stream.Length - stream.Position) break;
            long next = stream.Position + length + length % 2;
            if (head[..4].SequenceEqual("VP8X"u8)) announced = (stream.ReadByte() & 0x20) != 0;
            stream.Position = next;
        }

        return null;
    }

    private static byte[] ReadBytes(Stream stream, long length)
    {
        if (length > MaxProfile) throw TooLarge();
        if (length > stream.Length - stream.Position) throw Damaged();
        var data = new byte[length];
        stream.ReadExactly(data);
        return data;
    }

    private static InvalidDataException Damaged() => new(ColorConversion.DamagedProfile);

    private static InvalidDataException TooLarge() => new("it is too large");
}
