using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Mige.Codecs.Dng.Develop;

/// <summary>
/// The Camera Raw (<c>crs:</c>) develop settings of an image: an immutable, case-sensitive map of
/// property local names to their string values (scalar properties only; curves, masks and other
/// structured data are not in the map), plus the raw XMP packet they came from, which
/// <c>CreativeLook.FromXmp</c> needs for the look.
/// </summary>
public sealed class DevelopSettings
{
    private const string CrsNamespace = "http://ns.adobe.com/camera-raw-settings/1.0/";
    private static readonly XNamespace Crs = CrsNamespace;
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly byte[] XmpMetaEnd = "</x:xmpmeta>"u8.ToArray();

    private readonly Dictionary<string, string> _values;

    private DevelopSettings(Dictionary<string, string> values, ReadOnlyMemory<byte> packet)
    {
        _values = values;
        Packet = packet;
    }

    /// <summary>No settings and no packet.</summary>
    public static DevelopSettings Empty { get; } = new(new Dictionary<string, string>(StringComparer.Ordinal), ReadOnlyMemory<byte>.Empty);

    /// <summary>The packet these settings were parsed from (empty for <see cref="Empty"/>).</summary>
    public ReadOnlyMemory<byte> Packet { get; }

    /// <summary>The names of all scalar properties present.</summary>
    public IReadOnlyCollection<string> Names => _values.Keys;

    /// <summary>
    /// Parses an XMP packet (UTF-8, optionally with a BOM and the <c>xpacket</c> wrapper). An empty span
    /// gives <see cref="Empty"/>. A packet with no <c>crs:</c> scalar properties gives an instance with no
    /// names that still carries the packet, since it may hold a look or other structured data.
    /// </summary>
    /// <exception cref="FormatException">The packet is not well-formed XML.</exception>
    public static DevelopSettings Parse(ReadOnlySpan<byte> xmpPacket)
    {
        if (xmpPacket.IsEmpty) return Empty;

        byte[] packet = xmpPacket.ToArray();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);

        ReadOnlySpan<byte> xml = xmpPacket;
        if (xml.StartsWith("\uFEFF"u8)) xml = xml[3..];
        int end = xml.LastIndexOf(XmpMetaEnd);
        if (end >= 0) xml = xml[..(end + XmpMetaEnd.Length)];

        XDocument doc;
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(xml.ToArray()), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            });
            doc = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new FormatException($"The XMP packet is not well-formed XML: {ex.Message}", ex);
        }

        foreach (var description in doc.Descendants(Rdf + "RDF").Elements(Rdf + "Description"))
        {
            foreach (var attribute in description.Attributes())
            {
                if (attribute.Name.Namespace == Crs) values[attribute.Name.LocalName] = attribute.Value;
            }

            foreach (var child in description.Elements())
            {
                if (child.Name.Namespace != Crs) continue;
                // Structured values (rdf:Seq, rdf:Description, rdf:parseType) are not scalars.
                if (child.HasElements || child.Attributes().Any(a => a.Name.Namespace == Rdf)) continue;
                string text = child.Value;
                if (text.Length > 0) values[child.Name.LocalName] = text;
            }
        }

        return new DevelopSettings(values, packet);
    }

    public bool TryGetDouble(string name, out double value)
    {
        if (_values.TryGetValue(name, out string? text)
            && double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value))
        {
            return true;
        }

        value = 0;
        return false;
    }

    public double GetDouble(string name, double fallback) => TryGetDouble(name, out double v) ? v : fallback;

    public bool GetBool(string name) =>
        _values.TryGetValue(name, out string? text) && (text == "True" || text == "true");

    public string? GetString(string name) => _values.GetValueOrDefault(name);

    /// <summary>A copy with <paramref name="overrides"/> applied on top; the packet is kept.</summary>
    public DevelopSettings With(IReadOnlyDictionary<string, string> overrides)
    {
        var values = new Dictionary<string, string>(_values, StringComparer.Ordinal);
        foreach (var (name, value) in overrides) values[name] = value;
        return new DevelopSettings(values, Packet);
    }
}
