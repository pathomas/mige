using System.Globalization;
using System.Xml.Linq;

namespace Mige.Codecs.Dng.Develop;

/// <summary>
/// The Camera Raw (<c>crs:</c>) develop settings of an image: an immutable, case-sensitive map of
/// scalar property local names to their string values, the structured properties that have content
/// (<see cref="Structured"/>: curves, masks and the like), plus the raw XMP packet they came from,
/// which <c>CreativeLook.FromXmp</c> needs for the look.
/// </summary>
public sealed class DevelopSettings
{
    private const string CrsNamespace = "http://ns.adobe.com/camera-raw-settings/1.0/";
    private static readonly XNamespace Crs = CrsNamespace;
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";

    private readonly Dictionary<string, string> _values;
    private readonly Dictionary<string, StructuredSetting> _structured;

    private DevelopSettings(Dictionary<string, string> values, Dictionary<string, StructuredSetting> structured,
        ReadOnlyMemory<byte> packet, bool hasCameraRawContent)
    {
        _values = values;
        _structured = structured;
        Packet = packet;
        HasCameraRawContent = hasCameraRawContent;
    }

    /// <summary>No settings and no packet.</summary>
    public static DevelopSettings Empty { get; } = new(
        new Dictionary<string, string>(StringComparer.Ordinal),
        new Dictionary<string, StructuredSetting>(StringComparer.Ordinal),
        ReadOnlyMemory<byte>.Empty,
        hasCameraRawContent: false);

    /// <summary>The packet these settings were parsed from (empty for <see cref="Empty"/>).</summary>
    public ReadOnlyMemory<byte> Packet { get; }

    /// <summary>
    /// True when the packet has at least one <c>crs:</c> property (attribute or element, even an empty
    /// one) in an <c>rdf:Description</c>, or overrides were applied with <see cref="With"/>. False for a
    /// packet that only holds other metadata (<c>dc:</c>, <c>xmp:</c>, ...).
    /// </summary>
    public bool HasCameraRawContent { get; }

    /// <summary>The names of all scalar properties present.</summary>
    public IReadOnlyCollection<string> Names => _values.Keys;

    /// <summary>
    /// The structured top-level <c>crs:</c> properties that have content (items or fields), by local name.
    /// Empty ones (an <c>rdf:Seq</c> with no items) are left out.
    /// </summary>
    public IReadOnlyDictionary<string, StructuredSetting> Structured => _structured;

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
        var structured = new Dictionary<string, StructuredSetting>(StringComparer.Ordinal);
        bool hasCrs = false;

        var doc = XmpXml.Load(xmpPacket);

        foreach (var description in doc.Descendants(Rdf + "RDF").Elements(Rdf + "Description"))
        {
            foreach (var attribute in description.Attributes())
            {
                if (attribute.Name.Namespace != Crs) continue;
                values[attribute.Name.LocalName] = attribute.Value;
                hasCrs = true;
            }

            foreach (var child in description.Elements())
            {
                if (child.Name.Namespace != Crs) continue;
                hasCrs = true;
                // Structured values (rdf:Seq, rdf:Description, rdf:parseType, or crs: fields as
                // attributes, like crs:LensBlur) are not scalars.
                if (child.HasElements || child.Attributes().Any(a => a.Name.Namespace == Rdf || a.Name.Namespace == Crs))
                {
                    if (ReadStructured(child) is { } value) structured[child.Name.LocalName] = value;
                    continue;
                }

                string text = child.Value;
                if (text.Length > 0) values[child.Name.LocalName] = text;
            }
        }

        return new DevelopSettings(values, structured, packet, hasCrs);
    }

    // Items: the rdf:li of a direct rdf:Seq/Bag/Alt (the text of a leaf item, "" for a structured one).
    // Fields: crs: attributes and leaf crs: elements of the property or of its direct rdf:Description.
    private static StructuredSetting? ReadStructured(XElement property)
    {
        var items = property.Elements()
            .Where(e => e.Name == Rdf + "Seq" || e.Name == Rdf + "Bag" || e.Name == Rdf + "Alt")
            .SelectMany(list => list.Elements(Rdf + "li"))
            .Select(li => li.HasElements ? "" : li.Value.Trim())
            .ToList();

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var holder in property.Elements(Rdf + "Description").Prepend(property))
        {
            foreach (var a in holder.Attributes().Where(a => a.Name.Namespace == Crs)) fields[a.Name.LocalName] = a.Value;
            foreach (var e in holder.Elements().Where(e => e.Name.Namespace == Crs && !e.HasElements)) fields[e.Name.LocalName] = e.Value;
        }

        return items.Count == 0 && fields.Count == 0 ? null : new StructuredSetting(items, fields);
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
        return new DevelopSettings(values, _structured, Packet, HasCameraRawContent || overrides.Count > 0);
    }

    /// <summary>
    /// These settings on top of <paramref name="defaults"/>: the defaults' scalar and structured values with this
    /// one's in their place where both have one. The packet (which carries the look) is this one's when it has a
    /// <c>crs:Look</c>, else the defaults'. <see cref="HasCameraRawContent"/> is true.
    /// </summary>
    public DevelopSettings Under(DevelopSettings defaults)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        var values = new Dictionary<string, string>(defaults._values, StringComparer.Ordinal);
        foreach (var (name, value) in _values) values[name] = value;
        var structured = new Dictionary<string, StructuredSetting>(defaults._structured, StringComparer.Ordinal);
        foreach (var (name, value) in _structured) structured[name] = value;
        bool ownLook = _structured.ContainsKey("Look") || _values.ContainsKey("Look");
        return new DevelopSettings(values, structured, ownLook ? Packet : defaults.Packet, hasCameraRawContent: true);
    }
}

/// <summary>A structured <c>crs:</c> property: its list items and its named fields.</summary>
/// <param name="Items">The <c>rdf:li</c> values in order (a point <c>"x, y"</c> for a tone curve; "" for a structured item such as a mask).</param>
/// <param name="Fields">The property's own <c>crs:</c> fields (e.g. <c>Active</c> of <c>crs:LensBlur</c>).</param>
public sealed record StructuredSetting(IReadOnlyList<string> Items, IReadOnlyDictionary<string, string> Fields);
