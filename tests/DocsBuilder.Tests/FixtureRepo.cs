using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DocsBuilder;

namespace DocsBuilder.Tests;

/// <summary>A page entry for a fixture manifest.</summary>
public sealed record P(string Source, string Output, string Title, string Section = "Guide", int Order = 1, params string[] Sites)
{
    public string[] SiteList => Sites.Length == 0 ? new[] { "user", "staff" } : Sites;
}

/// <summary>A copy entry for a fixture manifest.</summary>
public sealed record C(string Source, string Target, params string[] Sites)
{
    public string[] SiteList => Sites.Length == 0 ? new[] { "user", "staff" } : Sites;
}

/// <summary>A throwaway repository in a temp folder with the real branding and stub (or real) Mermaid.</summary>
public sealed class FixtureRepo : IDisposable
{
    public string Root { get; }
    public string OutDir => Path.Combine(Root, "artifacts", "docs");

    public FixtureRepo(bool realMermaid = false)
    {
        Root = Path.Combine(Path.GetTempPath(), "docsbuilder-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, RootLocator.SolutionFile), "");

        var real = RealRepoRoot;
        CopyDir(Path.Combine(real, "docs", "branding"), Path.Combine(Root, "docs", "branding"));
        var mer = Path.Combine(Root, "docs", "vendor", "mermaid");
        Directory.CreateDirectory(mer);
        if (realMermaid)
            File.Copy(Path.Combine(real, "docs", "vendor", "mermaid", "mermaid.min.js"), Path.Combine(mer, "mermaid.min.js"));
        else
            File.WriteAllText(Path.Combine(mer, "mermaid.min.js"), "/* stub mermaid */");
    }

    public static string RealRepoRoot { get; } = FindRealRoot();

    private static string FindRealRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "MimVnaRetrieval.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("MimVnaRetrieval.sln not found above " + AppContext.BaseDirectory);
    }

    public static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }

    public string Path_(string rel) => Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));

    public FixtureRepo Write(string rel, string content)
    {
        var p = Path_(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content, new UTF8Encoding(false));
        return this;
    }

    public FixtureRepo Manifest(P[] pages, C[]? copies = null, string rel = "docs/guide/site.json")
    {
        var obj = new
        {
            pages = pages.Select(p => new { source = p.Source, output = p.Output, title = p.Title, section = p.Section, order = p.Order, sites = p.SiteList }),
            copies = (copies ?? Array.Empty<C>()).Select(c => new { source = c.Source, sites = c.SiteList, target = c.Target }),
        };
        return Write(rel, JsonSerializer.Serialize(obj, new JsonSerializerOptions { WriteIndented = true }));
    }

    public BuildResult Build(Action<BuildOptions>? tweak = null)
    {
        var o = new BuildOptions { OutDir = OutDir, Root = Root, StartDirectory = Root, Now = new DateTime(2026, 12, 4, 10, 0, 0) };
        tweak?.Invoke(o);
        return SiteBuilder.Build(o);
    }

    public string Html(string site, string output) => File.ReadAllText(Path.Combine(OutDir, site, output.Replace('/', Path.DirectorySeparatorChar)));

    public bool Exists(string site, string output) => File.Exists(Path.Combine(OutDir, site, output.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>A simple two-page fixture most tests start from.</summary>
    public static FixtureRepo Simple(bool realMermaid = false)
    {
        var f = new FixtureRepo(realMermaid);
        f.Write("docs/guide/index.md", "# Home\n\nWelcome.\n\n## First part\n\ntext\n\n### Sub part\n\ntext\n");
        f.Manifest(new[] { new P("docs/guide/index.md", "index.html", "Home", "Start", 1) });
        return f;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, true); } catch { /* best effort */ }
    }

    public static string GitOut(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return o.Trim();
    }
}
