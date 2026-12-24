using System.Xml;
using System.Xml.Linq;

namespace Mige.Codecs.Dng.Develop.Color;

/// <summary>
/// The settings a creative look carries, <c>crs:Look/…/crs:Parameters</c>, which
/// <see cref="DevelopSettings.Structured"/> does not reach (it reads one level deep).
/// </summary>
public static class LookParameters
{
    private static readonly XNamespace Crs = "http://ns.adobe.com/camera-raw-settings/1.0/";
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly byte[] XmpMetaEnd = "</x:xmpmeta>"u8.ToArray();

    private static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// The <c>crs:</c> fields (attributes and leaf elements) of the look's parameters in the first top-level
    /// <c>rdf:Description</c> that has a look, by local name. Empty when there is no look, it has no
    /// parameters, or the packet is not well-formed XML.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Read(ReadOnlySpan<byte> packet)
    {
        if (Load(packet) is not { } doc) return None;

        foreach (var description in doc.Descendants(Rdf + "RDF").Elements(Rdf + "Description"))
        {
            if (description.Element(Crs + "Look") is not { } look) continue;
            if (Body(look).Element(Crs + "Parameters") is not { } parameters) return None;

            var body = Body(parameters);
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var a in body.Attributes().Where(a => a.Name.Namespace == Crs)) fields[a.Name.LocalName] = a.Value;
            foreach (var e in body.Elements().Where(e => e.Name.Namespace == Crs && !e.HasElements)) fields[e.Name.LocalName] = e.Value;
            return fields;
        }

        return None;
    }

    // A struct's fields are on its rdf:Description child, or on the element itself (rdf:parseType="Resource").
    private static XElement Body(XElement element) => element.Element(Rdf + "Description") ?? element;

    // As DevelopSettings.Parse reads a packet: an optional BOM, and anything after </x:xmpmeta> left out.
    private static XDocument? Load(ReadOnlySpan<byte> packet)
    {
        if (packet.StartsWith("\uFEFF"u8)) packet = packet[3..];
        int end = packet.LastIndexOf(XmpMetaEnd);
        if (end >= 0) packet = packet[..(end + XmpMetaEnd.Length)];
        if (packet.IsEmpty) return null;

        try
        {
            using var reader = XmlReader.Create(new MemoryStream(packet.ToArray()), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            });
            return XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }
    }
}
