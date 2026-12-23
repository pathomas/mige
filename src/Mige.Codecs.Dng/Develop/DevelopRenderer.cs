using System.Globalization;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Codecs.Dng.Develop.Tone;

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
            return new DevelopPlan(negative, renderSettings, [], [], [], []);
        }

        var notes = new List<string>();
        var steps = new List<IPostRenderStep>();

        // Process versions before 2012 (PV2010 and older) use other sliders (Exposure, FillLight, ...),
        // which the catch-all below lists as unrecognised.
        if (settings.GetString("ProcessVersion") is { } pv && IsPre2012(pv))
        {
            notes.Add($"process version {pv.Trim()} settings (pre-2012) are not supported");
        }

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
                renderSettings = renderSettings with { Look = LookAmount.Apply(look, Amount(look, notes)) };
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

        // The tone sliders: one curve after the profile's own, in a copy of the profile. After the look,
        // whose settings the copy is made for.
        bool toneApplied = false;
        if (ToneSliders.Build(settings, options.EffectiveTuning) is { } toneCurve)
        {
            // The curve works on [0, 1], so it would clip an HDR render.
            if (DngRenderer.IsHdrOutput(negative, renderSettings))
            {
                notes.Add("tone sliders not applied: HDR profile");
            }
            else if (negative.Profile is null)
            {
                notes.Add("tone sliders not applied: no camera profile");
            }
            else
            {
                renderSettings = renderSettings with { ProfileOverride = ProfileToneCurve.WithGammaCurve(negative, renderSettings, toneCurve) };
                toneApplied = true;
            }
        }

        // Saturation and Vibrance: one edit of the look table, in a copy of the profile. After the tone
        // override, so that one copy carries both. A table has no gamma-space placement, so HDR is fine.
        bool colourApplied = false;
        if (ColorSliders.Build(settings, options.EffectiveTuning) is { } colourEdit)
        {
            if ((renderSettings.ProfileOverride ?? negative.Profile) is null)
            {
                notes.Add("colour sliders not applied: no camera profile");
            }
            else
            {
                renderSettings = renderSettings with { ProfileOverride = LookTableBuilder.WithEdit(negative, renderSettings, colourEdit) };
                colourApplied = true;
            }
        }

        // A crop with HasCrop=True is either applied or noted; its values are dealt with either way.
        bool cropHandled = settings.GetBool("HasCrop");
        if (cropHandled)
        {
            if (CropStep.TryCreate(settings, out string? problem) is { } crop) steps.Add(crop);
            else if (problem is not null) notes.Add(problem);
        }

        var unapplied = Unapplied(settings, options.Overrides, cropHandled, toneApplied, colourApplied);
        // The camera profile: applied when it is the one rendered (or "Embedded"); its LookTable goes with it.
        if (CameraRawDefaults.IsOtherProfile(settings.GetString("CameraProfile"), negative.Profile?.Name))
        {
            unapplied.Add("CameraProfile");
        }

        return new DevelopPlan(negative, renderSettings, steps, unapplied, notes, Unrecognised(settings));
    }

    // The look's Amount, in Camera Raw's range of 0 to 2; a value that is not a number is the full look.
    private static double Amount(CreativeLook look, List<string> notes)
    {
        double amount = double.IsFinite(look.Amount) ? look.Amount : 1;
        double clamped = Math.Clamp(amount, 0, 2);
        if (clamped != amount)
        {
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"look '{look.Name}': amount {amount:G} clamped to {clamped:G}"));
        }

        return clamped;
    }

    // Names Plan applies outside KnownSliders and OtherChecks (CameraProfile goes with LookTable).
    private static readonly HashSet<string> AppliedElsewhere = new(StringComparer.Ordinal)
    {
        "Exposure2012", "HasCrop", "CropTop", "CropLeft", "CropBottom", "CropRight", "Look", "CameraProfile", "LookTable",
    };

    // An inline look table, crs:Table_<digest>: the data of the look that crs:Look names. It is
    // applied with the look, and a table no look names has no effect of its own.
    private const string InlineTablePrefix = "Table_";

    // The catch-all: a crs: name, scalar or structured, present with a value that is not empty and
    // not "False", that Mige neither applies, checks, nor knows to have no effect. Ordinal order.
    private static List<string> Unrecognised(DevelopSettings settings)
    {
        bool Known(string name) => AppliedElsewhere.Contains(name) || name.StartsWith(InlineTablePrefix, StringComparison.Ordinal)
            || CameraRawDefaults.NoEffect.Contains(name)
            || CameraRawDefaults.KnownSliders.Contains(name) || CameraRawDefaults.OtherChecks.Contains(name);

        return settings.Names
            .Where(name => settings.GetString(name)!.Trim() is { Length: > 0 } value && value is not ("False" or "false"))
            .Concat(settings.Structured.Keys)
            .Where(name => !Known(name))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    // ProcessVersion 6.7 is PV2012; anything below is an older process.
    private static bool IsPre2012(string processVersion) =>
        Version.TryParse(processVersion.Trim(), out var v) && v < new Version(6, 7);

    // Applied so far: Exposure2012, the tone sliders when their curve was built, Saturation and Vibrance
    // when their look table was, the look, and the crop names when HasCrop is True. CropAngle stays listed
    // because the crop is applied without its rotation. Order: KnownSliders, then OtherChecks, then any other --set name, ordinal (Plan appends
    // CameraProfile last). A --set name the plan does not apply is listed unless its value is the one
    // that does nothing, so an explicit override is never dropped silently.
    private static List<string> Unapplied(DevelopSettings settings, IReadOnlyDictionary<string, string>? overrides, bool cropHandled, bool toneApplied, bool colourApplied)
    {
        bool Applied(string name) =>
            name is "Exposure2012" or "CameraProfile" || (toneApplied && ToneSliders.Names.Contains(name))
            || (colourApplied && ColorSliders.Names.Contains(name))
            || (cropHandled && name is "HasCrop" or "CropTop" or "CropLeft" or "CropBottom" or "CropRight");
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
