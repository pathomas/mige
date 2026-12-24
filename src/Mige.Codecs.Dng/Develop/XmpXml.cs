using System.Xml;
using System.Xml.Linq;

namespace Mige.Codecs.Dng.Develop;

/// <summary>The one hardened reader of an XMP packet's XML.</summary>
internal static class XmpXml
{
    private static readonly byte[] XmpMetaEnd = "</x:xmpmeta>"u8.ToArray();

    /// <summary>
    /// The packet as a document. A leading BOM is dropped, and so is anything after the last
    /// <c>&lt;/x:xmpmeta&gt;</c> (the <c>xpacket</c> trailer and its padding). DTDs are prohibited and nothing
    /// external is resolved.
    /// </summary>
    /// <exception cref="FormatException">The packet is not well-formed XML.</exception>
    internal static XDocument Load(ReadOnlySpan<byte> xml)
    {
        if (xml.StartsWith("\uFEFF"u8)) xml = xml[3..];
        int end = xml.LastIndexOf(XmpMetaEnd);
        if (end >= 0) xml = xml[..(end + XmpMetaEnd.Length)];

        try
        {
            using var reader = XmlReader.Create(new MemoryStream(xml.ToArray()), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            });
            return XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new FormatException($"The XMP packet is not well-formed XML: {ex.Message}", ex);
        }
    }
}
