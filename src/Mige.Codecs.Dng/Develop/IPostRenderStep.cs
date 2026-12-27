using Mige.Core;

namespace Mige.Codecs.Dng.Develop;

/// <summary>
/// A pixel step that runs on the CPU after the colour render, on the upright RGB image, 8 or 16 bits per
/// sample. A step must not mutate the input image: it returns a new image, or the input unchanged.
/// </summary>
public interface IPostRenderStep
{
    string Name { get; }

    /// <summary>The image with the step applied, at the input's <see cref="DecodedImage.BitDepth"/>.</summary>
    /// <param name="image">The upright image; not modified.</param>
    /// <param name="note">Receives a message when the step could not do what was asked.</param>
    DecodedImage Apply(DecodedImage image, Action<string> note);
}
