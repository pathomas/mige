using Mige.Codecs.Dng.Develop;
using Mige.DevelopFit;

namespace Mige.Tests.DevelopFit;

public sealed class OptimizerTests
{
    // Range 10, so 1% of it is 0.1.
    private static readonly TuningParameter X = new("T.X", 0, -4, 6, "");
    private static readonly TuningParameter Y = new("T.Y", 0, -4, 6, "");

    [Theory]
    [InlineData(-3.3)]
    [InlineData(0.7)]
    [InlineData(4.9)]
    public void Golden_section_finds_an_interior_minimum(double minimum)
    {
        var (value, objective) = Runner.GoldenSection(X, v => (v - minimum) * (v - minimum));

        Assert.InRange(value, minimum - 0.1, minimum + 0.1);
        Assert.Equal((value - minimum) * (value - minimum), objective);
    }

    [Theory]
    [InlineData(1, -4)]
    [InlineData(-1, 6)]
    public void Golden_section_goes_to_the_bound_of_a_monotonic_objective(double slope, double bound)
    {
        var (value, _) = Runner.GoldenSection(X, v => slope * v);

        Assert.InRange(value, bound - 0.1, bound + 0.1);
        Assert.InRange(value, X.Min, X.Max);
    }

    [Fact]
    public void A_flat_objective_leaves_the_start()
    {
        var (values, objective) = Runner.Descend([X, Y], [1.5, -2], passes: 2, _ => 3, (_, _, _) => { });

        Assert.Equal([1.5, -2], values);
        Assert.Equal(3, objective);
    }

    [Fact]
    public void Descent_finds_the_minimum_of_two_coupled_parameters()
    {
        // Minimum at (2, -1); the cross term makes one pass not enough.
        static double Quadratic(double[] v)
        {
            double x = v[0] - 2, y = v[1] + 1;
            return x * x + y * y + 0.5 * x * y;
        }

        var objectives = new List<double>();
        var (values, objective) = Runner.Descend([X, Y], [-3, 5], passes: 3, Quadratic, (_, _, best) => objectives.Add(best));

        Assert.InRange(values[0], 1.9, 2.1);
        Assert.InRange(values[1], -1.1, -0.9);
        Assert.Equal(Quadratic(values), objective);
        Assert.Equal(4, objectives.Count); // the start and each pass
        Assert.Equal(objectives.OrderDescending(), objectives);
    }
}
