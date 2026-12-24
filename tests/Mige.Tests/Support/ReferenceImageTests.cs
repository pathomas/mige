using BitMiracle.LibTiff.Classic;

namespace Mige.Tests.Support;

public class ReferenceImageTests
{
    private const int Width = 5, Height = 3;

    [Fact]
    public void Rgb8_tiff_reads_back_exactly()
    {
        byte[] pixels = new byte[Width * Height * 3];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i * 17 + 3);
        using var file = new TempTiff();
        Write(file.Path, bits: 8, format: SampleFormat.UINT, planar: PlanarConfig.CONTIG, tiled: false, data: pixels);

        var image = ReferenceImage.LoadRgb8Tiff(file.Path);

        Assert.Equal(Width, image.Width);
        Assert.Equal(Height, image.Height);
        Assert.Equal(pixels, image.Pixels);
    }

    [Theory]
    [InlineData("planar", 8, SampleFormat.UINT, PlanarConfig.SEPARATE, false)]
    [InlineData("16-bit", 16, SampleFormat.UINT, PlanarConfig.CONTIG, false)]
    [InlineData("sample format IEEEFP", 32, SampleFormat.IEEEFP, PlanarConfig.CONTIG, false)]
    [InlineData("tiled", 8, SampleFormat.UINT, PlanarConfig.CONTIG, true)]
    public void Unsupported_layouts_throw_naming_the_problem(
        string problem, int bits, SampleFormat format, PlanarConfig planar, bool tiled)
    {
        using var file = new TempTiff();
        Write(file.Path, bits, format, planar, tiled, data: null);

        var ex = Assert.Throws<NotSupportedException>(() => ReferenceImage.LoadRgb8Tiff(file.Path));

        Assert.Contains(problem, ex.Message);
    }

    private static void Write(string path, int bits, SampleFormat format, PlanarConfig planar, bool tiled, byte[]? data)
    {
        using var tiff = Tiff.Open(path, "w") ?? throw new InvalidOperationException($"Cannot create '{path}'.");
        tiff.SetField(TiffTag.IMAGEWIDTH, Width);
        tiff.SetField(TiffTag.IMAGELENGTH, Height);
        tiff.SetField(TiffTag.BITSPERSAMPLE, bits);
        tiff.SetField(TiffTag.SAMPLESPERPIXEL, 3);
        tiff.SetField(TiffTag.SAMPLEFORMAT, format);
        tiff.SetField(TiffTag.PLANARCONFIG, planar);
        tiff.SetField(TiffTag.PHOTOMETRIC, Photometric.RGB);
        tiff.SetField(TiffTag.COMPRESSION, Compression.NONE);
        if (tiled)
        {
            tiff.SetField(TiffTag.TILEWIDTH, 16);
            tiff.SetField(TiffTag.TILELENGTH, 16);
            tiff.WriteEncodedTile(0, new byte[16 * 16 * 3 * bits / 8], 16 * 16 * 3 * bits / 8);
            return;
        }
        tiff.SetField(TiffTag.ROWSPERSTRIP, Height);
        int planes = planar == PlanarConfig.SEPARATE ? 3 : 1;
        int rowBytes = Width * (3 / planes) * bits / 8;
        for (int plane = 0; plane < planes; plane++)
        {
            for (int y = 0; y < Height; y++)
            {
                byte[] row = data is null ? new byte[rowBytes] : data[(y * rowBytes)..((y + 1) * rowBytes)];
                tiff.WriteScanline(row, y, (short)plane);
            }
        }
    }

    private sealed class TempTiff : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"mige-ref-{Guid.NewGuid():N}.tif");

        public void Dispose()
        {
            if (File.Exists(Path)) File.Delete(Path);
        }
    }
}
