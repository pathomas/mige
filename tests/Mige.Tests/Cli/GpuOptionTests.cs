using DngSharp.Dng.Sdk.Gpu;
using Mige.Cli;

namespace Mige.Tests.Cli;

public class GpuOptionTests
{
    [Theory]
    [InlineData(new[] { "a.dng", "b.jpg" }, GpuBackend.Auto, new[] { "a.dng", "b.jpg" })]
    [InlineData(new[] { "a.dng", "--gpu", "cuda", "b.jpg" }, GpuBackend.Cuda, new[] { "a.dng", "b.jpg" })]
    [InlineData(new[] { "--gpu", "OpenCL", "a.dng", "b.jpg" }, GpuBackend.OpenCL, new[] { "a.dng", "b.jpg" })]
    [InlineData(new[] { "a.dng", "b.jpg", "--gpu", "off", "--gpu", "cuda" }, GpuBackend.Cuda, new[] { "a.dng", "b.jpg" })]
    [InlineData(new[] { "a.dng", "b.jpg", "--gpu", "off", "--gpu", "auto" }, GpuBackend.Auto, new[] { "a.dng", "b.jpg" })]
    public void Extracts_mode_and_removes_it(string[] args, GpuBackend expected, string[] rest)
    {
        Assert.True(GpuOption.TryExtract(ref args, out var backend, out var error));
        Assert.Null(error);
        Assert.Equal(expected, backend);
        Assert.Equal(rest, args);
    }

    [Fact]
    public void Off_gives_null_backend()
    {
        string[] args = ["a.dng", "b.jpg", "--gpu", "off"];
        Assert.True(GpuOption.TryExtract(ref args, out var backend, out _));
        Assert.Null(backend);
    }

    [Theory]
    [InlineData(new[] { "a.dng", "--gpu" }, "requires a value")]
    [InlineData(new[] { "a.dng", "--gpu", "fast" }, "unknown --gpu mode 'fast'")]
    [InlineData(new[] { "a.dng", "--gpu", "cpu" }, "unknown --gpu mode 'cpu'")]
    public void Rejects_bad_usage(string[] args, string messagePart)
    {
        Assert.False(GpuOption.TryExtract(ref args, out _, out var error));
        Assert.Contains(messagePart, error);
    }
}
