using DngSharp.Dng.Sdk;
using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Codecs.LosslessJpeg;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Jxl;
using DngSharp.Dng.Sdk.Pipeline;
using DngSharp.Dng.Sdk.Render;
using Mige.Core;

namespace Mige.Codecs.Dng;

/// <summary>
/// Decodes DNG (and DNG-flavored TIFF) raw files into a fully-rendered
/// <see cref="DecodedImage"/>, by driving the Dng.Sdk render pipeline the
/// same way <c>Dng.Validate</c>'s <c>RenderAndSave</c> does: parse → Stage 1
/// (raw strips) → Stage 2 (linearize) → Stage 3 (demosaic/passthrough) →
/// lens-correction opcodes → crop to the clean image rect → camera color
/// transform → HDR tone-map → gamma + quantize to RGB24.
///
/// <para>Transparency-mask compositing (native's depth/portrait-mode
/// handling) is intentionally not ported — it's a nice-to-have, not required
/// for basic format conversion.</para>
/// </summary>
public sealed class DngImageDecoder : IImageDecoder
{
    public string Name => "Dng";

    public bool CanDecode(string path)
    {
        string ext = Path.GetExtension(path);
        return ext.Equals(".dng", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tif", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tiff", StringComparison.OrdinalIgnoreCase);
    }

    public bool CanDecode(ReadOnlySpan<byte> header)
    {
        // TIFF magic: "II*\0" (little-endian) or "MM\0*" (big-endian). DNG is
        // a TIFF-structured format, so this is the same sniff for both.
        if (header.Length < 4) return false;
        bool little = header[0] == 'I' && header[1] == 'I' && header[2] == 42 && header[3] == 0;
        bool big = header[0] == 'M' && header[1] == 'M' && header[2] == 0 && header[3] == 42;
        return little || big;
    }

    public DecodedImage Decode(Stream stream)
    {
        using var dngStream = new DngStream(stream, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
        var container = DngContainer.Parse(dngStream);

        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        registry.Register(new DeflateDecoder());
        registry.Register(new LosslessJpegDecoder());
        if (JxlDecoder.IsAvailable) registry.Register(new JxlDecoder());

        // 1. Decode → Stage 1 (also reads linearization + mosaic from IFD).
        var result = StripReader.ReadStage1(dngStream, container, registry);
        var photometric = result.Photometric;

        if (!Stage3Builder.CanBuild(photometric, result.Mosaic))
        {
            throw new MigeConversionException(
                $"Dng decoder: render not supported for photometric={photometric}. " +
                "Supported: LinearRaw, RGB, and Bayer CFA (bilinear demosaic).");
        }

        // 2. Stage 2: linearize using IFD-read parameters.
        var stage2 = Stage2Builder.Build(result.Stage1, result.Linearization);

        // 3. Stage 3: passthrough for LinearRaw/RGB; bilinear demosaic for CFA.
        var stage3 = Stage3Builder.Build(stage2, photometric, result.Mosaic);
        if (stage3 is not SimpleImage simpleStage3)
        {
            throw new MigeConversionException("Dng decoder: Stage3 is not a SimpleImage — unexpected image type.");
        }

        // OpcodeList3 (e.g. WarpRectilinear lens-CA correction) runs on the
        // demosaiced Stage-3 image, per dng_negative::BuildStage3Image.
        simpleStage3 = OpcodeList3Applier.Apply(simpleStage3, result.OpcodeList3);

        // Crop to the "clean" rendered-image rect. DefaultCropArea (when
        // present) is tighter than ActiveArea and excludes sensor/lens-
        // correction edge pixels; fall back to ActiveArea when absent.
        var renderCrop = result.DefaultCropArea ?? result.ActiveArea;
        if (renderCrop is { } cropRect)
        {
            simpleStage3 = ImageCrop.Crop(simpleStage3, cropRect);
        }

        // 4. Color transform: embedded camera profile → XYZ_D50 → sRGB.
        var camToXyz = Stage3Renderer.ResolveCameraToXyzD50(result.CameraProfile, result.Shared);
        double baselineExposure = result.Shared.BaselineExposure;
        var toneCurveFunc = result.CameraProfile?.ToneCurve is { } tc
            ? (Func<double, double>)(x => HdrToneMapper.EvaluateCurve(x, tc))
            : null;

        HueSatMap? hueSatMap = null;
        if (result.CameraProfile is { } camProfile && camProfile.Illuminants.Count > 0)
        {
            double asShotKelvin = Stage3Renderer.EstimateAsShotKelvin(result.Shared);
            hueSatMap = CameraColorMatrix.ResolveHueSatMap(camProfile, asShotKelvin);
        }

        var linearRgb = Stage3Renderer.Render(
            simpleStage3,
            camToXyz,
            baselineExposure,
            toneCurve: toneCurveFunc,
            hueSatMap: hueSatMap);

        // 5. HDR tone-map down to SDR range.
        HdrToneMapper.Apply(linearRgb, result.CameraProfile?.ToneCurve);

        int width = (int)linearRgb.Bounds.W;
        int height = (int)linearRgb.Bounds.H;

        // 6. Gamma + quantize to the final RGB24 buffer.
        var rgbBytes = new byte[width * height * 3];
        Stage3Renderer.GammaAndQuantize(linearRgb, rgbBytes);

        return new DecodedImage(width, height, rgbBytes);
    }
}
