using SkiaSharp;

namespace Mige.Codecs.Common;

/// <summary>
/// Unpacks the JPEGs of the strips or tiles of a TIFF file with Skia. Skia needs a complete JPEG each, guesses its
/// colours from markers that say nothing in a TIFF, and gives a half picture without a word when data is missing. So each
/// one is taken apart, checked down to its last code, and put together again.
/// </summary>
/// <param name="ycbcr">Whether the TIFF says that three components are YCbCr; else they are taken as they are.</param>
internal sealed class TiffJpeg(int components, bool ycbcr)
{
    private const byte Start = 0xD8, End = 0xD9, Restart0 = 0xD0, HuffmanTables = 0xC4, QuantisationTables = 0xDB, RestartInterval = 0xDD, Scan = 0xDA;

    /// <summary>
    /// The tables that are valid at a place of a JPEG, as whole segments: 4 for the quantisation, then 4 of codes for the
    /// first coefficient of a block and 4 for the others. Each new one takes the place of an old one, so a file cannot
    /// make them long.
    /// </summary>
    private sealed record Tables(byte[]?[] Segments, HuffmanTable?[] Codes, int Restart)
    {
        public Tables Copy() => new([.. Segments], [.. Codes], Restart);
        public int Restart { get; set; } = Restart;
    }

    private readonly record struct Component(byte Id, int Across, int Down);

    private readonly Tables _common = new(new byte[]?[12], new HuffmanTable?[8], 0);

    // Used again for each strip.
    private byte[] _rgba = [];

    /// <summary>Takes the tables that the strips share (tag 347), a JPEG without a picture.</summary>
    public void ReadTables(byte[] data)
    {
        var reader = new Segments(data);
        while (!reader.AtEnd && reader.Next(out ReadOnlySpan<byte> body) is var marker && marker != End) ReadTable(marker, body, _common);
    }

    /// <param name="height">The rows that are needed.</param>
    /// <param name="mostHeight">How many it may have.</param>
    public TiffUnpacker Open(byte[] data, int width, int height, int mostHeight)
    {
        Tables tables = _common.Copy();
        var jpeg = new MemoryStream(data.Length + 1024);
        jpeg.Write([0xFF, Start]);
        // Only this decides about the colours then: 1 is YCbCr, 0 no conversion.
        if (components == 3) Put(jpeg, 0xEE, [.. "Adobe"u8, 0, 100, 0, 0, 0, 0, ycbcr ? (byte)1 : (byte)0]);

        var reader = new Segments(data);
        Component[]? frame = null;
        var missing = new HashSet<int>(Enumerable.Range(0, components));
        while (true)
        {
            byte marker = reader.Next(out ReadOnlySpan<byte> body);
            if (marker == End) break;
            if (marker is >= 0xC0 and <= 0xCF and not (HuffmanTables or 0xC8 or 0xCC))
            {
                if (frame is not null) throw Wrong();
                frame = ReadFrame(marker, body, width, height, mostHeight, out height);
                Put(jpeg, marker, body);
            }
            else if (marker == Scan)
            {
                if (frame is null) throw Wrong();
                for (int i = 0; i < 12; i++)
                {
                    if (tables.Segments[i] is { } table) Put(jpeg, i < 4 ? QuantisationTables : HuffmanTables, table);
                }

                Put(jpeg, RestartInterval, [(byte)(tables.Restart >> 8), (byte)tables.Restart]);
                Put(jpeg, Scan, body);
                jpeg.Write(CheckScan(ref reader, body, frame, missing, tables, width, height));
            }
            else
            {
                ReadTable(marker, body, tables);
            }
        }

        if (missing.Count > 0) throw TiffUnpacker.EndsEarly();
        jpeg.Write([0xFF, End]);
        return new Rows(this, jpeg, width, height);
    }

    private static InvalidDataException Wrong() => TiffUnpacker.Damaged("its JPEG data is not in order");

    private static void Put(MemoryStream to, byte marker, ReadOnlySpan<byte> body)
    {
        to.Write([0xFF, marker, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2)]);
        to.Write(body);
    }

    private static void ReadTable(byte marker, ReadOnlySpan<byte> body, Tables tables)
    {
        switch (marker)
        {
            case QuantisationTables:
                while (body.Length > 0)
                {
                    int size = body[0] >> 4 == 0 ? 65 : 129;
                    if ((body[0] & 15) > 3 || size > body.Length) throw Wrong();
                    tables.Segments[body[0] & 15] = body[..size].ToArray();
                    body = body[size..];
                }

                break;
            case HuffmanTables:
                while (body.Length > 0)
                {
                    int count = 0;
                    if (body.Length < 17 || (body[0] & 0xEF) > 3) throw Wrong();
                    foreach (byte codes in body[1..17]) count += codes;
                    if (count > 256 || body.Length < 17 + count) throw Wrong();
                    int slot = (body[0] >> 4) * 4 + (body[0] & 15);
                    tables.Segments[4 + slot] = body[..(17 + count)].ToArray();
                    tables.Codes[slot] = new HuffmanTable(tables.Segments[4 + slot]!);
                    body = body[(17 + count)..];
                }

                break;
            case RestartInterval:
                if (body.Length != 2) throw Wrong();
                tables.Restart = body[0] << 8 | body[1];
                break;
            case >= 0xE0 and <= 0xEF or 0xFE: // what programs add, and comments
                break;
            case 0xCC:
                throw new InvalidDataException("JPEG with arithmetic coding is not supported");
            default:
                throw Wrong();
        }
    }

    private Component[] ReadFrame(byte marker, ReadOnlySpan<byte> body, int width, int height, int mostHeight, out int stored)
    {
        // Skia reads progressive ones, but nobody could tell then whether all of the data is there.
        string? kind = marker switch { 0xC0 or 0xC1 => null, 0xC2 => "progressive JPEG", 0xC3 => "lossless JPEG", >= 0xC9 => "JPEG with arithmetic coding", _ => "hierarchical JPEG" };
        if (kind is not null) throw new InvalidDataException($"{kind} is not supported");
        if (body.Length < 6 || body.Length != 6 + 3 * body[5]) throw Wrong();
        if (body[0] != 8) throw new InvalidDataException($"JPEG with {body[0]} bits per sample is not supported");
        stored = body[1] << 8 | body[2];
        int across = body[3] << 8 | body[4];
        // Some writers give the last strip as many rows as the others.
        if (across != width || stored < height || stored > mostHeight || body[5] != components)
        {
            throw TiffUnpacker.Damaged($"a JPEG of {across}x{stored} pixels with {body[5]} components in a strip or tile of {width}x{height} with {components}");
        }

        var frame = new Component[components];
        for (int i = 0; i < components; i++)
        {
            byte factors = body[7 + 3 * i];
            frame[i] = new Component(body[6 + 3 * i], factors >> 4, factors & 15);
            if (frame[i].Across is < 1 or > 4 || frame[i].Down is < 1 or > 4) throw Wrong();
        }

        return frame;
    }

    /// <summary>
    /// Reads all codes of a scan, without making pixels of them, and gives its bytes. It must have the codes for each block
    /// of the picture and nothing else.
    /// </summary>
    private static ReadOnlySpan<byte> CheckScan(
        ref Segments reader, ReadOnlySpan<byte> header, Component[] frame, HashSet<int> missing, Tables tables, int width, int height)
    {
        if (header.Length < 1 || header[0] < 1 || header.Length != 4 + 2 * header[0]) throw Wrong();
        int mostAcross = frame.Max(c => c.Across), mostDown = frame.Max(c => c.Down);
        int unitWidth = 8 * mostAcross, unitHeight = 8 * mostDown;
        var blocks = new List<(HuffmanTable First, HuffmanTable Others)>(); // of one unit
        for (int i = 0; i < header[0]; i++)
        {
            byte id = header[1 + 2 * i], use = header[2 + 2 * i];
            int index = Array.FindIndex(frame, c => c.Id == id);
            while (index >= 0 && !missing.Contains(index)) index = Array.FindIndex(frame, index + 1, c => c.Id == id); // some have the same name
            if (index < 0 || (use & 0xCC) != 0) throw Wrong();
            missing.Remove(index);
            if (tables.Codes[use >> 4] is not { } first || tables.Codes[4 + (use & 15)] is not { } others) throw TiffUnpacker.Damaged("a table of its JPEG data is missing");
            Component component = frame[index];
            int count = component.Across * component.Down;
            if (header[0] == 1)
            {
                // Alone it comes block after block, and only as many as it needs.
                count = 1;
                (width, height) = (Divide(width * component.Across, mostAcross), Divide(height * component.Down, mostDown));
                unitWidth = unitHeight = 8;
            }

            for (int n = 0; n < count; n++) blocks.Add((first, others));
        }

        if (blocks.Count > 10) throw Wrong(); // the most that the standard allows

        ReadOnlySpan<byte> rest = reader.Rest;
        var bits = new BitReader(rest);
        long units = (long)Divide(width, unitWidth) * Divide(height, unitHeight);
        for (long unit = 0; unit < units; unit++)
        {
            if (tables.Restart > 0 && unit > 0 && unit % tables.Restart == 0) bits.Restart((byte)(Restart0 + (unit / tables.Restart - 1) % 8));
            foreach (var (first, others) in blocks)
            {
                bits.Skip(bits.Decode(first) & 15);
                for (int at = 1; at < 64; at++)
                {
                    int code = bits.Decode(others), size = code & 15;
                    if (size == 0 && code != 0xF0) break; // the rest of the block is 0
                    at += code >> 4; // so many are 0 before the next
                    if (at > 63) throw TiffUnpacker.Damaged("its JPEG data has too many values in a block");
                    bits.Skip(size);
                }
            }
        }

        int length = bits.End();
        reader.Skip(length);
        return rest[..length];

        static int Divide(int value, int by) => (value + by - 1) / by;
    }

    /// <summary>Goes through a JPEG from marker to marker.</summary>
    private ref struct Segments
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _at = 2;

        public Segments(ReadOnlySpan<byte> data)
        {
            if (data is not [0xFF, Start, ..]) throw TiffUnpacker.Damaged("its JPEG data has no start");
            _data = data;
        }

        public readonly bool AtEnd => _at == _data.Length;
        public readonly ReadOnlySpan<byte> Rest => _data[_at..];

        public void Skip(int count) => _at += count;

        /// <summary>The next marker, and what belongs to it.</summary>
        public byte Next(out ReadOnlySpan<byte> body)
        {
            body = [];
            if (_at < _data.Length && _data[_at] != 0xFF) throw Wrong();
            while (_at < _data.Length && _data[_at] == 0xFF) _at++; // a marker can have several
            if (_at == _data.Length) throw TiffUnpacker.EndsEarly();
            byte marker = _data[_at++];
            if (marker == TiffJpeg.End) return marker;
            if (_data.Length - _at < 2) throw TiffUnpacker.EndsEarly();
            int length = _data[_at] << 8 | _data[_at + 1];
            if (length < 2) throw Wrong();
            if (length > _data.Length - _at) throw TiffUnpacker.EndsEarly();
            body = _data.Slice(_at + 2, length - 2);
            _at += length;
            return marker;
        }
    }

    /// <summary>The codes of a table, as in the segment: its number, how many there are of 1 to 16 bits, and what they mean.</summary>
    private sealed class HuffmanTable
    {
        // For the next 8 bits: the length of the code and what it means, or 0 for a longer one.
        private readonly ushort[] _short = new ushort[256];
        // For each length: the first number that is no code of it (with 16 bits, so that they can be compared), and the
        // distance from a code to its place in the segment.
        private readonly int[] _end = new int[17], _offset = new int[17];
        private readonly byte[] _segment;

        public HuffmanTable(byte[] segment)
        {
            _segment = segment;
            int code = 0, at = 17;
            for (int length = 1; length <= 16; length++, code <<= 1)
            {
                _offset[length] = at - code;
                for (int i = 0; i < segment[length]; i++, code++, at++)
                {
                    if (code >= 1 << length) throw Wrong();
                    if (length <= 8) _short.AsSpan(code << (8 - length), 1 << (8 - length)).Fill((ushort)(length << 8 | segment[at]));
                }

                _end[length] = code << (16 - length);
            }
        }

        /// <param name="next">The next 16 bits.</param>
        /// <returns>The length of the code, 0 when there is none, and what it means.</returns>
        public (int Length, int Value) Find(int next)
        {
            int found = _short[next >> 8];
            if (found != 0) return (found >> 8, found & 255);
            for (int length = 9; length <= 16; length++)
            {
                if (next < _end[length]) return (length, _segment[_offset[length] + (next >> (16 - length))]);
            }

            return (0, 0);
        }
    }

    /// <summary>Reads the bits of a scan. Behind a byte FF there is a 0 that does not count; else it starts a marker.</summary>
    private ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private ulong _bits;
        private int _count, _at;

        private void Fill()
        {
            while (_count <= 48 && _at < _data.Length)
            {
                byte next = _data[_at];
                if (next == 0xFF)
                {
                    if (_at + 1 == _data.Length || _data[_at + 1] != 0) return;
                    _at++;
                }

                _at++;
                _bits = _bits << 8 | next;
                _count += 8;
            }
        }

        public int Decode(HuffmanTable table)
        {
            if (_count < 16) Fill();
            // Behind the last bits there are 0 for a moment.
            int next = (int)(_count >= 16 ? _bits >> (_count - 16) : _bits << (16 - _count)) & 0xFFFF;
            var (length, value) = table.Find(next);
            if (length > _count) throw TiffUnpacker.EndsEarly();
            if (length == 0) throw TiffUnpacker.Damaged("its JPEG data has a code that does not exist");
            _count -= length;
            return value;
        }

        public void Skip(int count)
        {
            if (_count < count) Fill();
            if (_count < count) throw TiffUnpacker.EndsEarly();
            _count -= count;
        }

        /// <summary>The place of the next marker. Before it there may only be the unused bits of the last byte.</summary>
        public int End()
        {
            Fill();
            if (_count >= 8) throw TiffUnpacker.Damaged("its JPEG data has more blocks than the picture");
            _bits = 0;
            _count = 0;
            return _at;
        }

        public void Restart(byte marker)
        {
            End();
            while (_at + 1 < _data.Length && _data[_at] == 0xFF && _data[_at + 1] == 0xFF) _at++;
            if (_at + 1 >= _data.Length) throw TiffUnpacker.EndsEarly();
            if (_data[_at + 1] != marker) throw TiffUnpacker.Damaged("a part of its JPEG data is missing");
            _at += 2;
        }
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
                if (_codec.GetScanlines((IntPtr)start, rows, _info.RowBytes) != rows) throw Failed();
            }

            if (!_owner.IsGrey) PixelPacking.RgbaToRgb(pixels, to);
        }

        public override void Dispose() => _codec.Dispose();
    }

    private bool IsGrey => components == 1;
}
