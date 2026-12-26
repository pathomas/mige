using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Core;

namespace Mige.DevelopFit;

/// <summary>
/// A case held for a sweep or fit: its proxy (or full negative) and the reference of the same size. A streamed
/// case (<see cref="RunnerSettings.StreamFullSize"/>) has neither, only <see cref="ReferenceJpeg"/>.
/// </summary>
/// <param name="Settings">For a proxy: without the crop (see <paramref name="Crop"/>) and, when <see cref="Unsharpened"/>, with <c>Sharpness</c> 0.</param>
/// <param name="Crop">What to keep of the render, in its pixels, or null for all of it.</param>
internal sealed record Prepared(
    ReferenceCase Case, PreparedNegative? Negative, DevelopSettings Settings, DecodedImage? Reference, PixelArea? Crop)
{
    /// <summary>True when the crop was taken out of <see cref="Settings"/>, to be cut from the render.</summary>
    public bool Uncropped { get; init; }

    /// <summary>True when <see cref="Settings"/> have <c>Sharpness</c> 0: a proxy outside a detail run.</summary>
    public bool Unsharpened { get; init; }

    /// <summary>The bytes of a streamed case's reference JPEG; null for a case held whole.</summary>
    public byte[]? ReferenceJpeg { get; init; }

    /// <summary>
    /// A proxy's Stage 3 samples as Half (<see cref="RunnerSettings.HalfProxyStage3"/>), or null. When set,
    /// <see cref="Negative"/>'s Stage 3 is a 1x1 placeholder with the same planes, never rendered, and the
    /// image has <see cref="Stage3Bounds"/>.
    /// </summary>
    public Half[]? Stage3Half { get; init; }

    /// <summary>The bounds of the Stage 3 image that <see cref="Stage3Half"/> holds.</summary>
    public DngRect Stage3Bounds { get; init; }
}

internal readonly record struct PixelArea(int Left, int Top, int Right, int Bottom);

/// <summary>
/// The cases a sweep or fit renders over and over: decides what to hold for each (a proxy, the full negative or, to
/// stream it, its JPEG), counts what that keeps in memory, and renders what is held. The list of held cases, and the
/// memory budget over it, are the caller's.
/// </summary>
internal sealed class HeldCases(RunnerOptions options, RunnerSettings limits, CaseRenderer renderer)
{
    // The Float32 image a Half Stage 3 is expanded into before a render: the most recent size, reused while the
    // cases rendered one after another have that size.
    private SimpleImage? _expanded;

    /// <summary>
    /// True when the proxies of a run keep sharpening: a run that sweeps or fits a <c>Detail.*</c> coefficient, or
    /// fits for the detail objective. Other runs render their proxies with <c>Sharpness</c> 0, since a proxy is a box
    /// average of the full image and the average all but cancels sharpening.
    /// </summary>
    internal static bool ProxiesSharpen(RunnerOptions options) =>
        options.Objective == FitObjective.Detail
        || options.Fit.Any(IsDetail)
        || (options.Sweep is { } sweep && IsDetail(sweep.Name));

    private static bool IsDetail(string name) => name.StartsWith("Detail.", StringComparison.Ordinal);

    internal static long ImageBytes(SimpleImage image) =>
        (long)image.Bounds.W * image.Bounds.H * image.Planes * image.Buffer.PixelSize;

    // What a case held for a sweep or fit keeps in memory.
    /// <summary>
    /// The held bytes of a case that counts the negative's own Stage 3. A Half proxy's negative holds only a 1x1
    /// placeholder, so its caller must use the overload that takes the Half samples.
    /// </summary>
    internal static long HeldBytes(PreparedNegative negative, DecodedImage reference) => HeldBytes(negative, reference, null);

    // As above, with the Stage 3 held as stage3Half (2 bytes a sample) in place of the negative's placeholder.
    internal static long HeldBytes(PreparedNegative negative, DecodedImage reference, Half[]? stage3Half)
    {
        long stage3 = stage3Half is null ? ImageBytes(negative.Stage3) : (long)stage3Half.Length * 2;
        long bytes = stage3 + reference.Pixels.Length;
        if (negative.Mask is { } mask) bytes += ImageBytes(mask);
        foreach (var semantic in negative.SemanticMasks) bytes += ImageBytes(semantic.Image);
        return bytes;
    }

    // Returns the memory of dropped negatives and renders to the system; the large object heap holds most of it.
    internal static void Compact()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    // One case of a sweep or fit: its row, what to hold (null when it is not compared) and the bytes that holds.
    // A method of its own, so that nothing roots the full negative, reference and render once it returns.
    public (ResultRow Row, Prepared? Held, long Bytes) PrepareCase(
        ReferenceCase item, string jpegPath, DngDecodeOptions baseline, DngDecodeOptions start)
    {
        var (negative, settings) = CaseRenderer.Load(item, baseline);
        byte[] jpeg = File.ReadAllBytes(jpegPath);
        var reference = ColorMetrics.DecodeJpeg(jpeg, Path.GetFileName(jpegPath), out string colorSpace);
        var full = renderer.Render(item, negative, settings, baseline);
        var row = Runner.Planned(new ResultRow(item, "Skipped") { RefColorSpace = colorSpace }, negative, settings, start);

        var atFullSize = ColorMetrics.Compare(full, reference);
        if (atFullSize.Status != "Compared") return (Runner.Compared(row with { Width = full.Width, Height = full.Height }, atFullSize), null, 0);

        var (held, decision) = ChooseProxy(item, negative, settings, reference, full, baseline);
        var (image, heldReference) = RenderHeld(held, start);
        var metrics = ColorMetrics.Compare(image, heldReference);
        row = Runner.Compared(row, metrics) with { Proxy = decision };
        if (metrics.Status != "Compared") return (row, null, 0);

        if (options.ToneReport) row = row with { Tone = ToneMetrics.Compare(image, heldReference) };
        // A full-size case is prepared again for each render; Prepare is deterministic, so it scores the same.
        return ReferenceEquals(held.Negative, negative) && limits.StreamFullSize
            ? (row, new Prepared(item, null, settings, null, null) { ReferenceJpeg = jpeg }, jpeg.Length)
            : (row, held, HeldBytes(held.Negative!, held.Reference!, held.Stage3Half));
    }

    // What to hold for a case: its proxy, when that renders close enough to the downscaled full
    // render; else the full negative.
    private (Prepared Held, string Decision) ChooseProxy(
        ReferenceCase item, PreparedNegative negative, DevelopSettings settings,
        DecodedImage reference, DecodedImage full, DngDecodeOptions baseline)
    {
        var fullSize = new Prepared(item, negative, settings, reference, Crop: null);
        int factor = options.Proxy;
        if (factor == 1) return (fullSize, "exact");
        if (ProxyNegative.Unsupported(negative, factor) is { } reason) return (fullSize, $"full:{reason}");

        try
        {
            // A crop rounded at proxy size would start up to half a proxy pixel away from the full
            // one. So the proxy is rendered uncropped, and keeps the proxy pixels that lie wholly
            // inside the full-size crop; the references are averaged over the same pixels.
            int width = (int)negative.Stage3.Bounds.W, height = (int)negative.Stage3.Bounds.H;
            if (negative.Orientation is >= 5 and <= 8) (width, height) = (height, width); // turned upright
            var (x0, y0, x1, y1) = (0, 0, width, height);
            // Outside a detail run a proxy renders without sharpening (see ProxiesSharpen); the check below
            // still compares it with the downscaled sharpened full render.
            bool unsharpened = !ProxiesSharpen(options);
            var uncropped = unsharpened ? settings.With(new Dictionary<string, string> { ["Sharpness"] = "0" }) : settings;
            var crop = DevelopRenderer.Plan(negative, settings, baseline).PostSteps.OfType<CropStep>().SingleOrDefault();
            // Cutting the proxy straight would drop the angle.
            if (crop is { AngleDegrees: not 0 }) return (fullSize, "full:angled crop");
            if (crop is not null)
            {
                var rect = crop.PixelRect(width, height);
                // A crop smaller than a pixel is ignored, as CropStep ignores it.
                if (rect.X1 > rect.X0 && rect.Y1 > rect.Y0) (x0, y0, x1, y1) = rect;
                uncropped = uncropped.With(new Dictionary<string, string> { ["HasCrop"] = "False" });
            }

            var area = new PixelArea((x0 + factor - 1) / factor, (y0 + factor - 1) / factor, x1 / factor, y1 / factor);
            if (area.Right <= area.Left || area.Bottom <= area.Top) return (fullSize, "full:the crop is smaller than a proxy pixel");

            int offsetX = area.Left * factor - x0, offsetY = area.Top * factor - y0;
            var proxy = new Prepared(item, ProxyNegative.Downscale(negative, factor), uncropped,
                ProxyNegative.DownscaleReference(reference, factor, offsetX, offsetY), area)
            {
                Uncropped = crop is not null,
                Unsharpened = unsharpened,
            };
            // Before the check, so that it renders what is held.
            if (limits.HalfProxyStage3) proxy = WithHalfStage3(proxy);
            var check = ColorMetrics.Compare(RenderHeld(proxy, baseline).Image, ProxyNegative.DownscaleReference(full, factor, offsetX, offsetY));
            if (check.Status != "Compared") return (fullSize, $"full:proxy {check.Reason}");

            // Written so that NaN (nothing left to compare) fails too.
            return check.MeanDeltaE <= limits.ProxyErrorLimit
                ? (proxy, "exact")
                : (fullSize, string.Create(CultureInfo.InvariantCulture,
                    $"full:proxy mean dE {check.MeanDeltaE:0.###} > {limits.ProxyErrorLimit:0.###}"));
        }
        catch (Exception ex) when (Runner.IsCaseFailure(ex))
        {
            return (fullSize, $"full:proxy render failed: {ex.Message}");
        }
    }

    // The proxy holding its Stage 3 as Half, or the proxy itself when a sample is beyond Half's range or NaN.
    private static Prepared WithHalfStage3(Prepared proxy)
    {
        SimpleImage stage3 = proxy.Negative!.Stage3;
        if (ProxyNegative.ToHalf(stage3) is not { } samples) return proxy;

        var placeholder = new SimpleImage(new DngRect(0, 0, 1, 1), stage3.Planes, PixelType.Float32);
        return proxy with { Negative = proxy.Negative.WithStage3(placeholder), Stage3Half = samples, Stage3Bounds = stage3.Bounds };
    }

    // The negative to render for a held case: with a Half Stage 3, a copy with it expanded into _expanded.
    private PreparedNegative Expanded(Prepared held)
    {
        if (held.Stage3Half is not { } samples) return held.Negative!;

        uint planes = held.Negative!.Stage3.Planes;
        if (_expanded is null || _expanded.Bounds != held.Stage3Bounds || _expanded.Planes != planes)
        {
            _expanded = null; // the old image can go before the new one is allocated
            _expanded = new SimpleImage(held.Stage3Bounds, planes, PixelType.Float32);
        }

        ProxyNegative.Expand(samples, _expanded);
        return held.Negative.WithStage3(_expanded);
    }

    // The render of a held case and the reference to compare it with. A streamed case is prepared and decoded
    // from its files again, so one that cannot be read now fails here, as a case.
    public (DecodedImage Image, DecodedImage Reference) RenderHeld(Prepared held, DngDecodeOptions render)
    {
        // The render applies the overrides again, so a crop or a Sharpness given with --set has to be taken out of
        // them too.
        if ((held.Uncropped || held.Unsharpened) && render.Overrides is { } overrides)
        {
            var taken = new Dictionary<string, string>(overrides, StringComparer.Ordinal);
            if (held.Uncropped) taken["HasCrop"] = "False";
            if (held.Unsharpened) taken["Sharpness"] = "0";
            render = render with { Overrides = taken };
        }

        if (held.ReferenceJpeg is { } jpeg)
        {
            // The render below is not cut, and is compared with the whole reference.
            Debug.Assert(held is { Crop: null, Uncropped: false, Unsharpened: false },
                "a streamed case renders at full size with its own crop and sharpening");
            var reference = ColorMetrics.DecodeJpeg(jpeg, Path.GetFileName(held.Case.JpegPath!), out _);
            return (renderer.Render(held.Case, CaseRenderer.PrepareNegative(held.Case.DngPath), held.Settings, render), reference);
        }

        var image = renderer.Render(held.Case, Expanded(held), held.Settings, render);
        return (held.Crop is { } area ? Cut(image, area) : image, held.Reference!);
    }

    private static DecodedImage Cut(DecodedImage image, PixelArea area)
    {
        int width = Math.Min(area.Right, image.Width) - area.Left, height = Math.Min(area.Bottom, image.Height) - area.Top;
        if (width == image.Width && height == image.Height) return image;

        var pixels = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            Buffer.BlockCopy(image.Pixels, ((area.Top + y) * image.Width + area.Left) * 3, pixels, y * width * 3, width * 3);
        }

        return new DecodedImage(width, height, pixels);
    }
}
