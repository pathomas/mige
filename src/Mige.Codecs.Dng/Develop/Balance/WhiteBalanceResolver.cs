using System.Globalization;
using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Render;

namespace Mige.Codecs.Dng.Develop.Balance;

/// <summary>What the white-balance settings ask for.</summary>
/// <param name="Mode">The canonical <c>WhiteBalance</c> name (<c>Custom</c>, a preset, <c>Auto</c>, or an unknown
/// name as written), or null for As Shot.</param>
/// <param name="Target">The white to render with, or null when nothing is applied.</param>
/// <param name="Note">Why a white balance other than As Shot is not applied, else null.</param>
public sealed record WhiteBalanceDecision(string? Mode, DngTemperature? Target, string? Note)
{
    /// <summary>True when there is a target white.</summary>
    public bool Applied => Target is not null;
}

/// <summary>
/// Turns <c>WhiteBalance</c>, <c>Temperature</c> and <c>Tint</c> into a target white or a "not applied" note.
/// The values of the presets are tuning entries (<c>WhiteBalance.&lt;Preset&gt;Kelvin</c> and <c>...Tint</c>).
/// </summary>
public static class WhiteBalanceResolver
{
    private const string AsShot = "As Shot";
    private const string Auto = "Auto";
    private const string Custom = "Custom";

    // Camera Raw's slider range.
    private const double MinKelvin = 2000;
    private const double MaxKelvin = 50000;
    private const double MaxTint = 150;

    /// <summary>Camera Raw's <c>WhiteBalance</c> presets.</summary>
    public static readonly IReadOnlyList<string> Presets =
        Array.AsReadOnly(["Daylight", "Cloudy", "Shade", "Tungsten", "Fluorescent", "Flash"]);

    /// <param name="n">The negative to be rendered.</param>
    /// <param name="settings">The render settings; a <see cref="RenderSettings.ProfileOverride"/> is the profile used.</param>
    /// <param name="develop">The Camera Raw settings.</param>
    /// <param name="overrides">The <c>--set</c> values, which win over <paramref name="develop"/>. A
    /// <c>Temperature</c> or <c>Tint</c> without a <c>WhiteBalance</c> among them means Custom.</param>
    /// <param name="tuning">The preset values.</param>
    public static WhiteBalanceDecision Resolve(PreparedNegative n, RenderSettings settings, DevelopSettings develop,
        IReadOnlyDictionary<string, string>? overrides, DevelopTuning tuning)
    {
        ArgumentNullException.ThrowIfNull(n);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(develop);
        ArgumentNullException.ThrowIfNull(tuning);

        string? written = develop.GetString("WhiteBalance");
        if (overrides is not null)
        {
            develop = develop.With(overrides);
            written = overrides.GetValueOrDefault("WhiteBalance")
                ?? (overrides.ContainsKey("Temperature") || overrides.ContainsKey("Tint") ? Custom : written);
        }

        if (written is null) return new(null, null, null);

        string name = written.Trim();
        if (Is(name, AsShot)) return new(null, null, null);
        if (Is(name, Auto)) return new(Auto, null, "white balance Auto not applied (no auto white balance yet)");

        string? mode = Is(name, Custom) ? Custom : Presets.FirstOrDefault(p => Is(name, p));
        if (mode is null) return new(written, null, $"white balance '{written}' not recognised; not applied");

        if (!CanApply(n, settings, out string? reason)) return new(mode, null, $"white balance not applied: {reason}");

        if (mode != Custom)
        {
            return new(mode, new DngTemperature(tuning[$"WhiteBalance.{mode}Kelvin"], tuning[$"WhiteBalance.{mode}Tint"]), null);
        }

        // A stored value that is not a number (--set values are checked by the CLI) is not replaced by the as-shot one.
        foreach (string slider in new[] { "Temperature", "Tint" })
        {
            if (develop.GetString(slider) is { } stored && !develop.TryGetDouble(slider, out _))
            {
                return new(mode, null, $"white balance not applied: {slider} '{stored}' is not a number");
            }
        }

        // A slider that was not moved keeps the as-shot value.
        bool hasKelvin = develop.TryGetDouble("Temperature", out double kelvin);
        bool hasTint = develop.TryGetDouble("Tint", out double tint);
        if (!hasKelvin || !hasTint)
        {
            var asShot = AsShotTemperature((settings.ProfileOverride ?? n.Profile)!, n.Shared);
            if (!hasKelvin) kelvin = asShot.Kelvin;
            if (!hasTint) tint = asShot.Tint;
        }

        if (kelvin is < MinKelvin or > MaxKelvin || tint is < -MaxTint or > MaxTint)
        {
            return new(mode, null, string.Create(CultureInfo.InvariantCulture,
                $"white balance not applied: Temperature {Shown(kelvin, MinKelvin, MaxKelvin)} K, " +
                $"Tint {Shown(tint, -MaxTint, MaxTint)} outside Camera Raw's range " +
                $"({MinKelvin}-{MaxKelvin} K, {-MaxTint} to +{MaxTint})"));
        }

        return new(mode, new DngTemperature(kelvin, tint), null);

        static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    // Two decimals, or all of them when two would show a value outside the range as one inside it.
    private static string Shown(double value, double min, double max)
    {
        string shown = value.ToString("0.##", CultureInfo.InvariantCulture);
        double rounded = double.Parse(shown, CultureInfo.InvariantCulture);
        return (value < min || value > max) && rounded >= min && rounded <= max
            ? value.ToString("R", CultureInfo.InvariantCulture)
            : shown;
    }

    /// <summary>The temperature and tint of the white the render uses when the white balance is As Shot.</summary>
    /// <exception cref="ArgumentException">The profile has no colour matrix.</exception>
    public static DngTemperature AsShotTemperature(DngCameraProfile profile, DngShared shared)
    {
        var temperature = new DngTemperature();
        temperature.SetXy(Stage3Renderer.ResolveWhiteXy(profile, shared)
            ?? throw new ArgumentException("White balance needs a profile with a colour matrix.", nameof(profile)));
        return temperature;
    }

    /// <summary>
    /// True when a target white can be given to this render (<see cref="RenderSettings.WhiteXy"/>): a
    /// camera-referred SDR file with three camera colours and a colour matrix, without which dngSharp ignores the
    /// white. An HDR profile is declined because no such render has been checked. Else <paramref name="reason"/>
    /// says what is wrong.
    /// </summary>
    public static bool CanApply(PreparedNegative n, RenderSettings settings, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(n);
        ArgumentNullException.ThrowIfNull(settings);

        var profile = settings.ProfileOverride ?? n.Profile;
        if (n.OutputReferred)
        {
            reason = "output-referred file (Temperature and Tint are relative there)";
        }
        else if (DngRenderer.IsHdrOutput(n, settings))
        {
            reason = "HDR profile";
        }
        else if (profile is null || profile.Illuminants.All(i => i.ColorMatrix is null))
        {
            reason = "no camera colour matrix";
        }
        else if (n.Stage3.Planes != 3 || n.Stage3.PixelType != PixelType.Float32
                 // A colour matrix has a row per camera colour: 4-colour and monochrome cameras are out.
                 || profile.Illuminants.Any(i => i.ColorMatrix is { Rows: not 3 }))
        {
            reason = "not a three-plane camera image";
        }
        else
        {
            reason = null;
        }

        return reason is null;
    }
}
