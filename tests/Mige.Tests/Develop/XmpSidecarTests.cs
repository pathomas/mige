using Mige.Codecs.Dng.Develop;

namespace Mige.Tests.Develop;

public sealed class XmpSidecarTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mige-xmp-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact] public void Reads_the_sidecar_next_to_the_source()
    {
        byte[] bytes = [1, 2, 3, 4];
        File.WriteAllBytes(Path.Combine(_dir, "photo.xmp"), bytes);
        Assert.True(XmpSidecar.TryRead(Path.Combine(_dir, "photo.dng"), out var packet, out var path, out var problem));
        Assert.Equal(bytes, packet);
        Assert.Equal(Path.Combine(_dir, "photo.xmp"), path);
        Assert.Null(problem);
    }

    [Fact] public void No_sidecar_is_false_without_a_problem()
    {
        Assert.False(XmpSidecar.TryRead(Path.Combine(_dir, "photo.dng"), out var packet, out var path, out var problem));
        Assert.Empty(packet);
        Assert.Null(path);
        Assert.Null(problem);
    }

    [Fact] public void Null_source_is_false_without_a_problem()
    {
        Assert.False(XmpSidecar.TryRead(null, out _, out _, out var problem));
        Assert.Null(problem);
    }

    [Fact] public void Locked_sidecar_reports_a_problem_naming_the_file()
    {
        string xmp = Path.Combine(_dir, "photo.xmp");
        File.WriteAllBytes(xmp, [1]);
        using var locked = new FileStream(xmp, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.False(XmpSidecar.TryRead(Path.Combine(_dir, "photo.dng"), out _, out var path, out var problem));
        Assert.NotNull(problem);
        Assert.Contains("photo.xmp", problem);
        Assert.Equal(xmp, path);
    }

    [Fact] public void A_sidecar_over_4_mb_is_refused_unread()
    {
        string xmp = Path.Combine(_dir, "photo.xmp");
        using (var f = File.Create(xmp)) f.SetLength(4 * 1024 * 1024 + 1);
        Assert.False(XmpSidecar.TryRead(Path.Combine(_dir, "photo.dng"), out var packet, out var path, out var problem));
        Assert.Empty(packet);
        Assert.Equal(xmp, path);
        Assert.Equal($"sidecar '{xmp}' is larger than 4 MB", problem);
    }

    [Fact] public void A_sidecar_of_exactly_4_mb_is_read()
    {
        string xmp = Path.Combine(_dir, "photo.xmp");
        using (var f = File.Create(xmp)) f.SetLength(4 * 1024 * 1024);
        Assert.True(XmpSidecar.TryRead(Path.Combine(_dir, "photo.dng"), out var packet, out _, out _));
        Assert.Equal(4 * 1024 * 1024, packet.Length);
    }
}
