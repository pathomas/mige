using System.Diagnostics;
using System.IO.Pipes;
using Mige.Codecs.Common;
using Mige.Codecs.Dng;
using Mige.Core;
using Mige.Tests.Dng;
using Mige.Tests.Support;

namespace Mige.Tests.Core;

public sealed class DecoderRegistryTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Claims .tif files whose last byte is <paramref name="last"/>, which is far behind the header.</summary>
    private sealed class ByContent(byte last) : IImageDecoder
    {
        public string Name => $"Last {last}";
        public bool CanDecode(string path) => path.EndsWith(".tif");
        public bool CanDecode(ReadOnlySpan<byte> header) => true;
        public bool CanDecode(Stream stream)
        {
            Assert.Equal(0, stream.Position); // also after another decoder has read it
            stream.Seek(-1, SeekOrigin.End);
            return stream.ReadByte() == last;
        }

        public DecodedImage Decode(Stream stream) => throw new NotSupportedException();
    }

    /// <summary>Only the members that every decoder must have.</summary>
    private sealed class ByHeader(byte first) : IImageDecoder
    {
        public int HeaderLength;
        public string Name => $"First {first}";
        public bool CanDecode(string path) => path.EndsWith(".old");
        public bool CanDecode(ReadOnlySpan<byte> header)
        {
            HeaderLength = header.Length;
            return header.Length > 0 && header[0] == first;
        }

        public DecodedImage Decode(Stream stream) => throw new NotSupportedException();
    }

    private string Write(string name, byte[] bytes)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static DecoderRegistry Registry(params IImageDecoder[] decoders)
    {
        var registry = new DecoderRegistry();
        foreach (var decoder in decoders) registry.Register(decoder);
        return registry;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Decoders_of_one_extension_are_told_apart_by_the_whole_file(bool swapped)
    {
        ByContent one = new(1), two = new(2);
        var registry = swapped ? Registry(two, one) : Registry(one, two);
        byte[] file = new byte[100];
        file[^1] = 1;
        Assert.Same(one, registry.Resolve(Write("one.tif", file)));
        file[^1] = 2;
        Assert.Same(two, registry.Resolve(Write("two.tif", file)));
        Assert.Same(two, registry.Resolve(Write("two", file))); // no extension
    }

    [Fact]
    public void One_match_by_extension_is_taken_without_a_look_at_the_file()
    {
        var one = new ByContent(1);
        Assert.Same(one, Registry(one, new ByHeader(1)).Resolve(Path.Combine(_folder, "missing.tif")));
    }

    [Fact]
    public void A_decoder_without_the_stream_member_gets_the_first_16_bytes()
    {
        ByHeader one = new(1), two = new(2);
        var registry = Registry(one, two);
        Assert.Same(one, registry.Resolve(Write("a.old", [1, .. new byte[99]])));
        Assert.Equal(16, one.HeaderLength);
        Assert.Same(two, registry.Resolve(Write("b", [2, 0, 0])));
        Assert.Equal(3, two.HeaderLength);
        Assert.Null(registry.Resolve(Write("c", [3])));
        Assert.Null(registry.Resolve(Write("empty", [])));
        Assert.Null(registry.Resolve(Path.Combine(_folder, "missing")));
        Assert.NotNull(registry.Resolve(Path.Combine(_folder, "missing.old"))); // its Decode reports the real error
    }

    /// <summary>Claims .tif files, but cannot read this one.</summary>
    private sealed class Failing : IImageDecoder
    {
        public string Name => "Failing";
        public bool CanDecode(string path) => path.EndsWith(".tif");
        public bool CanDecode(ReadOnlySpan<byte> header) => false;
        public bool CanDecode(Stream stream) => throw new EndOfStreamException();
        public DecodedImage Decode(Stream stream) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void After_a_decoder_that_fails_the_next_one_is_asked(bool swapped)
    {
        var one = new ByContent(1);
        var registry = swapped ? Registry(one, new Failing()) : Registry(new Failing(), one);
        Assert.Same(one, registry.Resolve(Write("one.tif", [0, 1])));
        Assert.Same(one, registry.Resolve(Write("one", [0, 1])));
    }

    // "mige <(cat picture) out.jpg" gives the program a pipe. Its bytes can be read only once, so nothing is sniffed.
    [Fact]
    public async Task A_pipe_without_an_extension_is_no_error_of_its_own()
    {
        using var pipe = new Pipe(_folder);
        Assert.Null(await Task.Run(() => Registry(new ByContent(1), new ByHeader(1)).Resolve(pipe.Path)).WaitAsync(TimeSpan.FromSeconds(30)));
    }

    /// <summary>A file that cannot seek, with one byte written to it.</summary>
    private sealed class Pipe : IDisposable
    {
        private readonly NamedPipeServerStream? _server;
        public string Path { get; }

        public Pipe(string folder)
        {
            if (OperatingSystem.IsWindows())
            {
                string name = $"mige-{Guid.NewGuid():N}";
                _server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                _ = _server.WaitForConnectionAsync();
                Path = $@"\\.\pipe\{name}";
                return;
            }

            Path = System.IO.Path.Combine(folder, "pipe");
            using (var mkfifo = Process.Start("mkfifo", [Path])) mkfifo.WaitForExit();
            _ = Task.Run(() => File.WriteAllBytes(Path, [1])); // waits for the reader
        }

        public void Dispose() => _server?.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_dng_without_an_extension_is_found_and_an_ordinary_tiff_is_not(bool bigTiff)
    {
        var dng = new DngImageDecoder();
        var registry = Registry(new CommonImageDecoder(), dng);
        Assert.Same(dng, registry.Resolve(Write("dng", SyntheticDng.LinearRaw(2, 1, new ushort[6], bigTiff: bigTiff))));
        Assert.Null(registry.Resolve(Write("tiff", DngSignatureTests.Picture())));
    }
}
