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
        Assert.True(XmpSidecar.TryRead(Path.Combine(_dir, "photo.dng"), out var packet, out var problem));
        Assert.Equal(bytes, packet);
        Assert.Null(problem);
    }

    [Fact] public void No_sidecar_is_false_without_a_problem()
    {
        Assert.False(XmpSidecar.TryRead(Path.Combine(_dir, "photo.dng"), out var packet, out var problem));
        Assert.Empty(packet);
        Assert.Null(problem);
    }

    [Fact] public void Null_source_is_false_without_a_problem()
    {
        Assert.False(XmpSidecar.TryRead(null, out _, out var problem));
        Assert.Null(problem);
    }

    [Fact] public void Locked_sidecar_reports_a_problem_naming_the_file()
    {
        string xmp = Path.Combine(_dir, "photo.xmp");
        File.WriteAllBytes(xmp, [1]);
        using var locked = new FileStream(xmp, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.False(XmpSidecar.TryRead(Path.Combine(_dir, "photo.dng"), out _, out var problem));
        Assert.NotNull(problem);
        Assert.Contains("photo.xmp", problem);
    }
}
