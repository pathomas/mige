using Mige.Codecs.Common;
using Mige.Core;

namespace Mige.Tests.Core;

public class DecodeContextTests
{
    private sealed class RecordingDecoder : IImageDecoder
    {
        public DecodeContext? Seen;
        public string Name => "Rec";
        public bool CanDecode(string path) => path.EndsWith(".rec");
        public bool CanDecode(ReadOnlySpan<byte> header) => false;
        public DecodedImage Decode(Stream stream) => new(1, 1, new byte[3]);
        public DecodedImage Decode(Stream stream, DecodeContext context) { Seen = context; return Decode(stream); }
    }

    private static (DecoderRegistry, EncoderRegistry, RecordingDecoder) Setup()
    {
        var decoders = new DecoderRegistry(); var rec = new RecordingDecoder(); decoders.Register(rec);
        var encoders = new EncoderRegistry(); encoders.Register(new PngImageEncoder());
        return (decoders, encoders, rec);
    }

    [Fact]
    public void The_wanted_space_is_sRGB_by_default_and_null_means_that_of_the_source()
    {
        Assert.Equal(RgbColorSpace.Srgb, new DecodeContext().ColorSpace);
        Assert.Null(new DecodeContext("a.jpg", 16, null).ColorSpace);
    }

    [Fact]
    public void Converter_passes_the_full_source_path()
    {
        string dir = Directory.CreateTempSubdirectory().FullName, input = Path.Combine(dir, "a.rec");
        try
        {
            File.WriteAllBytes(input, [1]);
            var (decoders, encoders, rec) = Setup();
            new ImageConverter(decoders, encoders).Convert(input, Path.Combine(dir, "a.png"));
            Assert.Equal(Path.GetFullPath(input), rec.Seen!.SourcePath);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task BatchConverter_passes_the_full_source_path()
    {
        string dir = Directory.CreateTempSubdirectory().FullName, input = Path.Combine(dir, "a.rec");
        try
        {
            File.WriteAllBytes(input, [1]);
            var (decoders, encoders, rec) = Setup();
            var result = await new BatchConverter(decoders, encoders).ConvertBatchAsync(
                [new BatchWorkItem(input, Path.Combine(dir, "a.png"))], "png");
            Assert.Empty(result.Failures);
            Assert.Equal(Path.GetFullPath(input), rec.Seen!.SourcePath);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void BenchmarkRunner_passes_the_full_source_path()
    {
        string dir = Directory.CreateTempSubdirectory().FullName, input = Path.Combine(dir, "a.rec");
        try
        {
            File.WriteAllBytes(input, [1]);
            var (decoders, encoders, rec) = Setup();
            var results = new BenchmarkRunner(decoders, encoders).Run(
                [new BenchmarkWorkItem(input, "png", Path.Combine(dir, "a.png"))]);
            Assert.All(results, r => Assert.Null(r.Error));
            Assert.Equal(Path.GetFullPath(input), rec.Seen!.SourcePath);
        }
        finally { Directory.Delete(dir, true); }
    }
}
