namespace Mige.Core;

/// <summary>What the R, G and B numbers of an image mean: the primaries, the white and the curve.</summary>
public enum RgbColorSpace
{
    /// <summary>sRGB (IEC 61966-2-1).</summary>
    Srgb,

    /// <summary>Display P3: the P3 primaries with the white and the curve of sRGB.</summary>
    DisplayP3,

    /// <summary>Adobe RGB (1998): gamma 563/256.</summary>
    AdobeRgb,

    /// <summary>ProPhoto RGB (ROMM): white D50, gamma 1.8 with a straight start.</summary>
    ProPhotoRgb,

    /// <summary>Rec. ITU-R BT.2020 with its own (SDR) curve.</summary>
    Rec2020,
}

/// <summary>The names of the colour spaces, for messages.</summary>
public static class RgbColorSpaceNames
{
    /// <summary>The usual name of <paramref name="space"/>, such as "Display P3".</summary>
    public static string DisplayName(this RgbColorSpace space) => space switch
    {
        RgbColorSpace.Srgb => "sRGB",
        RgbColorSpace.DisplayP3 => "Display P3",
        RgbColorSpace.AdobeRgb => "Adobe RGB",
        RgbColorSpace.ProPhotoRgb => "ProPhoto RGB",
        RgbColorSpace.Rec2020 => "Rec.2020",
        _ => throw new ArgumentOutOfRangeException(nameof(space), space, null),
    };
}
