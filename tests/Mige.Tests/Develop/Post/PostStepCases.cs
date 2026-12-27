using System.Text;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Effects;
using Mige.Codecs.Dng.Develop.Local;

namespace Mige.Tests.Develop.Post;

/// <summary>
/// Every post-render step under an active setting, for the tests that hold for all of them; a new step is added
/// here. (EightBitOutputTests has its own cases, because its hashes depend on their exact settings.)
/// </summary>
internal static class PostStepCases
{
    /// <summary>The one case whose step has something to note: the turned frame reaches outside the image.</summary>
    public const string FullFrameAngledCrop = "crop, full frame, angled";

    private static readonly Dictionary<string, Func<IPostRenderStep?>> Factories = new()
    {
        ["crop, straight"] = () => Crop(""),
        ["crop, angled"] = () => Crop("""crs:CropAngle="7.5" """),
        [FullFrameAngledCrop] = () => CropStep.TryCreate(TestImages.Settings("""
            crs:HasCrop="True" crs:CropAngle="7.5"
            """), out string? _),
        ["channel curves"] = ChannelCurves,
        ["colour noise reduction"] = () => ColorNoiseStep.TryCreate(TestImages.Settings("""
            crs:ColorNoiseReduction="50"
            """), DevelopTuning.Defaults, 6000, _ => { }),
        ["luminance noise reduction"] = () => LuminanceNoiseStep.TryCreate(TestImages.Settings("""
            crs:LuminanceSmoothing="60"
            """), DevelopTuning.Defaults, []),
        ["dehaze"] = () => Dehaze(70),
        ["dehaze, negative"] = () => Dehaze(-70),
        ["clarity and texture"] = () => LocalContrastStep.TryCreate(TestImages.Settings("""
            crs:Clarity2012="+80" crs:Texture="+60"
            """), DevelopTuning.Defaults, []),
        ["local highlights and shadows"] = () => LocalToneStep.TryCreate(TestImages.Settings("""
            crs:Shadows2012="+80" crs:Highlights2012="-60"
            """), DevelopTuning.Defaults.With("Local.ToneBlend", 1)),
        ["colour grading"] = () => ColorGradeStep.TryCreate(TestImages.Settings("""
            crs:SplitToningShadowHue="240" crs:SplitToningShadowSaturation="80" crs:ColorGradeGlobalLum="+20"
            """), DevelopTuning.Defaults, []),
        ["sharpening"] = () => Sharpen(0),
        ["sharpening, masked"] = () => Sharpen(80),
        ["vignette, highlight priority"] = () => Vignette(1),
        ["vignette, colour priority"] = () => Vignette(2),
        ["vignette, paint overlay"] = () => Vignette(3),
        ["grain"] = () => GrainStep.TryCreate(TestImages.Settings("""crs:GrainAmount="60" """), DevelopTuning.Defaults,
            "a.dng", []),
    };

    public static TheoryData<string> Names => new(Factories.Keys);

    public static IEnumerable<Type> StepTypes => Factories.Keys.Select(name => Create(name).GetType()).Distinct();

    public static IPostRenderStep Create(string name)
    {
        var step = Factories[name]();
        Assert.NotNull(step);
        return step;
    }

    private static CropStep? Crop(string angle) => CropStep.TryCreate(TestImages.Settings($"""
        crs:HasCrop="True" crs:CropTop="0.1" crs:CropLeft="0.1" crs:CropBottom="0.9" crs:CropRight="0.9" {angle}
        """), out string? _);

    private static ChannelCurveStep? ChannelCurves() => ChannelCurveStep.TryCreate(DevelopSettings.Parse(Encoding.UTF8.GetBytes("""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/">
        <crs:ToneCurvePV2012Red><rdf:Seq><rdf:li>0, 0</rdf:li><rdf:li>64, 100</rdf:li><rdf:li>192, 210</rdf:li><rdf:li>255, 255</rdf:li></rdf:Seq></crs:ToneCurvePV2012Red>
        <crs:ToneCurvePV2012Green><rdf:Seq><rdf:li>0, 20</rdf:li><rdf:li>255, 240</rdf:li></rdf:Seq></crs:ToneCurvePV2012Green>
        <crs:ToneCurvePV2012Blue><rdf:Seq><rdf:li>0, 255</rdf:li><rdf:li>255, 0</rdf:li></rdf:Seq></crs:ToneCurvePV2012Blue>
        </rdf:Description></rdf:RDF></x:xmpmeta>
        """)), _ => { });

    private static DehazeStep? Dehaze(int amount) =>
        DehazeStep.TryCreate(TestImages.Settings($"""crs:Dehaze="{amount}" """), DevelopTuning.Defaults, []);

    private static SharpenStep? Sharpen(int masking) => SharpenStep.TryCreate(TestImages.Settings($"""
        crs:Sharpness="80" crs:SharpenEdgeMasking="{masking}"
        """), DevelopTuning.Defaults, _ => { });

    private static VignetteStep? Vignette(int style) => VignetteStep.TryCreate(TestImages.Settings($"""
        crs:PostCropVignetteAmount="-60" crs:PostCropVignetteStyle="{style}" crs:PostCropVignetteMidpoint="0"
        crs:PostCropVignetteRoundness="-30" crs:PostCropVignetteHighlightContrast="50"
        """), DevelopTuning.Defaults, []);
}
