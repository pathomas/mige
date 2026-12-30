namespace Mige.Tests.Support;

/// <summary>
/// Makes baseline JPEGs whose blocks of 8x8 samples each have one value, so that the decoded numbers are known exactly.
/// It can do what the usual writers do not: restart markers, other component names, several scans, wrong headers.
/// </summary>
internal sealed record FlatJpeg(int Width, int Height, params (byte Id, int Across, int Down)[] Components)
{
    /// <summary>The value of a block: component, column, row.</summary>
    public Func<int, int, int, byte> Value { get; init; } = (c, x, y) => (byte)(40 + 50 * c + 13 * x + 7 * y);

    /// <summary>MCUs between two restart markers; 0 for none.</summary>
    public int Restart { get; init; }

    /// <summary>One scan for each component.</summary>
    public bool Apart { get; init; }

    public byte Frame { get; init; } = 0xC0;
    public byte Precision { get; init; } = 8;

    /// <summary>Whole marker segments that go behind the start.</summary>
    public byte[] First { get; init; } = [];

    public static byte[] Segment(byte marker, params byte[] data) => [0xFF, marker, (byte)((data.Length + 2) >> 8), (byte)(data.Length + 2), .. data];

    /// <summary>The start of a JFIF file, which means YCbCr.</summary>
    public static byte[] Jfif { get; } = Segment(0xE0, [.. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0]);

    public static byte[] Adobe(byte transform) => Segment(0xEE, [.. "Adobe"u8, 0, 100, 0, 0, 0, 0, transform]);

    /// <summary>
    /// The quantisation divides by 8, so the first coefficient is the value less 128. The codes: 12 sizes of a
    /// difference, 4 bits each; and one bit for the end of a block.
    /// </summary>
    public static byte[] Tables { get; } =
    [
        .. Segment(0xDB, [0, .. Enumerable.Repeat((byte)8, 64)]),
        .. Segment(0xC4, [0x00, 0, 0, 0, 12, .. new byte[12], 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 0x10, 1, .. new byte[15], 0]),
    ];

    public byte[] Make(bool tables = true)
    {
        var file = new List<byte>([0xFF, 0xD8, .. First]);
        if (tables) file.AddRange(Tables);
        if (Restart > 0) file.AddRange(Segment(0xDD, 0, (byte)Restart));
        file.AddRange(Segment(Frame, [Precision, (byte)(Height >> 8), (byte)Height, (byte)(Width >> 8), (byte)Width, (byte)Components.Length,
            .. Components.SelectMany(c => (byte[])[c.Id, (byte)(c.Across << 4 | c.Down), 0])]));
        int[] all = [.. Enumerable.Range(0, Components.Length)];
        foreach (int[] scan in Apart ? all.Select(c => new[] { c }) : [all]) Scan(file, scan);
        file.AddRange([0xFF, 0xD9]);
        return [.. file];
    }

    private void Scan(List<byte> file, int[] scan)
    {
        file.AddRange(Segment(0xDA, [(byte)scan.Length, .. scan.SelectMany(c => (byte[])[Components[c].Id, 0]), 0, 63, 0]));
        int mostAcross = Components.Max(c => c.Across), mostDown = Components.Max(c => c.Down);
        bool alone = scan.Length == 1;
        int Blocks(int size, int part, int most) => ((size * part + most - 1) / most + 7) / 8;
        int across = alone ? Blocks(Width, Components[scan[0]].Across, mostAcross) : (Width + 8 * mostAcross - 1) / (8 * mostAcross);
        int down = alone ? Blocks(Height, Components[scan[0]].Down, mostDown) : (Height + 8 * mostDown - 1) / (8 * mostDown);
        var before = new int[Components.Length];
        int bits = 0, count = 0, restarts = 0;
        for (int mcu = 0; mcu < across * down; mcu++)
        {
            if (Restart > 0 && mcu > 0 && mcu % Restart == 0)
            {
                Align();
                file.AddRange([0xFF, (byte)(0xD0 + restarts++ % 8)]);
                Array.Clear(before);
            }

            foreach (int c in scan)
            {
                int wide = alone ? 1 : Components[c].Across, high = alone ? 1 : Components[c].Down;
                for (int i = 0; i < wide * high; i++) Block(c, mcu % across * wide + i % wide, mcu / across * high + i / wide);
            }
        }

        Align();

        void Block(int c, int x, int y)
        {
            int value = Value(c, x, y) - 128, difference = value - before[c], size = 0;
            before[c] = value;
            while (Math.Abs(difference) >> size != 0) size++;
            Put(size, 4);
            Put(difference < 0 ? difference + (1 << size) - 1 : difference, size);
            Put(0, 1);
        }

        void Put(int value, int length)
        {
            while (length-- > 0)
            {
                bits = bits << 1 | (value >> length & 1);
                if (++count < 8) continue;
                file.Add((byte)bits);
                if ((byte)bits == 0xFF) file.Add(0);
                bits = count = 0;
            }
        }

        void Align()
        {
            while (count != 0) Put(1, 1);
        }
    }
}
