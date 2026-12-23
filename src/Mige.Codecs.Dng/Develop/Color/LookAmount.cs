using DngSharp.Dng.Sdk.Render;

namespace Mige.Codecs.Dng.Develop.Color;

/// <summary>
/// The creative look's <c>Amount</c>, which dngSharp carries but does not render: the look's table and
/// curve scaled toward identity, so that dngSharp's look path renders the result unchanged.
/// </summary>
public static class LookAmount
{
    /// <summary>
    /// <paramref name="look"/> at <paramref name="amount"/> of its strength: 1 is the look itself, 0
    /// changes nothing and above 1 extrapolates. Every table delta and every curve point moves that far
    /// from identity; scales stay at 0 or more, and curve outputs stay in [0, 1] and never decrease.
    /// The same instance when <paramref name="amount"/> is 1 or the look has neither a table nor a curve.
    /// <see cref="CreativeLook.Amount"/> of the result is that of <paramref name="look"/>.
    /// </summary>
    public static CreativeLook Apply(CreativeLook look, double amount)
    {
        ArgumentNullException.ThrowIfNull(look);
        if (amount == 1 || (look.Table is null && look.ToneCurve is null)) return look;

        return look with
        {
            Table = look.Table is { } table ? Scale(table, amount) : null,
            ToneCurve = look.ToneCurve is { } curve ? Scale(curve, amount) : null,
        };
    }

    // On the entries themselves, not HueSatMap.Interpolate, which does not extrapolate.
    private static HueSatMap Scale(HueSatMap table, double amount)
    {
        var data = new float[table.EntryCount * 3];
        table.CopyTo(data);
        for (int i = 0; i < data.Length; i += 3)
        {
            data[i] = (float)(amount * data[i]);
            data[i + 1] = (float)Math.Max(0, 1 + amount * (data[i + 1] - 1));
            data[i + 2] = (float)Math.Max(0, 1 + amount * (data[i + 2] - 1));
        }

        return new HueSatMap(table.HueDivisions, table.SatDivisions, table.ValDivisions, data)
        {
            ValueEncoding = table.ValueEncoding,
        };
    }

    private static (double Input, double Output)[] Scale((double Input, double Output)[] curve, double amount)
    {
        var result = new (double Input, double Output)[curve.Length];
        double floor = 0;
        for (int i = 0; i < curve.Length; i++)
        {
            var (x, y) = curve[i];
            floor = Math.Max(floor, Math.Clamp(x + amount * (y - x), 0, 1));
            result[i] = (x, floor);
        }

        return result;
    }
}
