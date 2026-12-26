using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;

namespace Mige.DevelopFit;

/// <summary>Loads and renders the cases of one run, and reports a GPU fallback of a render to <paramref name="error"/>.</summary>
internal sealed class CaseRenderer(GpuDngRenderBackend? gpu, TextWriter error)
{
    private readonly HashSet<string> _renderNotes = new(StringComparer.Ordinal);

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

    public DecodedImage Render(ReferenceCase item, PreparedNegative negative, DevelopSettings settings, DngDecodeOptions render) =>
        DngDevelop.Render(negative, settings, render with { SourceName = Path.GetFileName(item.DngPath) }, gpu, note =>
        {
            // Of the render's notes only a GPU fallback matters here; each once.
            if (note.Contains(DngDevelop.GpuFallbackMarker, StringComparison.Ordinal) && _renderNotes.Add($"{item.Name}: {note}"))
            {
                error.WriteLine($"{item.Name}: {note}");
            }
        });
}
