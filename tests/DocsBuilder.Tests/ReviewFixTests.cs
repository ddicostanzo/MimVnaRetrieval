using DocsBuilder;

namespace DocsBuilder.Tests;

/// <summary>Findings from the pre-merge code review of the documentation site.</summary>
public class ReviewFixTests
{
    [Fact]
    public void Two_types_with_the_same_file_name_are_a_build_error_not_a_crash()
    {
        using var f = FixtureRepo.Simple();
        f.Write("dup.xml",
            "<?xml version=\"1.0\"?><doc><assembly><name>Demo</name></assembly><members>" +
            "<member name=\"T:Ns1.Widget\"><summary>One.</summary></member>" +
            "<member name=\"T:Ns2.Widget\"><summary>Two.</summary></member>" +
            "</members></doc>");
        var r = f.Build(o => o.XmlDocPath = Path.Combine(f.Root, "dup.xml"));
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.Message.Contains("would both be written to api/"));
    }

    [Theory]
    [InlineData("faq?.html")]
    [InlineData("notes:v2.html")]
    [InlineData("a*b.html")]
    [InlineData("dir/x|y.html")]
    public void Output_path_with_an_invalid_character_inside_a_segment_is_a_manifest_error(string output)
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n");
        f.Manifest(new[] { new P("docs/a.md", output, "A") });
        var r = f.Build();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.File == "docs/guide/site.json" && e.Message.Contains("invalid characters"));
    }

    [Theory]
    [InlineData("<img src=\"assets/x.png\" srcset=\"https://cdn.example.org/x.png 2x\">")]
    [InlineData("<img src=\"assets/x.png\" srcset=\"assets/a.png 1x, //cdn.example.org/b.png 2x\">")]
    [InlineData("<video poster=\"https://example.org/p.png\"></video>")]
    [InlineData("<object data=\"https://example.org/x.swf\"></object>")]
    [InlineData("<svg><image href=\"https://example.org/x.png\"/></svg>")]
    [InlineData("<svg><use xlink:href=\"//example.org/s.svg#i\"/></svg>")]
    public void Other_raw_html_that_loads_external_content_fails_the_build(string raw)
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n\n" + raw + "\n");
        f.Manifest(new[] { new P("docs/a.md", "index.html", "A") });
        var r = f.Build();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.File == "docs/a.md");
    }

    // G2a-3: pins the offline scan for the element/attribute pairs that load content without src=.
    [Theory]
    [InlineData("<object data=//cdn.example.org/x.swf></object>")]
    [InlineData("<embed src=\"https://example.org/x.swf\">")]
    [InlineData("<picture><source srcset=\"a.png 1x, https://x.example.org/b.png 2x\"></picture>")]
    public void Object_embed_and_source_pointing_outside_the_site_fail_the_build(string raw)
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n\n" + raw + "\n");
        f.Manifest(new[] { new P("docs/a.md", "index.html", "A") });
        var r = f.Build();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.File == "docs/a.md" && e.Message.Contains("external resource"));
    }

    [Theory]
    [InlineData("{\"pages\": null}")]
    [InlineData("{\"pages\": [null]}")]
    [InlineData("{\"copies\": null, \"pages\": []}")]
    [InlineData("{\"pages\": [{\"source\": \"docs/a.md\", \"output\": \"a.html\", \"title\": \"A\", \"sites\": null}]}")]
    [InlineData("{\"copies\": [null], \"pages\": []}")]
    [InlineData("{\"copies\": [{\"source\": \"x.txt\", \"target\": \"x.txt\", \"sites\": null}], \"pages\": []}")]
    public void Null_collections_and_entries_in_the_manifest_are_errors_not_crashes(string json)
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n").Write("x.txt", "x");
        f.Write("docs/guide/site.json", json);
        var r = f.Build();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.File == "docs/guide/site.json");
    }

    [Fact]
    public void Unreadable_manifest_is_an_error_not_a_crash()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n");
        f.Manifest(new[] { new P("docs/a.md", "index.html", "A") });
        var manifest = Path.Combine(f.Root, "docs", "guide", "site.json");
        using (new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var r = f.Build();
            Assert.False(r.Success);
            Assert.Contains(r.Errors, e => e.File == "docs/guide/site.json" && e.Message.Contains("cannot read"));
        }
    }

    [Fact]
    public void Mermaid_fence_language_is_matched_ignoring_case()
    {
        using var f = new FixtureRepo();
        f.Write("docs/d.md", "# D\n\n```Mermaid\ngraph TD\n  A --> B\n```\n");
        f.Manifest(new[] { new P("docs/d.md", "index.html", "D") });
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        var html = f.Html("user", "index.html");
        Assert.Contains("<pre class=\"mermaid\">", html);
        Assert.Contains("mermaid.min.js", html);
    }
}
