using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;

namespace Mige.Codecs.Dng.Develop.Color;

/// <summary>
/// The creative look of an XMP packet, as dngSharp's <see cref="CreativeLook.FromXmp"/> gives it, with one difference:
/// the installed look files (about a thousand) are searched once per table digest and directory set, not for every
/// photo. A table in the packet itself comes first and is not kept. The tables are immutable, so photos share them.
/// </summary>
internal static class LookReader
{
    private static readonly SearchCache<HueSatMap?> s_tables = new();

    /// <summary>The look, or null when the packet has none; a table that no file holds is its <c>MissingTableDigest</c>.</summary>
    public static CreativeLook? FromXmp(ReadOnlySpan<byte> packet, IReadOnlyList<string> directories)
    {
        // Without directories dngSharp looks in the packet only, and names the table it did not find.
        var look = CreativeLook.FromXmp(packet, []);
        if (look?.MissingTableDigest is not { } digest) return look;

        string key = string.Join('\n', [digest, .. directories]);
        var table = s_tables.Get(key, () => XmpLook.FindTable(digest, [], directories)?.Map);
        return table is null ? look : look with { Table = table, MissingTableDigest = null };
    }
}
