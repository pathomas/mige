using System.Text;
using System.Xml;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;

namespace Mige.Tests.Develop;

public class XmpXmlTests
{
    private const string Body = """
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:Contrast2012="&e;">
        <crs:Look><rdf:Description crs:Name="Vivid"><crs:Parameters><rdf:Description crs:GrayMixerRed="20"/>
        </crs:Parameters></rdf:Description></crs:Look>
        </rdf:Description></rdf:RDF></x:xmpmeta>
        """;

    // An internal entity, the shape of an entity-expansion attack; a DTD that defined nothing would be refused too.
    private static readonly byte[] WithDoctype = Encoding.UTF8.GetBytes("<!DOCTYPE x:xmpmeta [<!ENTITY e \"20\">]>\n" + Body);

    [Fact]
    public void A_doctype_is_refused_with_a_FormatException()
    {
        var ex = Assert.Throws<FormatException>(() => DevelopSettings.Parse(WithDoctype));

        Assert.StartsWith("The XMP packet is not well-formed XML: ", ex.Message);
        Assert.Contains("DTD", ex.Message);
        Assert.IsType<XmlException>(ex.InnerException);
    }

    [Fact]
    public void A_doctype_gives_no_look_parameters()
    {
        Assert.Empty(LookParameters.Read(WithDoctype));
        // Premise: without the DTD (and its entity) the same packet has look parameters.
        Assert.Equal("20", LookParameters.Read(Encoding.UTF8.GetBytes(Body.Replace("&e;", "20")))["GrayMixerRed"]);
    }

    [Fact]
    public void A_leading_bom_is_dropped()
    {
        byte[] packet = Encoding.UTF8.GetBytes(Body.Replace("&e;", "+15"));
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. packet];

        Assert.Equal(15, DevelopSettings.Parse(withBom).GetDouble("Contrast2012", 0));
        Assert.Equal("20", LookParameters.Read(withBom)["GrayMixerRed"]);
        Assert.Equal(XmpXml.Load(packet).ToString(), XmpXml.Load(withBom).ToString());
    }
}
