using System.Collections.Concurrent;
using System.Reflection;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Gpu;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using ILGPU.Runtime.Cuda;
using ILGPU.Runtime.OpenCL;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Gpu;
using Mige.Tests.Support;

namespace Mige.Tests.Dng;

/// <summary>
/// What <see cref="GpuDngRenderBackend"/> does after the device ran out of memory. The failures are
/// thrown by a fake: no test fills a real device.
/// </summary>
public class GpuOutOfMemoryTests
{
    private const string Sample = "04_PGTM2_per_profile";
    private static readonly RenderSettings Settings = new();

    /// <summary>
    /// ILGPU's exception for a CUDA error. Its public constructor asks the CUDA driver for the message, which
    /// needs a driver, so the error name (a string property without a setter) is put in by reflection.
    /// </summary>
    private static CudaException Cuda(CudaError error)
    {
        var ex = new CudaException("driver message");
        typeof(CudaException).GetField("<Error>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(ex, error.ToString());
        Assert.Equal(error.ToString(), ex.Error);
        return ex;
    }

    private static CudaException OutOfMemory() => Cuda(CudaError.CUDA_ERROR_OUT_OF_MEMORY);

    private static PreparedNegative Negative(int width, int height = 10) => new()
    {
        Stage3 = new SimpleImage(new DngRect(0, 0, height, width), 3, PixelType.Float32),
        Shared = new DngShared(),
        UncroppedBounds = new DngRect(0, 0, height, width),
    };

    /// <summary>A device: counts how often it is opened and closed, and renders through <paramref name="render"/>.</summary>
    private sealed class FakeDevice(Func<PreparedNegative, byte[]> render) : IRenderBackend
    {
        public int Opened, Closed;
        public readonly ConcurrentQueue<uint> Widths = new();
        public string Name => "Fake";
        public bool CanRender(PreparedNegative n, RenderSettings s) => true;

        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s)
        {
            Widths.Enqueue(n.Stage3.Bounds.W);
            return render(n);
        }

        public GpuSession? Open()
        {
            Opened++;
            return new GpuSession(this, "Fake: device", "Fake device", () => Closed++);
        }
    }

    private static FakeDevice DeviceThatFits(int width) => new(n => n.Stage3.Bounds.W <= width ? [1] : throw OutOfMemory());

    [Fact]
    public void Only_a_device_memory_error_counts_as_out_of_memory()
    {
        Assert.True(DeviceMemoryLimit.IsOutOfDeviceMemory(OutOfMemory()));
        Assert.True(DeviceMemoryLimit.IsOutOfDeviceMemory(new CLException(CLError.CL_MEM_OBJECT_ALLOCATION_FAILURE)));

        Assert.False(DeviceMemoryLimit.IsOutOfDeviceMemory(Cuda(CudaError.CUDA_ERROR_INVALID_VALUE)));
        Assert.False(DeviceMemoryLimit.IsOutOfDeviceMemory(new CLException(CLError.CL_OUT_OF_RESOURCES)));
        Assert.False(DeviceMemoryLimit.IsOutOfDeviceMemory(new CLException(CLError.CL_OUT_OF_HOST_MEMORY)));
        Assert.False(DeviceMemoryLimit.IsOutOfDeviceMemory(new OutOfMemoryException()));
        Assert.False(DeviceMemoryLimit.IsOutOfDeviceMemory(new InvalidOperationException("out of memory")));
    }

    [Fact]
    public void Limit_keeps_the_smallest_failure()
    {
        var limit = new DeviceMemoryLimit();
        Assert.False(limit.Excludes(long.MaxValue));
        limit.RecordFailure(100);
        limit.RecordFailure(200);
        Assert.True(limit.Excludes(100));
        Assert.False(limit.Excludes(99));
        limit.RecordFailure(50);
        Assert.True(limit.Excludes(50));
        Assert.False(limit.Excludes(49));
    }

    [Fact]
    public void Required_bytes_are_the_source_the_result_and_the_masks()
    {
        const long image = 20 * 10 * 6 * 4;
        Assert.Equal(image, DeviceMemoryLimit.RequiredBytes(Negative(20), Settings));

        static RgbTable Table(string name) => new(name, 2, default, default, default, default, new ushort[24], []);
        static SemanticMask Mask(string name, int width) => new() { Name = name, Image = new SimpleImage(new DngRect(0, 0, 12, width), 1, PixelType.UInt8) };
        var profile = new DngCameraProfile
        {
            RgbTables = MaskedRgbTables.Create(RgbTableComposite.Sequential, [Table("sky"), Table("skin"), Table("small"), Table("")]),
        };
        // Only "sky" has a mask on the uncropped 30 x 12 frame; the background table has none.
        PreparedNegative Masked(DngCameraProfile? p) => new()
        {
            Stage3 = Negative(20).Stage3,
            Shared = new DngShared(),
            UncroppedBounds = new DngRect(0, 0, 12, 30),
            SemanticMasks = [Mask("sky", 30), Mask("small", 15), Mask("unused", 30)],
            Profile = p,
        };
        const long mask = 30 * 12 * 4;
        Assert.Equal(image + mask, DeviceMemoryLimit.RequiredBytes(Masked(profile), Settings));
        Assert.Equal(image, DeviceMemoryLimit.RequiredBytes(Masked(null), Settings));
        Assert.Equal(image + mask, DeviceMemoryLimit.RequiredBytes(Masked(null), Settings with { ProfileOverride = profile }));
    }

    [Fact]
    public void After_out_of_memory_only_smaller_renders_use_the_device()
    {
        var device = DeviceThatFits(99);
        var notes = new List<string>();
        using var gpu = new GpuDngRenderBackend(device.Open, notes.Add);

        Assert.True(gpu.CanRender(Negative(100), Settings));
        Assert.Throws<CudaException>(() => gpu.RenderRgb8(Negative(100), Settings));

        Assert.False(gpu.CanRender(Negative(100), Settings));
        Assert.False(gpu.CanRender(Negative(300), Settings));
        Assert.True(gpu.CanRender(Negative(99), Settings));
        Assert.Equal([1], gpu.RenderRgb8(Negative(99), Settings));
        Assert.Equal([100u, 99u], device.Widths);
    }

    [Fact]
    public void Skipping_is_explained_once_for_each_limit()
    {
        var device = DeviceThatFits(40);
        var notes = new List<string>();
        using var gpu = new GpuDngRenderBackend(device.Open, notes.Add);
        List<string> Skips() => notes.FindAll(n => n.Contains("ran out of memory"));

        Assert.Throws<CudaException>(() => gpu.RenderRgb8(Negative(100), Settings));
        Assert.Empty(Skips()); // the failed file has its own note
        for (int i = 0; i < 5; i++) Assert.False(gpu.CanRender(Negative(100 + i), Settings));
        Assert.Single(Skips());

        Assert.Throws<CudaException>(() => gpu.RenderRgb8(Negative(50), Settings));
        for (int i = 0; i < 5; i++) Assert.False(gpu.CanRender(Negative(60), Settings));
        Assert.Equal(2, Skips().Count);
        Assert.Single(notes, n => n.Contains("rendering on")); // reopening the device is not announced again
    }

    [Fact]
    public void Device_is_reopened_after_out_of_memory_when_it_is_next_needed()
    {
        var device = DeviceThatFits(99);
        using (var gpu = new GpuDngRenderBackend(device.Open, null))
        {
            Assert.Throws<CudaException>(() => gpu.RenderRgb8(Negative(100), Settings));
            Assert.Equal((1, 1), (device.Opened, device.Closed));
            Assert.Equal("GPU (Fake: device)", gpu.Name); // the failure note names the device

            Assert.False(gpu.CanRender(Negative(100), Settings));
            Assert.Equal(1, device.Opened); // a skipped file does not need it

            gpu.RenderRgb8(Negative(10), Settings);
            Assert.Equal((2, 1), (device.Opened, device.Closed));
        }

        Assert.Equal((2, 2), (device.Opened, device.Closed));
    }

    [Fact]
    public void Failing_to_close_or_reopen_the_device_leaves_the_cpu()
    {
        var notes = new List<string>();
        int opened = 0;
        var fake = new FakeDevice(_ => throw OutOfMemory());
        using var gpu = new GpuDngRenderBackend(
            () => opened++ == 0 ? new GpuSession(fake, "x", "x", () => throw new InvalidOperationException("close failed")) : throw new InvalidOperationException("open failed"),
            notes.Add);

        Assert.Throws<CudaException>(() => gpu.RenderRgb8(Negative(100), Settings));
        Assert.False(gpu.CanRender(Negative(10), Settings));
        Assert.False(gpu.CanRender(Negative(10), Settings));
        Assert.Equal(2, opened);
        Assert.Single(notes, n => n.Contains("close failed"));
        Assert.Single(notes, n => n.Contains("open failed"));
    }

    [Fact]
    public void Other_failures_do_not_change_what_the_device_is_tried_for()
    {
        var device = new FakeDevice(_ => throw Cuda(CudaError.CUDA_ERROR_INVALID_VALUE));
        var notes = new List<string>();
        using var gpu = new GpuDngRenderBackend(device.Open, notes.Add);
        Assert.Throws<CudaException>(() => gpu.RenderRgb8(Negative(100), Settings));
        Assert.True(gpu.CanRender(Negative(100), Settings));
        Assert.Equal((1, 0), (device.Opened, device.Closed));
        Assert.Single(notes);
    }

    [Fact]
    public void Render_accepted_before_the_failure_does_not_try_the_device_again()
    {
        // Two workers ask CanRender before either renders.
        var device = DeviceThatFits(99);
        using var gpu = new GpuDngRenderBackend(device.Open, null);
        Assert.True(gpu.CanRender(Negative(100), Settings));
        Assert.True(gpu.CanRender(Negative(200), Settings));
        Assert.Throws<CudaException>(() => gpu.RenderRgb8(Negative(100), Settings));
        var ex = Assert.Throws<NotSupportedException>(() => gpu.RenderRgb8(Negative(200), Settings));
        Assert.Contains("ran out of memory", ex.Message);
        Assert.Equal([100u], device.Widths);
    }

    [Fact]
    public void Workers_share_one_limit()
    {
        var device = DeviceThatFits(99);
        var notes = new ConcurrentQueue<string>();
        using var gpu = new GpuDngRenderBackend(device.Open, notes.Enqueue);
        Parallel.For(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 16 }, i =>
        {
            var n = Negative(i % 2 == 0 ? 100 : 50, height: 2);
            if (!gpu.CanRender(n, Settings)) { Assert.Equal(100u, n.Stage3.Bounds.W); return; }
            var ex = Record.Exception(() => gpu.RenderRgb8(n, Settings));
            if (n.Stage3.Bounds.W == 50) Assert.Null(ex);
            else Assert.True(ex is CudaException or NotSupportedException, ex?.ToString());
        });
        Assert.Equal(1, device.Widths.Count(w => w == 100));
        Assert.Equal(200, device.Widths.Count(w => w == 50));
        Assert.Single(notes, n => n.Contains("ran out of memory"));
    }

    [GoldenFact]
    public void Files_convert_on_the_cpu_after_out_of_memory()
    {
        var device = new FakeDevice(_ => throw OutOfMemory());
        var notes = new List<string>();
        using var gpu = new GpuDngRenderBackend(device.Open, notes.Add);
        var decoder = new DngImageDecoder(gpu, notes.Add);
        var cpu = SampleDecoder.Decode(new DngImageDecoder(), Sample);
        for (int i = 0; i < 3; i++) Assert.Equal(cpu.Pixels, SampleDecoder.Decode(decoder, Sample).Pixels);
        Assert.Single(device.Widths);
        Assert.Single(notes, n => n.Contains(DngDevelop.GpuFallbackMarker) && n.Contains("GPU (Fake: device)"));
        Assert.Single(notes, n => n.StartsWith("GPU: ") && n.Contains("ran out of memory"));
    }

    /// <summary>Passes renders on to the real device, except that one runs out of memory.</summary>
    private sealed class FailingOnce(IRenderBackend real, Func<bool> fail) : IRenderBackend
    {
        public string Name => real.Name;
        public bool CanRender(PreparedNegative n, RenderSettings s) => real.CanRender(n, s);
        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s) => fail() ? throw OutOfMemory() : real.RenderRgb8(n, s);
    }

    [GpuFact]
    public void Real_device_renders_correctly_after_it_was_reopened()
    {
        using var file = File.OpenRead(GoldenData.SamplePath(Sample));
        var n = DngDevelop.Prepare(file);
        var larger = Negative((int)n.Stage3.Bounds.W + 1, (int)n.Stage3.Bounds.H);
        byte[] cpu = DngRenderer.RenderRgb8(n, Settings);
        bool fail = false;
        int opened = 0;
        using var gpu = new GpuDngRenderBackend(() =>
        {
            opened++;
            var real = GpuSession.OpenHardware(GpuBackend.Auto)!;
            return new GpuSession(new FailingOnce(real.Backend, () => fail), real.DeviceName, real.Description, real.Dispose);
        }, null);

        void RenderAndCompare()
        {
            byte[] actual = gpu.RenderRgb8(n, Settings);
            Assert.Equal(cpu.Length, actual.Length);
            int max = 0;
            for (int i = 0; i < cpu.Length; i++) max = Math.Max(max, Math.Abs(cpu[i] - actual[i]));
            Assert.True(max <= 2, $"GPU vs CPU max {max}");
        }

        // ILGPU binds a device to each thread that uses it: this thread has the closed device bound
        // when it renders again, and the device is closed on another thread.
        RenderAndCompare();
        fail = true;
        Exception? failure = null;
        var other = new Thread(() => failure = Record.Exception(() => gpu.RenderRgb8(larger, Settings)));
        other.Start();
        other.Join();
        Assert.IsType<CudaException>(failure);
        fail = false;
        RenderAndCompare();
        Assert.Equal(2, opened);
    }
}
