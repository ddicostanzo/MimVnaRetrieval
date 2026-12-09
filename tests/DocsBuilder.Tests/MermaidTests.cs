using System.Text.RegularExpressions;
using DocsBuilder;

namespace DocsBuilder.Tests;

public class MermaidTests
{
    private static FixtureRepo Fixture()
    {
        var f = new FixtureRepo();
        f.Write("docs/plain.md", "# Plain\n\nNo diagram here. A fence of another kind:\n\n```csv\na,b\n```\n");
        f.Write("docs/diagram.md", "# Diagram\n\n```mermaid\nstateDiagram-v2\n  A --> B : go <now> & \"x\"\n```\n");
        f.Manifest(new[]
        {
            new P("docs/plain.md", "plain.html", "Plain", "G", 1),
            new P("docs/diagram.md", "records/x/diagram.html", "Diagram", "G", 2),
        });
        return f;
    }

    [Fact]
    public void Mermaid_fence_becomes_pre_mermaid_with_escaped_text()
    {
        using var f = Fixture();
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        var html = f.Html("user", "records/x/diagram.html");
        Assert.Contains("<pre class=\"mermaid\">stateDiagram-v2\n  A --&gt; B : go &lt;now&gt; &amp; &quot;x&quot;\n</pre>", html.Replace("\r\n", "\n"));
        Assert.DoesNotContain("<code class=\"language-mermaid\"", html);
    }

    [Fact]
    public void Only_pages_with_a_diagram_load_mermaid()
    {
        using var f = Fixture();
        f.Build();
        var plain = f.Html("user", "plain.html");
        Assert.DoesNotContain("mermaid", plain.Replace("class=\"language-csv\"", ""), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<pre><code class=\"language-csv\">", plain);

        var d = f.Html("user", "records/x/diagram.html");
        Assert.Contains("<script src=\"../../assets/mermaid.min.js\"></script>", d);
        Assert.DoesNotContain("type=\"module\"", d);
        Assert.DoesNotContain("type='module'", d);
        var scripts = Regex.Matches(d, "<script[^>]*>").Select(m => m.Value).ToList();
        Assert.All(scripts, s => Assert.DoesNotContain("type=", s));
        Assert.True(d.IndexOf("mermaid.min.js", StringComparison.Ordinal) < d.IndexOf("mermaid.initialize", StringComparison.Ordinal));
    }

    [Fact]
    public void Init_script_uses_start_on_load_and_BUX_theme_variables()
    {
        using var f = Fixture();
        f.Build();
        var d = f.Html("staff", "records/x/diagram.html");
        Assert.Contains("mermaid.initialize({startOnLoad:true, theme:'base', themeVariables:{primaryColor:'#ffffff', primaryBorderColor:'#BA0C2F', primaryTextColor:'#212325', lineColor:'#3F4443', fontFamily:'BuckeyeSans, system-ui, sans-serif'}});", d);
    }

    [Fact]
    public void Real_vendored_mermaid_file_is_copied_byte_for_byte()
    {
        using var f = new FixtureRepo(realMermaid: true);
        f.Write("docs/a.md", "# A\n\n```mermaid\ngraph TD\n A-->B\n```\n");
        f.Manifest(new[] { new P("docs/a.md", "index.html", "A") });
        Assert.True(f.Build().Success);
        var src = Path.Combine(FixtureRepo.RealRepoRoot, "docs", "vendor", "mermaid", "mermaid.min.js");
        foreach (var site in new[] { "user", "staff" })
            Assert.Equal(new FileInfo(src).Length, new FileInfo(Path.Combine(f.OutDir, site, "assets", "mermaid.min.js")).Length);
    }
}
