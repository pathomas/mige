using System.Buffers.Binary;
using System.Text;
using Mige.Codecs.Dng;
using Mige.DevelopFit;
using Mige.Tests.Support;

namespace Mige.Tests.DevelopFit;

public sealed class DngXmpWriterTests
{
    private static readonly byte[] Old = Encoding.UTF8.GetBytes("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>");

    private static byte[] Packet(string value = "50") => Encoding.UTF8.GetBytes($"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/">
         <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
          <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:Vibrance="{value}"/>
         </rdf:RDF>
        </x:xmpmeta>
        """);

    private static byte[] Dng(bool bigEndian, bool withXmp, bool bigTiff = false)
    {
        var random = new Random(5);
        byte[] file = SyntheticDng.LinearRaw(12, 8, [.. Enumerable.Range(0, 12 * 8 * 3).Select(_ => (ushort)random.Next(65536))],
            bigTiff: bigTiff, xmp: withXmp ? Old : null);
        return bigEndian ? SyntheticDng.BigEndian(file) : file;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void The_copy_prepares_with_the_same_image_and_the_new_packet(bool bigEndian, bool withXmp)
    {
        byte[] file = Dng(bigEndian, withXmp);
        byte[] before = [.. file];
        var original = DngDevelop.Prepare(new MemoryStream(file));
        Assert.Equal(withXmp ? Old : [], original.Xmp.ToArray());

        // An odd and an even length: the packet starts on a word either way.
        foreach (string value in new[] { "50", "100" })
        {
            byte[] packet = Packet(value);
            byte[] copy = DngXmpWriter.Replace(file, packet);

            var prepared = DngDevelop.Prepare(new MemoryStream(copy));
            Assert.Equal(packet, prepared.Xmp.ToArray());
            Assert.Equal(original.Stage3.Bounds, prepared.Stage3.Bounds);
            Assert.True(original.Stage3.Buffer.AsByteSpan().SequenceEqual(prepared.Stage3.Buffer.AsByteSpan()), "Stage 3 changed");
            Assert.Equal(original.Orientation, prepared.Orientation);
        }

        Assert.Equal(before, file);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_file_with_the_tag_keeps_its_bytes_but_the_entry(bool bigEndian)
    {
        byte[] file = Dng(bigEndian, withXmp: true);
        byte[] packet = Packet();
        byte[] copy = DngXmpWriter.Replace(file, packet);

        Assert.Equal(file.Length + file.Length % 2 + packet.Length, copy.Length);
        Assert.Equal(packet, copy[^packet.Length..]);
        int differing = Enumerable.Range(0, file.Length).Count(i => file[i] != copy[i]);
        Assert.InRange(differing, 1, 8); // the count and the offset of the one entry
    }

    [Fact]
    public void A_replaced_packet_can_be_replaced_again()
    {
        byte[] once = DngXmpWriter.Replace(Dng(bigEndian: false, withXmp: false), Packet("10"));
        byte[] twice = DngXmpWriter.Replace(once, Packet("20"));
        Assert.Equal(Packet("20"), DngDevelop.Prepare(new MemoryStream(twice)).Xmp.ToArray());
    }

    [Fact]
    public void A_new_ifd_keeps_the_tags_in_order()
    {
        byte[] copy = DngXmpWriter.Replace(Dng(bigEndian: false, withXmp: false), Packet());
        int ifd = (int)BinaryPrimitives.ReadUInt32LittleEndian(copy.AsSpan(4));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(ifd));
        var tags = Enumerable.Range(0, count).Select(i => BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(ifd + 2 + i * 12))).ToList();

        Assert.Contains((ushort)700, tags);
        Assert.Equal(tags.Order(), tags);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(copy.AsSpan(ifd + 2 + count * 12)));
    }

    [Fact]
    public void A_bigtiff_is_refused()
    {
        var ex = Assert.Throws<InvalidDataException>(() => DngXmpWriter.Replace(Dng(bigEndian: false, withXmp: false, bigTiff: true), Packet()));
        Assert.Contains("BigTIFF", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("II*")]
    [InlineData("not a TIFF at all")]
    [InlineData("II*\0\u00ff\u00ff\u00ff\u007f")] // an IFD outside the file
    public void What_is_not_a_tiff_is_refused(string text)
    {
        var ex = Assert.Throws<InvalidDataException>(() => DngXmpWriter.Replace(Encoding.Latin1.GetBytes(text), Packet()));
        Assert.Contains("TIFF", ex.Message);
    }
}
