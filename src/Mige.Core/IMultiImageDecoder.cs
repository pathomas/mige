namespace Mige.Core;

/// <summary>
/// A decoder of a format whose files can hold several images. <see cref="IImageDecoder.Decode(Stream, DecodeContext)"/>
/// gives one of them, <see cref="DecodeAll"/> gives them all.
/// </summary>
public interface IMultiImageDecoder : IImageDecoder
{
    /// <summary>
    /// Decodes every image in <paramref name="stream"/>, one at a time, so that only one is in memory. When the format's
    /// tool cannot decode them all, it throws before the first call of <paramref name="onImage"/>.
    /// </summary>
    /// <param name="stream">The file, seekable and at its start.</param>
    /// <param name="context">What is known of the source, and what is wanted of each image.</param>
    /// <param name="onImage">
    /// Called for each image in order, with its number from 1, the number of images, and the image. An exception it
    /// throws ends the decoding and is passed on.
    /// </param>
    /// <returns>The number of images, at least 1.</returns>
    int DecodeAll(Stream stream, DecodeContext context, Action<int, int, DecodedImage> onImage);
}
