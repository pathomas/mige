using System.Globalization;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;

namespace Mige.Codecs.Dng.Develop;

/// <summary>Turns Camera Raw settings and render options into a <see cref="DevelopPlan"/>.</summary>
public static class DevelopRenderer
{
    public static DevelopPlan Plan(PreparedNegative negative, DevelopSettings settings, DngDecodeOptions options)
    {
        ArgumentNullException.ThrowIfNull(negative);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);

        bool develop = options.DevelopEnabled;
        var renderSettings = new RenderSettings
        {
            Exposure = options.Exposure + (develop ? settings.GetDouble("Exposure2012", 0) : 0),
            RecoverHighlights = options.RecoverHighlights,
            LinearNegativeExposure = options.LinearNegativeExposure,
        };

        if (!develop)
        {
            return new DevelopPlan(negative, renderSettings, [], [], []);
        }

        var notes = new List<string>();
        var steps = new List<IPostRenderStep>();

        if (!settings.Packet.IsEmpty)
        {
            CreativeLook? look = null;
            try
            {
                look = CreativeLook.FromXmp(settings.Packet.Span, options.LookDirectories ?? XmpLook.DefaultSearchDirectories);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                notes.Add($"look could not be read: {ex.Message}");
            }

            if (look is not null)
            {
                renderSettings = renderSettings with { Look = look };
                if (look.MissingTableDigest is { } digest)
                {
                    notes.Add($"look '{look.Name}': table not found (digest {digest}); install Camera Raw profiles or pass --look-dir");
                }

                if (look.Unsupported is { Count: > 0 } unsupported)
                {
                    notes.Add($"look '{look.Name}': not applied: {string.Join(", ", unsupported)}");
                }
            }
        }

        if (settings.GetBool("HasCrop"))
        {
            if (CropStep.TryCreate(settings, out string? problem) is { } crop) steps.Add(crop);
            else if (problem is not null) notes.Add(problem);
        }

        // Exposure2012 is the only slider applied so far; crop is not a slider. CropAngle stays listed
        // because the crop is applied without its rotation.
        var unapplied = CameraRawDefaults.KnownSliders
            .Where(name => name != "Exposure2012" && CameraRawDefaults.IsActive(settings, name))
            .ToList();

        return new DevelopPlan(negative, renderSettings, steps, unapplied, notes);
    }
}
