using System.Collections.Concurrent;
using System.Reflection;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Gpu;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;
using ILGPU.Runtime.OpenCL;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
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

    /// <summary>A device: counts how often it is opened, and renders through <paramref name="render"/>.</summary>
    private sealed class FakeDevice(Func<PreparedNegative, byte[]> render) : IRenderBackend
    {
        public int Opened;
        public readonly ConcurrentQueue<uint> Widths = new();
        public string Name => "Fake";
        public bool CanRender(PreparedNegative n, RenderSettings s) => true;

        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s)
        {
            Widths.Enqueue(n.Stage3.Bounds.W);
            return render(n);
        }

        public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s) => [.. RenderRgb8(n, s).Select(v => (ushort)(v + 1000))];

        public SimpleImage RenderLinear(PreparedNegative n, RenderSettings s)
        {
            RenderRgb8(n, s);
            return n.Stage3;
        }

        public GpuSession? Open()
        {
            Opened++;
            return new GpuSession(this, "Fake: device", "Fake device", () => { });
        }
    }

    private static FakeDevice DeviceThatFits(int width) => new(n => n.Stage3.Bounds.W <= width ? [1] : throw OutOfMemory());

    private static Array Render(IRenderBackend gpu, PreparedNegative n, int bitDepth) =>
        bitDepth == 16 ? gpu.RenderRgb16(n, Settings) : gpu.RenderRgb8(n, Settings);

    [Fact]
    public void Only_a_device_memory_error_counts_as_out_of_memory()
    {
        Assert.True(DeviceMemoryLimit.IsOutOfDeviceMemory(OutOfMemory()));
        Assert.True(DeviceMemoryLimit.IsOutOfDeviceMemory(new CLException(CLError.CL_MEM_OBJECT_ALLOCATION_FAILURE)));
        Assert.True(DeviceMemoryLimit.IsOutOfDeviceMemory(new CLException(CLError.CL_INVALID_BUFFER_SIZE)));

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

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void After_out_of_memory_only_smaller_renders_use_the_device(int bitDepth)
    {
        var device = DeviceThatFits(99);
        var notes = new List<string>();
        using var gpu = new GpuDngRenderBackend(device.Open, notes.Add);

        Assert.True(gpu.CanRender(Negative(100), Settings));
        Assert.Throws<CudaException>(() => Render(gpu, Negative(100), bitDepth));

        Assert.False(gpu.CanRender(Negative(100), Settings));
        Assert.False(gpu.CanRender(Negative(300), Settings));
        Assert.True(gpu.CanRender(Negative(99), Settings));
        Assert.Equal<Array>(bitDepth == 16 ? new ushort[] { 1001 } : new byte[] { 1 }, Render(gpu, Negative(99), bitDepth));
        Assert.Equal([100u, 99u], device.Widths);
        Assert.Equal(1, device.Opened); // the device stays open
    }

    [Fact]
    public void Skipping_is_explained_once_for_each_limit()
    {
        var device = DeviceThatFits(40);
        var notes = new List<string>();
        using var gpu = new GpuDngRenderBackend(device.Open, notes.Add);
        List<string> Skips() => notes.FindAll(n => n.Contains("had no room"));

        Assert.Throws<CudaException>(() => gpu.RenderRgb8(Negative(100), Settings));
        Assert.Empty(Skips()); // the failed file has its own note
        for (int i = 0; i < 5; i++) Assert.False(gpu.CanRender(Negative(100 + i), Settings));
        Assert.Single(Skips());

        Assert.Throws<CudaException>(() => gpu.RenderRgb8(Negative(50), Settings));
        for (int i = 0; i < 5; i++) Assert.False(gpu.CanRender(Negative(60), Settings));
        Assert.Equal(2, Skips().Count);
    }

    [Fact]
    public void A_linear_render_shares_the_limit()
    {
        var device = DeviceThatFits(99);
        using var gpu = new GpuDngRenderBackend(device.Open, null);

        Assert.Throws<CudaException>(() => gpu.RenderLinear(Negative(100), Settings));

        Assert.False(gpu.CanRender(Negative(100), Settings));
        Assert.Throws<NotSupportedException>(() => gpu.RenderLinear(Negative(100), Settings));
        var smaller = Negative(99);
        Assert.Same(smaller.Stage3, gpu.RenderLinear(smaller, Settings));
        Assert.Equal([100u, 99u], device.Widths);
    }

    /// <summary>Stands for a device buffer: only its finalizer frees it.</summary>
    private sealed class Buffer(Action freed)
    {
        ~Buffer() => freed();
    }

    [Fact]
    public void Buffer_left_behind_by_the_failure_is_freed_before_the_failure_is_reported()
    {
        int freed = 0;
        var device = new FakeDevice(_ =>
        {
            var buffer = new Buffer(() => Interlocked.Increment(ref freed));
            try { throw OutOfMemory(); }
            finally { GC.KeepAlive(buffer); }
        });
        using var gpu = new GpuDngRenderBackend(device.Open, null);
        Assert.Throws<CudaException>(() => gpu.RenderRgb8(Negative(100), Settings));
        Assert.Equal(1, freed);
    }

    [Fact]
    public void Device_that_cannot_be_opened_leaves_the_cpu()
    {
        var notes = new List<string>();
        using var gpu = new GpuDngRenderBackend(() => throw new InvalidOperationException("broken driver"), notes.Add);

        Assert.False(gpu.IsAvailable);
        Assert.False(gpu.CanRender(Negative(10), Settings));
        Assert.Contains("broken driver", Assert.Single(notes));
    }

    [Fact]
    public void Other_failures_do_not_change_what_the_device_is_tried_for()
    {
        var device = new FakeDevice(_ => throw Cuda(CudaError.CUDA_ERROR_INVALID_VALUE));
        var notes = new List<string>();
        using var gpu = new GpuDngRenderBackend(device.Open, notes.Add);
        Assert.Throws<CudaException>(() => gpu.RenderRgb8(Negative(100), Settings));
        Assert.True(gpu.CanRender(Negative(100), Settings));
        Assert.Single(notes);
    }

    [Theory] // the limit holds for both depths: the device does the same render
    [InlineData(8, 8)]
    [InlineData(16, 16)]
    [InlineData(8, 16)]
    [InlineData(16, 8)]
    public void Render_accepted_before_the_failure_does_not_try_the_device_again(int failed, int next)
    {
        // Two workers ask CanRender before either renders.
        var device = DeviceThatFits(99);
        using var gpu = new GpuDngRenderBackend(device.Open, null);
        Assert.True(gpu.CanRender(Negative(100), Settings));
        Assert.True(gpu.CanRender(Negative(200), Settings));
        Assert.Throws<CudaException>(() => Render(gpu, Negative(100), failed));
        var ex = Assert.Throws<NotSupportedException>(() => Render(gpu, Negative(200), next));
        Assert.Contains("had no room", ex.Message);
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
        Assert.Single(notes, n => n.Contains("had no room"));
    }

    /// <summary>Accepts every render, then refuses it as <see cref="IRenderBackend.RenderRgb8"/> documents for a declined one.</summary>
    private sealed class Refusing : IRenderBackend
    {
        public string Name => "Fake";
        public bool CanRender(PreparedNegative n, RenderSettings s) => true;
        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s) => throw new NotSupportedException("too large");
        public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s) => throw new NotSupportedException("too large");
        public SimpleImage RenderLinear(PreparedNegative n, RenderSettings s) => throw new NotSupportedException("too large");
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void Render_that_was_not_tried_is_noted_as_skipped(int bitDepth)
    {
        var notes = new List<string>();
        DngDevelop.Render(Negative(10), DevelopSettings.Empty, DngDecodeOptions.Default, new Refusing(), notes.Add, bitDepth);
        Assert.Equal("Fake render skipped, using the CPU: too large", Assert.Single(notes));
        Assert.Contains(DngDevelop.GpuFallbackMarker, notes[0]);
    }

    [GoldenTheory]
    [InlineData(8)]
    [InlineData(16)]
    public void Files_convert_on_the_cpu_after_out_of_memory(int bitDepth)
    {
        var device = new FakeDevice(_ => throw OutOfMemory());
        var notes = new List<string>();
        using var gpu = new GpuDngRenderBackend(device.Open, notes.Add);
        var decoder = new DngImageDecoder(gpu, notes.Add);
        var cpu = SampleDecoder.Decode(new DngImageDecoder(), Sample, bitDepth);
        for (int i = 0; i < 3; i++)
        {
            var image = SampleDecoder.Decode(decoder, Sample, bitDepth);
            if (bitDepth == 16) Assert.Equal(cpu.Pixels16, image.Pixels16);
            else Assert.Equal(cpu.Pixels, image.Pixels);
        }

        Assert.Single(device.Widths);
        Assert.Single(notes, n => n.Contains(DngDevelop.GpuFallbackMarker) && n.Contains("GPU (Fake: device)"));
        Assert.Single(notes, n => n.StartsWith("GPU: ") && n.Contains("had no room"));
    }

    /// <summary>A real device whose render fails after an upload, as when the copy to a new buffer fails.</summary>
    private sealed class FailingUpload(GpuDevice device, IRenderBackend real, Func<bool> fail) : IRenderBackend
    {
        public WeakReference? Left;
        public string Name => real.Name;
        public bool CanRender(PreparedNegative n, RenderSettings s) => real.CanRender(n, s);

        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s)
        {
            if (!fail()) return real.RenderRgb8(n, s);
            var buffer = device.Accelerator.Allocate1D<float>(1 << 20);
            // Tracked past its finalizer, which is what frees the memory.
            Left = new WeakReference(((IArrayView)buffer).Buffer, trackResurrection: true);
            throw OutOfMemory();
        }

        public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s) => real.RenderRgb16(n, s);

        public SimpleImage RenderLinear(PreparedNegative n, RenderSettings s) => real.RenderLinear(n, s);
    }

    [GpuFact]
    public void Real_device_stays_usable_and_frees_the_buffer_left_behind()
    {
        using var file = File.OpenRead(GoldenData.SamplePath(Sample));
        var n = DngDevelop.Prepare(file);
        var larger = Negative((int)n.Stage3.Bounds.W + 1, (int)n.Stage3.Bounds.H);
        byte[] cpu = DngRenderer.RenderRgb8(n, Settings);
        bool fail = true;
        int opened = 0;
        FailingUpload? backend = null;
        using var gpu = new GpuDngRenderBackend(() =>
        {
            opened++;
            var device = GpuDevice.Create();
            backend = new FailingUpload(device, new GpuRenderBackend(new GpuRenderPipeline(device)), () => fail);
            return new GpuSession(backend, device.Name, device.Name, device.Dispose);
        }, null);

        Assert.Throws<CudaException>(() => gpu.RenderRgb8(larger, Settings));
        var left = Assert.IsType<WeakReference>(backend!.Left);
        Assert.True(left.Target is null or MemoryBuffer { IsDisposed: true }, "the buffer is still allocated");

        fail = false;
        byte[] actual = gpu.RenderRgb8(n, Settings);
        Assert.Equal(cpu.Length, actual.Length);
        int max = 0;
        for (int i = 0; i < cpu.Length; i++) max = Math.Max(max, Math.Abs(cpu[i] - actual[i]));
        Assert.True(max <= 2, $"GPU vs CPU max {max}");
        Assert.Equal(1, opened);
    }
}
