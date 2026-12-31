using System.Globalization;
using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Balance;
using Mige.Tests.Support;

namespace Mige.Tests.Develop.Balance;

public sealed class WhiteBalanceResolverTests
{
    private const string Sample = "21_orientation_6";

    private static readonly Lazy<PreparedNegative> s_negative = new(() =>
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(Sample));
        return DngDevelop.Prepare(stream);
    });

    private static PreparedNegative N => s_negative.Value;

    private static DevelopSettings Settings(params (string Name, string Value)[] values) =>
        DevelopSettings.Empty.With(Map(values));

    private static Dictionary<string, string> Map(params (string Name, string Value)[] values) =>
        values.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal);

    private static WhiteBalanceDecision Resolve(
        DevelopSettings develop,
        IReadOnlyDictionary<string, string>? overrides = null,
        PreparedNegative? negative = null,
        RenderSettings? render = null,
        DevelopTuning? tuning = null) =>
        WhiteBalanceResolver.Resolve(negative ?? N, render ?? new RenderSettings(), develop, overrides, tuning ?? DevelopTuning.Defaults);

    private static DngTemperature AsShot => WhiteBalanceResolver.AsShotTemperature(N.Profile!, N.Shared);

    public static TheoryData<string> PresetNames => [.. WhiteBalanceResolver.Presets];

    [GoldenFact]
    public void As_shot_and_absent_are_not_applied_and_have_no_note()
    {
        var expected = new WhiteBalanceDecision(null, null, null);

        Assert.Equal(expected, Resolve(DevelopSettings.Empty));
        Assert.Equal(expected, Resolve(Settings(("WhiteBalance", "As Shot"), ("Temperature", "6000"), ("Tint", "+12"))));
        Assert.Equal(expected, Resolve(Settings(("WhiteBalance", " as shot "))));
        Assert.False(expected.Applied);
    }

    [GoldenTheory]
    [MemberData(nameof(PresetNames))]
    public void Presets_read_their_tuning_entries(string preset)
    {
        // Stored values next to a preset are part of the preset: neither applied nor reported.
        var develop = Settings(("WhiteBalance", preset), ("Temperature", "12345"), ("Tint", "+99"));

        var decision = Resolve(develop);

        var tuning = DevelopTuning.Defaults;
        Assert.True(decision.Applied);
        Assert.Null(decision.Note);
        Assert.Equal(preset, decision.Mode);
        Assert.Equal(new DngTemperature(tuning[$"WhiteBalance.{preset}Kelvin"], tuning[$"WhiteBalance.{preset}Tint"]), decision.Target);

        var parameter = DevelopTuning.Known.Single(p => p.Name == $"WhiteBalance.{preset}Kelvin");
        var tuned = Resolve(develop, tuning: tuning.With(parameter.Name, parameter.Min));
        Assert.Equal(parameter.Min, tuned.Target!.Value.Kelvin);
    }

    [GoldenFact]
    public void Names_match_trimmed_and_in_any_case()
    {
        Assert.Equal("Daylight", Resolve(Settings(("WhiteBalance", " daylight "))).Mode);
        Assert.Equal("Custom", Resolve(Settings(("WhiteBalance", "CUSTOM"))).Mode);
        Assert.Equal("Daylight", Resolve(DevelopSettings.Empty, Map(("WhiteBalance", "daylight"))).Mode);
    }

    [GoldenFact]
    public void Custom_uses_the_stored_values()
    {
        var decision = Resolve(Settings(("WhiteBalance", "Custom"), ("Temperature", "6000"), ("Tint", "+12")));

        Assert.Equal(new WhiteBalanceDecision("Custom", new DngTemperature(6000, 12), null), decision);
    }

    [GoldenFact]
    public void Custom_missing_tint_uses_the_as_shot_tint()
    {
        var decision = Resolve(Settings(("WhiteBalance", "Custom"), ("Temperature", "4500")));

        Assert.Equal(new DngTemperature(4500, AsShot.Tint), decision.Target);
    }

    [GoldenFact]
    public void Custom_missing_kelvin_uses_the_as_shot_kelvin()
    {
        var decision = Resolve(Settings(("WhiteBalance", "Custom"), ("Tint", "-20")));

        Assert.Equal(new DngTemperature(AsShot.Kelvin, -20), decision.Target);
    }

    [GoldenTheory]
    [InlineData("Temperature", "4500")]
    [InlineData("Tint", "25")]
    public void Set_temperature_or_tint_implies_custom(string name, string value)
    {
        // Over As Shot and over a preset, as moving a slider does in Camera Raw.
        foreach (string balance in new[] { "As Shot", "Daylight" })
        {
            var decision = Resolve(Settings(("WhiteBalance", balance)), Map((name, value)));

            Assert.Equal("Custom", decision.Mode);
            var target = decision.Target!.Value;
            Assert.Equal(double.Parse(value, CultureInfo.InvariantCulture), name == "Tint" ? target.Tint : target.Kelvin);
            Assert.Equal(name == "Tint" ? AsShot.Kelvin : AsShot.Tint, name == "Tint" ? target.Kelvin : target.Tint); // the other slider
        }
    }

    [GoldenFact]
    public void Explicit_as_shot_override_wins_over_implied_custom()
    {
        var decision = Resolve(DevelopSettings.Empty, Map(("WhiteBalance", "As Shot"), ("Temperature", "4500")));

        Assert.Equal(new WhiteBalanceDecision(null, null, null), decision);
    }

    [GoldenFact]
    public void Auto_has_its_note() =>
        Assert.Equal(
            new WhiteBalanceDecision("Auto", null, "white balance Auto not applied (no auto white balance yet)"),
            Resolve(Settings(("WhiteBalance", " auto "))));

    [GoldenFact]
    public void Unknown_name_has_its_note()
    {
        var decision = Resolve(Settings(("WhiteBalance", "Kelvin")));

        Assert.False(decision.Applied);
        Assert.Equal("white balance 'Kelvin' not recognised; not applied", decision.Note);
    }

    [GoldenTheory]
    [InlineData("Temperature", "warm")]
    [InlineData("Tint", "")]
    public void An_unparseable_stored_value_has_its_note(string name, string value)
    {
        var values = Map(("WhiteBalance", "Custom"), ("Temperature", "6000"), ("Tint", "+12"));
        values[name] = value;

        var decision = Resolve(DevelopSettings.Empty.With(values));

        Assert.Equal(new WhiteBalanceDecision("Custom", null, $"white balance not applied: {name} '{value}' is not a number"), decision);
    }

    [GoldenTheory]
    [InlineData("2000", "-150")]
    [InlineData("50000", "150")]
    public void Range_ends_apply(string kelvin, string tint)
    {
        var decision = Resolve(Settings(("WhiteBalance", "Custom"), ("Temperature", kelvin), ("Tint", tint)));

        Assert.True(decision.Applied);
        Assert.Null(decision.Note);
        Assert.Equal(new DngTemperature(double.Parse(kelvin, CultureInfo.InvariantCulture), double.Parse(tint, CultureInfo.InvariantCulture)),
            decision.Target);
    }

    [GoldenTheory]
    [InlineData("1999", "0", "1999", "0")]
    [InlineData("50001", "0", "50001", "0")]
    [InlineData("5500", "151", "5500", "151")]
    [InlineData("5500", "-150.5", "5500", "-150.5")]
    // Two decimals would show these on the bound they are past.
    [InlineData("50000.004", "0", "50000.004", "0")]
    [InlineData("1999.999", "0", "1999.999", "0")]
    [InlineData("5500", "150.001", "5500", "150.001")]
    [InlineData("5500", "-150.001", "5500", "-150.001")]
    public void Beyond_the_range_is_noted(string kelvin, string tint, string shownKelvin, string shownTint)
    {
        var decision = Resolve(Settings(("WhiteBalance", "Custom"), ("Temperature", kelvin), ("Tint", tint)));

        Assert.False(decision.Applied);
        Assert.Equal(
            $"white balance not applied: Temperature {shownKelvin} K, Tint {shownTint} outside Camera Raw's range (2000-50000 K, -150 to +150)",
            decision.Note);
    }

    [GoldenFact]
    public void An_sdr_camera_file_can_be_applied()
    {
        Assert.True(WhiteBalanceResolver.CanApply(N, new RenderSettings(), out string? reason));
        Assert.Null(reason);
    }

    private static void AssertNotApplicable(string reason, PreparedNegative negative, RenderSettings? render = null)
    {
        render ??= new RenderSettings();
        Assert.False(WhiteBalanceResolver.CanApply(negative, render, out string? actual));
        Assert.Equal(reason, actual);

        // A preset and a Custom with missing values (which would read the as-shot white) are both only noted.
        foreach (string balance in new[] { "Daylight", "Custom" })
        {
            var decision = Resolve(Settings(("WhiteBalance", balance)), negative: negative, render: render);
            Assert.False(decision.Applied);
            Assert.Equal($"white balance not applied: {reason}", decision.Note);
        }
    }

    private static PreparedNegative Variant(SimpleImage? stage3 = null, DngCameraProfile? profile = null, bool outputReferred = false) =>
        new() { Stage3 = stage3 ?? N.Stage3, Shared = N.Shared, Profile = profile ?? N.Profile, OutputReferred = outputReferred };

    [GoldenFact]
    public void Output_referred_is_noted() =>
        AssertNotApplicable("output-referred file (Temperature and Tint are relative there)", Variant(outputReferred: true));

    [GoldenFact]
    public void Hdr_profile_is_noted()
    {
        var profile = N.Profile!.CopyForEdit();
        profile.DynamicRange = ProfileDynamicRange.HighDynamicRange;

        AssertNotApplicable("HDR profile", Variant(profile: profile));
        // The override is the profile the render uses.
        AssertNotApplicable("HDR profile", N, new RenderSettings { ProfileOverride = profile });
    }

    [GoldenFact]
    public void No_profile_is_noted()
    {
        AssertNotApplicable("no camera colour matrix", new PreparedNegative { Stage3 = N.Stage3, Shared = N.Shared, Profile = null });
        AssertNotApplicable("no camera colour matrix", Variant(profile: new DngCameraProfile()));
    }

    [GoldenFact]
    public void One_plane_is_noted() =>
        AssertNotApplicable("not a three-plane camera image", Variant(new SimpleImage(new DngRect(4u, 4u), 1, PixelType.Float32)));

    [GoldenTheory]
    [InlineData(1)]
    [InlineData(4)]
    public void Colour_matrix_without_three_rows_is_noted(int rows)
    {
        var profile = new DngCameraProfile();
        profile.Illuminants.Add(new CalibrationIlluminant { Kelvin = 6504, ColorMatrix = new DngMatrix(rows, 3) });

        AssertNotApplicable("not a three-plane camera image", Variant(profile: profile));
    }
}
