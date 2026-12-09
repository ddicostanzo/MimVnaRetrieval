using System.Xml.Linq;

namespace MimVnaRetrieval.Tests.XmlDocs;

// Build-time enforcement of XML documentation for the whole MimVnaRetrieval assembly. The compiler flags (CS1591 and
// friends as errors) only cover public members; this test also covers internal members and record parameters.
public class XmlDocCoverageTests
{
    private static string XmlPath => Path.Combine(AppContext.BaseDirectory, "MimVnaRetrieval.xml");

    [Fact]
    public void Whole_assembly_has_no_undocumented_members()
    {
        Assert.True(File.Exists(XmlPath), "MimVnaRetrieval.xml should be in the test output folder: " + XmlPath);

        var offenders = XmlDocCoverage.FindUndocumented(typeof(ServiceSetup).Assembly, XmlPath);

        Assert.True(offenders.Count == 0,
            $"{offenders.Count} undocumented member(s) in MimVnaRetrieval:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void Csproj_generates_docs_and_treats_missing_or_broken_docs_as_errors()
    {
        var path = Path.Combine(XmlDocCoverage.FindRepoRoot(), "src", "MimVnaRetrieval", "MimVnaRetrieval.csproj");
        var project = XDocument.Load(path).Root!;

        var generate = project.Descendants("GenerateDocumentationFile").Select(e => e.Value.Trim()).ToList();
        Assert.True(generate.Count > 0 && generate.All(v => v == "true"),
            "GenerateDocumentationFile must be true in " + path);

        var codes = project.Descendants("WarningsAsErrors")
            .SelectMany(e => e.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var code in new[] { "CS1591", "CS1573", "CS1574" })
            Assert.True(codes.Contains(code), $"WarningsAsErrors must contain {code} in {path}");
    }

    private static readonly System.Text.RegularExpressions.Regex DocCodes = new(@"CS15(91|73|74)");

    /// <summary>NoWarn wins over WarningsAsErrors, so a suppression anywhere would switch enforcement off silently.</summary>
    [Fact]
    public void Doc_warnings_are_not_suppressed_anywhere()
    {
        var root = XmlDocCoverage.FindRepoRoot();
        var projectDir = Path.Combine(root, "src", "MimVnaRetrieval");
        var problems = new List<string>();

        var project = XDocument.Load(Path.Combine(projectDir, "MimVnaRetrieval.csproj")).Root!;
        foreach (var e in project.Descendants().Where(e => e.Name.LocalName is "NoWarn" or "WarningsNotAsErrors"))
            if (DocCodes.IsMatch(e.Value)) problems.Add($"MimVnaRetrieval.csproj <{e.Name.LocalName}> {e.Value.Trim()}");

        // Build and analyzer config files that MSBuild/Roslyn pick up between the project and the repo root.
        for (var dir = new DirectoryInfo(projectDir); dir != null; dir = dir.Parent)
        {
            foreach (var name in new[] { "Directory.Build.props", "Directory.Build.targets", ".editorconfig" })
            {
                var f = Path.Combine(dir.FullName, name);
                if (File.Exists(f) && DocCodes.IsMatch(File.ReadAllText(f))) problems.Add(f);
            }
            foreach (var f in dir.GetFiles("*.globalconfig"))
                if (DocCodes.IsMatch(File.ReadAllText(f.FullName))) problems.Add(f.FullName);
            if (string.Equals(dir.FullName.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) break;
        }

        var pragma = new System.Text.RegularExpressions.Regex(@"#pragma\s+warning\s+disable\b[^\r\n]*CS15(91|73|74)");
        foreach (var f in Directory.GetFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
            if (pragma.IsMatch(File.ReadAllText(f))) problems.Add(f + " (#pragma warning disable)");

        Assert.True(problems.Count == 0, "XML doc warnings are suppressed:\n" + string.Join("\n", problems));
    }
}
