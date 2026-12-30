using System.Buffers.Binary;
using System.Text;
using Mige.Core;

namespace Mige.Codecs.Common;

/// <summary>
/// Writes the ICC profile of a colour space: version 4, a matrix and one curve, about half a kilobyte. Mige makes
/// it itself, so that it ships no profile file with a licence of its own.
/// </summary>
public static class IccProfile
{
    // The white of the connection space, as the ICC specification writes it. The matrices in RgbNumbers add up to the
    // D50 of x and y (0.3457, 0.3585), whose Z is 0.8251, as those of the usual sRGB profiles do.
    private static readonly double[] D50 = [0.9642, 1, 0.8249];

    // Bradford, from D65 to D50: how the white of every space but ProPhoto was adapted.
    private static readonly double[] D65ToD50 =
        [1.047882, 0.022919, -0.050217, 0.029587, 0.990479, -0.017075, -0.009247, 0.015076, 0.751678];

    /// <summary>The profile. The same bytes each time, in a new array.</summary>
    public static byte[] For(RgbColorSpace space)
    {
        string name = space switch
        {
            RgbColorSpace.Srgb => "sRGB",
            RgbColorSpace.DisplayP3 => "Display P3",
            RgbColorSpace.AdobeRgb => "Compatible with Adobe RGB (1998)",
            RgbColorSpace.ProPhotoRgb => "ProPhoto RGB",
            RgbColorSpace.Rec2020 => "Rec. ITU-R BT.2020",
            _ => throw new ArgumentOutOfRangeException(nameof(space), space, null),
        };
        RgbNumbers numbers = RgbNumbers.Of(space);
        double[] m = numbers.ToXyz;
        var tags = new List<(string Name, byte[] Data)>
        {
            ("desc", Text(name)),
            ("cprt", Text("Public domain. Made by mige.")),
            ("wtpt", Fixed("XYZ ", D50)),
            ("rXYZ", Fixed("XYZ ", m[0], m[3], m[6])),
            ("gXYZ", Fixed("XYZ ", m[1], m[4], m[7])),
            ("bXYZ", Fixed("XYZ ", m[2], m[5], m[8])),
        };
        if (space != RgbColorSpace.ProPhotoRgb) tags.Add(("chad", Fixed("sf32", D65ToD50)));

        // Parametric type 3: (a x + b)^g from d on, and c x below it.
        byte[] trc = [.. Encoding.ASCII.GetBytes("para"), 0, 0, 0, 0, 0, 3, 0, 0, .. Fixed(numbers.G, numbers.A, numbers.B, numbers.C, numbers.D)];
        tags.Add(("rTRC", trc));
        tags.Add(("gTRC", trc));
        tags.Add(("bTRC", trc));

        int offset = 128 + 4 + 12 * tags.Count;
        var table = new List<byte>(Int(tags.Count));
        var data = new List<byte>();
        byte[]? last = null;
        int start = 0;
        foreach (var (tag, bytes) in tags)
        {
            // The three curves are one piece of data. Each piece starts at a multiple of 4; its size is without the
            // padding.
            if (bytes != last)
            {
                start = data.Count;
                data.AddRange([.. bytes, .. new byte[-bytes.Length & 3]]);
            }

            last = bytes;
            table.AddRange([.. Encoding.ASCII.GetBytes(tag), .. Int(offset + start), .. Int(bytes.Length)]);
        }

        var header = new byte[128];
        Int(offset + data.Count).CopyTo(header, 0);
        header[8] = 4;
        Encoding.ASCII.GetBytes("mntrRGB XYZ ").CopyTo(header, 12);
        new byte[] { 0x07, 0xEA, 0, 1, 0, 1 }.CopyTo(header, 24); // 2026-01-01, always, so that the bytes stay the same
        Encoding.ASCII.GetBytes("acsp").CopyTo(header, 36);
        Fixed(D50).CopyTo(header, 68);
        return [.. header, .. table, .. data];
    }

    private static byte[] Text(string text)
    {
        // One text, in American English, at offset 28.
        byte[] utf16 = Encoding.BigEndianUnicode.GetBytes(text);
        return
        [
            .. Encoding.ASCII.GetBytes("mluc"), .. Int(0), .. Int(1), .. Int(12), .. Encoding.ASCII.GetBytes("enUS"),
            .. Int(utf16.Length), .. Int(28), .. utf16,
        ];
    }

    private static byte[] Fixed(string type, params double[] values) => [.. Encoding.ASCII.GetBytes(type), .. Int(0), .. Fixed(values)];

    private static byte[] Fixed(params double[] values) => [.. values.SelectMany(v => Int((int)Math.Round(v * 65536)))];

    private static byte[] Int(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }
}
