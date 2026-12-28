using System.Text;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng.Develop.Color;

namespace Mige.Tests.Develop.Color;

/// <summary><see cref="LookReader"/> against dngSharp's <see cref="CreativeLook.FromXmp"/>, and its cache. Invented tables.</summary>
public sealed class LookReaderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mige-lookreader-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static XmpLookTable Table(float shift)
    {
        var data = new float[4 * 3 * 3];
        for (int i = 0; i < data.Length; i += 3) (data[i], data[i + 1], data[i + 2]) = (shift + i, 1.2f, 0.9f);
        return new XmpLookTable(new HueSatMap(4, 3, 1, data), 1.0, 1.0, 0);
    }

    private static string Attribute(XmpLookTable table) => $"crs:Table_{XmpBigTable.Digest(table)}=\"{XmpBigTable.EncodeLookTable(table)}\"";

    private static string Xmp(string attributes, string content = "") => $"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {attributes}>{content}</rdf:Description></rdf:RDF></x:xmpmeta>
        """;

    // A packet whose look names the table; inline puts the table in the packet too.
    private static byte[] Packet(XmpLookTable table, bool inline = false) => Encoding.UTF8.GetBytes(Xmp(inline ? Attribute(table) : "", $"""
        <crs:Look><rdf:Description crs:Name="Invented" crs:Amount="0.5"><crs:Parameters><rdf:Description crs:LookTable="{XmpBigTable.Digest(table)}" crs:RGBTable="AA">
        <crs:ToneCurvePV2012><rdf:Seq><rdf:li>0, 0</rdf:li><rdf:li>64, 40</rdf:li><rdf:li>255, 255</rdf:li></rdf:Seq></crs:ToneCurvePV2012>
        </rdf:Description></crs:Parameters></rdf:Description></crs:Look>
        """));

    private string Install(XmpLookTable table, string folder = "", string file = "Look.xmp")
    {
        string dir = Path.Combine(_dir, folder);
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, file);
        File.WriteAllText(path, Xmp(Attribute(table)));
        return path;
    }

    private static float[]? Values(HueSatMap? table)
    {
        if (table is null) return null;
        var values = new float[table.EntryCount * 3];
        table.CopyTo(values);
        return values;
    }

    private static CreativeLook? AssertAsDngSharp(byte[] packet, params string[] dirs)
    {
        var expected = CreativeLook.FromXmp(packet, dirs);
        var actual = LookReader.FromXmp(packet, dirs);
        Assert.Equal(expected is null, actual is null);
        if (expected is null) return null;
        Assert.Equal(Values(expected.Table), Values(actual!.Table));
        Assert.Equal(expected.Table?.ValueEncoding, actual.Table?.ValueEncoding);
        Assert.Equal(expected.ToneCurve, actual.ToneCurve);
        Assert.Equal(expected.Unsupported, actual.Unsupported);
        Assert.Equal((expected.Name, expected.MissingTableDigest, expected.Amount), (actual.Name, actual.MissingTableDigest, actual.Amount));
        return actual;
    }

    [Fact]
    public void The_look_is_the_one_dngSharp_reads()
    {
        XmpLookTable installed = Table(1), missing = Table(2);
        Install(installed, "Profiles/Raw");

        Assert.NotNull(AssertAsDngSharp(Packet(installed), _dir)!.Table);
        Assert.Equal(XmpBigTable.Digest(missing), AssertAsDngSharp(Packet(missing), _dir)!.MissingTableDigest);
        Assert.NotNull(AssertAsDngSharp(Packet(missing, inline: true), _dir)!.Table);
        Assert.Null(AssertAsDngSharp(Packet(installed), Path.Combine(_dir, "none"))!.Table);
        Assert.Null(AssertAsDngSharp(Packet(installed))!.Table);
        Assert.Null(AssertAsDngSharp(Encoding.UTF8.GetBytes(Xmp("")), _dir));
        Assert.Null(AssertAsDngSharp([], _dir));
    }

    [Fact]
    public void A_found_table_is_kept()
    {
        var table = Table(3);
        string file = Install(table);
        var first = LookReader.FromXmp(Packet(table), [_dir])!.Table;
        Assert.NotNull(first);

        File.Delete(file);
        Assert.Same(first, LookReader.FromXmp(Packet(table), [_dir])!.Table);
    }

    [Fact]
    public void A_missing_table_is_searched_again()
    {
        var table = Table(4);
        string digest = XmpBigTable.Digest(table);
        string missing = Path.Combine(_dir, "later");
        Assert.Equal(digest, LookReader.FromXmp(Packet(table), [missing])!.MissingTableDigest);
        Assert.Equal(digest, LookReader.FromXmp(Packet(table), [missing])!.MissingTableDigest); // every photo gets its note

        Install(table, "later");
        Assert.NotNull(AssertAsDngSharp(Packet(table), missing)!.Table);
    }

    // dngSharp passes over a locked file without a word, so the table only looks missing. The next photo must get it.
    [Fact]
    public void A_file_locked_during_the_first_search_is_found_by_the_second()
    {
        var table = Table(9);
        string file = Install(table);
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Null(LookReader.FromXmp(Packet(table), [_dir])!.Table);
        }

        Assert.NotNull(LookReader.FromXmp(Packet(table), [_dir])!.Table);
    }

    [Fact]
    public void Another_directory_set_is_searched_for_itself()
    {
        var table = Table(10);
        Install(table, "a");
        Assert.NotNull(LookReader.FromXmp(Packet(table), [Path.Combine(_dir, "a")])!.Table);
        Assert.Null(LookReader.FromXmp(Packet(table), [Path.Combine(_dir, "b")])!.Table);
    }

    [Fact]
    public void Each_digest_has_its_own_table()
    {
        XmpLookTable a = Table(5), b = Table(6);
        Install(a, file: "A.xmp");
        Install(b, file: "B.xmp");
        Assert.Equal(Values(a.Map), Values(LookReader.FromXmp(Packet(a), [_dir])!.Table));
        Assert.Equal(Values(b.Map), Values(LookReader.FromXmp(Packet(b), [_dir])!.Table));
    }

    [Fact]
    public void An_unreadable_file_is_passed_over()
    {
        var table = Table(7);
        File.WriteAllText(Path.Combine(_dir, "A.xmp"), $"Table_{XmpBigTable.Digest(table)} <not xml");
        string locked = Install(table, file: "B.xmp");
        Install(table, file: "C.xmp");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.NotNull(AssertAsDngSharp(Packet(table), _dir)!.Table);
    }

    // A search of its own would give each caller a table of its own.
    [Fact]
    public async Task Concurrent_first_callers_share_one_search()
    {
        var table = Table(8);
        Install(table);
        byte[] packet = Packet(table);
        using var start = new Barrier(8);
        var looks = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Factory.StartNew(() =>
        {
            start.SignalAndWait();
            return LookReader.FromXmp(packet, [_dir])!.Table;
        }, TaskCreationOptions.LongRunning)));
        Assert.NotNull(looks[0]);
        Assert.All(looks, t => Assert.Same(looks[0], t));
    }
}
