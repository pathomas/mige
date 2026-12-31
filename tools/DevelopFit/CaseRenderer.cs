using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;

namespace Mige.DevelopFit;

/// <summary>
/// Loads and renders the cases of one run, and reports to <paramref name="error"/> each case that the CPU rendered
/// because the GPU failed on it, or was not tried after a render that needed no more device memory ran out of it.
/// </summary>
internal sealed class CaseRenderer(GpuDngRenderBackend? gpu, TextWriter error)
{
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);

    // The negative and the settings the decoder would use for the case, the --set overrides on top.
    public static (PreparedNegative, DevelopSettings) Load(ReferenceCase item, DngDecodeOptions render)
    {
        var negative = PrepareNegative(item.DngPath);
        // The sidecar notes are already on the case.
        var settings = XmpSidecar.ReadSettings(item.DngPath, negative.Xmp, _ => { });
        return (negative, render.Overrides is { } overrides ? settings.With(overrides) : settings);
    }

    public static PreparedNegative PrepareNegative(string path)
    {
        using var stream = File.OpenRead(path);
        return DngDevelop.Prepare(stream);
    }

    public DecodedImage Render(ReferenceCase item, PreparedNegative negative, DevelopSettings settings, DngDecodeOptions render)
    {
        var watched = gpu is null ? null : new WatchedBackend(gpu);
        var image = DngDevelop.Render(negative, settings, render with { SourceName = Path.GetFileName(item.DngPath) }, watched, _ => { });
        if (watched?.FallbackReason is { } reason)
        {
            // A fit renders a case many times.
            string line = $"{item.Name}: rendered on the CPU instead of the {watched.Name}: {reason}";
            if (_reported.Add(line)) error.WriteLine(line);
        }

        return image;
    }

    /// <summary>The GPU backend for one render, remembering why the CPU had to take over.</summary>
    private sealed class WatchedBackend(GpuDngRenderBackend gpu) : IRenderBackend
    {
        /// <summary>Null when the GPU rendered, or never takes such a render (no device, or an sRGB-encoded profile table).</summary>
        public string? FallbackReason { get; private set; }

        public string Name => gpu.Name;

        public bool CanRender(PreparedNegative n, RenderSettings s)
        {
            if (gpu.CanRender(n, s)) return true;
            // The backend explains this in one general note, not for each render. A case over the limit is always
            // reported as skipped for memory, also when the device would never take it for another reason (an
            // sRGB-encoded look or HueSatMap table): the backend checks the limit first and does not say which.
            if (gpu.IsOverMemoryLimit(n, s))
            {
                FallbackReason = "not tried, since a render that needed no more device memory ran out of it";
            }

            return false;
        }

        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s) => Watch(() => gpu.RenderRgb8(n, s));

        // Cases render at 8 bits, those with an HDR profile from linear light; the interface asks for this one.
        public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s) => Watch(() => gpu.RenderRgb16(n, s));

        public SimpleImage RenderLinear(PreparedNegative n, RenderSettings s) => Watch(() => gpu.RenderLinear(n, s));

        private T Watch<T>(Func<T> render)
        {
            try
            {
                return render();
            }
            catch (Exception ex)
            {
                FallbackReason = ex.Message;
                throw;
            }
        }
    }
}
