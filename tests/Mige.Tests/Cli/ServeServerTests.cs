using System.Text.Json;
using Mige.Cli;
using Mige.Core;

namespace Mige.Tests.Cli;

[Collection(ConsoleCollection.Name)]
public sealed class ServeServerTests : IDisposable
{
    private readonly TextWriter _out = Console.Out, _error = Console.Error;
    private readonly TextReader _in = Console.In;
    private readonly StringWriter _stdout = new(), _stderr = new();
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;

    public ServeServerTests()
    {
        Console.SetOut(_stdout);
        Console.SetError(_stderr);
    }

    public void Dispose()
    {
        Console.SetOut(_out);
        Console.SetError(_error);
        Console.SetIn(_in);
        Directory.Delete(_dir, true);
    }

    [Fact]
    public async Task Ready_ping_malformed_line_and_shutdown()
    {
        Console.SetIn(new StringReader(
            "{not-json}\n" +
            "{\"id\":\"p\",\"command\":\"ping\"}\n" +
            "{\"id\":\"s\",\"command\":\"shutdown\"}\n"));
        var decoders = new DecoderRegistry();
        var encoders = new EncoderRegistry();
        var server = new ServeServer(decoders, encoders);

        Assert.Equal(0, await server.RunAsync(2));

        string[] lines = _stdout.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.True(lines.Length >= 4);
        using JsonDocument ready = JsonDocument.Parse(lines[0]);
        Assert.Equal(1, ready.RootElement.GetProperty("protocol").GetInt32());
        Assert.True(ready.RootElement.GetProperty("ready").GetBoolean());

        using JsonDocument malformed = JsonDocument.Parse(lines[1]);
        Assert.False(malformed.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid-json", malformed.RootElement.GetProperty("error").GetString());

        using JsonDocument ping = JsonDocument.Parse(lines[2]);
        Assert.True(ping.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("p", ping.RootElement.GetProperty("id").GetString());

        using JsonDocument shutdown = JsonDocument.Parse(lines[3]);
        Assert.True(shutdown.RootElement.GetProperty("shutdown").GetBoolean());
    }

    [Fact]
    public async Task A_damaged_file_between_good_files_does_not_end_the_process()
    {
        var decoders = new DecoderRegistry();
        decoders.Register(new SrcDecoder());
        var encoders = new EncoderRegistry();
        encoders.Register(new OneByteEncoder());

        string good1 = Path.Combine(_dir, "1.src");
        string good2 = Path.Combine(_dir, "2.src");
        string bad = Path.Combine(_dir, "bad.src");
        File.WriteAllBytes(good1, [1]);
        File.WriteAllBytes(good2, [1]);
        File.WriteAllBytes(bad, [0]);

        Console.SetIn(new StringReader(
            $"{{\"id\":1,\"command\":\"convert\",\"input\":\"{good1}\",\"output\":\"{Path.Combine(_dir, "1.png")}\",\"options\":{{\"format\":\"png\"}}}}\n" +
            $"{{\"id\":2,\"command\":\"convert\",\"input\":\"{bad}\",\"output\":\"{Path.Combine(_dir, "bad.png")}\",\"options\":{{\"format\":\"png\"}}}}\n" +
            $"{{\"id\":3,\"command\":\"convert\",\"input\":\"{good2}\",\"output\":\"{Path.Combine(_dir, "2.png")}\",\"options\":{{\"format\":\"png\"}}}}\n" +
            "{\"id\":4,\"command\":\"shutdown\"}\n"));

        var server = new ServeServer(decoders, encoders);
        Assert.Equal(0, await server.RunAsync(1));

        string[] lines = _stdout.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(lines, line => line.Contains("\"ok\":true") && line.Contains("\"id\":1"));
        Assert.Contains(lines, line => line.Contains("\"error\":\"damaged-file\"") && line.Contains("\"id\":2"));
        Assert.Contains(lines, line => line.Contains("\"ok\":true") && line.Contains("\"id\":3"));
        Assert.True(File.Exists(Path.Combine(_dir, "1.png")));
        Assert.True(File.Exists(Path.Combine(_dir, "2.png")));
        Assert.False(File.Exists(Path.Combine(_dir, "bad.png")));
    }

    private sealed class SrcDecoder : IImageDecoder
    {
        public string Name => "Src";
        public bool CanDecode(string path) => path.EndsWith(".src", StringComparison.OrdinalIgnoreCase);
        public bool CanDecode(ReadOnlySpan<byte> header) => false;
        public DecodedImage Decode(Stream stream) => Decode(stream, new DecodeContext());
        public DecodedImage Decode(Stream stream, DecodeContext context)
        {
            int sample = stream.ReadByte();
            if (sample == 0) throw new MigeConversionException("damaged");
            byte[] pixels = [1, 2, 3];
            return new DecodedImage(1, 1, pixels);
        }
    }

    private sealed class OneByteEncoder : IImageEncoder
    {
        public string Name => "PNG";
        public int MaxBitDepth => 8;
        public bool CanEncode(string format) => format.Equals("png", StringComparison.OrdinalIgnoreCase);
        public byte[] Encode(DecodedImage image, EncodeOptions options) => [image.Pixels[0]];
    }
}
