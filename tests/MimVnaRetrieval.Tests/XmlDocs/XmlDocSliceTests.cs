namespace MimVnaRetrieval.Tests.XmlDocs;

// Incremental checker used while documenting src/ in slices. Set XMLDOC_SLICE to a comma-separated list of source
// file names under src/MimVnaRetrieval/ (for example Mim.cs,Repository.cs) to fail on undocumented members declared
// in those files. Unset, it passes trivially. Task-07's full-assembly test replaces this for the final state.
public class XmlDocSliceTests
{
    private static string XmlPath => Path.Combine(AppContext.BaseDirectory, "MimVnaRetrieval.xml");

    [Fact]
    public void MimVnaRetrieval_xml_is_in_the_test_output_folder()
    {
        Assert.True(File.Exists(XmlPath), "MimVnaRetrieval.xml should be copied through the ProjectReference: " + XmlPath);
        Assert.NotNull(XmlDocCoverage.LoadDocEntries(XmlPath));   // and it parses
    }

    [Fact]
    public void Slice_has_no_undocumented_members()
    {
        var slice = Environment.GetEnvironmentVariable("XMLDOC_SLICE");
        if (string.IsNullOrWhiteSpace(slice))
            return;   // not requested: passes trivially

        var srcDir = Path.Combine(XmlDocCoverage.FindRepoRoot(), "src", "MimVnaRetrieval");
        var files = slice.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(f => Path.Combine(srcDir, f))
            .ToList();
        var missing = files.Where(f => !File.Exists(f)).ToList();
        Assert.True(missing.Count == 0, "XMLDOC_SLICE names files that do not exist: " + string.Join(", ", missing));

        var assembly = typeof(ServiceSetup).Assembly;
        var types = XmlDocCoverage.TypesDeclaredIn(assembly, files);
        var offenders = XmlDocCoverage.FindUndocumented(assembly, XmlPath, types);

        Assert.True(offenders.Count == 0,
            $"{offenders.Count} undocumented member(s) in [{slice}]:\n" + string.Join("\n", offenders));
    }
}
