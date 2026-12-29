using System.Runtime.CompilerServices;
using Mige.Core;

namespace Mige.Tests.Core;

/// <summary><see cref="ImageConverter.ConvertAll"/> with a decoder that gives the images it is told to.</summary>
public sealed class ConvertAllTests : IDisposable
{
    private static readonly EncodeOptions Sixteen = new(BitDepth: 16);
    private readonly string _dir = Directory.CreateTempSubdirectory("mige-test-convert-all-").FullName;
    private readonly List<string> _notes = [];

    public void Dispose() => Directory.Delete(_dir, true);

    private static DecodedImage Eight(byte value) => new(1, 1, [value, value, value]);

    private static DecodedImage Deep(byte value) => new(1, 1, new ushort[] { value, value, value });

    /// <summary>Gives one image, like most decoders.</summary>
    private class SingleDecoder(DecodedImage image) : IImageDecoder
    {
        public string Name => "Fake";
        public bool CanDecode(string path) => path.EndsWith(".src");
        public bool CanDecode(ReadOnlySpan<byte> header) => false;
        public DecodedImage Decode(Stream stream) => image;
    }

    private sealed class MultiDecoder(params Func<DecodedImage>[] images) : SingleDecoder(Eight(99)), IMultiImageDecoder
    {
        /// <summary>Set to check that nobody keeps an image once it is written.</summary>
        public bool ChecksMemory;

        public int DecodeAll(Stream stream, DecodeContext context, Action<int, int, DecodedImage> onImage)
        {
            for (int i = 0; i < images.Length; i++)
            {
                var given = Give(i, onImage);
                if (!ChecksMemory) continue;
                GC.Collect();
                Assert.False(given.IsAlive, $"Image {i + 1} is still in use.");
            }

            return images.Length;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private WeakReference Give(int i, Action<int, int, DecodedImage> onImage)
        {
            var image = images[i]();
            onImage(i + 1, images.Length, image);
            return new WeakReference(image);
        }
    }

    /// <summary>Writes the depth and the first sample; refuses the sample 13.</summary>
    private sealed class Encoder(string format, int maxBitDepth) : IImageEncoder
    {
        public string Name => format;
        public int MaxBitDepth => maxBitDepth;
        public bool CanEncode(string f) => f == format;

        public byte[] Encode(DecodedImage image, EncodeOptions options)
        {
            byte value = image.BitDepth == 16 ? (byte)image.Pixels16[0] : image.Pixels[0];
            return value == 13 ? throw new IOException("bad luck") : [(byte)image.BitDepth, value];
        }
    }

    private static MultiDecoder Several(params byte[] values) => new([.. values.Select(value => (Func<DecodedImage>)(() => Eight(value)))]);

    private IReadOnlyList<string> ConvertAll(
        IImageDecoder decoder, string output = "out.deep", string? format = null, EncodeOptions? options = null,
        Func<string, bool>? claim = null, string source = "a.src")
    {
        string input = Path.Combine(_dir, source);
        File.WriteAllBytes(input, [1]);
        var decoders = new DecoderRegistry();
        decoders.Register(decoder);
        var encoders = new EncoderRegistry();
        encoders.Register(new Encoder("deep", 16));
        encoders.Register(new Encoder("shallow", 8));
        return new ImageConverter(decoders, encoders).ConvertAll(input, At(output), format, options, _notes.Add, claim);
    }

    private string At(string name) => Path.Combine(_dir, name);

    private void AssertFiles(params string[] names) =>
        Assert.Equal(names.Append("a.src").Order(), Directory.GetFiles(_dir).Select(Path.GetFileName).Order());

    [Theory]
    [InlineData("out.deep", null, "out-1.deep", "out-2.deep")]
    [InlineData("out-1.deep", null, "out-1-1.deep", "out-1-2.deep")]
    [InlineData("my.photo.deep", null, "my.photo-1.deep", "my.photo-2.deep")]
    [InlineData("out", "deep", "out-1", "out-2")]
    public void Several_images_get_numbered_names(string output, string? format, params string[] expected)
    {
        Assert.Equal(expected.Select(At), ConvertAll(Several(1, 2), output, format));

        Assert.Equal([8, 1], File.ReadAllBytes(At(expected[0])));
        Assert.Equal([8, 2], File.ReadAllBytes(At(expected[1])));
        AssertFiles(expected);
        Assert.Equal(["a.src: 2 images written"], _notes);
    }

    [Fact]
    public void Eleven_images_are_numbered_without_padding()
    {
        var written = ConvertAll(Several([.. Enumerable.Range(20, 11).Select(i => (byte)i)]));

        Assert.Equal(Enumerable.Range(1, 11).Select(i => At($"out-{i}.deep")), written);
        Assert.Equal(Enumerable.Range(20, 11), written.Select(path => (int)File.ReadAllBytes(path)[1]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a decoder that knows only one image
    public void One_image_keeps_the_name(bool single)
    {
        Assert.Equal([At("out.deep")], ConvertAll(single ? new SingleDecoder(Eight(5)) : Several(5)));

        Assert.Equal([8, 5], File.ReadAllBytes(At("out.deep")));
        AssertFiles("out.deep");
        Assert.Empty(_notes);
    }

    [Fact]
    public void Existing_files_are_overwritten()
    {
        File.WriteAllText(At("out-2.deep"), "something longer");

        ConvertAll(Several(1, 2));

        Assert.Equal([8, 2], File.ReadAllBytes(At("out-2.deep")));
    }

    [Fact]
    public void No_image_is_kept_after_it_is_written() => ConvertAll(new MultiDecoder(() => Eight(1), () => Eight(2)) { ChecksMemory = true });

    [Fact]
    public void An_error_after_the_first_image_says_how_many_were_written()
    {
        var error = Assert.Throws<MigeConversionException>(() => ConvertAll(Several(1, 13, 3)));

        Assert.Equal("Image 2 of 3 could not be converted, and only the 1 before it was written: bad luck", error.Message);
        Assert.IsType<IOException>(error.InnerException);
        AssertFiles("out-1.deep");
        Assert.Empty(_notes);
    }

    [Fact]
    public void An_error_at_the_first_image_stays_as_it_is()
    {
        Assert.Equal("bad luck", Assert.Throws<IOException>(() => ConvertAll(Several(13, 2))).Message);
        AssertFiles();
    }

    [Theory]
    [InlineData(1, "out.deep")]
    [InlineData(3, "out-3.deep")]
    public void A_name_of_another_input_fails_before_anything_is_written(int count, string taken)
    {
        var error = Assert.Throws<MigeConversionException>(() =>
            ConvertAll(Several([.. Enumerable.Range(1, count).Select(i => (byte)i)]), claim: path => path != At(taken)));

        Assert.Equal($"'{At(taken)}' already exists or belongs to another file of this run, so nothing was written.", error.Message);
        AssertFiles();
        Assert.Empty(_notes);
    }

    [Theory]
    [InlineData("a.src")]
    [InlineData("sub/../a.src")] // another way to write the path
    public void A_numbered_name_that_is_the_input_fails_before_anything_is_written(string output)
    {
        var claimed = new List<string>();

        var error = Assert.Throws<MigeConversionException>(() => ConvertAll(
            Several(1, 2), output, "deep", claim: path => { claimed.Add(path); return true; }, source: "a-2.src"));

        Assert.Equal($"'{At(output.Replace("a.src", "a-2.src"))}' is the input file itself, so nothing was written.", error.Message);
        Assert.Equal([At("a-2.src")], Directory.GetFiles(_dir));
        Assert.Equal([1], File.ReadAllBytes(At("a-2.src")));
        Assert.Empty(claimed);
    }

    [Fact]
    public void The_case_of_the_input_name_counts_only_on_Linux()
    {
        var error = Record.Exception(() => ConvertAll(Several(1, 2), "A.src", "deep", source: "a-2.src"));

        if (OperatingSystem.IsLinux()) Assert.Null(error);
        else Assert.Contains("is the input file itself", Assert.IsType<MigeConversionException>(error).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void One_image_can_replace_the_input_as_with_Convert(bool single)
    {
        ConvertAll(single ? new SingleDecoder(Eight(5)) : Several(5), "a.src", "deep");

        Assert.Equal([8, 5], File.ReadAllBytes(At("a.src")));
    }

    [Fact]
    public void Every_name_is_claimed_once()
    {
        var claimed = new List<string>();
        Func<string, bool> claim = path => { claimed.Add(path); return true; };

        ConvertAll(Several(1, 2), claim: claim);
        ConvertAll(new SingleDecoder(Eight(1)), claim: claim);

        Assert.Equal([At("out-1.deep"), At("out-2.deep"), At("out.deep")], claimed);
    }

    [Fact]
    public void Images_of_16_bits_stay_deep()
    {
        ConvertAll(new MultiDecoder(() => Deep(1), () => Deep(2)), options: Sixteen);

        Assert.Equal([16, 1], File.ReadAllBytes(At("out-1.deep")));
        Assert.Equal([16, 2], File.ReadAllBytes(At("out-2.deep")));
        Assert.Equal(["a.src: 2 images written"], _notes);
    }

    [Fact]
    public void The_depth_note_comes_once()
    {
        ConvertAll(Several(1, 2, 3), options: Sixteen);

        Assert.Equal(["a.src: 3 images written", "a.src: decoded at 8 bits, so the output is 8-bit"], _notes);
    }

    [Fact]
    public void The_depth_note_counts_the_images_when_only_some_are_shallow()
    {
        ConvertAll(new MultiDecoder(() => Eight(1), () => Deep(2), () => Eight(3)), options: Sixteen);

        Assert.Equal(["a.src: 3 images written", "a.src: 2 of 3 images decoded at 8 bits, so their output is 8-bit"], _notes);
    }

    [Fact]
    public void Every_image_is_checked()
    {
        // One sample too few, and a deeper image than asked for.
        foreach (var bad in new Func<DecodedImage>[] { () => new(1, 1, new byte[2]), () => Deep(2) })
        {
            var error = Assert.Throws<MigeConversionException>(() => ConvertAll(new MultiDecoder(() => Eight(1), bad)));
            Assert.StartsWith("Image 2 of 2 could not be converted", error.Message);
            AssertFiles("out-1.deep");
        }
    }

    [Fact]
    public void A_format_that_is_too_shallow_fails_before_decoding()
    {
        var decoder = new MultiDecoder(() => throw new InvalidOperationException("decoded"));

        Assert.Contains(".shallow", Assert.Throws<MigeConversionException>(() => ConvertAll(decoder, "out.shallow", options: Sixteen)).Message);
    }
}
