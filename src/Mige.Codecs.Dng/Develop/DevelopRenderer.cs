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

        // A crop with HasCrop=True is either applied or noted; its values are dealt with either way.
        bool cropHandled = settings.GetBool("HasCrop");
        if (cropHandled)
        {
            if (CropStep.TryCreate(settings, out string? problem) is { } crop) steps.Add(crop);
            else if (problem is not null) notes.Add(problem);
        }

        var unapplied = Unapplied(settings, options.Overrides, cropHandled);
        // The camera profile: applied when it is the one rendered (or "Embedded"); its LookTable goes with it.
        if (CameraRawDefaults.IsOtherProfile(settings.GetString("CameraProfile"), negative.Profile?.Name))
        {
            unapplied.Add("CameraProfile");
        }

        return new DevelopPlan(negative, renderSettings, steps, unapplied, notes);
    }

    // Applied so far: Exposure2012, the look, and the crop names when HasCrop is True. CropAngle stays
    // listed because the crop is applied without its rotation. Order: KnownSliders, then OtherChecks,
    // then any other --set name, ordinal (Plan appends CameraProfile last). A --set name the plan does
    // not apply is listed unless its value is the one that does nothing, so an explicit override is never dropped silently.
    private static List<string> Unapplied(DevelopSettings settings, IReadOnlyDictionary<string, string>? overrides, bool cropHandled)
    {
        bool Applied(string name) =>
            name is "Exposure2012" or "CameraProfile" || (cropHandled && name is "HasCrop" or "CropTop" or "CropLeft" or "CropBottom" or "CropRight");
        bool Overridden(string name) => overrides is not null && overrides.TryGetValue(name, out string? value)
            && !Applied(name) && !CameraRawDefaults.IsDefaultValue(name, value);

        var unapplied = CameraRawDefaults.KnownSliders.Concat(CameraRawDefaults.OtherChecks)
            .Where(name => !Applied(name) && (CameraRawDefaults.IsActive(settings, name) || Overridden(name)))
            .ToList();
        if (overrides is not null)
        {
            unapplied.AddRange(overrides.Keys.Where(Overridden).Except(unapplied).Order(StringComparer.Ordinal));
        }

        return unapplied;
    }
}
