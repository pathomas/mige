using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Local;

namespace Mige.Tests.Develop.Post;

/// <summary>What every post-render step holds to.</summary>
public sealed class PostStepContractTests
{
    public static TheoryData<string> Steps => PostStepCases.Names;

    [Fact]
    public void Every_step_in_the_order_has_a_case() =>
        Assert.Equal(DevelopRenderer.PostStepOrder.OrderBy(t => t.Name), PostStepCases.StepTypes.OrderBy(t => t.Name));

    [Theory]
    [MemberData(nameof(Steps))]
    public void Steps_do_not_mutate_input(string name)
    {
        var step = PostStepCases.Create(name);
        var image = TestImages.ColourNoise(64, 48, seed: 1);
        byte[] before = [.. image.Pixels];

        var output = step.Apply(image, _ => { });

        Assert.Equal(before, image.Pixels);
        Assert.NotEqual(before, output.Pixels);
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public void Tiny_images_pass_through_every_step(string name)
    {
        var step = PostStepCases.Create(name);
        // A NaN in a step's float planes becomes 0 in the bytes, so the values are checked, not only the size.
        // Every step but the vignette and grain is uniform on a solid image, whatever its size, so a tiny image
        // must give what a larger one gives at its centre.
        bool uniform = !name.StartsWith("vignette", StringComparison.Ordinal) && name != "grain";
        var reference = step.Apply(TestImages.Solid(32, 32, 200, 100, 50), _ => { });
        int centre = (reference.Height / 2 * reference.Width + reference.Width / 2) * 3;
        // A NaN at every size would make the reference 0 too; no step takes 200, 100, 50 to black.
        Assert.True(reference.Pixels[centre] > 0 || reference.Pixels[centre + 1] > 0 || reference.Pixels[centre + 2] > 0,
            $"{name}: a 32x32 solid image gives black");
        foreach (var (w, h) in new[] { (1, 1), (2, 3), (8, 1) })
        {
            var output = step.Apply(TestImages.Solid(w, h, 200, 100, 50), _ => { });

            var (x0, y0, x1, y1) = step is CropStep crop ? crop.PixelRect(w, h) : (0, 0, w, h);
            Assert.Equal((x1 - x0, y1 - y0), (output.Width, output.Height));
            output.Validate();
            if (step is LocalToneStep local)
            {
                // One step's float output, before the bytes hide a NaN as 0.
                Assert.DoesNotContain(local.LumaChange(TestImages.Solid(w, h, 200, 100, 50)), v => double.IsNaN(v));
            }

            for (int i = 0; i < output.Pixels.Length; i++)
            {
                int c = i % 3;
                int value = output.Pixels[i];
                if (uniform)
                {
                    int expected = reference.Pixels[centre + c];
                    Assert.True(Math.Abs(value - expected) <= 2, $"{w}x{h} byte {i}: {value}, a solid image gives {expected}");
                }
                else
                {
                    // Vignette and grain darken or vary, but nowhere near to 0 from 200, 100, 50.
                    int input = c == 0 ? 200 : c == 1 ? 100 : 50;
                    Assert.True(value >= input / 4, $"{w}x{h} byte {i}: {value} from {input}");
                }
            }
        }
    }
}
