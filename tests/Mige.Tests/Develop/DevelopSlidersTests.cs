using Mige.Codecs.Dng.Develop;

namespace Mige.Tests.Develop;

public sealed class DevelopSlidersTests
{
    private static DevelopSettings Settings(string name, string value) =>
        DevelopSettings.Empty.With(new Dictionary<string, string> { [name] = value });

    private static List<string> Notes(DevelopSettings settings, string name)
    {
        var notes = new List<string>();
        DevelopSliders.NoteClamped(settings, [name], notes.Add);
        return notes;
    }

    [Fact]
    public void Unit_clamps_to_one()
    {
        Assert.Equal(1.0, DevelopSliders.Unit(Settings("Contrast2012", "250"), "Contrast2012"));
        Assert.Equal(-1.0, DevelopSliders.Unit(Settings("Contrast2012", "-250"), "Contrast2012"));
        Assert.Equal(0.0, DevelopSliders.Unit(DevelopSettings.Empty, "Contrast2012"));
        Assert.Equal(0.0, DevelopSliders.Unit(Settings("Contrast2012", "abc"), "Contrast2012"));
    }

    [Fact]
    public void NoteClamped_names_value_and_limit()
    {
        Assert.Equal(["Shadows2012 150 clamped to 100"], Notes(Settings("Shadows2012", "150"), "Shadows2012"));
        Assert.Equal(["Shadows2012 -120 clamped to -100"], Notes(Settings("Shadows2012", "-120"), "Shadows2012"));
        Assert.Empty(Notes(Settings("Shadows2012", "80"), "Shadows2012"));
    }
}
