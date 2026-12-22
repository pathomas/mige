namespace Mige.Tests.Support;

public class GoldenDataTests
{
    [Fact]
    public void Required_without_root_is_reported_not_skipped()
    {
        // Resolve(root: null, required: true) is the pure function behind the attributes.
        Assert.Equal(GoldenAvailability.Fail, GoldenData.Resolve(root: null, required: true));
        Assert.Equal(GoldenAvailability.Skip, GoldenData.Resolve(root: null, required: false));
        Assert.Equal(GoldenAvailability.Run, GoldenData.Resolve(root: @"X:\any", required: false));
    }

    [Fact]
    public void Env_value_set_but_invalid_does_not_fall_back_to_the_sibling()
    {
        string parent = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string repo = Directory.CreateDirectory(Path.Combine(parent, "repo")).FullName;
            Directory.CreateDirectory(Path.Combine(parent, "dngSharp", "tests", "golden"));
            Assert.Null(GoldenData.FindRoot(envValue: @"X:\none", repoRoot: repo));
            Assert.NotNull(GoldenData.FindRoot(envValue: null, repoRoot: repo));
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [GoldenFact]
    public void Sample_and_reference_paths_exist_for_a_sdk_sample_and_a_synthetic_one()
    {
        Assert.True(File.Exists(GoldenData.SamplePath("05_PGTM2_unsigned8")));
        Assert.True(File.Exists(GoldenData.ReferencePath("05_PGTM2_unsigned8")));
        Assert.EndsWith("sample.dng", GoldenData.SamplePath("21_orientation_6"));
    }
}
