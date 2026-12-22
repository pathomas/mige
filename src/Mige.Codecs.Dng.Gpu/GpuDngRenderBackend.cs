using DngSharp.Dng.Sdk.Gpu;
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
/// </summary>
public sealed class GpuDngRenderBackend : IRenderBackend, IDisposable
{
    private readonly GpuBackend _requested;
    private readonly Action<string>? _diagnostics;
    private readonly object _gate = new();
    private GpuDevice? _device;
    private GpuRenderPipeline? _pipeline;
    private GpuRenderBackend? _backend;
    private bool _initialized;
    private bool _disposed;

    /// <param name="backend">
    /// <see cref="GpuBackend.Auto"/> picks CUDA, then OpenCL. <see cref="GpuBackend.Cpu"/>
    /// is rejected: it is never faster than the CPU renderer.
    /// </param>
    /// <param name="diagnostics">Receives one line naming the device, or why none could be opened.</param>
    public GpuDngRenderBackend(GpuBackend backend = GpuBackend.Auto, Action<string>? diagnostics = null)
    {
        if (backend == GpuBackend.Cpu)
            throw new ArgumentException("The ILGPU CPU accelerator is not supported; use the CPU renderer.", nameof(backend));
        _requested = backend;
        _diagnostics = diagnostics;
    }

    public string Name => _device is { } d ? $"GPU ({d.Backend}: {d.Name})" : "GPU";

    /// <summary>True once a hardware device has been opened.</summary>
    public bool IsAvailable
    {
        get
        {
            lock (_gate)
            {
                EnsureInitialized();
                return _backend is not null;
            }
        }
    }

    public bool CanRender(PreparedNegative n, RenderSettings s)
    {
        lock (_gate)
        {
            EnsureInitialized();
            return _backend is { } b && b.CanRender(n, s);
        }
    }

    public byte[] RenderRgb8(PreparedNegative n, RenderSettings s)
    {
        lock (_gate)
        {
            EnsureInitialized();
            if (_backend is null) throw new NotSupportedException("No GPU device is available.");
            return _backend.RenderRgb8(n, s);
        }
    }

    private void EnsureInitialized()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialized) return;
        _initialized = true;

        try
        {
            if (_requested == GpuBackend.Auto && !GpuDevice.HasHardwareDevice())
            {
                _diagnostics?.Invoke("GPU: no CUDA or OpenCL device found, rendering on the CPU");
                return;
            }

            _device = GpuDevice.Create(_requested);
            _pipeline = new GpuRenderPipeline(_device);
            _backend = new GpuRenderBackend(_pipeline);
            _diagnostics?.Invoke($"GPU: rendering on {_device.Backend} device '{_device.Name}' ({_device.MemorySize / (1024 * 1024)} MiB)");
        }
        catch (Exception ex)
        {
            // A missing or broken driver must not fail the conversion: the
            // decoder falls back to the CPU when CanRender is false.
            _pipeline?.Dispose();
            _device?.Dispose();
            _pipeline = null;
            _device = null;
            _backend = null;
            _diagnostics?.Invoke($"GPU: could not open the {_requested} device, rendering on the CPU: {ex.Message}");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _pipeline?.Dispose();
            _device?.Dispose();
        }
    }
}
