using DngSharp.Dng.Sdk.Gpu;
using DngSharp.Dng.Sdk.Render;

namespace Mige.Codecs.Dng.Gpu;

/// <summary>An open device with its render backend. Disposing it runs <paramref name="close"/>.</summary>
/// <param name="backend">Renders on the device.</param>
/// <param name="deviceName">Short name, such as <c>Cuda: NVIDIA GeForce RTX 3060</c>.</param>
/// <param name="description">The device as the start-up note names it.</param>
/// <param name="close">Releases the device and everything still allocated on it.</param>
internal sealed class GpuSession(IRenderBackend backend, string deviceName, string description, Action close) : IDisposable
{
    public IRenderBackend Backend => backend;

    public string DeviceName => deviceName;

    public string Description => description;

    /// <summary>Opens a CUDA or OpenCL device, or gives null when <paramref name="requested"/> is Auto and there is none.</summary>
    public static GpuSession? OpenHardware(GpuBackend requested)
    {
        if (requested == GpuBackend.Auto && !GpuDevice.HasHardwareDevice()) return null;

        var device = GpuDevice.Create(requested);
        try
        {
            var pipeline = new GpuRenderPipeline(device);
            return new GpuSession(new GpuRenderBackend(pipeline), $"{device.Backend}: {device.Name}",
                $"{device.Backend} device '{device.Name}' ({device.MemorySize / (1024 * 1024)} MiB)",
                () =>
                {
                    pipeline.Dispose();
                    device.Dispose();
                });
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    public void Dispose() => close();
}
