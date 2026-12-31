using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Mige.Codecs.Common;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Effects;
using Mige.Codecs.Dng.Develop.Local;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Develop.Post;

/// <summary>
/// The 8-bit output of the post-render steps and of the PNG and TIFF encoders, byte for byte, and the float planes
/// the steps work on, bit for bit. The hashes were recorded before 16-bit output was added; a change to one of
/// them is a change to 8-bit output. Only the two of the local tone step at its defaults are newer: M23 refitted
/// those defaults. Its first hashes stay, with the coefficients they were recorded with (<see cref="BeforeM23"/>).
/// </summary>
public sealed class EightBitOutputTests
{
    // An odd size, so that the vector loops have a scalar tail.
    private const int Width = 97, Height = 61;

    // The local tone step's defaults before M23, with the plain guided filter. Declared before Cases, which reads it.
    private static readonly DevelopTuning BeforeM23 = DevelopTuning.Defaults
        .With("Local.ToneBlend", 0.652).With("Local.ToneEpsilon", 0.114).With("Local.ToneEdgeWeight", 0)
        .With("Tone.HighlightsStrength", 0.0598).With("Tone.ShadowsStrength", 0.113);

    private const string FullFrame = "crop, full frame, angled";

    private static readonly Dictionary<string, (Func<List<string>, IPostRenderStep?> Create, string Hash)> Cases = new()
    {
        ["crop, straight"] = (notes => Crop("", notes),
            "61b59bc0151a703aba685a04f6c59fb71d200dc49879e528690d923ea7484eba"),
        ["crop, angled"] = (notes => Crop("""crs:CropAngle="7.5" """, notes),
            "fc8d77f8181840f96cc6d8eef7c3860af7fe64eeeaf20f09bfa06dd96f1ed72d"),
        // The corners of a turned full frame lie outside the image, so this runs the edge clamps.
        [FullFrame] = (_ => CropStep.TryCreate(TestImages.Settings("""
            crs:HasCrop="True" crs:CropTop="0" crs:CropLeft="0" crs:CropBottom="1" crs:CropRight="1"
            crs:CropAngle="7.5"
            """), out string? _),
            "3f4cdca5d2cbb9f216797ef75d5cf585f7ae202c08ee8858445395144bafdae6"),
        ["channel curves"] = (ChannelCurves,
            "e4184edf432e4a9a9db41d26ab1de429c8e5fd595ad4f2b10f93cc2e5f66824f"),
        ["colour noise reduction"] = (notes => ColorNoiseStep.TryCreate(TestImages.Settings("""
            crs:ColorNoiseReduction="50"
            """), DevelopTuning.Defaults, 6000, notes.Add),
            "a9c536ca9af4e3e51d8cc54ccb5bcadfd9cecd2d3dbe88e654dadb8aa3edc5e3"),
        ["luminance noise reduction"] = (notes => LuminanceNoiseStep.TryCreate(TestImages.Settings("""
            crs:LuminanceSmoothing="60"
            """), DevelopTuning.Defaults, notes),
            "5ffe7b4ca3441151f00c363d3b9c65207dd801c9f3f3aa5e5bd15205b5cd9398"),
        ["dehaze"] = (notes => Dehaze(70, notes),
            "2b9f7288850c45745f55ea5b89746c827320aff0ce9c6cf7f7e1f5fba5961fa7"),
        ["dehaze, negative"] = (notes => Dehaze(-70, notes),
            "b98e247f3f2027c594ead4ea25370c7d19a07393af0eeb8e7e82ca29d6ce04cd"),
        ["clarity and texture"] = (notes => LocalContrast(80, 60, notes),
            "6003d4373dac70bff12aa029eae2eb9c63a29cca7a5645e43fdaa88dcb95e0bf"),
        ["clarity and texture, negative"] = (notes => LocalContrast(-80, -60, notes),
            "b717c6dd0bf8f14911ddaf2bcefb032740d71f9188b27dcd47b148e9f8bb49f9"),
        ["local highlights and shadows"] = (_ => LocalToneStep.TryCreate(TestImages.Settings("""
            crs:Shadows2012="+80" crs:Highlights2012="-60"
            """), DevelopTuning.Defaults),
            "9f402c489192810c3f8c356cced31388048d739a86bf391fc65de543d254bf35"),
        ["local highlights and shadows, before M23"] = (_ => LocalToneStep.TryCreate(TestImages.Settings("""
            crs:Shadows2012="+80" crs:Highlights2012="-60"
            """), BeforeM23),
            "3d2dc1964ebaf57b8a970c4ba1959922812fde9041666713db1a08b85268d2ea"),
        ["colour grading"] = (notes => ColorGradeStep.TryCreate(TestImages.Settings("""
            crs:SplitToningShadowHue="240" crs:SplitToningShadowSaturation="80" crs:ColorGradeMidtoneHue="120"
            crs:ColorGradeMidtoneSat="30" crs:SplitToningHighlightHue="40" crs:SplitToningHighlightSaturation="60"
            crs:ColorGradeBlending="70" crs:SplitToningBalance="+25" crs:ColorGradeGlobalLum="+20"
            """), DevelopTuning.Defaults, notes),
            "a6efa2ac90ea074a9aef4f44c20c2e3a91cafc54b8a4ea0a467290504dd0bdf0"),
        ["sharpening"] = (notes => Sharpen(0, notes),
            "470238c3cd5c305bc62f2036424bbe0edfdf4370682d640ecf0aacdf92105c84"),
        ["sharpening, masked"] = (notes => Sharpen(80, notes),
            "d991138d0b43bd2e3f094cdefedfc62b970356e987b3cf79bc2d934548b4b6ca"),
        ["vignette, highlight priority"] = (notes => Vignette(1, -60, notes),
            "0ca5975168495cc0b1d7e4359712f52d3d9ce4404989d4f3d480bf5608585361"),
        ["vignette, highlight priority, lighten"] = (notes => Vignette(1, 60, notes),
            "aeca2926da29e8e1750bcd1ca04cb436d3c0499f2349e1dd6102df091da74abd"),
        ["vignette, colour priority"] = (notes => Vignette(2, -60, notes),
            "75b5397031501f6b3d9c379d7fba8382ea19a766aa7f07a56552705518a739d1"),
        // Only a lightening colour priority vignette scales a pixel back under white.
        ["vignette, colour priority, lighten"] = (notes => Vignette(2, 60, notes),
            "e126179868c45fcd9a0c330280036c10ce5a10ed2ecb407ee5ee65cc3d943fb4"),
        ["vignette, paint overlay"] = (notes => Vignette(3, -60, notes),
            "a6d971c073a5dd8d77f63a857b879a98e724551389dfc8f4122ff01c4cbc5d3d"),
        ["vignette, paint overlay, lighten"] = (notes => Vignette(3, 60, notes),
            "0fb2be984c753a957197bd7bc1934efe33e593555a12dc97bd0be39484c14e8e"),
        ["grain"] = (notes => GrainStep.TryCreate(TestImages.Settings("""crs:GrainAmount="60" """),
            DevelopTuning.Defaults, "a.dng", notes),
            "ce7659ae9f8a516c53098aa12438a6c0ae2d18dfbdb6c1ae5c19fd64c0516e92"),
    };

    public static TheoryData<string> Names => new(Cases.Keys);

    [PinnedFact]
    public void Every_step_in_the_order_is_pinned()
    {
        var covered = Cases.Values.Select(c => c.Create([])!.GetType()).Distinct();

        Assert.Equal(DevelopRenderer.PostStepOrder.OrderBy(t => t.Name), covered.OrderBy(t => t.Name));
        // Two cases with one hash would not exercise what tells them apart.
        Assert.Equal(Cases.Count, Cases.Values.Select(c => c.Hash).Distinct().Count());
    }

    [PinnedTheory]
    [MemberData(nameof(Names))]
    public void Every_step_gives_the_pinned_bytes(string name)
    {
        var (create, hash) = Cases[name];
        var notes = new List<string>();
        var step = create(notes);
        Assert.NotNull(step);
        var image = Image();
        byte[] before = [.. image.Pixels];

        var output = step.Apply(image, notes.Add);

        Assert.Equal(name == FullFrame ? ["crop extends outside the rotated image; edges repeated"] : [], notes);
        Assert.NotEqual(before, output.Pixels);
        output.Validate();
        AssertPinned(name, hash, Hash(output));
    }

    [PinnedTheory]
    [InlineData("gamma RGB",
        "3bf9160835853dea42362d850cd34b363920f3d1379a98a7fa7a6c287f9645fc")]
    [InlineData("Rec.709 luma",
        "37a4bd55b8bb244dad7414d381adaa3cbe6810437e7b9b1bbae353b8ba73125b")]
    [InlineData("Split Y",
        "c070e99026f57b74ccf16b6be43b4cce22704421efdbd141a84fa747b82c9e81")]
    [InlineData("Split Cb",
        "da732cb03e921aa2d93b5eeb625130e4b411bb29ab168d8879c68e752b5f5e69")]
    [InlineData("Split Cr",
        "7b5b3a4f3c66276cc55150e01e172b8863159c0a649900e89d1d4370714396d5")]
    [InlineData("Y",
        "c070e99026f57b74ccf16b6be43b4cce22704421efdbd141a84fa747b82c9e81")]
    [InlineData("local tone luma change",
        "1758f6c89d542d3d42e2ca602c8624574aec14dcd7dd7bd0f92dcab391624fce")]
    [InlineData("local tone luma change, before M23",
        "5873e5c28e6449d3dc58a094b8fc361211e766255314dae143941d81be4c83a2")]
    public void Float_planes_give_the_pinned_bits(string name, string hash)
    {
        var image = AllCodes();
        for (int c = 0; c < 3; c++) Assert.Equal(256, image.Pixels.Where((_, i) => i % 3 == c).Distinct().Count());

        float[] plane = name switch
        {
            "gamma RGB" => PostPixels.ToGamma(image),
            "Rec.709 luma" => PostPixels.Luma(image),
            "Split Y" => Luma.Split(image).Y,
            "Split Cb" => Luma.Split(image).Cb,
            "Split Cr" => Luma.Split(image).Cr,
            "Y" => Luma.Y(image),
            "local tone luma change" or "local tone luma change, before M23" => LocalToneStep.TryCreate(TestImages.Settings("""
                crs:Shadows2012="+80" crs:Highlights2012="-60"
                """), name.EndsWith("M23") ? BeforeM23 : DevelopTuning.Defaults)!.LumaChange(image),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };

        AssertPinned(name, hash, Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(plane.AsSpan()))));
    }

    [PinnedTheory]
    [InlineData("png", Width,
        "a11b1b084e05af09daabfd9143c3310c6907eea448603fbb806e29c6467821f9")]
    // TIFF pads a strip of odd length (97 x 61 x 3); 96 wide gives an even one.
    [InlineData("tiff", Width,
        "64333a64cee8bedeebcdd03b9ffa0e0d244135c8a867c363e2b1e8502571a9f7")]
    [InlineData("tiff", Width - 1,
        "a8b1f7551d9f87c91a7865253cd695149521aa1c803f09ce06e6f02d8b1ed55e")]
    public void Png_and_tiff_give_the_pinned_bytes(string format, int width, string hash)
    {
        IImageEncoder encoder = format == "png" ? new PngImageEncoder() : new TiffImageEncoder();

        byte[] file = encoder.Encode(TestImages.ColourNoise(width, Height, seed: 1), new EncodeOptions());

        AssertPinned($"{format} {width}", hash, Convert.ToHexStringLower(SHA256.HashData(file)));
    }

    private static DecodedImage Image() => TestImages.ColourNoise(Width, Height, seed: 1);

    // Colour noise whose first 256 pixels hold every code once in each channel, in different combinations.
    private static DecodedImage AllCodes()
    {
        var image = Image();
        for (int n = 0; n < 256; n++)
        {
            image.Pixels[3 * n] = (byte)n;
            image.Pixels[3 * n + 1] = (byte)(7 * n + 85);
            image.Pixels[3 * n + 2] = (byte)(13 * n + 170);
        }

        return image;
    }

    // The message carries the hash found, to record it again after a deliberate change.
    private static void AssertPinned(string name, string expected, string actual) =>
        Assert.True(expected == actual, $"PIN|{name}|{actual}|");

    // The size goes into the hash, so that a crop of another shape with the same bytes does not match.
    private static string Hash(DecodedImage image) => Convert.ToHexStringLower(
        SHA256.HashData([.. Encoding.ASCII.GetBytes($"{image.Width}x{image.Height}:"), .. image.Pixels]));

    private static CropStep? Crop(string angle, List<string> notes)
    {
        var step = CropStep.TryCreate(TestImages.Settings($"""
            crs:HasCrop="True" crs:CropTop="0.1" crs:CropLeft="0.15" crs:CropBottom="0.85" crs:CropRight="0.9" {angle}
            """), out string? problem);
        if (problem is not null) notes.Add(problem);
        return step;
    }

    private static ChannelCurveStep? ChannelCurves(List<string> notes)
    {
        static string Curve(string channel, params string[] points) =>
            $"<crs:ToneCurvePV2012{channel}><rdf:Seq>{string.Concat(points.Select(p => $"<rdf:li>{p}</rdf:li>"))}"
            + $"</rdf:Seq></crs:ToneCurvePV2012{channel}>";

        return ChannelCurveStep.TryCreate(DevelopSettings.Parse(Encoding.UTF8.GetBytes($"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/">
            {Curve("Red", "0, 0", "64, 100", "192, 210", "255, 255")}
            {Curve("Green", "0, 20", "128, 110", "255, 240")}
            {Curve("Blue", "0, 255", "255, 0")}
            </rdf:Description></rdf:RDF></x:xmpmeta>
            """)), notes.Add);
    }

    private static DehazeStep? Dehaze(int amount, List<string> notes) =>
        DehazeStep.TryCreate(Invariant($"""crs:Dehaze="{amount}" """), DevelopTuning.Defaults, notes);

    private static LocalContrastStep? LocalContrast(int clarity, int texture, List<string> notes) =>
        LocalContrastStep.TryCreate(Invariant($"""crs:Clarity2012="{clarity}" crs:Texture="{texture}" """),
            DevelopTuning.Defaults, notes);

    private static SharpenStep? Sharpen(int masking, List<string> notes) => SharpenStep.TryCreate(Invariant($"""
        crs:Sharpness="80" crs:SharpenRadius="1.5" crs:SharpenDetail="40" crs:SharpenEdgeMasking="{masking}"
        """), DevelopTuning.Defaults, notes.Add);

    private static VignetteStep? Vignette(int style, int amount, List<string> notes) => VignetteStep.TryCreate(Invariant($"""
        crs:PostCropVignetteAmount="{amount}" crs:PostCropVignetteStyle="{style}" crs:PostCropVignetteMidpoint="0"
        crs:PostCropVignetteRoundness="-30" crs:PostCropVignetteHighlightContrast="50"
        """), DevelopTuning.Defaults, notes);

    // A negative number must be written with '-', which some cultures do not use.
    private static DevelopSettings Invariant(FormattableString attributes) =>
        TestImages.Settings(attributes.ToString(CultureInfo.InvariantCulture));
}
