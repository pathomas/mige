using Mige.Core;

namespace Mige.Codecs.Dng.Develop;

/// <summary>A pixel step that runs on the CPU after the colour render, on the upright RGB24 image.</summary>
public interface IPostRenderStep
{
    string Name { get; }

    /// <param name="note">Receives a message when the step could not do what was asked.</param>
    DecodedImage Apply(DecodedImage image, Action<string> note);
}
