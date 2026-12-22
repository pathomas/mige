using DngSharp.Dng.Sdk.Gpu;

namespace Mige.Cli;

internal static class GpuOption
{
    /// <summary>
    /// Removes <c>--gpu &lt;mode&gt;</c> from <paramref name="args"/> (it applies to
    /// every mode, including <c>benchmark</c>). Modes: <c>auto</c> (default:
    /// CUDA, then OpenCL, else CPU), <c>cuda</c>, <c>opencl</c>, <c>off</c>.
    /// <paramref name="backend"/> is null for <c>off</c>.
    /// </summary>
    internal static bool TryExtract(ref string[] args, out GpuBackend? backend, out string? error)
    {
        backend = GpuBackend.Auto;
        error = null;
        var rest = new List<string>(args.Length);
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] != "--gpu")
            {
                rest.Add(args[i]);
                continue;
            }

            if (i + 1 >= args.Length)
            {
                error = "--gpu requires a value (auto, cuda, opencl or off)";
                return false;
            }

            string mode = args[++i];
            switch (mode.ToLowerInvariant())
            {
                case "auto": backend = GpuBackend.Auto; break;
                case "cuda": backend = GpuBackend.Cuda; break;
                case "opencl": backend = GpuBackend.OpenCL; break;
                case "off": backend = null; break;
                default:
                    error = $"unknown --gpu mode '{mode}' (expected auto, cuda, opencl or off)";
                    return false;
            }
        }

        args = [.. rest];
        return true;
    }
}
