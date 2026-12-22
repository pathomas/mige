using Mige.Core;

namespace Mige.Codecs.Dng.Develop;

/// <summary>A pixel step that runs on the CPU after the colour render, on the upright RGB24 image.</summary>
public interface IPostRenderStep
{
    string Name { get; }

    DecodedImage Apply(DecodedImage image);
}
