using DngSharp.Dng.Sdk.Gpu;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Render;

namespace Mige.Codecs.Dng.Gpu;

/// <summary>
/// Thread-safe wrapper around dngSharp's GPU render backend for
/// <see cref="DngImageDecoder"/>. The device is opened on first use, so a run
/// that converts no DNGs never pays for ILGPU start-up or kernel compilation.
///
/// <para>One device and one <see cref="GpuRenderPipeline"/> are shared by all
/// callers. A pipeline is not thread-safe, so renders are serialized; in batch
/// mode the other workers keep decoding (<see cref="DngRenderer.Prepare"/> runs
/// on the CPU) and encoding while one file renders on the device.</para>
///
/// <para>Only hardware devices (CUDA or OpenCL) are used. ILGPU's CPU
/// accelerator is slower than dngSharp's own CPU renderer, so when no hardware
/// device is present <see cref="CanRender"/> returns false and the decoder
/// renders on the CPU.</para>
///
/// <para>When a render runs out of device memory, renders that need at least as much
/// (<see cref="DeviceMemoryLimit.RequiredBytes"/>) are declined for the rest of this backend's
/// lifetime, so a batch does not repeat the failure; smaller ones still use the device.</para>
/// </summary>
public sealed class GpuDngRenderBackend : IRenderBackend, IDisposable
{
    private readonly GpuBackend _requested;
    private readonly Func<GpuSession?> _open;
    private readonly Action<string>? _diagnostics;
    private readonly object _gate = new();
    private readonly DeviceMemoryLimit _memoryLimit = new();
    private GpuSession? _session;
    private bool _initialized;
    private bool _skipExplained;
    private bool _disposed;

    /// <param name="backend">
    /// <see cref="GpuBackend.Auto"/> picks CUDA, then OpenCL. <see cref="GpuBackend.Cpu"/>
    /// is rejected: it is never faster than the CPU renderer.
    /// </param>
    /// <param name="diagnostics">
    /// Receives one line naming the device, or why none could be opened, and one line at the first render
    /// skipped after an out-of-memory failure (again only when a smaller render fails and lowers the limit).
    /// </param>
    public GpuDngRenderBackend(GpuBackend backend = GpuBackend.Auto, Action<string>? diagnostics = null)
        : this(() => GpuSession.OpenHardware(backend), diagnostics, backend)
    {
        if (backend == GpuBackend.Cpu)
            throw new ArgumentException("The ILGPU CPU accelerator is not supported; use the CPU renderer.", nameof(backend));
    }

    /// <summary>For tests: <paramref name="open"/> opens the device, or gives null when there is none.</summary>
    internal GpuDngRenderBackend(Func<GpuSession?> open, Action<string>? diagnostics, GpuBackend requested = GpuBackend.Auto)
    {
        _open = open;
        _requested = requested;
        _diagnostics = diagnostics;
    }

    public string Name { get; private set; } = "GPU";

    /// <summary>True once a hardware device has been opened.</summary>
    public bool IsAvailable
    {
        get
        {
            lock (_gate)
            {
                EnsureInitialized();
                return _session is not null;
            }
        }
    }

    /// <summary>True when <see cref="CanRender"/> declines this render because one that needed no more device memory ran out of it.</summary>
    internal bool IsOverMemoryLimit(PreparedNegative n, RenderSettings s)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _memoryLimit.Excludes(DeviceMemoryLimit.RequiredBytes(n, s));
        }
    }

    public bool CanRender(PreparedNegative n, RenderSettings s)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_memoryLimit.Excludes(DeviceMemoryLimit.RequiredBytes(n, s)))
            {
                // Not a line per file: the limit holds for the rest of the batch.
                if (!_skipExplained) _diagnostics?.Invoke($"GPU: {MemoryLimitReason()}");
                _skipExplained = true;
                return false;
            }

            EnsureInitialized();
            return _session is { } session && session.Backend.CanRender(n, s);
        }
    }

    public byte[] RenderRgb8(PreparedNegative n, RenderSettings s) =>
        Render(n, s, static (backend, n, s) => backend.RenderRgb8(n, s));

    public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s) =>
        Render(n, s, static (backend, n, s) => backend.RenderRgb16(n, s));

    public SimpleImage RenderLinear(PreparedNegative n, RenderSettings s) =>
        Render(n, s, static (backend, n, s) => backend.RenderLinear(n, s));

    // The device does the same float render for all three (dngSharp quantises it on the CPU), so they share one memory limit.
    private T Render<T>(PreparedNegative n, RenderSettings s, Func<IRenderBackend, PreparedNegative, RenderSettings, T> render)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Another worker's render may have failed since this one asked CanRender. The caller notes a
            // NotSupportedException as a skipped render, not a failed one.
            long bytes = DeviceMemoryLimit.RequiredBytes(n, s);
            if (_memoryLimit.Excludes(bytes)) throw new NotSupportedException(MemoryLimitReason());

            EnsureInitialized();
            if (_session is null) throw new NotSupportedException("No GPU device is available.");
            try
            {
                return render(_session.Backend, n, s);
            }
            catch (Exception ex) when (DeviceMemoryLimit.IsOutOfDeviceMemory(ex))
            {
                _memoryLimit.RecordFailure(bytes);
                _skipExplained = false;
                FreeAbandonedBuffers();
                throw;
            }
        }
    }

    private string MemoryLimitReason() =>
        $"the device had no room for a render of about {_memoryLimit.SmallestFailure / (1024 * 1024)} MiB; renders of that size or larger use the CPU from now on";

    /// <summary>
    /// Frees device buffers the failed render left behind. dngSharp's <c>GpuRenderPipeline.Upload</c> does not
    /// dispose its full-size buffer when the copy into it fails, which is where a driver that allocates on first
    /// use runs out of memory; only the finalizer of ILGPU's buffer frees it then. The device itself stays usable.
    /// <para>Called from the catch block, where the frames that held the buffer are unwound and neither the
    /// exception nor ILGPU (which keeps weak references) refers to it, in Release and Debug builds alike. Called
    /// under the lock, so that no other render meets a full device: the finalizers waited for free the buffers
    /// under ILGPU's own locks, which this thread does not hold, and none of Mige's types has a finalizer, so
    /// none can need this lock.</para>
    /// </summary>
    private static void FreeAbandonedBuffers()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    private void EnsureInitialized()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialized) return;
        _initialized = true;

        try
        {
            _session = _open();
            if (_session is null)
            {
                _diagnostics?.Invoke("GPU: no CUDA or OpenCL device found, rendering on the CPU");
                return;
            }

            Name = $"GPU ({_session.DeviceName})";
            _diagnostics?.Invoke($"GPU: rendering on {_session.Description}");
        }
        catch (Exception ex)
        {
            // A missing or broken driver must not fail the conversion: the
            // decoder falls back to the CPU when CanRender is false.
            _session?.Dispose();
            _session = null;
            _diagnostics?.Invoke($"GPU: could not open the {_requested} device, rendering on the CPU: {ex.Message}");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _session?.Dispose();
            _session = null;
        }
    }
}
