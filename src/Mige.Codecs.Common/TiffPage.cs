using System.Buffers.Binary;
using System.Runtime.InteropServices;
using BitMiracle.LibTiff.Classic;
using Mige.Core;
using SkiaSharp;
using static Mige.Core.DngSignature;

namespace Mige.Codecs.Common;

/// <summary>
/// One image (IFD) of a TIFF file. It reads and checks the tags itself, and has LibTiff.NET only unpack the strips or
/// tiles.
/// </summary>
/// <remarks>
/// LibTiff.NET reserves memory for whatever a tag asks for, goes on with zeros when it cannot read one, and warns of tags
/// that do no harm. So it never sees the directory of the file, but one that is made of the values that were checked.
/// <para>What is wrong with the file is an <see cref="InvalidDataException"/> with a message for the user.</para>
/// </remarks>
internal sealed class TiffPage
{
    private const ushort SubfileType = 254, OldSubfileType = 255, Width = 256, Height = 257, BitsPerSample = 258, CompressionTag = 259,
        PhotometricTag = 262, FillOrder = 266, StripOffsets = 273, Orientation = 274, SamplesPerPixel = 277, RowsPerStrip = 278,
        StripByteCounts = 279, PlanarConfiguration = 284, Fax3Options = 292, Fax4Options = 293, PredictorTag = 317, ColorMap = 320,
        TileWidth = 322, TileLength = 323, TileOffsets = 324, TileByteCounts = 325, SubIfds = 330, InkSet = 332, ExtraSamples = 338,
        SampleFormat = 339, JpegTables = 347, YCbCrCoefficients = 529, YCbCrSubSampling = 530, ReferenceBlackWhite = 532, IccProfile = 34675;

    /// <summary>Only these are kept of a directory.</summary>
    private static readonly HashSet<ushort> Used =
    [
        SubfileType, OldSubfileType, Width, Height, BitsPerSample, CompressionTag, PhotometricTag, FillOrder, StripOffsets, Orientation,
        SamplesPerPixel, RowsPerStrip, StripByteCounts, PlanarConfiguration, Fax3Options, Fax4Options, PredictorTag, ColorMap, TileWidth,
        TileLength, TileOffsets, TileByteCounts, SubIfds, InkSet, ExtraSamples, SampleFormat, JpegTables, YCbCrCoefficients,
        YCbCrSubSampling, ReferenceBlackWhite, IccProfile,
    ];

    private const ushort Short = 3, Long = 4, Undefined = 7, Long8 = 16;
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

    /// <summary>How many bytes a strip or tile may share with others, besides as many as it has unpacked: a small JPEG is mostly headers.</summary>
    private const int MaxShared = 1024;

    // A camera RAW has up to four.
    private const int MaxSubIfds = 16;

    // An empty directory has 6 bytes, and much more in memory.
    private const int MaxImages = 65535;

    /// <param name="Count">The number of values; more than any file holds when it does not fit in 60 bits.</param>
    /// <param name="At">Where the values are, in the entry or elsewhere.</param>
    private readonly record struct Entry(ushort Type, long Count, long At)
    {
        public int Size => Type switch { 1 or 2 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 or 11 or 13 => 4, 5 or 10 or 12 or 16 or 17 or 18 => 8, _ => 0 };
    }

    private readonly Stream _file;
    private readonly bool _big, _bigTiff;
    private readonly Dictionary<ushort, Entry> _entries = [];

    // Set by Check. A unit is a strip or a tile.
    private int _compression, _width, _height, _bits, _samples, _colours, _photometric, _planes, _alpha, _unitWidth, _unitHeight, _units, _rowBytes;
    private bool _tiled, _rgbFromLibrary;

    private TiffPage(Stream file, bool big, bool bigTiff) => (_file, _big, _bigTiff) = (file, big, bigTiff);

    // ---- The file ----

    /// <summary>Whether a file starts as a TIFF or a BigTIFF.</summary>
    /// <param name="header">Its first 16 bytes, or all when it is shorter.</param>
    public static bool IsTiff(ReadOnlySpan<byte> header) =>
        (header.Length >= 8 && (header.StartsWith("II*\0"u8) || header.StartsWith("MM\0*"u8)))
        || (header.Length >= 16 && (header.StartsWith("II+\0\u0008\0\0\0"u8) || header.StartsWith("MM\0+\0\u0008\0\0"u8)));

    /// <summary>The full images of a file, at least one: not the small copies and the masks.</summary>
    /// <param name="problem">Why the list of images ends too early, after at least one full image; else null.</param>
    public static List<TiffPage> ReadImages(Stream file, out string? problem)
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

        problem = null;
        var pages = new List<TiffPage>();
        var seen = new HashSet<long>();
        long left = file.Length;
        while (next != 0)
        {
            var page = new TiffPage(file, big, bigTiff);
            problem = !seen.Add(next) ? "its list of images has no end"
                : pages.Count == MaxImages ? $"it has more than {MaxImages} images"
                : page.TryRead(next, ref left, out next);
            if (problem is not null) break;
            pages.Add(page);
        }

        if (raw || pages.Any(page => page.IsRaw || page.HasRawSubIfd(ref left)))
        {
            throw new InvalidDataException("this is a camera RAW file, not a picture; mige reads one by the extension of its kind (.cr2, .nef, .arw, ...)");
        }

        List<TiffPage> images = pages.FindAll(page => page.IsFull);
        return images.Count > 0 ? images : throw (problem is not null ? Damaged(problem)
            : new InvalidDataException("the file holds no full picture, only small copies or masks; it may be a camera RAW file with another extension"));
    }

    private const string Overlap = "its directories overlap";

    /// <summary>Reads the tags at a place in the file, and where the next image is. What is wrong with them, or null.</summary>
    /// <param name="left">
    /// How many bytes all directories that are still to come may have. They cannot overlap, so together they have fewer
    /// than the file; a file made to waste time and memory uses the same ones again and again.
    /// </param>
    private string? TryRead(long at, ref long left, out long next)
    {
        const string incomplete = "the directory of an image is not complete";
        next = 0;
        int countSize = _bigTiff ? 8 : 2, slot = _bigTiff ? 8 : 4, entrySize = 4 + 2 * slot;
        if (at > _file.Length - countSize) return incomplete;
        long count = Number(Read(at, countSize));
        at += countSize;
        if (count > ushort.MaxValue || count * entrySize > _file.Length - at) return incomplete;

        int length = (int)count * entrySize;
        // Some writers leave the last offset, 0, away.
        bool hasNext = at + length <= _file.Length - slot;
        int size = countSize + length + (hasNext ? slot : 0);
        if (size > left) return Overlap;
        left -= size;

        byte[] table = Read(at, length);
        for (int i = 0; i < table.Length; i += entrySize)
        {
            ReadOnlySpan<byte> raw = table.AsSpan(i, entrySize);
            ushort tag = UInt16(raw, _big);
            if (!Used.Contains(tag)) continue;
            var entry = new Entry(UInt16(raw[2..], _big), Number(raw.Slice(4, slot)), at + i + 4 + slot);
            if (entry.Count * entry.Size > slot) entry = entry with { At = Number(raw[(4 + slot)..]) };
            _entries.TryAdd(tag, entry);
        }

        if (hasNext) next = Number(Read(at + length, slot));
        return null;
    }

    private bool IsRaw => First(PhotometricTag) is Cfa or LinearRaw;

    // 1 is a smaller copy, 4 a mask. In the old tag 2 is a smaller copy.
    private bool IsFull => ((First(SubfileType) ?? 0) & 5) == 0 && First(OldSubfileType) != 2 && First(PhotometricTag) != TransparencyMask;

    // One that cannot be read is no reason to refuse the picture.
    private bool HasRawSubIfd(ref long left)
    {
        foreach (long at in TryValues(SubIfds, MaxSubIfds) ?? [])
        {
            var sub = new TiffPage(_file, _big, _bigTiff);
            if (at == 0) continue;
            string? problem = sub.TryRead(at, ref left, out _);
            if (problem == Overlap) throw Damaged(problem); // else such a file could hide its camera RAW
            if (problem is null && sub.IsRaw) return true;
        }

        return false;
    }

    // ---- The tags ----

    private bool IsInFile(Entry entry) => entry.At <= _file.Length && entry.Count * entry.Size <= _file.Length - entry.At;

    private long Count(ushort tag) => _entries.TryGetValue(tag, out Entry entry) ? entry.Count : 0;

    /// <summary>
    /// The first whole numbers of a tag, not more than <paramref name="most"/>, which is what the caller needs: a file can
    /// have millions. Null when it is not there, holds other values or lies outside the file.
    /// </summary>
    private long[]? TryValues(ushort tag, int most)
    {
        if (!_entries.TryGetValue(tag, out Entry entry) || entry.Type is not (1 or 3 or 4 or 13 or 16 or 18) || entry.Count == 0 || !IsInFile(entry)) return null;
        var values = new long[Math.Min(entry.Count, most)];
        byte[] bytes = Read(entry.At, checked(values.Length * entry.Size));
        for (int i = 0; i < values.Length; i++) values[i] = Number(bytes.AsSpan(i * entry.Size, entry.Size));
        return values;
    }

    private long? First(ushort tag) => TryValues(tag, 1)?[0];

    /// <summary>Like <see cref="TryValues"/>, but null only when the tag is not there.</summary>
    private long[]? Values(ushort tag, int most) => TryValues(tag, most) ?? (_entries.ContainsKey(tag) ? throw Damaged($"tag {tag} cannot be read") : null);

    private long One(ushort tag, long missing) => Values(tag, 1)?[0] ?? missing;

    private long Required(ushort tag, string name) => Values(tag, 1)?[0] ?? throw Damaged($"{name} is missing");

    /// <summary>The fractions of a tag; <paramref name="missing"/> when there are not as many good ones.</summary>
    private double[] Fractions(ushort tag, double[] missing)
    {
        if (!_entries.TryGetValue(tag, out Entry entry) || entry.Type != 5 || entry.Count != missing.Length || !IsInFile(entry)) return missing;
        byte[] bytes = Read(entry.At, missing.Length * 8);
        double[] values = [.. Enumerable.Range(0, missing.Length).Select(i => UInt32(bytes.AsSpan(i * 8), _big) / (double)UInt32(bytes.AsSpan(i * 8 + 4), _big))];
        return values.All(double.IsFinite) ? values : missing;
    }

    /// <summary>The length of the ICC profile, or 0 without one.</summary>
    public long ProfileLength => Count(IccProfile);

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
        _photometric = (int)Math.Min(int.MaxValue, Values(PhotometricTag, 1)?[0] ?? throw NotSupported("a picture without a photometric interpretation"));
        if (_photometric is not (WhiteIsZero or BlackIsZero or Rgb or Palette or YCbCr)) throw NotSupported(PhotometricName());

        long compression = One(CompressionTag, None);
        if (compression is not (None or Fax3 or Fax4 or Lzw or Jpeg or AdobeDeflate or PackBits or Deflate)) throw NotSupported(CompressionName(compression));
        if (compression is Lzw or AdobeDeflate or Deflate && One(PredictorTag, 1) is not (1 or 2) and var predictor) throw NotSupported($"predictor {predictor}");

        _compression = (int)compression;
        CheckSamples(compression);
        CheckSize(width, height, compression);
        if (_photometric == Palette && (Count(ColorMap) != 3 << _bits || TryValues(ColorMap, 1) is null)) throw Damaged("its palette is missing or not complete");
    }

    private void CheckSamples(long compression)
    {
        // Some files have only the depth of each.
        long samples = One(SamplesPerPixel, Math.Max(1, Count(BitsPerSample)));
        int most = (int)Math.Clamp(samples, 1, short.MaxValue);
        // 4 is "undefined", which the standard says to read as if the tag were not there.
        foreach (long format in Values(SampleFormat, most) ?? [])
        {
            if (format is not (1 or 4)) throw NotSupported(format switch { 2 => "signed samples", 3 => "floating point samples", _ => $"sample format {format}" });
        }

        long[] depths = Values(BitsPerSample, most) ?? [1];
        if (depths.Any(bits => bits != depths[0])) throw NotSupported("samples of different depths");
        bool deep = _photometric is not (Palette or YCbCr), shallow = _photometric is not (Rgb or YCbCr);
        if (!(depths[0] == 8 || (deep && depths[0] == 16) || (shallow && depths[0] is 1 or 2 or 4)))
        {
            throw NotSupported($"{depths[0]} bits per sample in {(IsGrey ? "a grey" : _photometric == Palette ? "a palette" : _photometric == Rgb ? "an RGB" : "a YCbCr")} picture");
        }

        _bits = (int)depths[0];
        _colours = _photometric is Rgb or YCbCr ? 3 : 1;
        if (samples < _colours || samples > short.MaxValue || (_photometric == YCbCr && samples != 3)) throw NotSupported($"{samples} samples per pixel in such a picture");
        _samples = (int)samples;
        if (compression is Fax3 or Fax4 && (_bits != 1 || _samples != 1)) throw NotSupported("fax compression of a picture with more than 1 bit per pixel");

        if (compression == Jpeg && _bits != 8) throw NotSupported($"JPEG with {_bits} bits per sample");
        if (compression is Lzw or AdobeDeflate or Deflate && _bits < 8 && One(PredictorTag, 1) == 2) throw NotSupported($"a predictor with {_bits} bits per sample");

        long planar = One(PlanarConfiguration, 1);
        if (planar is not (1 or 2)) throw NotSupported($"planar configuration {planar}");
        _planes = planar == 2 ? _samples : 1;

        // A colour that is multiplied by its alpha. The index in a palette cannot be.
        int alpha = _photometric == Palette ? -1 : Array.IndexOf(Values(ExtraSamples, _samples) ?? [], 1L);
        _alpha = alpha >= 0 && _colours + alpha < _samples ? _colours + alpha : -1;

        // The JPEG decoder makes RGB of it, whatever its subsampling is.
        _rgbFromLibrary = _photometric == YCbCr && compression == Jpeg && _planes == 1;
        if (_photometric == YCbCr && !_rgbFromLibrary && Values(YCbCrSubSampling, 2) is not [1, 1])
        {
            throw NotSupported("YCbCr with subsampled colours that is not a JPEG");
        }
    }

    private void CheckSize(long width, long height, long compression)
    {
        _tiled = _entries.ContainsKey(TileWidth);
        long unitWidth = _tiled ? One(TileWidth, 0) : width;
        // 0 rows per strip are as good as no such tag: all are in one strip.
        long unitHeight = _tiled ? One(TileLength, 0) : One(RowsPerStrip, 0) is > 0 and var given ? Math.Min(given, height) : height;
        if (new[] { width, height, unitWidth, unitHeight }.Any(side => side is < 1 or > int.MaxValue)) throw Damaged($"a size of {width}x{height} pixels, in parts of {unitWidth}x{unitHeight}");

        ushort offsetsTag = _tiled ? TileOffsets : StripOffsets, countsTag = _tiled ? TileByteCounts : StripByteCounts;
        long across = (width + unitWidth - 1) / unitWidth, down = (height + unitHeight - 1) / unitHeight;
        // Numbers of any size, so not a long.
        double units = (double)across * down * _planes;
        if (Count(offsetsTag) == 0) throw Damaged("the places of its data are missing");
        if (units > Count(offsetsTag) || (_entries.ContainsKey(countsTag) && units > Count(countsTag))) throw Damaged($"it has {Count(offsetsTag)} strips or tiles instead of {units}");
        _units = checked((int)units);
        long[] offsets = Values(offsetsTag, _units)!;
        long[]? counts = Values(countsTag, _units);
        if (compression != None && counts is null) throw Damaged("the sizes of its data are missing");

        long rowBytes = (unitWidth * (_planes == 1 ? _samples : 1) * _bits + 7) / 8;
        for (int i = 0; i < units; i++)
        {
            double size = counts?[i] ?? 0;
            if (compression == None)
            {
                double needed = (double)rowBytes * (_tiled ? unitHeight : Math.Min(unitHeight, height - i % down * unitHeight));
                // Some writers leave the sizes of such data away, or give 0 or too much.
                if (size > 0 && size < needed) throw Damaged($"strip or tile {i + 1} is too short");
                size = needed;
            }

            if (offsets[i] > _file.Length || size > _file.Length - offsets[i]) throw Damaged($"strip or tile {i + 1} goes on after the end of the file");
        }

        double rows = _tiled ? (double)unitHeight * units : (double)height * _planes;
        double sum = compression == None ? 0 : counts!.Sum(count => (double)count);
        // Blank tiles can share their bytes, and those are fewer than the tile has unpacked, but for some headers. If many
        // could share more than that, reading them again and again would take hours. With this limit the work grows only
        // with the size of the file and of the picture.
        if (sum > _file.Length + units * (MaxShared + (double)rowBytes * unitHeight)) throw Damaged("its strips or tiles share too much data");

        // They can be the same bytes, so not more than the file has.
        double stored = compression == None ? _file.Length : Math.Min(_file.Length, sum);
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

        int turn = First(Orientation) is >= 1 and <= 8 and var value ? (int)value : 1;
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
        long[]? map = _photometric == Palette ? Values(ColorMap, 3 * count) : null;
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
        long[] offsets = Values(_tiled ? TileOffsets : StripOffsets, _units)!;
        long[]? counts = _compression == PackBits ? Values(_tiled ? TileByteCounts : StripByteCounts, _units) : null;
        int perUnit = Math.Max(1, (int)Math.Min(_unitHeight, MaxPiece / _rowBytes));
        bool own = _compression is None or PackBits, pieces = own || (!_tiled && (long)_rowBytes * _unitHeight > MaxStrip);
        byte[] buffer = new byte[_rowBytes * (pieces ? perUnit : _unitHeight)];
        using Tiff? library = own ? null : Open();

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

                PackBitsData? packed = counts is null ? null : new PackBitsData(Straighten(Read(offsets[unit], checked((int)counts[unit]))));
                for (int row = 0; row < rows; row += perUnit)
                {
                    int count = Math.Min(perUnit, rows - row);
                    Span<byte> part = buffer.AsSpan(0, count * _rowBytes);
                    if (library is not null)
                    {
                        for (int i = 0; i < count; i++) CheckMessages(library.ReadScanline(buffer, i * _rowBytes, top + row + i, (short)plane));
                    }
                    else if (packed is not null)
                    {
                        packed.Read(part);
                        SwapSamples(part);
                    }
                    else
                    {
                        _file.Position = offsets[unit] + (long)row * _rowBytes;
                        _file.ReadExactly(part);
                        Straighten(buffer, part.Length);
                        SwapSamples(part);
                    }

                    place(x, top + row, columns, count, plane, buffer);
                }
            }
        }
    }

    /// <summary>Turns the bits of each stored byte round when the file has them in reverse order.</summary>
    private byte[] Straighten(byte[] bytes, int length = int.MaxValue)
    {
        if (One(FillOrder, 1) == 2)
        {
            foreach (ref byte b in bytes.AsSpan(0, Math.Min(length, bytes.Length))) b = (byte)((b * 0x0202020202UL & 0x010884422010UL) % 1023);
        }

        return bytes;
    }

    /// <summary>Gives 16-bit samples the byte order of this machine.</summary>
    private void SwapSamples(Span<byte> bytes)
    {
        if (_bits != 16 || _big != BitConverter.IsLittleEndian) return;
        Span<ushort> samples = MemoryMarshal.Cast<byte, ushort>(bytes);
        BinaryPrimitives.ReverseEndianness(samples, samples);
    }

    /// <summary>
    /// Unpacks PackBits. LibTiff.NET does not see when the data ends within a run: it goes on with what was in its buffer
    /// before.
    /// </summary>
    private sealed class PackBitsData(byte[] data)
    {
        private int _at, _left; // of the run
        private bool _repeat;

        public void Read(Span<byte> to)
        {
            while (to.Length > 0)
            {
                if (_left == 0)
                {
                    int code = (sbyte)Next(1)[0];
                    if (code == -128) continue;
                    _repeat = code < 0;
                    _left = Math.Abs(code) + 1;
                }

                // A run can go on after the end of the strip. The rest of it is not needed.
                int count = Math.Min(_left, to.Length);
                if (_repeat) to[..count].Fill(Next(1)[0]);
                else Next(count).CopyTo(to);
                _left -= count;
                if (_repeat && _left > 0) _at--; // its byte is needed again
                to = to[count..];
            }
        }

        private ReadOnlySpan<byte> Next(int count)
        {
            if (count > data.Length - _at) throw Damaged("its data ends early");
            _at += count;
            return data.AsSpan(_at - count, count);
        }
    }

    // ---- LibTiff.NET ----

    private Tiff Open()
    {
        TiffMessages.Start();
        Tiff? tiff = Tiff.ClientOpen("image", "rh", _file, new TiffPageStream(_file, Directory()));
        try
        {
            CheckMessages(tiff is not null && tiff.SetSubDirectory(TiffPageStream.DirectoryAt(_file)));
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

    /// <summary>
    /// A directory for LibTiff.NET, in the format of the file, and the values that belong to it: only what it needs, from
    /// the values that were checked, each with the type and the count of the standard.
    /// </summary>
    private byte[] Directory()
    {
        ushort place = _bigTiff ? Long8 : Long; // for a place or a size in the file
        var tags = new SortedDictionary<ushort, (ushort Type, long[] Values)>
        {
            [Width] = (Long, [_width]),
            [Height] = (Long, [_height]),
            [BitsPerSample] = (Short, [.. Enumerable.Repeat((long)_bits, _samples)]),
            [CompressionTag] = (Short, [_compression]),
            [PhotometricTag] = (Short, [_photometric]),
            [FillOrder] = (Short, [One(FillOrder, 1) == 2 ? 2 : 1]),
            [SamplesPerPixel] = (Short, [_samples]),
            [PlanarConfiguration] = (Short, [_planes > 1 ? 2 : 1]),
            [_tiled ? TileOffsets : StripOffsets] = (place, Values(_tiled ? TileOffsets : StripOffsets, _units)!),
            [_tiled ? TileByteCounts : StripByteCounts] = (place, Values(_tiled ? TileByteCounts : StripByteCounts, _units)!),
        };
        if (_tiled) (tags[TileWidth], tags[TileLength]) = ((Long, [_unitWidth]), (Long, [_unitHeight]));
        else tags[RowsPerStrip] = (Long, [_unitHeight]);
        if (_compression == Fax3) tags[Fax3Options] = (Long, [One(Fax3Options, 0)]);
        if (_compression == Fax4) tags[Fax4Options] = (Long, [One(Fax4Options, 0)]);
        if (_compression is Lzw or AdobeDeflate or Deflate) tags[PredictorTag] = (Short, [One(PredictorTag, 1)]);
        if (_photometric == Palette) tags[ColorMap] = (Short, Values(ColorMap, 3 << _bits)!);
        if (_photometric == YCbCr && Values(YCbCrSubSampling, 2) is [1 or 2 or 4, 1 or 2 or 4] sampling) tags[YCbCrSubSampling] = (Short, sampling);
        byte[] tables = _compression == Jpeg && _entries.TryGetValue(JpegTables, out Entry entry)
            ? entry.Size == 1 && IsInFile(entry) ? Read(entry.At, checked((int)entry.Count)) : throw Damaged($"tag {JpegTables} cannot be read")
            : [];

        int slot = _bigTiff ? 8 : 4, count = tags.Count + (tables.Length > 0 ? 1 : 0);
        var directory = new MemoryStream();
        var values = new MemoryStream();
        long valuesAt = TiffPageStream.DirectoryAt(_file) + (_bigTiff ? 8 : 2) + count * (4 + 2 * slot) + slot;
        Put(directory, count, _bigTiff ? 8 : 2);
        foreach (var (tag, (type, numbers)) in tags)
        {
            // JPEGTables comes after ColorMap and the tiles, and before YCbCrSubSampling.
            if (tag > JpegTables) AddTables();
            var data = new MemoryStream();
            foreach (long number in numbers) Put(data, number, type switch { Short => 2, Long8 => 8, _ => 4 });
            Add(tag, type, numbers.Length, data.ToArray());
        }

        AddTables();
        Put(directory, 0, slot); // no other image
        return [.. directory.ToArray(), .. values.ToArray()];

        void AddTables()
        {
            if (tables.Length > 0) Add(JpegTables, Undefined, tables.Length, tables);
            tables = [];
        }

        void Add(ushort tag, ushort type, int length, byte[] data)
        {
            Put(directory, tag, 2);
            Put(directory, type, 2);
            Put(directory, length, slot);
            if (data.Length <= slot)
            {
                Array.Resize(ref data, slot);
                directory.Write(data);
                return;
            }

            Put(directory, valuesAt + values.Length, slot);
            values.Write(data);
            if (values.Length % 2 != 0) values.WriteByte(0);
        }
    }

    private void Put(MemoryStream to, long value, int size)
    {
        // Only a BigTIFF can have places over 4 GB, and there they have 8 bytes.
        if (size < 8 && value >> (8 * size) != 0) throw Damaged($"{value} does not fit in a tag");
        for (int i = 0; i < size; i++) to.WriteByte((byte)(value >> (8 * (_big ? size - 1 - i : i))));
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
}
