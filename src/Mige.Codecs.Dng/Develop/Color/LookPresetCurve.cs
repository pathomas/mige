using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace Mige.Codecs.Dng.Develop.Color;

/// <summary>
/// The master point curve (<c>crs:ToneCurvePV2012</c>) of an installed flat look preset: an <c>.xmp</c> whose
/// top-level <c>rdf:Description</c> has <c>crs:PresetType="Look"</c>, as Camera Raw installs its profiles (Adobe
/// Color and the like). A look named only by its UUID and table digest (Camera Raw's defaults do this, and so does a
/// packet that leaves the look's curve out) gets its curve from there. The directories are scanned once per set,
/// in their order; the first preset with a given UUID or table digest wins. A scan that fails is not cached.
/// </summary>
public static class LookPresetCurve
{
    private static readonly byte[] PresetMarker = Encoding.ASCII.GetBytes("PresetType");

    private static readonly ConcurrentDictionary<string, Lazy<Index>> s_indexes = new(StringComparer.Ordinal);

    // Reads a preset's bytes; a test replaces it to make a scan fail in a way the scan does not expect.
    internal static Func<string, byte[]> ReadAllBytes { get; set; } = File.ReadAllBytes;

    private sealed record Index(
        IReadOnlyDictionary<string, (double X, double Y)[]?> ByUuid,
        IReadOnlyDictionary<string, (double X, double Y)[]?> ByTable);

    /// <summary>
    /// The curve, as (input, output) pairs in 0-1 with increasing input, of the preset whose <c>crs:UUID</c> is
    /// <paramref name="uuid"/>, or failing that whose <c>crs:LookTable</c> is <paramref name="tableDigest"/>
    /// (both matched without case). Null when no preset matches, or the matching one has no usable curve or only
    /// the identity.
    /// </summary>
    public static (double X, double Y)[]? Find(string? uuid, string? tableDigest, IEnumerable<string> directories)
    {
        ArgumentNullException.ThrowIfNull(directories);
        string[] dirs = [.. directories];
        string key = string.Join('\n', dirs);
        // One scan per set, however many callers come first; they wait for it. A Lazy in this mode caches an
        // exception, so a failed scan's entry is removed (only that one, should a later scan have replaced it).
        var lazy = s_indexes.GetOrAdd(key, _ => new Lazy<Index>(() => Build(dirs), LazyThreadSafetyMode.ExecutionAndPublication));
        Index index;
        try
        {
            index = lazy.Value;
        }
        catch
        {
            s_indexes.TryRemove(new KeyValuePair<string, Lazy<Index>>(key, lazy));
            throw;
        }

        if (Key(uuid) is { } u && index.ByUuid.TryGetValue(u, out var byUuid)) return byUuid;
        if (Key(tableDigest) is { } t && index.ByTable.TryGetValue(t, out var byTable)) return byTable;
        return null;
    }

    private static string? Key(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();

    private static Index Build(string[] dirs)
    {
        var byUuid = new Dictionary<string, (double, double)[]?>(StringComparer.Ordinal);
        var byTable = new Dictionary<string, (double, double)[]?>(StringComparer.Ordinal);
        var enumeration = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive,
        };

        foreach (string dir in dirs)
        {
            IEnumerable<string> files;
            try
            {
                if (!Directory.Exists(dir)) continue;
                files = Directory.EnumerateFiles(dir, "*.xmp", enumeration).Order(StringComparer.Ordinal).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                continue;
            }

            foreach (string file in files)
            {
                if (Read(file) is not { } preset) continue;
                if (Key(preset.GetString("UUID")) is { } u) byUuid.TryAdd(u, Curve(preset));
                if (Key(preset.GetString("LookTable")) is { } t) byTable.TryAdd(t, Curve(preset));
            }
        }

        return new Index(byUuid, byTable);
    }

    // The preset's settings, or null when the file cannot be read, is too large, is not XML or is no look preset.
    private static DevelopSettings? Read(string file)
    {
        try
        {
            var info = new FileInfo(file);
            if (info.Length > XmpSidecar.MaxBytes) return null;
            byte[] bytes = ReadAllBytes(file);
            if (bytes.AsSpan().IndexOf(PresetMarker) < 0) return null;
            var settings = DevelopSettings.Parse(bytes);
            return settings.GetString("PresetType") is { } type && type.Trim() == "Look" ? settings : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }

    // "x, y" pairs of finite numbers in 0-255 with x strictly increasing, at least two, not the identity; scaled to 0-1.
    internal static (double X, double Y)[]? Curve(DevelopSettings preset)
    {
        if (!preset.Structured.TryGetValue("ToneCurvePV2012", out var curve) || curve.Items.Count < 2) return null;
        var points = new (double X, double Y)[curve.Items.Count];
        double previous = double.NegativeInfinity;
        for (int i = 0; i < points.Length; i++)
        {
            string[] parts = curve.Items[i].Split(',');
            if (parts.Length != 2
                || !double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                || !double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double y)
                || !double.IsFinite(x) || !double.IsFinite(y)
                || x is < 0 or > 255 || y is < 0 or > 255
                || x <= previous)
            {
                return null;
            }

            previous = x;
            points[i] = (x / 255, y / 255);
        }

        bool identity = points.All(p => p.X == p.Y) && points[0].X == 0 && points[^1].X == 1;
        return identity ? null : points;
    }
}
