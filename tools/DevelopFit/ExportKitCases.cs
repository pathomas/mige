using System.Globalization;
using System.Security;
using System.Text;
using Mige.Codecs.Dng.Develop;

namespace Mige.DevelopFit;

/// <summary>One file of an export kit: a base DNG with only these settings.</summary>
/// <param name="Name">Short, and part of the file name: <c>&lt;base&gt;-&lt;name&gt;.dng</c>.</param>
/// <param name="Settings">The <c>crs:</c> values that differ from Camera Raw's defaults; none for the base case.</param>
internal sealed record ExportKitCase(string Name, IReadOnlyDictionary<string, string> Settings)
{
    /// <summary>
    /// The values that leave the case out: each of <see cref="Settings"/> at its default
    /// (<see cref="CameraRawDefaults.Defaults"/>), but the crop rectangle kept, so that a crop angle is compared with
    /// the straight crop between the same corners.
    /// </summary>
    public IReadOnlyDictionary<string, string> Neutral { get; } = Settings.Keys
        .Where(name => name is not ("HasCrop" or "CropTop" or "CropLeft" or "CropBottom" or "CropRight"))
        .ToDictionary(name => name, name => ExportKitCases.Text(CameraRawDefaults.Defaults.GetValueOrDefault(name, 0)), StringComparer.Ordinal);
}

/// <summary>The cases of an export kit, and the XMP packet of each.</summary>
internal static class ExportKitCases
{
    /// <summary>The process version the packets name: the one of <see cref="CameraRawDefaults.Unprocessed"/>.</summary>
    public const string ProcessVersion = "15.4";

    /// <summary>The name of the case without a slider, which the other cases of a file are measured from.</summary>
    public const string BaseName = "base";

    /// <summary>
    /// The cases of issue 8, the unedited base first: Vibrance, sharpening edge masking (at Sharpness 100; the
    /// default 40 is too weak to see the mask), grain (size and frequency at Camera Raw's defaults, written out),
    /// Texture, Dehaze and the crop angle. The angle cases put the crop's corners at a quarter and three quarters
    /// of the width and height; the crop is the turned rectangle between them (<see cref="CropStep"/>), which lies
    /// inside the frame for both angles.
    /// </summary>
    public static IReadOnlyList<ExportKitCase> All { get; } =
    [
        Case(BaseName),
        Case("vibrance+50", ("Vibrance", "50")),
        Case("vibrance+100", ("Vibrance", "100")),
        Sharpen(0), Sharpen(50), Sharpen(100),
        Grain(25), Grain(50), Grain(100),
        Case("texture-50", ("Texture", "-50")),
        Case("texture+50", ("Texture", "50")),
        Case("texture+100", ("Texture", "100")),
        Case("dehaze-50", ("Dehaze", "-50")),
        Case("dehaze+25", ("Dehaze", "25")),
        Case("dehaze+50", ("Dehaze", "50")),
        Case("dehaze+100", ("Dehaze", "100")),
        Angle("angle+5", 5),
        Angle("angle-10", -10),
    ];

    /// <summary>
    /// The case of the file <paramref name="name"/> (no extension) of a kit folder: the one whose name ends it,
    /// after a hyphen. Null for any other file.
    /// </summary>
    public static ExportKitCase? Of(string name) =>
        All.FirstOrDefault(c => name.Length > c.Name.Length + 1 && name.EndsWith("-" + c.Name, StringComparison.Ordinal));

    /// <summary>
    /// The XMP packet of <paramref name="item"/>, UTF-8 without a byte order mark, in attribute form: the process
    /// version, <c>HasSettings</c>, the As Shot white balance, every <see cref="CameraRawDefaults.KnownSliders"/> name
    /// at its default (Temperature and Tint left out: they belong to a Custom white balance) and the case's settings
    /// in their place or after them. No look, no HDR editing, no curve.
    /// </summary>
    public static byte[] Packet(ExportKitCase item)
    {
        var values = new List<(string Name, string Value)>
        {
            ("ProcessVersion", ProcessVersion), ("HasSettings", "True"), ("WhiteBalance", "As Shot"),
        };
        foreach (string name in CameraRawDefaults.KnownSliders)
        {
            if (name is "Temperature" or "Tint") continue;
            values.Add((name, item.Settings.GetValueOrDefault(name) ?? Text(CameraRawDefaults.Defaults[name])));
        }

        var known = values.Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        values.AddRange(item.Settings.Where(p => !known.Contains(p.Key)).Select(p => (p.Key, p.Value)));

        var xml = new StringBuilder();
        // The wrapper an embedded packet has; a sidecar may have it too.
        xml.Append("<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n");
        xml.Append("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">\n");
        xml.Append(" <rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">\n");
        xml.Append("  <rdf:Description rdf:about=\"\"\n");
        xml.Append("    xmlns:crs=\"http://ns.adobe.com/camera-raw-settings/1.0/\"");
        foreach (var (name, value) in values) xml.Append("\n   crs:").Append(name).Append("=\"").Append(SecurityElement.Escape(value)).Append('"');
        xml.Append("/>\n </rdf:RDF>\n</x:xmpmeta>\n<?xpacket end=\"w\"?>");
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(xml.ToString());
    }

    /// <summary>A number as the packets hold it, with the invariant culture.</summary>
    internal static string Text(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static ExportKitCase Case(string name, params (string Name, string Value)[] settings)
    {
        // In the order given, which is the order written.
        var ordered = new OrderedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in settings) ordered.Add(key, value);
        return new ExportKitCase(name, ordered);
    }

    private static ExportKitCase Sharpen(int masking) =>
        Case($"sharpen-mask{masking}", ("Sharpness", "100"), ("SharpenEdgeMasking", Text(masking)));

    private static ExportKitCase Grain(int amount) =>
        Case($"grain{amount}", ("GrainAmount", Text(amount)), ("GrainSize", "25"), ("GrainFrequency", "50"));

    private static ExportKitCase Angle(string name, double degrees) => Case(name,
        ("HasCrop", "True"), ("CropTop", "0.25"), ("CropLeft", "0.25"), ("CropBottom", "0.75"), ("CropRight", "0.75"),
        ("CropAngle", Text(degrees)));
}
