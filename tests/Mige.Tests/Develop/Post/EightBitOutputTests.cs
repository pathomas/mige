using System.Security.Cryptography;
using System.Text;
using Mige.Codecs.Common;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Effects;
using Mige.Codecs.Dng.Develop.Local;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Develop.Post;

/// <summary>
/// The 8-bit output of the post-render steps and of the PNG and TIFF encoders, byte for byte. The hashes were
/// recorded before 16-bit output was added; a change to one of them is a change to 8-bit output.
/// </summary>
public sealed class EightBitOutputTests
{
    // An odd size, so that the vector loops have a scalar tail.
    private const int Width = 97, Height = 61;

    private static readonly Dictionary<string, (Func<IPostRenderStep?> Create, string Hash)> Cases = new()
    {
        ["crop, straight"] = (() => Crop(""), 
            "61b59bc0151a703aba685a04f6c59fb71d200dc49879e528690d923ea7484eba"),
        ["crop, angled"] = (() => Crop("""crs:CropAngle="7.5" """), 
            "58cd4dbb0eca6390c4771f4eb1e3016ec147c985d989e3321186e743aaf09a81"),
        ["channel curves"] = (ChannelCurves, 
            "e4184edf432e4a9a9db41d26ab1de429c8e5fd595ad4f2b10f93cc2e5f66824f"),
        ["colour noise reduction"] = (() => ColorNoiseStep.TryCreate(TestImages.Settings("""
            crs:ColorNoiseReduction="50"
            """), DevelopTuning.Defaults, 6000, Fail), 
            "a9c536ca9af4e3e51d8cc54ccb5bcadfd9cecd2d3dbe88e654dadb8aa3edc5e3"),
        ["luminance noise reduction"] = (() => LuminanceNoiseStep.TryCreate(TestImages.Settings("""
            crs:LuminanceSmoothing="60"
            """), DevelopTuning.Defaults, []), 
            "5ffe7b4ca3441151f00c363d3b9c65207dd801c9f3f3aa5e5bd15205b5cd9398"),
        ["dehaze"] = (() => Dehaze(70), 
            "2b9f7288850c45745f55ea5b89746c827320aff0ce9c6cf7f7e1f5fba5961fa7"),
        ["dehaze, negative"] = (() => Dehaze(-70), 
            "b98e247f3f2027c594ead4ea25370c7d19a07393af0eeb8e7e82ca29d6ce04cd"),
        ["clarity and texture"] = (() => LocalContrast(80, 60), 
            "6003d4373dac70bff12aa029eae2eb9c63a29cca7a5645e43fdaa88dcb95e0bf"),
        ["clarity and texture, negative"] = (() => LocalContrast(-80, -60), 
            "b717c6dd0bf8f14911ddaf2bcefb032740d71f9188b27dcd47b148e9f8bb49f9"),
        ["local highlights and shadows"] = (() => LocalToneStep.TryCreate(TestImages.Settings("""
            crs:Shadows2012="+80" crs:Highlights2012="-60"
            """), DevelopTuning.Defaults), 
            "3d2dc1964ebaf57b8a970c4ba1959922812fde9041666713db1a08b85268d2ea"),
        ["colour grading"] = (() => ColorGradeStep.TryCreate(TestImages.Settings("""
            crs:SplitToningShadowHue="240" crs:SplitToningShadowSaturation="80" crs:ColorGradeMidtoneHue="120"
            crs:ColorGradeMidtoneSat="30" crs:SplitToningHighlightHue="40" crs:SplitToningHighlightSaturation="60"
            crs:ColorGradeBlending="70" crs:SplitToningBalance="+25" crs:ColorGradeGlobalLum="+20"
            """), DevelopTuning.Defaults, []), 
            "a6efa2ac90ea074a9aef4f44c20c2e3a91cafc54b8a4ea0a467290504dd0bdf0"),
        ["sharpening"] = (() => Sharpen(0), 
            "470238c3cd5c305bc62f2036424bbe0edfdf4370682d640ecf0aacdf92105c84"),
        ["sharpening, masked"] = (() => Sharpen(80), 
            "d991138d0b43bd2e3f094cdefedfc62b970356e987b3cf79bc2d934548b4b6ca"),
        ["vignette, highlight priority"] = (() => Vignette(1, -60), 
            "0ca5975168495cc0b1d7e4359712f52d3d9ce4404989d4f3d480bf5608585361"),
        ["vignette, colour priority"] = (() => Vignette(2, -60), 
            "75b5397031501f6b3d9c379d7fba8382ea19a766aa7f07a56552705518a739d1"),
        // Only a lightening colour priority vignette scales a pixel back under white.
        ["vignette, colour priority, lighten"] = (() => Vignette(2, 60), 
            "e126179868c45fcd9a0c330280036c10ce5a10ed2ecb407ee5ee65cc3d943fb4"),
        ["vignette, paint overlay"] = (() => Vignette(3, -60), 
            "a6d971c073a5dd8d77f63a857b879a98e724551389dfc8f4122ff01c4cbc5d3d"),
        ["grain"] = (() => GrainStep.TryCreate(TestImages.Settings("""crs:GrainAmount="60" """),
            DevelopTuning.Defaults, "a.dng", []), 
            "ce7659ae9f8a516c53098aa12438a6c0ae2d18dfbdb6c1ae5c19fd64c0516e92"),
    };

    public static TheoryData<string> Names => new(Cases.Keys);

    [PinnedFact]
    public void Every_step_in_the_order_is_pinned()
    {
        var covered = Cases.Values.Select(c => c.Create()!.GetType()).Distinct();

        Assert.Equal(DevelopRenderer.PostStepOrder.OrderBy(t => t.Name), covered.OrderBy(t => t.Name));
        // Two cases with one hash would not exercise what tells them apart.
        Assert.Equal(Cases.Count, Cases.Values.Select(c => c.Hash).Distinct().Count());
    }

    [PinnedTheory]
    [MemberData(nameof(Names))]
    public void Every_step_gives_the_pinned_bytes(string name)
    {
        var (create, hash) = Cases[name];
        var step = create();
        Assert.NotNull(step);
        var image = Image();
        byte[] before = [.. image.Pixels];

        var output = step.Apply(image, Fail);

        Assert.NotEqual(before, output.Pixels);
        output.Validate();
        Assert.Equal(hash, Hash(output));
    }

    [PinnedTheory]
    [InlineData("png",
        "a11b1b084e05af09daabfd9143c3310c6907eea448603fbb806e29c6467821f9")]
    [InlineData("tiff",
        "64333a64cee8bedeebcdd03b9ffa0e0d244135c8a867c363e2b1e8502571a9f7")]
    public void Png_and_tiff_give_the_pinned_bytes(string format, string hash)
    {
        IImageEncoder encoder = format == "png" ? new PngImageEncoder() : new TiffImageEncoder();

        byte[] file = encoder.Encode(Image(), new EncodeOptions());

        Assert.Equal(hash, Convert.ToHexStringLower(SHA256.HashData(file)));
    }

    private static DecodedImage Image() => TestImages.ColourNoise(Width, Height, seed: 1);

    // The size goes into the hash, so that a crop of another shape with the same bytes does not match.
    private static string Hash(DecodedImage image) => Convert.ToHexStringLower(
        SHA256.HashData([.. Encoding.ASCII.GetBytes($"{image.Width}x{image.Height}:"), .. image.Pixels]));

    private static void Fail(string note) => Assert.Fail(note);

    private static CropStep? Crop(string angle) => CropStep.TryCreate(TestImages.Settings($"""
        crs:HasCrop="True" crs:CropTop="0.1" crs:CropLeft="0.15" crs:CropBottom="0.85" crs:CropRight="0.9" {angle}
        """), out _);

    private static ChannelCurveStep? ChannelCurves()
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
            """)), Fail);
    }

    private static DehazeStep? Dehaze(int amount) =>
        DehazeStep.TryCreate(TestImages.Settings($"""crs:Dehaze="{amount}" """), DevelopTuning.Defaults, []);

    private static LocalContrastStep? LocalContrast(int clarity, int texture) => LocalContrastStep.TryCreate(
        TestImages.Settings($"""crs:Clarity2012="{clarity}" crs:Texture="{texture}" """), DevelopTuning.Defaults, []);

    private static SharpenStep? Sharpen(int masking) => SharpenStep.TryCreate(TestImages.Settings($"""
        crs:Sharpness="80" crs:SharpenRadius="1.5" crs:SharpenDetail="40" crs:SharpenEdgeMasking="{masking}"
        """), DevelopTuning.Defaults, Fail);

    private static VignetteStep? Vignette(int style, int amount) => VignetteStep.TryCreate(TestImages.Settings($"""
        crs:PostCropVignetteAmount="{amount}" crs:PostCropVignetteStyle="{style}" crs:PostCropVignetteMidpoint="0"
        crs:PostCropVignetteRoundness="-30" crs:PostCropVignetteHighlightContrast="50"
        """), DevelopTuning.Defaults, []);
}
