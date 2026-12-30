using Mige.Core;

namespace Mige.Tests.Core;

/// <summary>What the converters say when an image is not in the colour space asked for.</summary>
public sealed class ColorSpaceConversionTests : IDisposable
{
    private static readonly EncodeOptions P3 = new(ColorSpace: RgbColorSpace.DisplayP3);
    private readonly string _dir = Directory.CreateTempSubdirectory("mige-test-space-").FullName;
    private readonly List<string> _notes = [];

    public void Dispose() => Directory.Delete(_dir, true);

    private static DecodedImage In(RgbColorSpace space, bool noted = false) =>
        new(1, 1, new byte[3]) { ColorSpace = space, ColorSpaceNoted = noted };

    /// <summary>Gives these images, whatever is asked for.</summary>
    private sealed class Decoder(DecodedImage[] images) : IMultiImageDecoder
    {
        public string Name => "Fake";
        public bool CanDecode(string path) => path.EndsWith(".src");
        public bool CanDecode(ReadOnlySpan<byte> header) => false;
        public DecodedImage Decode(Stream stream) => images[0];

        public int DecodeAll(Stream stream, DecodeContext context, Action<int, int, DecodedImage> onImage)
        {
            for (int i = 0; i < images.Length; i++) onImage(i + 1, images.Length, images[i]);
            return images.Length;
        }
    }

    /// <summary>Writes the space of the image it is given as its only byte.</summary>
    private sealed class Encoder : IImageEncoder
    {
        public string Name => "fake";
        public int MaxBitDepth => 16;
        public bool CanEncode(string f) => f == "out";
        public byte[] Encode(DecodedImage image, EncodeOptions options) => [(byte)image.ColorSpace];
    }

    private void Run(EncodeOptions? options, bool all, params DecodedImage[] images)
    {
        var decoders = new DecoderRegistry();
        decoders.Register(new Decoder(images));
        var encoders = new EncoderRegistry();
        encoders.Register(new Encoder());
        var converter = new ImageConverter(decoders, encoders);
        string input = Path.Combine(_dir, "a.src"), output = Path.Combine(_dir, "a.out");
        File.WriteAllBytes(input, [1]);
        if (all) converter.ConvertAll(input, output, null, options, _notes.Add);
        else converter.Convert(input, output, null, options, _notes.Add);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_image_in_another_space_is_noted_and_written_in_it(bool all)
    {
        Run(P3, all, In(RgbColorSpace.AdobeRgb));

        Assert.Equal(["a.src: not converted to Display P3, so the output is in Adobe RGB"], _notes);
        Assert.Equal([(byte)RgbColorSpace.AdobeRgb], File.ReadAllBytes(Path.Combine(_dir, "a.out")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Nothing_is_noted_when_there_is_nothing_new_to_say(bool all)
    {
        Run(P3, all, In(RgbColorSpace.DisplayP3));
        Run(null, all, In(RgbColorSpace.Srgb));
        Run(new EncodeOptions(ColorSpace: null), all, In(RgbColorSpace.Rec2020)); // that of the source
        Run(P3, all, In(RgbColorSpace.Srgb, noted: true)); // the decoder has said why

        Assert.Empty(_notes);
    }

    [Fact]
    public void Several_images_get_one_note()
    {
        Run(P3, true, In(RgbColorSpace.Srgb), In(RgbColorSpace.Srgb));
        Assert.Equal(["a.src: 2 images written", "a.src: not converted to Display P3, so the output is in sRGB"], _notes);

        _notes.Clear();
        Run(P3, true, In(RgbColorSpace.Srgb), In(RgbColorSpace.DisplayP3), In(RgbColorSpace.Srgb, noted: true), In(RgbColorSpace.Rec2020));
        Assert.Equal(
            ["a.src: 4 images written", "a.src: 2 of 4 images not converted to Display P3, so their output is in sRGB or Rec.2020"], _notes);
    }

    [Fact]
    public void The_note_about_the_depth_comes_too()
    {
        Run(P3 with { BitDepth = 16 }, false, In(RgbColorSpace.Srgb));

        Assert.Equal(["a.src: decoded at 8 bits, so the output is 8-bit", "a.src: not converted to Display P3, so the output is in sRGB"], _notes);
    }
}
