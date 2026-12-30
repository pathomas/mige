using System.Globalization;
using BitMiracle.LibTiff.Classic;

namespace Mige.Codecs.Common;

/// <summary>The file with a directory added behind it. The file stays open.</summary>
internal sealed class TiffPageStream(Stream file, byte[] directory) : TiffStream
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
internal sealed class TiffMessages : TiffErrorHandler
{
    [ThreadStatic]
    private static List<string>? _messages;

    private static readonly TiffMessages Handler = new();
    private readonly TiffErrorHandler _before;

    private TiffMessages() => _before = Tiff.SetErrorHandler(this) ?? new TiffErrorHandler(); // none: the default was not needed yet

    /// <summary>Starts to keep the messages of this thread.</summary>
    /// <exception cref="InvalidDataException">
    /// They do not come here, because another part of the program has put its own handler in place since. This one is not
    /// put back: a handler that passes messages on to it would then call itself without end.
    /// </exception>
    public static void Start()
    {
        GC.KeepAlive(Handler); // puts the handler in place
        _messages = [];
        Tiff.Warning(null, "mige", "a test of the error handler, to be ignored");
        if (_messages.Count == 0)
        {
            throw new InvalidDataException("another part of the program has replaced the error handler of LibTiff.NET, "
                + "and without it mige cannot tell whether a compressed TIFF is complete");
        }

        _messages.Clear();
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
