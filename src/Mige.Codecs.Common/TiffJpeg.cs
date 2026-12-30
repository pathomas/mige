using SkiaSharp;

namespace Mige.Codecs.Common;

/// <summary>
/// Unpacks the JPEGs of the strips or tiles of a TIFF file with Skia. Skia needs a complete JPEG for each, guesses its
/// colours from markers that say nothing in a TIFF, and reserves memory for any size. So each one is checked and put
/// together again.
/// </summary>
/// <param name="ycbcr">Whether the TIFF says that three components are YCbCr; else they are taken as they are.</param>
internal sealed class TiffJpeg(int components, bool ycbcr)
{
    private const byte HuffmanTables = 0xC4, Start = 0xD8, End = 0xD9, Scan = 0xDA, QuantisationTables = 0xDB, RestartInterval = 0xDD;

    /// <summary>The common tables go before each strip, so they must be short. All that a JPEG can use have 2.7 KB.</summary>
    private const int MaxTables = 8192;

    /// <summary>
    /// Wrong Huffman tables, three codes of one bit each, that stand before all others. When a table is missing Skia
    /// takes the one of the standard, and gives wrong pixels without a word; with these it fails.
    /// </summary>
    private static readonly byte[] NoCodes =
        [0xFF, HuffmanTables, 0, 82, .. new byte[] { 0x00, 0x01, 0x10, 0x11 }.SelectMany(table => (byte[])[table, 3, .. new byte[18]])];

    private readonly MemoryStream _tables = new();

    // Used again for each strip.
    private byte[] _rgba = [];

    private bool IsGrey => components == 1;

    /// <summary>Takes the tables that the strips share (tag 347), a JPEG without a picture.</summary>
    public void ReadTables(byte[] data)
    {
        int at = FirstMarker(data);
        while (at < data.Length)
        {
            byte marker = Next(data, ref at, out ReadOnlySpan<byte> segment);
            if (marker == End) break;
            // A restart interval ends with the JPEG that it stands in, so this one is not for the strips.
            if (IsNeeded(marker) && marker != RestartInterval) _tables.Write(segment);
        }

        if (_tables.Length > MaxTables) throw TiffUnpacker.Damaged("its JPEG tables are too long");
    }

    /// <param name="height">The rows that are needed.</param>
    /// <param name="unitHeight">The rows of a whole strip or tile within the picture.</param>
    /// <param name="mostHeight">The rows of a whole strip or tile as the file says it, which can be any number.</param>
    public TiffUnpacker Open(byte[] data, int width, int height, int unitHeight, int mostHeight)
    {
        var jpeg = new MemoryStream(data.Length + NoCodes.Length + (int)_tables.Length + 32);
        jpeg.Write([0xFF, Start]);
        // Only this decides about the colours then: 1 is YCbCr, 0 no conversion.
        if (!IsGrey) jpeg.Write([0xFF, 0xEE, 0, 14, .. "Adobe"u8, 0, 100, 0, 0, 0, 0, ycbcr ? (byte)1 : (byte)0]);
        jpeg.Write(NoCodes);
        _tables.WriteTo(jpeg); // a table of the strip itself comes later, and so takes the place of a common one

        // From marker to marker up to the end, without which the data was cut. Data that is missing before a good
        // end is not seen, as in an ordinary .jpg: Skia fills the rest with grey, and only another decoder could tell.
        int at = FirstMarker(data), rows = 0;
        bool scanned = false, restarts = false;
        while (true)
        {
            byte marker = Next(data, ref at, out ReadOnlySpan<byte> segment);
            if (marker == End) break;
            if (marker is >= 0xC0 and <= 0xCF and not HuffmanTables)
            {
                if (rows > 0) throw Wrong();
                rows = CheckFrame(marker, segment[4..], width, height, unitHeight, mostHeight);
            }
            else if (marker == Scan)
            {
                if (rows == 0) throw Wrong();
                scanned = true;
                int start = at - segment.Length;
                at = EndOfScan(data, at, restarts);
                segment = data.AsSpan(start, at - start);
            }
            else if (!IsNeeded(marker))
            {
                continue;
            }

            if (marker == RestartInterval) restarts = segment[4..].ContainsAnyExcept((byte)0);
            jpeg.Write(segment);
        }

        if (!scanned) throw TiffUnpacker.EndsEarly();
        jpeg.Write([0xFF, End]);
        return new Rows(this, jpeg, width, rows);
    }

    private static InvalidDataException Wrong() => TiffUnpacker.Damaged("its JPEG data is not in order");

    /// <summary>Whether it is a table. What programs add, and comments, are left out; there is nothing else.</summary>
    private static bool IsNeeded(byte marker) => marker switch
    {
        QuantisationTables or HuffmanTables or RestartInterval => true,
        >= 0xE0 and <= 0xEF or 0xFE => false,
        _ => throw Wrong(),
    };

    private static int FirstMarker(byte[] data) => data is [0xFF, Start, ..] ? 2 : throw TiffUnpacker.Damaged("its JPEG data has no start");

    /// <summary>The next marker, and its segment: the marker, the length and what belongs to it.</summary>
    private static byte Next(byte[] data, ref int at, out ReadOnlySpan<byte> segment)
    {
        segment = [];
        if (at < data.Length && data[at] != 0xFF) throw Wrong();
        while (at < data.Length && data[at] == 0xFF) at++; // a marker can have several
        if (at == data.Length) throw TiffUnpacker.EndsEarly();
        byte marker = data[at++];
        if (marker == End) return marker;
        if (data.Length - at < 2) throw TiffUnpacker.EndsEarly();
        int length = data[at] << 8 | data[at + 1];
        if (length < 2) throw Wrong();
        if (length > data.Length - at) throw TiffUnpacker.EndsEarly();
        segment = data.AsSpan(at - 2, length + 2);
        at += length;
        return marker;
    }

    /// <summary>The place of the marker behind the data of a scan. A byte FF in the data has a 0 behind it, or belongs to a restart.</summary>
    /// <param name="restarts">Whether the JPEG says that it has restarts; else Skia would lose its place at one without a word.</param>
    private static int EndOfScan(byte[] data, int at, bool restarts)
    {
        for (; at < data.Length - 1; at++)
        {
            int next = data.AsSpan(at).IndexOf((byte)0xFF);
            if (next < 0) break;
            at += next;
            if (at == data.Length - 1 || data[at + 1] is 0 or 0xFF) continue;
            if (data[at + 1] is not (>= 0xD0 and <= 0xD7)) return at;
            if (!restarts) throw TiffUnpacker.Damaged("its JPEG data has restart markers without an interval");
        }

        throw TiffUnpacker.EndsEarly();
    }

    /// <summary>Checks the kind and the size, and gives the number of rows.</summary>
    private int CheckFrame(byte marker, ReadOnlySpan<byte> body, int width, int height, int unitHeight, int mostHeight)
    {
        string? kind = marker switch { <= 0xC2 => null, 0xC3 => "lossless JPEG", >= 0xC9 => "JPEG with arithmetic coding", _ => "hierarchical JPEG" };
        if (kind is not null) throw new InvalidDataException($"{kind} is not supported");
        if (body.Length < 6 || body.Length != 6 + 3 * body[5]) throw Wrong();
        if (body[0] != 8) throw new InvalidDataException($"JPEG with {body[0]} bits per sample is not supported");
        int rows = body[1] << 8 | body[2], columns = body[3] << 8 | body[4];
        // Some writers give the last strip as many rows as the others, or fill the last row of blocks below the picture.
        int block = 8;
        for (int i = 7; i < body.Length; i += 3) block = Math.Max(block, 8 * (body[i] & 15));
        mostHeight = (int)Math.Min(mostHeight, ((long)unitHeight + block - 1) / block * block);
        return columns == width && rows >= height && rows <= mostHeight && body[5] == components ? rows : throw TiffUnpacker.Damaged(
            $"a JPEG of {columns}x{rows} pixels with {body[5]} components in a strip or tile of {width}x{height} with {components}");
    }

    /// <summary>The rows of one JPEG, which Skia unpacks as they are asked for.</summary>
    private sealed class Rows : TiffUnpacker
    {
        private readonly TiffJpeg _owner;
        private readonly SKCodec _codec;
        private readonly SKImageInfo _info;

        public Rows(TiffJpeg owner, MemoryStream jpeg, int width, int height)
        {
            _owner = owner;
            // No colour space, so the numbers stay as they are.
            _info = new SKImageInfo(width, height, owner.IsGrey ? SKColorType.Gray8 : SKColorType.Rgba8888, SKAlphaType.Opaque);
            using SKData data = SKData.CreateCopy(jpeg.GetBuffer().AsSpan(0, (int)jpeg.Length));
            _codec = SKCodec.Create(data) ?? throw Failed();
            if (_codec.StartScanlineDecode(_info) == SKCodecResult.Success) return;
            _codec.Dispose();
            throw Failed();
        }

        private static InvalidDataException Failed() => Damaged("its JPEG data cannot be unpacked");

        public override unsafe void Read(Span<byte> to)
        {
            int rows = to.Length / (_info.Width * (_owner.IsGrey ? 1 : 3)), size = rows * _info.RowBytes;
            if (!_owner.IsGrey && _owner._rgba.Length < size) _owner._rgba = new byte[size];
            Span<byte> pixels = _owner.IsGrey ? to : _owner._rgba.AsSpan(0, size);
            fixed (byte* start = pixels)
            {
                // Fewer rows are what "incomplete input" is here.
                if (_codec.GetScanlines((IntPtr)start, rows, _info.RowBytes) != rows) throw Failed();
            }

            if (!_owner.IsGrey) PixelPacking.RgbaToRgb(pixels, to);
        }

        public override void Dispose() => _codec.Dispose();
    }
}
