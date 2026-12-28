using Mige.Codecs.Dng;
using Mige.Core;

namespace Mige.Tests.Support;

public static class SampleDecoder
{
    public static DecodedImage Decode(DngImageDecoder decoder, string sample, int bitDepth = 8)
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(sample));
        return decoder.Decode(stream, new DecodeContext(BitDepth: bitDepth));
    }
}
