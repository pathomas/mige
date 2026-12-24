using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;

namespace Mige.Codecs.Dng.Develop.Color;

/// <summary>
/// Composes an HSV edit into a profile's look table, so both render backends run it as an ordinary
/// <c>ProfileLookTable</c>.
/// </summary>
public static class LookTableBuilder
{
    /// <summary>
    /// A table that combines <paramref name="existing"/> with <paramref name="edit"/>: at each cell hue
    /// shifts are added, saturation and value scales multiplied. The edit is evaluated at the cell's input
    /// hue and saturation, not at the existing table's output, and the product is applied once. Without
    /// an existing table the grid is
    /// <paramref name="hueDivisions"/> by <paramref name="satDivisions"/>. With one, it is the coarsest grid
    /// at least that fine which keeps every old node, so that an identity edit changes nothing: the hue
    /// divisions are a multiple of the old ones, and the saturation intervals (divisions - 1) a multiple of
    /// the old intervals (an old table with one saturation division gets <paramref name="satDivisions"/>).
    /// The value divisions and value encoding are those of the existing table (one, linear, without one).
    /// </summary>
    /// <param name="existing">The table to edit, or null for none. It is not changed.</param>
    /// <param name="edit">
    /// The edit for a hue in degrees [0, 360), a saturation in [0, 1] and a value in [0, 1]. The value is in
    /// the table's own value coordinate (encoded when the table's is). With one value division the 1 passed stands
    /// for no particular value: an edit that needs one takes its own (the grayscale edit uses 0.5, mid-grey).
    /// </param>
    /// <param name="hueDivisions">The fewest hue divisions of the result.</param>
    /// <param name="satDivisions">The fewest saturation divisions of the result.</param>
    public static HueSatMap Compose(HueSatMap? existing, Func<double, double, double, HueSatMap.HsbModify> edit,
        int hueDivisions = 90, int satDivisions = 16)
    {
        ArgumentNullException.ThrowIfNull(edit);

        // A whole multiple of the old grid, so every old node is a new node.
        int hues = existing is null ? hueDivisions : Multiple(existing.HueDivisions, hueDivisions);
        int sats = existing is null || existing.SatDivisions == 1
            ? satDivisions
            : Multiple(existing.SatDivisions - 1, satDivisions - 1) + 1;
        int values = existing?.ValDivisions ?? 1;

        float[]? old = null;
        if (existing is not null)
        {
            old = new float[existing.EntryCount * 3];
            existing.CopyTo(old);
        }

        // DNG storage order: value, then hue, then saturation.
        var data = new float[hues * sats * values * 3];
        int at = 0;
        for (int k = 0; k < values; k++)
        {
            double value = values == 1 ? 1 : (double)k / (values - 1);
            for (int i = 0; i < hues; i++)
            {
                double hue = 360.0 * i / hues;
                for (int j = 0; j < sats; j++)
                {
                    double sat = sats == 1 ? 0 : (double)j / (sats - 1);
                    var entry = old is null
                        ? new HueSatMap.HsbModify(0, 1, 1)
                        : Resample(old, existing!.HueDivisions, existing.SatDivisions, k, (double)i * existing.HueDivisions / hues,
                            sats == 1 ? 0 : (double)j * (existing.SatDivisions - 1) / (sats - 1));
                    var change = edit(hue, sat, value);
                    data[at++] = entry.HueShift + change.HueShift;
                    data[at++] = entry.SatScale * change.SatScale;
                    data[at++] = entry.ValScale * change.ValScale;
                }
            }
        }

        return new HueSatMap(hues, sats, values, data)
        {
            ValueEncoding = existing?.ValueEncoding ?? ProfileTableEncoding.Linear,
        };
    }

    /// <summary>
    /// A copy of the profile <paramref name="settings"/> renders with, whose look table has
    /// <paramref name="edit"/> composed into it (see <see cref="Compose"/>). The look table encoding is
    /// kept, also when the profile had no table.
    /// </summary>
    /// <param name="n">The negative to be rendered; its profile is not changed.</param>
    /// <param name="settings">The render settings the copy is for.</param>
    /// <param name="edit">The edit, as for <see cref="Compose"/>.</param>
    /// <exception cref="InvalidOperationException">There is no profile.</exception>
    public static DngCameraProfile WithEdit(PreparedNegative n, RenderSettings settings,
        Func<double, double, double, HueSatMap.HsbModify> edit)
    {
        ArgumentNullException.ThrowIfNull(n);
        ArgumentNullException.ThrowIfNull(settings);

        var profile = settings.ProfileOverride ?? n.Profile
            ?? throw new InvalidOperationException("A look table edit needs a camera profile to carry it.");

        var copy = profile.CopyForEdit();
        copy.LookTable = Compose(profile.LookTable, edit);
        return copy;
    }

    // The smallest positive multiple of step that is at least least.
    private static int Multiple(int step, int least) => step * Math.Max(1, (least + step - 1) / step);

    // Bilinear in hue (which wraps) and saturation, within value slice k. u and w are positions in the
    // old table's hue and saturation indexes; whole positions give the old entry exactly.
    private static HueSatMap.HsbModify Resample(float[] table, int hues, int sats, int k, double u, double w)
    {
        int i0 = (int)u % hues;
        int i1 = (i0 + 1) % hues;
        double fu = u - Math.Floor(u);
        int j0 = Math.Clamp((int)w, 0, Math.Max(0, sats - 2));
        int j1 = Math.Min(j0 + 1, sats - 1);
        double fw = w - j0;

        float At(int i, int j, int channel) => table[((k * hues + i) * sats + j) * 3 + channel];
        float Channel(int channel) => (float)(
            (1 - fu) * ((1 - fw) * At(i0, j0, channel) + fw * At(i0, j1, channel))
            + fu * ((1 - fw) * At(i1, j0, channel) + fw * At(i1, j1, channel)));

        return new HueSatMap.HsbModify(Channel(0), Channel(1), Channel(2));
    }
}
