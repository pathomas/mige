using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using ILGPU.Runtime.OpenCL;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Gpu;
using Mige.DevelopFit;

namespace Mige.Tests.DevelopFit;

/// <summary>Which cases DevelopFit says the CPU rendered in place of the GPU, with a fake device.</summary>
public sealed class CaseRendererTests
{
    private readonly StringWriter _error = new();

    /// <summary>A device that fails with <paramref name="failure"/> on images wider than <paramref name="fits"/>.</summary>
    private sealed class Device(int fits, Func<Exception> failure) : IRenderBackend
    {
        public int Renders;
        public string Name => "Fake";
        public bool CanRender(PreparedNegative n, RenderSettings s) => true;

        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s)
        {
            Renders++;
            return n.Stage3.Bounds.W <= fits ? new byte[n.Stage3.Bounds.W * n.Stage3.Bounds.H * 3] : throw failure();
        }

        // DevelopFit renders at 8 bits.
        public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s) => throw new InvalidOperationException("rendered at 16 bits");

        public SimpleImage RenderLinear(PreparedNegative n, RenderSettings s)
        {
            Renders++;
            return n.Stage3.Bounds.W <= fits ? new SimpleImage(n.Stage3.Bounds, 3, PixelType.Float32) : throw failure();
        }

        public GpuDngRenderBackend Backend() => new(() => new GpuSession(this, "Fake: device", "Fake device", () => { }), null);
    }

    private static CLException OutOfMemory() => new(CLError.CL_MEM_OBJECT_ALLOCATION_FAILURE);

    private static PreparedNegative Negative(int width, DngCameraProfile? profile = null) => new()
    {
        Stage3 = new SimpleImage(new DngRect(0, 0, 8, width), 3, PixelType.Float32),
        Shared = new DngShared(),
        UncroppedBounds = new DngRect(0, 0, 8, width),
        Profile = profile,
    };

    private static void Render(CaseRenderer renderer, string name, PreparedNegative negative) =>
        renderer.Render(new ReferenceCase(name, name + ".dng", null, "none", null), negative, DevelopSettings.Empty, DngDecodeOptions.Default);

    // The names of the cases reported, a line each.
    private string[] Reported() =>
        [.. _error.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l[..l.IndexOf(": ", StringComparison.Ordinal)])];

    [Fact]
    public void Every_case_skipped_after_out_of_memory_is_reported()
    {
        var device = new Device(fits: 10, OutOfMemory);
        using var gpu = device.Backend();
        var renderer = new CaseRenderer(gpu, _error);

        Render(renderer, "failed", Negative(20));
        Render(renderer, "skipped", Negative(20));
        Render(renderer, "larger", Negative(30));
        Render(renderer, "larger", Negative(30)); // a sweep renders a case many times
        Render(renderer, "small", Negative(10));

        Assert.Equal(["failed", "skipped", "larger"], Reported());
        Assert.Equal(2, device.Renders); // "failed" and "small"
    }

    [Fact]
    public void A_failure_is_reported_with_its_reason()
    {
        using var gpu = new Device(fits: 0, () => new InvalidOperationException("driver fault")).Backend();
        Render(new CaseRenderer(gpu, _error), "a", Negative(8));

        Assert.Equal(["a"], Reported());
        Assert.Contains("driver fault", _error.ToString());
    }

    [Fact]
    public void An_hdr_case_is_reported_only_when_the_gpu_did_not_render_it()
    {
        var device = new Device(fits: 10, OutOfMemory);
        using var gpu = device.Backend();
        var renderer = new CaseRenderer(gpu, _error);
        var hdr = new DngCameraProfile { DynamicRange = ProfileDynamicRange.HighDynamicRange };
        Render(renderer, "failed", Negative(20));
        Render(renderer, "hdr skipped", Negative(20, hdr));
        Render(renderer, "hdr small", Negative(10, hdr));

        Assert.Equal(["failed", "hdr skipped"], Reported());
        Assert.Equal(2, device.Renders); // "failed" and "hdr small"
    }

    [Fact]
    public void Without_a_gpu_nothing_is_reported()
    {
        Render(new CaseRenderer(null, _error), "a", Negative(8));
        Assert.Empty(Reported());
    }
}
