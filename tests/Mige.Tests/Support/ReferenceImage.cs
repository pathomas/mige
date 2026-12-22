using BitMiracle.LibTiff.Classic;
using Mige.Core;

namespace Mige.Tests.Support;

public static class ReferenceImage
{
    /// <summary>Reads an 8- or 16-bit contiguous RGB(+extra) TIFF as RGB24.</summary>
    public static DecodedImage LoadRgb8Tiff(string path)
    {
        using var tiff = Tiff.Open(path, "r")
            ?? throw new InvalidDataException($"Cannot open TIFF '{path}'.");

        var width = tiff.GetField(TiffTag.IMAGEWIDTH)[0].ToInt();
        var height = tiff.GetField(TiffTag.IMAGELENGTH)[0].ToInt();
        var bits = tiff.GetField(TiffTag.BITSPERSAMPLE)?[0].ToInt() ?? 1;
        var spp = tiff.GetField(TiffTag.SAMPLESPERPIXEL)?[0].ToInt() ?? 1;
        var planar = tiff.GetField(TiffTag.PLANARCONFIG)?[0].ToInt() ?? (int)PlanarConfig.CONTIG;

        if (planar != (int)PlanarConfig.CONTIG)
            throw new NotSupportedException($"'{path}': planar TIFF is not supported.");
        if (bits != 8 && bits != 16)
            throw new NotSupportedException($"'{path}': {bits}-bit samples are not supported.");
        if (spp < 3)
            throw new NotSupportedException($"'{path}': {spp} samples per pixel, expected at least 3.");

        var scanline = new byte[tiff.ScanlineSize()];
        var pixels = new byte[checked(width * height * 3)];
        var bytesPer = bits / 8;
        var o = 0;
        for (var y = 0; y < height; y++)
        {
            if (!tiff.ReadScanline(scanline, y))
                throw new InvalidDataException($"'{path}': failed to read scanline {y}.");
            for (var x = 0; x < width; x++)
            {
                for (var c = 0; c < 3; c++)
                {
                    var i = (x * spp + c) * bytesPer;
                    if (bits == 8)
                        pixels[o++] = scanline[i];
                    else
                    {
                        int v = scanline[i] | (scanline[i + 1] << 8); // little-endian in memory
                        pixels[o++] = (byte)((v * 255 + 32767) / 65535);
                    }
                }
            }
        }
        return new DecodedImage(width, height, pixels);
    }
}
