namespace Mige.Codecs.Common;

/// <summary>
/// Unpacks the LZW of TIFF: codes of 9 to 12 bits with the highest bit first, which become longer one code earlier than
/// they must.
/// </summary>
internal sealed class TiffLzw : TiffUnpacker
{
    private const int Clear = 256, End = 257, MaxCodes = 4096;

    private readonly byte[] _data;

    // The string of each code: that of another code, and one more byte.
    private readonly ushort[] _before = new ushort[MaxCodes], _length = new ushort[MaxCodes];
    private readonly byte[] _first = new byte[MaxCodes], _last = new byte[MaxCodes];

    // The rest of a string that went over the end of the last piece, at the end of the array.
    private readonly byte[] _string = new byte[MaxCodes];
    private int _left;

    private int _at, _bits, _bitCount;
    private int _width = 9, _next = End + 1, _previous = -1;

    public TiffLzw(byte[] data)
    {
        // The first versions of the format began with the lowest bit. The first code is "clear", so they start like this.
        if (data is [0, var second, ..] && (second & 1) == 1) throw new InvalidDataException("old-style LZW is not supported");
        _data = data;
        for (int i = 0; i < Clear; i++) (_first[i], _last[i], _length[i]) = ((byte)i, (byte)i, 1);
    }

    public override void Read(Span<byte> to)
    {
        int rest = Math.Min(_left, to.Length);
        _string.AsSpan(MaxCodes - _left, rest).CopyTo(to);
        _left -= rest;
        to = to[rest..];
        while (to.Length > 0)
        {
            int code = NextString(), length = _length[code];
            if (length <= to.Length)
            {
                Fill(to[..length], code);
                to = to[length..];
                continue;
            }

            Fill(_string.AsSpan(MaxCodes - length), code);
            _string.AsSpan(MaxCodes - length, to.Length).CopyTo(to);
            _left = length - to.Length;
            return;
        }
    }

    private void Fill(Span<byte> to, int code)
    {
        for (int i = to.Length - 1; i >= 0; i--, code = _before[code]) to[i] = _last[code];
    }

    /// <summary>The next code that stands for a string, which is in the table then.</summary>
    private int NextString()
    {
        while (true)
        {
            while (_bitCount < _width)
            {
                if (_at == _data.Length) throw EndsEarly();
                _bits = _bits << 8 | _data[_at++];
                _bitCount += 8;
            }

            _bitCount -= _width;
            int code = _bits >> _bitCount & ((1 << _width) - 1);
            if (code == End) throw EndsEarly();
            if (code == Clear)
            {
                (_width, _next, _previous) = (9, End + 1, -1);
                continue;
            }

            // It can be the one that is made now: the string before, and its own first byte again.
            if (_previous < 0 ? code > Clear : code > _next) throw Damaged("its LZW data has a code that does not exist");
            // Some writers go on with a full table.
            if (_previous >= 0 && _next < MaxCodes)
            {
                _before[_next] = (ushort)_previous;
                _first[_next] = _first[_previous];
                _last[_next] = _first[code == _next ? _previous : code];
                _length[_next] = (ushort)(_length[_previous] + 1);
                if (++_next >= (1 << _width) - 1 && _width < 12) _width++;
            }

            _previous = code;
            return code;
        }
    }
}
