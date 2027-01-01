using DngSharp.Dng.Sdk.Render;
using ILGPU.Runtime.Cuda;
using ILGPU.Runtime.OpenCL;

namespace Mige.Codecs.Dng.Gpu;

/// <summary>
/// Remembers the smallest render that ran out of device memory, so that renders needing at least
/// as much are not tried again. Not thread-safe: <see cref="GpuDngRenderBackend"/> uses it under its lock.
/// </summary>
internal sealed class DeviceMemoryLimit
{
    /// <summary>Bytes of the smallest render that ran out of memory, or null when none has.</summary>
    public long? SmallestFailure { get; private set; }

    /// <summary>True when a render of <paramref name="bytes"/> needs at least as much as one that failed.</summary>
    public bool Excludes(long bytes) => bytes >= SmallestFailure;

    public void RecordFailure(long bytes) => SmallestFailure = Math.Min(bytes, SmallestFailure ?? long.MaxValue);

    /// <summary>
    /// The device memory dngSharp's <c>GpuRenderPipeline.RenderWithBounds</c> holds at once for this render. It uploads
    /// Stage 3 and allocates the result, each a float per plane and pixel (24 bytes a pixel together), and
    /// uploads one float per pixel of the uncropped frame for every masked RGB table that has its semantic mask.
    /// So the pixel count alone does not order renders: a file with masks needs more than one of the same size
    /// without. The profile's tables, the tone curve and the gain map are left out: their size does not grow
    /// with the image, and they are a few MB at most.
    /// The output depth does not matter: dngSharp quantises the downloaded floats on the CPU.
    /// </summary>
    public static long RequiredBytes(PreparedNegative n, RenderSettings s)
    {
        var image = n.Stage3.Bounds;
        long pixels = (long)image.W * image.H;
        long bytes = pixels * (n.Stage3.Planes + 3) * sizeof(float);

        if ((s.ProfileOverride ?? n.Profile)?.RgbTables is { } rgb)
        {
            var frame = n.UncroppedBounds;
            long masks = rgb.Tables.Count(t => n.SemanticMasks.FirstOrDefault(m => m.Name == t.SemanticName) is { } mask
                && mask.Image.Bounds.W == frame.W && mask.Image.Bounds.H == frame.H);
            bytes += masks * frame.W * frame.H * sizeof(float);
        }

        return bytes;
    }

    /// <summary>
    /// True only for the error codes that mean the device has no room for the render: no memory left, or a
    /// buffer over OpenCL's limit for one buffer. That limit is on a buffer, while <see cref="RequiredBytes"/> is
    /// a total, so a smaller image with several masks can be skipped although each of its buffers would fit; it
    /// then renders on the CPU. ILGPU throws the driver's error as a <see cref="CudaException"/> or
    /// <see cref="CLException"/>, and dngSharp lets it through unwrapped. OpenCL's CL_OUT_OF_RESOURCES is left
    /// out: drivers also report it for faults that have nothing to do with memory. A managed
    /// <see cref="OutOfMemoryException"/> is the host's memory, not the device's.
    /// </summary>
    public static bool IsOutOfDeviceMemory(Exception ex) => ex switch
    {
        CudaException cuda => cuda.Error == nameof(CudaError.CUDA_ERROR_OUT_OF_MEMORY),
        CLException cl => cl.Error is CLError.CL_MEM_OBJECT_ALLOCATION_FAILURE or CLError.CL_INVALID_BUFFER_SIZE,
        _ => false,
    };
}
