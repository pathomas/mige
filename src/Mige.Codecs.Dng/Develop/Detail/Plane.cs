namespace Mige.Codecs.Dng.Develop.Detail;

// Argument checks for row-major float planes.
internal static class Plane
{
    public static void CheckLength(int length, int width, int height, string name)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        if (length != (long)width * height)
        {
            throw new ArgumentException($"length {length} does not match {width}x{height}", name);
        }
    }
}
