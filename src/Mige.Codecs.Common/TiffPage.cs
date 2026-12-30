using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using BitMiracle.LibTiff.Classic;
using Mige.Core;
using SkiaSharp;

namespace Mige.Codecs.Common;

/// <summary>
/// One image (IFD) of a TIFF file. It reads and checks the tags itself, and has LibTiff.NET only unpack the strips or
/// tiles.
/// </summary>
/// <remarks>
/// LibTiff.NET reserves memory for whatever a tag asks for, and goes on with zeros when it cannot read one. So it never
/// sees the directory of the file, but one with only the tags it needs, which have been checked.
/// <para>What is wrong with the file is an <see cref="InvalidDataException"/> with a message for the user.</para>
/// </remarks>
internal sealed class TiffPage
{
    private const ushort Width = 256, Height = 257, BitsPerSample = 258, CompressionTag = 259, PhotometricTag = 262, FillOrder = 266, StripOffsets = 273,
        SamplesPerPixel = 277, RowsPerStrip = 278, StripByteCounts = 279, PlanarConfiguration = 284, PredictorTag = 317, ColorMap = 320,
        TileWidth = 322, TileLength = 323, TileOffsets = 324, TileByteCounts = 325, InkSet = 332, ExtraSamples = 338, SampleFormat = 339,
        YCbCrCoefficients = 529, YCbCrSubSampling = 530, ReferenceBlackWhite = 532, IccProfile = 34675;

    /// <summary>What LibTiff.NET needs to unpack an image: the tags for that, with the options of the two fax kinds and JPEGTables.</summary>
    private static readonly HashSet<ushort> ForLibrary =
    [
        Width, Height, BitsPerSample, CompressionTag, PhotometricTag, FillOrder, StripOffsets, SamplesPerPixel, RowsPerStrip, StripByteCounts,
        PlanarConfiguration, 292, 293, PredictorTag, ColorMap, TileWidth, TileLength, TileOffsets, TileByteCounts, 347, YCbCrSubSampling,
    ];

    private const int None = 1, Fax3 = 3, Fax4 = 4, Lzw = 5, Jpeg = 7, AdobeDeflate = 8, PackBits = 32773, Deflate = 32946;
    private const int WhiteIsZero = 0, BlackIsZero = 1, Rgb = 2, Palette = 3, TransparencyMask = 4, Separated = 5, YCbCr = 6, Cfa = 32803, LinearRaw = 34892;

    /// <summary>No compression but the two for fax makes data more than this many times smaller. LZW comes nearest, with 1335.</summary>
    private const int MaxRatio = 1400;

    /// <summary>A fax row can be one bit, however long it is, and the library reserves 16 bytes for each of its pixels.</summary>
    private const int MaxFaxWidth = 1 << 17;

    /// <summary>A larger strip is unpacked in pieces, so that it is not in memory twice.</summary>
    private const int MaxStrip = 16 << 20;

    /// <summary>The size of such a piece, at least one row. What is not compressed is always read in pieces.</summary>
    private const int MaxPiece = 1 << 20;

    // A camera RAW has up to four.
    private const int MaxSubIfds = 16;

    /// <param name="Count">The number of values; more than any file holds when it does not fit in 60 bits.</param>
    /// <param name="At">Where the values are, in the entry or elsewhere.</param>
    /// <param name="Raw">The entry as it is in the file.</param>
    private readonly record struct Entry(ushort Type, long Count, long At, byte[] Raw)
    {
        public int Size => Type switch { 1 or 2 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 or 11 or 13 => 4, 5 or 10 or 12 or 16 or 17 or 18 => 8, _ => 0 };
    }

    private readonly Stream _file;
    private readonly bool _big, _bigTiff;
    private readonly SortedDictionary<ushort, Entry> _entries = [];

    // Set by Check. A unit is a strip or a tile.
    private int _compression, _width, _height, _bits, _samples, _colours, _photometric, _planes, _alpha, _unitWidth, _unitHeight, _rowBytes;
    private bool _tiled, _rgbFromLibrary;

    private TiffPage(Stream file, bool big, bool bigTiff) => (_file, _big, _bigTiff) = (file, big, bigTiff);

    // ---- The file ----

    /// <summary>Whether a file starts as a TIFF or a BigTIFF.</summary>
    /// <param name="header">Its first 16 bytes, or all when it is shorter.</param>
    public static bool IsTiff(ReadOnlySpan<byte> header) =>
        (header.Length >= 8 && (header.StartsWith("II*\0"u8) || header.StartsWith("MM\0*"u8)))
        || (header.Length >= 16 && (header.StartsWith("II+\0\u0008\0\0\0"u8) || header.StartsWith("MM\0+\0\u0008\0\0"u8)));

    /// <summary>The full images of a file, at least one: not the small copies and the masks.</summary>
    public static List<TiffPage> ReadImages(Stream file)
    {
        file.Position = 0;
        byte[] header = new byte[16];
        int length = file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        if (!IsTiff(header.AsSpan(0, length))) throw new InvalidDataException("this is not a TIFF file");
        bool big = header[0] == 'M', bigTiff = header[big ? 3 : 2] == 43;
        // LibTiff.NET takes the wrong bytes of such a file.
        if (big && bigTiff) throw new InvalidDataException("a big-endian BigTIFF is not supported");

        long next = bigTiff ? Clamp(UInt64(header.AsSpan(8), big)) : UInt32(header.AsSpan(4), big);
        // A CR2 has a mark after the header, and its first IFD right behind that. A picture can start with the same two bytes.
        bool raw = !bigTiff && next == 16 && header.AsSpan(8).StartsWith("CR"u8);
        if (next == 0) throw Damaged("it holds no image");

        var pages = new List<TiffPage>();
        var seen = new HashSet<long>();
        while (next != 0)
        {
            if (!seen.Add(next)) throw Damaged("its list of images has no end");
            var page = new TiffPage(file, big, bigTiff);
            if (!page.TryRead(next, out next)) throw Damaged("the directory of an image is not complete");
            pages.Add(page);
        }

        if (raw || pages.Any(page => page.IsRaw || page.SubIfds().Any(sub => sub.IsRaw)))
        {
            throw new InvalidDataException("this is a camera RAW file, not a picture; mige reads one by the extension of its kind (.cr2, .nef, .arw, ...)");
        }

        List<TiffPage> images = pages.FindAll(page => page.IsFull);
        return images.Count > 0 ? images
            : throw new InvalidDataException("the file holds no full picture, only small copies or masks; it may be a camera RAW file with another extension");
    }

    private bool TryRead(long at, out long next)
    {
        next = 0;
        int countSize = _bigTiff ? 8 : 2, slot = _bigTiff ? 8 : 4, entrySize = 4 + 2 * slot;
        if (at > _file.Length - countSize) return false;
        long count = Number(Read(at, countSize));
        at += countSize;
        if (count > ushort.MaxValue || count * entrySize > _file.Length - at) return false;

        byte[] table = Read(at, (int)count * entrySize);
        for (int i = 0; i < count; i++)
        {
            byte[] raw = table.AsSpan(i * entrySize, entrySize).ToArray();
            var entry = new Entry(UInt16(raw.AsSpan(2), _big), Number(raw.AsSpan(4, slot)), at + i * entrySize + 4 + slot, raw);
            if (entry.Count * entry.Size > slot) entry = entry with { At = Number(raw.AsSpan(4 + slot)) };
            _entries.TryAdd(UInt16(raw, _big), entry);
        }

        // Some writers leave the last offset, 0, away.
        at += table.Length;
        if (at <= _file.Length - slot) next = Number(Read(at, slot));
        return true;
    }

    private bool IsRaw => First(PhotometricTag) is Cfa or LinearRaw;

    // NewSubfileType: 1 is a smaller copy, 4 a mask. SubfileType, the old one: 2 is a smaller copy.
    private bool IsFull => ((First(254) ?? 0) & 5) == 0 && First(255) != 2 && First(PhotometricTag) != TransparencyMask;

    // Those that cannot be read are no reason to refuse the picture.
    private IEnumerable<TiffPage> SubIfds()
    {
        foreach (long at in (TryValues(330) ?? []).Take(MaxSubIfds))
        {
            var sub = new TiffPage(_file, _big, _bigTiff);
            if (at > 0 && sub.TryRead(at, out _)) yield return sub;
        }
    }

    // ---- The tags ----

    private bool IsInFile(Entry entry) => entry.At <= _file.Length && entry.Count * entry.Size <= _file.Length - entry.At;

    /// <summary>The whole numbers of a tag; null when it is not there, holds other values or lies outside the file.</summary>
    private long[]? TryValues(ushort tag)
    {
        if (!_entries.TryGetValue(tag, out Entry entry) || entry.Type is not (1 or 3 or 4 or 13 or 16 or 18) || entry.Count == 0 || !IsInFile(entry)) return null;
        byte[] bytes = Read(entry.At, checked((int)(entry.Count * entry.Size)));
        var values = new long[entry.Count];
        for (int i = 0; i < values.Length; i++) values[i] = Number(bytes.AsSpan(i * entry.Size, entry.Size));
        return values;
    }

    private long? First(ushort tag) => TryValues(tag)?[0];

    /// <summary>The whole numbers of a tag, or null when it is not there.</summary>
    private long[]? Values(ushort tag) => TryValues(tag) ?? (_entries.ContainsKey(tag) ? throw Damaged($"tag {tag} cannot be read") : null);

    private long One(ushort tag, long missing) => Values(tag)?[0] ?? missing;

    private long Required(ushort tag, string name) => Values(tag)?[0] ?? throw Damaged($"{name} is missing");

    /// <summary>The fractions of a tag; <paramref name="missing"/> when there are not as many good ones.</summary>
    private double[] Fractions(ushort tag, double[] missing)
    {
        if (!_entries.TryGetValue(tag, out Entry entry) || entry.Type != 5 || entry.Count != missing.Length || !IsInFile(entry)) return missing;
        byte[] bytes = Read(entry.At, missing.Length * 8);
        double[] values = [.. Enumerable.Range(0, missing.Length).Select(i => UInt32(bytes.AsSpan(i * 8), _big) / (double)UInt32(bytes.AsSpan(i * 8 + 4), _big))];
        return values.All(double.IsFinite) ? values : missing;
    }

    /// <summary>The length of the ICC profile, or 0 without one.</summary>
    public long ProfileLength => _entries.TryGetValue(IccProfile, out Entry entry) ? entry.Count : 0;

    /// <summary>The ICC profile, or null without one. One that lies outside the file is empty, so it counts as damaged.</summary>
    public byte[]? ReadProfile() =>
        !_entries.TryGetValue(IccProfile, out Entry entry) ? null
        : entry.Size == 1 && IsInFile(entry) ? Read(entry.At, checked((int)entry.Count)) : [];

    private byte[] Read(long at, int length)
    {
        byte[] bytes = new byte[length];
        _file.Position = at;
        _file.ReadExactly(bytes);
        return bytes;
    }

    private long Number(ReadOnlySpan<byte> bytes) => bytes.Length switch
    {
        1 => bytes[0],
        2 => UInt16(bytes, _big),
        4 => UInt32(bytes, _big),
        _ => Clamp(UInt64(bytes, _big)),
    };

    private static ushort UInt16(ReadOnlySpan<byte> bytes, bool big) =>
        big ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes);

    private static uint UInt32(ReadOnlySpan<byte> bytes, bool big) =>
        big ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);

    private static ulong UInt64(ReadOnlySpan<byte> bytes, bool big) =>
        big ? BinaryPrimitives.ReadUInt64BigEndian(bytes) : BinaryPrimitives.ReadUInt64LittleEndian(bytes);

    // More than any file has, and still eight times that fits in a long.
    private static long Clamp(ulong value) => (long)Math.Min(value, 1UL << 59);

    private static InvalidDataException Damaged(string detail) => new($"the file is damaged: {detail}");

    // ---- The kind of image ----

    /// <summary>Whether it is a grey image, which a profile for grey fits too.</summary>
    public bool IsGrey => _photometric is WhiteIsZero or BlackIsZero;

    /// <summary>Checks that the image is of a kind that can be read, and that its strips or tiles can be there.</summary>
    /// <exception cref="InvalidDataException">It is not. The message names the property.</exception>
    public void Check()
    {
        long width = Required(Width, "the width"), height = Required(Height, "the height");
        _photometric = (int)Math.Min(int.MaxValue, Values(PhotometricTag)?[0] ?? throw NotSupported("a picture without a photometric interpretation"));
        if (_photometric is not (WhiteIsZero or BlackIsZero or Rgb or Palette or YCbCr)) throw NotSupported(PhotometricName());

        long compression = One(CompressionTag, None);
        if (compression is not (None or Fax3 or Fax4 or Lzw or Jpeg or AdobeDeflate or PackBits or Deflate)) throw NotSupported(CompressionName(compression));
        if (compression is Lzw or AdobeDeflate or Deflate && One(PredictorTag, 1) is not (1 or 2) and var predictor) throw NotSupported($"predictor {predictor}");

        // 4 is "undefined", which the standard says to read as if the tag were not there.
        foreach (long format in Values(SampleFormat) ?? [])
        {
            if (format is not (1 or 4)) throw NotSupported(format switch { 2 => "signed samples", 3 => "floating point samples", _ => $"sample format {format}" });
        }

        _compression = (int)compression;
        CheckSamples(compression);
        CheckSize(width, height, compression);
        if (_photometric == Palette && Values(ColorMap)?.Length != 3 << _bits) throw Damaged("its palette is missing or not complete");
    }

    private void CheckSamples(long compression)
    {
        long[] depths = Values(BitsPerSample) ?? [1];
        if (depths.Any(bits => bits != depths[0])) throw NotSupported("samples of different depths");
        bool deep = _photometric is not (Palette or YCbCr), shallow = _photometric is not (Rgb or YCbCr);
        if (!(depths[0] == 8 || (deep && depths[0] == 16) || (shallow && depths[0] is 1 or 2 or 4)))
        {
            throw NotSupported($"{depths[0]} bits per sample in {(IsGrey ? "a grey" : _photometric == Palette ? "a palette" : _photometric == Rgb ? "an RGB" : "a YCbCr")} picture");
        }

        _bits = (int)depths[0];
        _colours = _photometric is Rgb or YCbCr ? 3 : 1;
        long samples = One(SamplesPerPixel, 1);
        if (samples < _colours || samples > short.MaxValue || (_photometric == YCbCr && samples != 3)) throw NotSupported($"{samples} samples per pixel in such a picture");
        _samples = (int)samples;
        if (compression is Fax3 or Fax4 && (_bits != 1 || _samples != 1)) throw NotSupported("fax compression of a picture with more than 1 bit per pixel");

        if (compression == Jpeg && _bits != 8) throw NotSupported($"JPEG with {_bits} bits per sample");
        if (compression is Lzw or AdobeDeflate or Deflate && _bits < 8 && One(PredictorTag, 1) == 2) throw NotSupported($"a predictor with {_bits} bits per sample");

        long planar = One(PlanarConfiguration, 1);
        if (planar is not (1 or 2)) throw NotSupported($"planar configuration {planar}");
        _planes = planar == 2 ? _samples : 1;

        // A colour that is multiplied by its alpha. The index in a palette cannot be.
        int alpha = _photometric == Palette ? -1 : Array.IndexOf(Values(ExtraSamples) ?? [], 1L);
        _alpha = alpha >= 0 && _colours + alpha < _samples ? _colours + alpha : -1;

        // The JPEG decoder makes RGB of it, whatever its subsampling is.
        _rgbFromLibrary = _photometric == YCbCr && compression == Jpeg && _planes == 1;
        if (_photometric == YCbCr && !_rgbFromLibrary && Values(YCbCrSubSampling) is not [1, 1])
        {
            throw NotSupported("YCbCr with subsampled colours that is not a JPEG");
        }
    }

    private void CheckSize(long width, long height, long compression)
    {
        _tiled = _entries.ContainsKey(TileWidth);
        long unitWidth = _tiled ? One(TileWidth, 0) : width, unitHeight = _tiled ? One(TileLength, 0) : Math.Min(One(RowsPerStrip, height), height);
        if (new[] { width, height, unitWidth, unitHeight }.Any(side => side is < 1 or > int.MaxValue)) throw Damaged($"a size of {width}x{height} pixels, in parts of {unitWidth}x{unitHeight}");

        long[] offsets = Values(_tiled ? TileOffsets : StripOffsets) ?? throw Damaged("the places of its data are missing");
        long[]? counts = Values(_tiled ? TileByteCounts : StripByteCounts);
        long across = (width + unitWidth - 1) / unitWidth, down = (height + unitHeight - 1) / unitHeight;
        // Numbers of any size, so not a long.
        double units = (double)across * down * _planes;
        if (units > offsets.Length || units > (counts ?? offsets).Length) throw Damaged($"it has {offsets.Length} strips or tiles instead of {units}");
        if (compression != None && counts is null) throw Damaged("the sizes of its data are missing");

        long rowBytes = (unitWidth * (_planes == 1 ? _samples : 1) * _bits + 7) / 8;
        for (int i = 0; i < units; i++)
        {
            double size = counts?[i] ?? 0;
            if (compression == None)
            {
                double needed = (double)rowBytes * (_tiled ? unitHeight : Math.Min(unitHeight, height - i % down * unitHeight));
                // Some writers leave the sizes of such data away, or give 0.
                if (size > 0 && size < needed) throw Damaged($"strip or tile {i + 1} is too short");
                size = Math.Max(size, needed);
            }

            if (offsets[i] > _file.Length || size > _file.Length - offsets[i]) throw Damaged($"strip or tile {i + 1} goes on after the end of the file");
        }

        double rows = _tiled ? (double)unitHeight * units : (double)height * _planes;
        // The strips can be the same bytes many times, so not more than the file has.
        double stored = compression == None ? _file.Length : Math.Min(_file.Length, counts!.Take((int)units).Sum(count => (double)count));
        if (compression is Fax3 or Fax4 ? rows > stored * 8 || unitWidth > MaxFaxWidth : rowBytes * rows > stored * (compression == None ? 1 : MaxRatio))
        {
            throw Damaged($"it is too short for a picture of {width}x{height} pixels");
        }

        if ((double)width * height * 3 > Array.MaxLength || (_tiled && (double)rowBytes * unitHeight > Array.MaxLength) || rowBytes > Array.MaxLength)
        {
            throw NotSupported($"a picture as large as {width}x{height} pixels");
        }

        (_width, _height, _unitWidth, _unitHeight, _rowBytes) = ((int)width, (int)height, (int)unitWidth, (int)unitHeight, (int)rowBytes);
    }

    private static InvalidDataException NotSupported(string what) => new($"{what} is not supported");

    private string PhotometricName() => _photometric switch
    {
        Separated => One(InkSet, 1) == 1 ? "CMYK" : "a picture in inks other than CMYK",
        8 => "CIELab",
        9 => "ICCLab",
        10 => "ITULab",
        32844 => "LogL",
        32845 => "LogLuv",
        _ => $"photometric interpretation {_photometric}",
    };

    private static string CompressionName(long compression)
    {
        string name = compression switch
        {
            6 => "old-style JPEG", 34712 => "JPEG 2000", 34887 => "LERC", 34925 => "LZMA", 50000 => "Zstandard", 50001 => "WebP", 50002 => "JPEG XL", _ => "",
        };
        return $"compression {compression}" + (name == "" ? "" : $" ({name})");
    }

    // ---- The pixels ----

    /// <summary>
    /// The upright image with the numbers of the file, after <see cref="Check"/>: at 16 bits when the file has them,
    /// else at 8.
    /// </summary>
    public DecodedImage Decode()
    {
        try
        {
            return DecodePixels();
        }
        finally
        {
            TiffMessages.Stop();
        }
    }

    private DecodedImage DecodePixels()
    {
        // One of the two.
        byte[] narrow = _bits == 16 ? [] : new byte[_width * _height * 3];
        ushort[] wide = _bits == 16 ? new ushort[_width * _height * 3] : [];

        int turn = First(274) is >= 1 and <= 8 and var value ? (int)value : 1;
        var origin = (SKEncodedOrigin)turn;
        var (first, stepX, stepY) = SkiaImageReader.Placement(origin, _width, _height);

        ReadUnits((x, y, columns, rows, plane, unit) =>
        {
            for (int row = 0; row < rows; row++)
            {
                ReadOnlySpan<byte> source = unit.AsSpan(row * _rowBytes, _rowBytes);
                int to = (first + x * stepX + (y + row) * stepY) * 3, step = stepX * 3;
                if (_planes == 1 && _samples == 3 && step == 3 && _bits >= 8)
                {
                    // The usual picture is stored as it is wanted.
                    if (_bits == 8) source[..(columns * 3)].CopyTo(narrow.AsSpan(to));
                    else MemoryMarshal.Cast<byte, ushort>(source)[..(columns * 3)].CopyTo(wide.AsSpan(to));
                    continue;
                }

                // In planes the alpha comes last, too.
                for (int colour = 0; colour < _colours; colour++)
                {
                    if (_planes == 1) Copy(source, colour, _samples, columns, narrow, wide, to + colour, step);
                    else if (plane == colour) Copy(source, 0, 1, columns, narrow, wide, to + colour, step);
                }

                if (_alpha >= 0 && _planes == 1) DivideByAlpha(source, _alpha, _samples, columns, narrow, wide, to, step);
                else if (_alpha >= 0 && plane == _alpha) DivideByAlpha(source, 0, 1, columns, narrow, wide, to, step);
            }
        });

        bool sideways = turn >= 5; // 5 to 8 swap the sides
        int width = sideways ? _height : _width, height = sideways ? _width : _height;
        if (_bits == 16)
        {
            if (_colours == 1) SpreadGrey(wide, width, height);
            return new DecodedImage(width, height, wide);
        }

        if (_colours == 1) ApplyTable(narrow, width, height);
        else if (_photometric == YCbCr && !_rgbFromLibrary) ConvertYCbCr(narrow, width, height);
        return new DecodedImage(width, height, narrow);
    }

    private uint Sample(ReadOnlySpan<byte> row, int index)
    {
        if (_bits == 16) return MemoryMarshal.Cast<byte, ushort>(row)[index]; // the library gives the order of this machine
        if (_bits == 8) return row[index];
        int bit = index * _bits;
        return (uint)(row[bit >> 3] >> (8 - _bits - (bit & 7)) & ((1 << _bits) - 1));
    }

    private void Copy(ReadOnlySpan<byte> row, int from, int stride, int count, byte[] narrow, ushort[] wide, int to, int step)
    {
        if (_bits == 16)
        {
            for (int i = 0; i < count; i++, from += stride, to += step) wide[to] = (ushort)Sample(row, from);
        }
        else
        {
            for (int i = 0; i < count; i++, from += stride, to += step) narrow[to] = (byte)Sample(row, from);
        }
    }

    /// <summary>Divides the colours, which are already in the result, by their alpha. Without any the colour is black.</summary>
    private void DivideByAlpha(ReadOnlySpan<byte> row, int from, int stride, int count, byte[] narrow, ushort[] wide, int to, int step)
    {
        uint max = (1u << _bits) - 1, black = _photometric == WhiteIsZero ? max : 0;
        for (int i = 0; i < count; i++, from += stride, to += step)
        {
            uint alpha = Sample(row, from);
            for (int at = to; at < to + _colours; at++)
            {
                uint colour = _bits == 16 ? wide[at] : narrow[at];
                colour = alpha == 0 ? black : (uint)Math.Min(max, (2UL * colour * max + alpha) / (2 * alpha));
                if (_bits == 16) wide[at] = (ushort)colour;
                else narrow[at] = (byte)colour;
            }
        }
    }

    private void SpreadGrey(ushort[] pixels, int width, int height)
    {
        ushort flip = _photometric == WhiteIsZero ? ushort.MaxValue : (ushort)0;
        Parallel.For(0, height, y =>
        {
            Span<ushort> row = pixels.AsSpan(y * width * 3, width * 3);
            for (int i = 0; i < row.Length; i += 3) row[i] = row[i + 1] = row[i + 2] = (ushort)(row[i] ^ flip); // 65535 - v
        });
    }

    /// <summary>Gives each grey level or palette index, which is where the red goes, its colour.</summary>
    private void ApplyTable(byte[] pixels, int width, int height)
    {
        int count = 1 << _bits, max = count - 1;
        var table = new byte[count * 3];
        long[]? map = _photometric == Palette ? Values(ColorMap) : null;
        // Some old writers put 8-bit numbers in the palette.
        bool narrow = map is not null && map.All(v => v < 256);
        for (int i = 0; i < count; i++)
        {
            int grey = ((_photometric == WhiteIsZero ? max - i : i) * 255 + max / 2) / max;
            for (int c = 0; c < 3; c++) table[i * 3 + c] = (byte)(map is null ? grey : narrow ? map[c * count + i] : (map[c * count + i] + 128) / 257);
        }

        Parallel.For(0, height, y =>
        {
            Span<byte> row = pixels.AsSpan(y * width * 3, width * 3);
            for (int i = 0; i < row.Length; i += 3) table.AsSpan(row[i] * 3, 3).CopyTo(row[i..]);
        });
    }

    private void ConvertYCbCr(byte[] pixels, int width, int height)
    {
        double[] share = Fractions(YCbCrCoefficients, [0.299, 0.587, 0.114]);
        if (share[1] == 0) share = [0.299, 0.587, 0.114];
        // Where black and white are, and no colour and the most of it.
        double[] range = Fractions(ReferenceBlackWhite, [0, 255, 128, 255, 128, 255]);
        if (range[0] == range[1] || range[2] == range[3] || range[4] == range[5]) range = [0, 255, 128, 255, 128, 255];
        double light = 255 / (range[1] - range[0]), blues = 127 / (range[3] - range[2]), reds = 127 / (range[5] - range[4]);
        Parallel.For(0, height, y =>
        {
            Span<byte> row = pixels.AsSpan(y * width * 3, width * 3);
            for (int i = 0; i < row.Length; i += 3)
            {
                double luma = (row[i] - range[0]) * light;
                double blue = luma + (2 - 2 * share[2]) * (row[i + 1] - range[2]) * blues;
                double red = luma + (2 - 2 * share[0]) * (row[i + 2] - range[4]) * reds;
                double green = (luma - share[0] * red - share[2] * blue) / share[1];
                (row[i], row[i + 1], row[i + 2]) = (ToByte(red), ToByte(green), ToByte(blue));
            }
        });

        static byte ToByte(double value) => (byte)(Math.Clamp(value, 0, 255) + 0.5);
    }

    // ---- The strips and tiles ----

    /// <summary>Takes rows of a strip or tile: the place of its first pixel, its columns and rows within the picture, its plane, and the bytes.</summary>
    private delegate void Place(int x, int y, int columns, int rows, int plane, byte[] bytes);

    private void ReadUnits(Place place)
    {
        long[] offsets = Values(_tiled ? TileOffsets : StripOffsets)!;
        int perUnit = Math.Max(1, (int)Math.Min(_unitHeight, MaxPiece / _rowBytes));
        bool pieces = _compression == None || (!_tiled && (long)_rowBytes * _unitHeight > MaxStrip);
        byte[] buffer = new byte[_rowBytes * (pieces ? perUnit : _unitHeight)];
        using Tiff? library = _compression == None ? null : Open();

        int across = (_width - 1) / _unitWidth + 1, down = (_height - 1) / _unitHeight + 1;
        for (int plane = 0; plane < _planes; plane++)
        {
            if (plane >= _colours && plane != _alpha) continue; // an extra plane that nobody needs
            for (int index = 0; index < across * down; index++)
            {
                int unit = plane * across * down + index, x = index % across * _unitWidth, top = index / across * _unitHeight;
                int columns = Math.Min(_unitWidth, _width - x), rows = Math.Min(_unitHeight, _height - top);
                if (!pieces)
                {
                    int size = _rowBytes * (_tiled ? _unitHeight : rows);
                    int read = _tiled ? library!.ReadEncodedTile(unit, buffer, 0, size) : library!.ReadEncodedStrip(unit, buffer, 0, size);
                    CheckMessages(read == size);
                    place(x, top, columns, rows, plane, buffer);
                    continue;
                }

                for (int row = 0; row < rows; row += perUnit)
                {
                    int count = Math.Min(perUnit, rows - row);
                    if (library is null) ReadStored(offsets[unit] + (long)row * _rowBytes, buffer.AsSpan(0, count * _rowBytes));
                    else ReadRows(library, buffer, top + row, count, plane);
                    place(x, top + row, columns, count, plane, buffer);
                }
            }
        }
    }

    /// <summary>Reads samples that are not compressed. LibTiff.NET is not needed for them.</summary>
    private void ReadStored(long at, Span<byte> bytes)
    {
        _file.Position = at;
        _file.ReadExactly(bytes);
        if (One(FillOrder, 1) == 2)
        {
            foreach (ref byte b in bytes) b = (byte)((b * 0x0202020202UL & 0x010884422010UL) % 1023); // its bits the other way round
        }

        if (_bits == 16 && _big == BitConverter.IsLittleEndian)
        {
            Span<ushort> samples = MemoryMarshal.Cast<byte, ushort>(bytes);
            BinaryPrimitives.ReverseEndianness(samples, samples);
        }
    }

    private void ReadRows(Tiff library, byte[] buffer, int top, int count, int plane)
    {
        for (int i = 0; i < count; i++) CheckMessages(library.ReadScanline(buffer, i * _rowBytes, top + i, (short)plane));
    }

    // ---- LibTiff.NET ----

    private Tiff Open()
    {
        TiffMessages.Start();
        Tiff? tiff = Tiff.ClientOpen("image", "rh", _file, new PageStream(_file, Directory()));
        try
        {
            CheckMessages(tiff is not null && tiff.SetSubDirectory(PageStream.DirectoryAt(_file)));
            // The numbers are made RGB, and all colours as large as the picture.
            if (_rgbFromLibrary) CheckMessages(tiff!.SetField(TiffTag.JPEGCOLORMODE, JpegColorMode.RGB));
            // It must agree on the size of a row, or it would write past its end.
            CheckMessages((_tiled ? tiff!.TileRowSize() : tiff!.ScanlineSize()) == _rowBytes);
            return tiff!;
        }
        catch
        {
            tiff?.Dispose();
            throw;
        }
    }

    /// <summary>The bytes of a directory with only the tags that LibTiff.NET needs, in the format of the file.</summary>
    private byte[] Directory()
    {
        // Strips and tiles go to the same fields of the library.
        ushort[] others = _tiled ? [StripOffsets, RowsPerStrip, StripByteCounts] : [TileLength, TileOffsets, TileByteCounts];
        var kept = new SortedDictionary<ushort, byte[]>();
        foreach (var (tag, entry) in _entries)
        {
            if (!ForLibrary.Contains(tag) || others.Contains(tag)) continue;
            if (entry.Size == 0 || !IsInFile(entry)) throw Damaged($"tag {tag} cannot be read");
            kept[tag] = entry.Raw;
        }

        int slot = _bigTiff ? 8 : 4, countSize = _bigTiff ? 8 : 2;
        if (!_tiled)
        {
            // It divides by this number, and it does not know what a missing one means.
            byte[] entry = new byte[4 + 2 * slot];
            Put(entry, RowsPerStrip, 2);
            Put(entry.AsSpan(2), 4, 2);
            Put(entry.AsSpan(4), 1, slot);
            Put(entry.AsSpan(4 + slot), _unitHeight, 4);
            kept[RowsPerStrip] = entry;
        }

        byte[] count = new byte[countSize];
        Put(count, kept.Count, countSize);
        return [.. count, .. kept.Values.SelectMany(entry => entry), .. new byte[slot]];
    }

    private void Put(Span<byte> to, int value, int size)
    {
        for (int i = 0; i < size && i < 4; i++) to[_big ? size - 1 - i : i] = (byte)(value >> (8 * i));
    }

    /// <summary>
    /// Fails when a call did, and also on a message of LibTiff.NET: some of its codecs only warn when the data ends early,
    /// and leave the rest of the picture black.
    /// </summary>
    private void CheckMessages(bool success)
    {
        string? message = TiffMessages.Take(text =>
            text.Contains("Old-style LZW", StringComparison.Ordinal)
            // The JPEG itself is right about its subsampling. For other kinds the numbers would be wrong.
            || (_rgbFromLibrary && (text.Contains("Improper JPEG sampling factors", StringComparison.Ordinal)
                || text.Contains("Decompressor will try", StringComparison.Ordinal))));
        if (!success || message is not null) throw Damaged(message ?? "its data cannot be unpacked");
    }

    /// <summary>The file with a directory added behind it. The file stays open.</summary>
    private sealed class PageStream(Stream file, byte[] directory) : TiffStream
    {
        private readonly long _end = DirectoryAt(file);
        private long _position;

        public static long DirectoryAt(Stream file) => file.Length + (file.Length & 1);

        public override int Read(object clientData, byte[] buffer, int offset, int count)
        {
            int read = 0;
            if (_position < file.Length)
            {
                read = (int)Math.Min(count, file.Length - _position);
                file.Position = _position;
                file.ReadExactly(buffer, offset, read);
            }
            else if (_position >= _end && _position < _end + directory.Length)
            {
                int from = (int)(_position - _end);
                read = Math.Min(count, directory.Length - from);
                directory.AsSpan(from, read).CopyTo(buffer.AsSpan(offset));
            }

            _position += read;
            return read;
        }

        public override long Seek(object clientData, long offset, SeekOrigin origin) => _position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            _ => _end + directory.Length + offset,
        };

        public override long Size(object clientData) => _end + directory.Length;

        public override void Write(object clientData, byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Close(object clientData)
        {
        }
    }

    /// <summary>
    /// Keeps what LibTiff.NET says about a file. It has one handler for the whole process, which writes to the console by
    /// default. So this one is put in its place once and never changed: it keeps the messages of a thread that decodes
    /// here, and gives all others to the handler that was there. The library works on the thread that calls it, so the
    /// messages of files that are read at once do not mix.
    /// </summary>
    private sealed class TiffMessages : TiffErrorHandler
    {
        [ThreadStatic]
        private static List<string>? _messages;

        private static readonly TiffMessages Handler = new();
        private readonly TiffErrorHandler _before;

        private TiffMessages() => _before = Tiff.SetErrorHandler(this) ?? new TiffErrorHandler(); // none: the default was not needed yet

        /// <summary>Starts to keep the messages of this thread.</summary>
        public static void Start()
        {
            GC.KeepAlive(Handler); // puts the handler in place
            _messages = [];
        }

        public static void Stop() => _messages = null;

        /// <summary>The first message that matters, and forgets them all.</summary>
        public static string? Take(Func<string, bool> harmless)
        {
            string? message = _messages?.Find(text => !harmless(text));
            _messages?.Clear();
            return message;
        }

        // A damaged file can give one for every row.
        private static bool Keep(string module, string format, object[] values)
        {
            if (_messages is null) return false;
            if (_messages.Count < 100) _messages.Add($"{module}: {string.Format(CultureInfo.InvariantCulture, format, values)}");
            return true;
        }

        public override void ErrorHandler(Tiff tif, string method, string format, params object[] args)
        {
            if (!Keep(method, format, args)) _before.ErrorHandler(tif, method, format, args);
        }

        public override void WarningHandler(Tiff tif, string method, string format, params object[] args)
        {
            if (!Keep(method, format, args)) _before.WarningHandler(tif, method, format, args);
        }

        public override void ErrorHandlerExt(Tiff tif, object clientData, string method, string format, params object[] args)
        {
            if (_messages is null) _before.ErrorHandlerExt(tif, clientData, method, format, args);
        }

        public override void WarningHandlerExt(Tiff tif, object clientData, string method, string format, params object[] args)
        {
            if (_messages is null) _before.WarningHandlerExt(tif, clientData, method, format, args);
        }
    }
}
