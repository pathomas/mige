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

    private static DecodedImage Flat(int width, int height) => new(width, height, new byte[width * height * 3]);

    [Fact]
    public void Angle_zero_is_the_straight_crop()
    {
        var img = Gradient(100, 50);
        var straight = new CropStep(0.2, 0.1, 0.8, 0.6).Apply(img, _ => { });
        var zero = new CropStep(0.2, 0.1, 0.8, 0.6, angleDegrees: 0).Apply(img, _ => { });
        Assert.Equal(Size(straight), Size(zero));
        Assert.Equal(straight.Pixels, zero.Pixels);
    }

    [Theory]
    [InlineData(45.5)]
    [InlineData(-46)]
    [InlineData(double.NaN)]
    public void The_constructor_rejects_invalid_angles(double angle) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new CropStep(0, 0, 1, 1, angle));

    [Theory]
    [InlineData(null, 0.0)]
    [InlineData("10", 10.0)]
    [InlineData("-45", -45.0)]
    public void The_angle_is_read_from_the_settings(string? value, double expected)
    {
        var s = value is null ? Settings(("HasCrop", "True")) : Settings(("HasCrop", "True"), ("CropAngle", value));
        var step = CropStep.TryCreate(s, out var problem);
        Assert.Null(problem);
        Assert.Equal(expected, step!.AngleDegrees);
    }

    [Theory]
    [InlineData("60")]
    [InlineData("-45.1")]
    public void An_angle_out_of_range_gives_a_straight_crop_and_a_problem(string value)
    {
        var step = CropStep.TryCreate(Settings(("HasCrop", "True"), ("CropLeft", 0.5), ("CropAngle", value)), out var problem);
        Assert.Equal(0, step!.AngleDegrees);
        Assert.Equal($"crop angle ignored: {value} is outside -45..45", problem);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("abc")]
    public void An_angle_that_is_not_a_number_gives_a_straight_crop_and_a_problem(string value)
    {
        var step = CropStep.TryCreate(Settings(("HasCrop", "True"), ("CropLeft", 0.5), ("CropAngle", value)), out var problem);
        Assert.Equal(0, step!.AngleDegrees);
        Assert.Equal($"crop angle ignored: '{value}' is not a number", problem);
    }

    // Camera Raw's model, from its export of the kit's angle-10 case: the crop's top-left and bottom-right corners
    // stay where CropLeft/Top and CropRight/Bottom put them, and the rectangle between them has its sides turned by
    // the angle. The middle half of 6000x4000 at -10 degrees came out 2607x2490.
    [Theory]
    [InlineData(6000, 4000, -10, 2607, 2490)]
    [InlineData(6000, 4000, 10, 3301, 1448)]
    [InlineData(4000, 6000, 5, 2253, 2814)]
    public void Angled_output_has_the_size_of_the_turned_rectangle_between_the_corners(int width, int height, double angle, int w, int h)
    {
        var o = new CropStep(0.25, 0.25, 0.75, 0.75, angle).Apply(Flat(width, height), _ => { });
        Assert.Equal((w, h), Size(o));
    }

    [Fact]
    public void Angled_crop_samples_the_rotated_source()
    {
        var o = new CropStep(0.25, 0.25, 0.75, 0.75, 30).Apply(Gradient(256, 256), _ => { });

        // The diagonal (128, 128) in axes turned by 30 degrees.
        double theta = 30 * Math.PI / 180, cos = Math.Cos(theta), sin = Math.Sin(theta);
        int w = (int)Math.Floor(128 * cos + 128 * sin), h = (int)Math.Floor(-128 * sin + 128 * cos);
        Assert.Equal((w, h), Size(o));
        for (int v = 1; v < h - 1; v++)
            for (int u = 1; u < w - 1; u++)
            {
                double du = u + 0.5 - w / 2.0, dv = v + 0.5 - h / 2.0;
                double r = 128 + cos * du - sin * dv - 0.5, g = 128 + sin * du + cos * dv - 0.5;
                int i = (v * w + u) * 3;
                Assert.InRange(o.Pixels[i], r - 1, r + 1);
                Assert.InRange(o.Pixels[i + 1], g - 1, g + 1);
            }
    }

    [Fact]
    public void The_corners_of_the_output_are_the_corners_of_the_crop()
    {
        var o = new CropStep(0.25, 0.25, 0.75, 0.75, -10).Apply(Gradient(200, 120), _ => { });

        // Top-left of the crop is (50, 30), bottom-right (150, 90); red is x and green is y.
        Assert.InRange(o.Pixels[0], 49, 52);
        Assert.InRange(o.Pixels[1], 29, 32);
        int last = o.Pixels.Length - 3;
        Assert.InRange(o.Pixels[last], 148, 151);
        Assert.InRange(o.Pixels[last + 1], 88, 91);
    }

    [Fact]
    public void Positive_angle_turns_content_counter_clockwise()
    {
        var img = Flat(101, 101);
        for (int y = 0; y < 101; y++) img.Pixels.AsSpan((y * 101 + 50) * 3, 3).Fill(255);

        var o = new CropStep(0.2, 0.2, 0.8, 0.8, 10).Apply(img, _ => { });

        int Brightest(int row) => Enumerable.Range(0, o.Width).MaxBy(x => o.Pixels[(row * o.Width + x) * 3]);
        int top = Brightest(3), bottom = Brightest(o.Height - 4);
        Assert.True(top < bottom - 3, $"top at {top}, bottom at {bottom}");
    }

    [Fact]
    public void Outside_samples_clamp_and_note()
    {
        var img = Flat(64, 64);
        Array.Fill(img.Pixels, (byte)77);
        var notes = new List<string>();

        var o = new CropStep(0, 0, 1, 1, 20).Apply(img, notes.Add);

        Assert.Equal((82, 38), Size(o));
        Assert.All(o.Pixels, p => Assert.Equal(77, p));
        Assert.Equal("crop extends outside the rotated image; edges repeated", Assert.Single(notes));
    }

    [Fact]
    public void An_angled_crop_inside_the_image_has_no_note()
    {
        var notes = new List<string>();
        new CropStep(0.25, 0.25, 0.75, 0.75, -10).Apply(Gradient(64, 64), notes.Add);
        Assert.Empty(notes);
    }

    [Fact]
    public void An_angle_that_leaves_the_rectangle_no_area_gives_the_straight_crop_and_says_so()
    {
        var img = Gradient(64, 64);
        var notes = new List<string>();

        // A square's diagonal lies along one side at 45 degrees.
        var o = new CropStep(0.25, 0.25, 0.75, 0.75, -45).Apply(img, notes.Add);

        Assert.Equal(new CropStep(0.25, 0.25, 0.75, 0.75).Apply(img, _ => { }).Pixels, o.Pixels);
        Assert.Equal("crop angle ignored: the crop has no area at -45 degrees", Assert.Single(notes));
    }

    [Fact]
    public void Input_is_not_mutated()
    {
        var img = Gradient(64, 32);
        var before = img.Pixels.ToArray();
        new CropStep(0, 0, 1, 1, 20).Apply(img, _ => { });
        Assert.Equal(before, img.Pixels);
    }
}
