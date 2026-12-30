using System.IO.Compression;

namespace Mige.Codecs.Common;

/// <summary>
/// Unpacks one strip or tile of a TIFF file, from its start on. What is wrong with the data is an
/// <see cref="InvalidDataException"/>.
/// </summary>
internal abstract class TiffUnpacker : IDisposable
{
    /// <summary>Gives the next bytes: whole rows, and all of them. What comes behind the last one that is asked for is ignored.</summary>
    public abstract void Read(Span<byte> to);

    public virtual void Dispose()
    {
    }

    public static InvalidDataException Damaged(string detail) => new($"the file is damaged: {detail}");

    public static InvalidDataException EndsEarly() => Damaged("its data ends early");
}

internal sealed class TiffPackBits(byte[] data) : TiffUnpacker
{
    private int _at, _left; // of the run
    private bool _repeat;

    public override void Read(Span<byte> to)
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
        if (count > data.Length - _at) throw EndsEarly();
        _at += count;
        return data.AsSpan(_at - count, count);
    }
}

/// <param name="size">How many bytes will be read in all.</param>
internal sealed class TiffDeflate(byte[] data, long size) : TiffUnpacker
{
    private readonly ZLibStream _stream = new(new MemoryStream(data), CompressionMode.Decompress);
    private long _left = size;

    public override void Read(Span<byte> to)
    {
        try
        {
            _stream.ReadExactly(to);
            _left -= to.Length;
            if (_left > 0) return;
            // A little further, to the checksum: it can be missing, but not wrong. More data than that is not looked at.
            Span<byte> rest = stackalloc byte[4096];
            for (int i = 0; i < 4 && _stream.Read(rest) > 0; i++)
            {
            }
        }
        catch (EndOfStreamException)
        {
            throw EndsEarly();
        }
        catch (InvalidDataException)
        {
            throw Damaged("its Deflate data cannot be unpacked"); // the message of .NET speaks of an archive
        }
    }

    public override void Dispose() => _stream.Dispose();
}
