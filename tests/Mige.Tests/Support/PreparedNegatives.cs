using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;

namespace Mige.Tests.Support;

public static class PreparedNegatives
{
    /// <summary>
    /// A copy of <paramref name="n"/> with <paramref name="profile"/> as its camera profile (the fields
    /// <see cref="PreparedNegative.WithStage3"/> copies), and with <paramref name="semanticMasks"/> if given.
    /// </summary>
    public static PreparedNegative WithProfile(
        PreparedNegative n, DngCameraProfile? profile, bool? outputReferred = null, IReadOnlyList<SemanticMask>? semanticMasks = null) => new()
    {
        Stage3 = n.Stage3,
        Mask = n.Mask,
        Profile = profile,
        Shared = n.Shared,
        Orientation = n.Orientation,
        MaskWarning = n.MaskWarning,
        OutputReferred = outputReferred ?? n.OutputReferred,
        UncroppedBounds = n.UncroppedBounds,
        CropOffsetX = n.CropOffsetX,
        CropOffsetY = n.CropOffsetY,
        Stage3OriginX = n.Stage3OriginX,
        Stage3OriginY = n.Stage3OriginY,
        SemanticMasks = semanticMasks ?? n.SemanticMasks,
        SemanticMaskWarning = n.SemanticMaskWarning,
        XmpExposure2012 = n.XmpExposure2012,
        Xmp = n.Xmp,
    };

    /// <summary>A copy of <paramref name="n"/> with <paramref name="mask"/> as its transparency mask.</summary>
    public static PreparedNegative WithMask(PreparedNegative n, SimpleImage? mask) => new()
    {
        Stage3 = n.Stage3,
        Mask = mask,
        Profile = n.Profile,
        Shared = n.Shared,
        Orientation = n.Orientation,
        MaskWarning = n.MaskWarning,
        OutputReferred = n.OutputReferred,
        UncroppedBounds = n.UncroppedBounds,
        CropOffsetX = n.CropOffsetX,
        CropOffsetY = n.CropOffsetY,
        Stage3OriginX = n.Stage3OriginX,
        Stage3OriginY = n.Stage3OriginY,
        SemanticMasks = n.SemanticMasks,
        SemanticMaskWarning = n.SemanticMaskWarning,
        XmpExposure2012 = n.XmpExposure2012,
        Xmp = n.Xmp,
    };
}
