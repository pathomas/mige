using Mige.Codecs.Dng.Develop;
using Mige.Core;

namespace Mige.Tests.Develop;

public class CropStepTests
{
    private static DecodedImage Gradient(int width, int height)
    {
        var px = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 3;
                px[i] = (byte)x; px[i + 1] = (byte)y;
            }
        return new DecodedImage(width, height, px);
    }

    private static (int, int) Size(DecodedImage i) => (i.Width, i.Height);

    private static DevelopSettings Settings(params (string, object)[] values) =>
        DevelopSettings.Empty.With(values.ToDictionary(v => v.Item1,
            v => Convert.ToString(v.Item2, System.Globalization.CultureInfo.InvariantCulture)!));

    [Fact]
    public void Crops_by_fractions_of_the_image()
    {
        var img = Gradient(width: 100, height: 50);
        var o = new CropStep(top: 0.2, left: 0.1, bottom: 0.8, right: 0.6).Apply(img, _ => { });
        Assert.Equal((50, 30), (o.Width, o.Height));
        Assert.Equal(new byte[] { 10, 10, 0 }, o.Pixels[..3]);
    }

    [Theory]
    [InlineData(0.5, 0.0, 0.5, 1.0)]
    [InlineData(0.0, 0.7, 1.0, 0.2)]
    [InlineData(-0.1, 0.0, 1.0, 1.0)]
    [InlineData(0.0, 0.0, 1.0, 1.5)]
    public void Rejects_degenerate_or_out_of_range_rectangles(double t, double l, double b, double r)
    {
        var s = Settings(("HasCrop", "True"), ("CropTop", t), ("CropLeft", l), ("CropBottom", b), ("CropRight", r));
        Assert.Null(CropStep.TryCreate(s, out var problem));
        Assert.NotNull(problem);
    }

    [Fact]
    public void Missing_values_default_to_the_full_frame()
    {
        var step = CropStep.TryCreate(Settings(("HasCrop", "True"), ("CropLeft", 0.5)), out var problem);
        Assert.NotNull(step);
        Assert.Null(problem);
        Assert.Equal((50, 50), Size(step!.Apply(Gradient(100, 50), _ => { })));
    }

    [Fact]
    public void A_crop_smaller_than_a_pixel_leaves_the_image_alone_and_says_so()
    {
        var notes = new List<string>();
        Assert.Equal((4, 4), Size(new CropStep(0.5, 0.5, 0.5001, 0.5001).Apply(Gradient(4, 4), notes.Add)));
        Assert.Equal("crop ignored: smaller than one pixel", Assert.Single(notes));
    }

    [Theory]
    [InlineData("CropTop")]
    [InlineData("CropLeft")]
    [InlineData("CropBottom")]
    [InlineData("CropRight")]
    public void A_non_numeric_value_is_a_problem_naming_the_setting(string name)
    {
        Assert.Null(CropStep.TryCreate(Settings(("HasCrop", "True"), (name, "abc")), out var problem));
        Assert.Contains(name, problem);
    }

    [Theory]
    [InlineData(0.5, 0.0, 0.5, 1.0)]
    [InlineData(0.0, 0.7, 1.0, 0.2)]
    [InlineData(-0.1, 0.0, 1.0, 1.0)]
    [InlineData(0.0, 0.0, 1.0, 1.5)]
    [InlineData(double.NaN, 0.0, 1.0, 1.0)]
    public void The_constructor_rejects_invalid_rectangles(double t, double l, double b, double r) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new CropStep(t, l, b, r));

    [Fact]
    public void Pixel_rectangle_rounds_each_edge_of_the_given_size() =>
        Assert.Equal((13, 6, 90, 44), new CropStep(top: 0.11, left: 0.13, bottom: 0.87, right: 0.9).PixelRect(100, 50));
}
