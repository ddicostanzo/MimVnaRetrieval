using DocsBuilder;

namespace DocsBuilder.Tests;

public class LinkTests
{
    private static FixtureRepo Two(string aMd, string bMd, string aOut = "a.html", string bOut = "b.html", C[]? copies = null, string[]? aSites = null, string[]? bSites = null)
    {
        var f = new FixtureRepo();
        f.Write("docs/a.md", aMd).Write("docs/b.md", bMd);
        f.Manifest(new[]
        {
            new P("docs/a.md", aOut, "A", "S", 1, aSites ?? Array.Empty<string>()),
            new P("docs/b.md", bOut, "B", "S", 2, bSites ?? Array.Empty<string>()),
        }, copies);
        return f;
    }

    [Fact]
    public void Link_to_page_is_rewritten_to_html_and_keeps_fragment()
    {
        using var f = Two("# A\n\nSee [b](b.md#target-heading).\n", "# B\n\n## Target heading\n");
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        Assert.Contains("<a href=\"b.html#target-heading\">b</a>", f.Html("user", "a.html"));
    }

    [Fact]
    public void Link_without_fragment_is_rewritten()
    {
        using var f = Two("# A\n\n[b](b.md)\n", "# B\n");
        Assert.True(f.Build().Success);
        Assert.Contains("href=\"b.html\"", f.Html("staff", "a.html"));
    }

    [Fact]
    public void Link_respects_manifest_output_path_and_current_page_depth()
    {
        using var f = new FixtureRepo();
        f.Write("README.md", "# Readme\n\n[triage](docs/triage/README.md#top-heading)\n");
        f.Write("docs/triage/README.md", "# Triage\n\n## Top heading\n\n[back](../../README.md)\n");
        f.Manifest(new[]
        {
            new P("README.md", "readme.html", "Readme", "Records", 1),
            new P("docs/triage/README.md", "records/triage/index.html", "Triage", "Records", 2),
        });
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        Assert.Contains("href=\"records/triage/index.html#top-heading\"", f.Html("user", "readme.html"));
        Assert.Contains("href=\"../../readme.html\"", f.Html("user", "records/triage/index.html"));
    }

    [Fact]
    public void Link_to_copied_file_is_rewritten_to_its_target()
    {
        using var f = Two("# A\n\n[job](../examples/x.mimjob) and [tpl](templates/job-template.csv)\n", "# B\n",
            copies: new[] { new C("examples/x.mimjob", "downloads/x.mimjob"), new C("docs/templates/job-template.csv", "downloads/job-template.csv") });
        f.Write("examples/x.mimjob", "#!MIMJOB v1\n").Write("docs/templates/job-template.csv", "a,b\n");
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        var html = f.Html("user", "a.html");
        Assert.Contains("href=\"downloads/x.mimjob\"", html);
        Assert.Contains("href=\"downloads/job-template.csv\"", html);
        Assert.True(f.Exists("user", "downloads/x.mimjob"));
        Assert.Equal("#!MIMJOB v1\n", f.Html("staff", "downloads/x.mimjob"));
    }

    [Fact]
    public void Link_to_copied_file_from_subfolder_page_climbs_to_site_root()
    {
        using var f = new FixtureRepo();
        f.Write("docs/deep.md", "# Deep\n\n[job](../examples/x.mimjob)\n").Write("examples/x.mimjob", "x");
        f.Manifest(new[] { new P("docs/deep.md", "records/deep/index.html", "Deep") }, new[] { new C("examples/x.mimjob", "downloads/x.mimjob") });
        Assert.True(f.Build().Success);
        Assert.Contains("href=\"../../downloads/x.mimjob\"", f.Html("user", "records/deep/index.html"));
    }

    [Fact]
    public void Fragment_only_link_must_match_a_heading_id_including_explicit_ids()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n\n[x](#custom-id) [y](#auto-heading)\n\n## Auto heading\n\n## Another {#custom-id}\n");
        f.Manifest(new[] { new P("docs/a.md", "a.html", "A") });
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        var html = f.Html("user", "a.html");
        Assert.Contains("id=\"custom-id\"", html);
        Assert.Contains("href=\"#custom-id\"", html);
    }

    [Fact]
    public void External_links_stay_as_they_are()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n\n[web](https://example.org/x?y=1#z) [mail](mailto:a@example.org) <http://example.org/auto>\n");
        f.Manifest(new[] { new P("docs/a.md", "a.html", "A") });
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        var html = f.Html("user", "a.html");
        Assert.Contains("<a href=\"https://example.org/x?y=1#z\">web</a>", html);
        Assert.Contains("<a href=\"mailto:a@example.org\">mail</a>", html);
        Assert.Contains("<a href=\"http://example.org/auto\">", html);
    }

    [Fact]
    public void Cross_site_link_is_an_error_naming_file_line_and_site()
    {
        using var f = Two("# A\n\nline\n\nSee [staff only](b.md).\n", "# B\n", aSites: new[] { "user" }, bSites: new[] { "staff" });
        var r = f.Build();
        Assert.False(r.Success);
        var e = Assert.Single(r.Errors);
        Assert.Equal("docs/a.md", e.File);
        Assert.Equal(5, e.Line);
        Assert.Contains("link to docs/b.md is not in the user site", e.Message);
        Assert.StartsWith("docs/a.md:5: ", e.ToString());
    }

    [Fact]
    public void Link_to_copy_that_is_not_in_the_same_site_is_an_error()
    {
        using var f = Two("# A\n\n[vendor](vendor/spec.html)\n", "# B\n", copies: new[] { new C("docs/vendor/spec.html", "vendor/spec.html", "staff") }, aSites: new[] { "user" });
        f.Write("docs/vendor/spec.html", "<html></html>");
        var r = f.Build();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.File == "docs/a.md" && e.Line == 3 && e.Message.Contains("is not in the user site"));
    }

    [Fact]
    public void Link_to_a_repo_file_that_is_neither_page_nor_copy_is_an_error()
    {
        using var f = Two("# A\n\n[x](../src/thing.cs)\n", "# B\n");
        f.Write("src/thing.cs", "class X {}");
        var r = f.Build();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.Line == 3 && e.Message.Contains("link to src/thing.cs is not in the user site"));
    }

    [Fact]
    public void Missing_anchor_is_an_error_with_file_and_line()
    {
        using var f = Two("# A\n\n\n\n[b](b.md#nope)\n", "# B\n\n## Real\n");
        var r = f.Build();
        Assert.False(r.Success);
        var e = r.Errors.First();
        Assert.Equal("docs/a.md", e.File);
        Assert.Equal(5, e.Line);
        Assert.Contains("nope", e.Message);
        Assert.Contains("docs/b.md", e.Message);
    }

    [Fact]
    public void Missing_anchor_in_the_same_page_is_an_error()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n\n[x](#missing)\n");
        f.Manifest(new[] { new P("docs/a.md", "a.html", "A") });
        var r = f.Build();
        Assert.Contains(r.Errors, e => e.Line == 3 && e.Message.Contains("#missing"));
    }

    [Fact]
    public void Relative_image_must_be_a_copied_file_and_is_rewritten()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n\n![shot](pics/s.png)\n").Write("docs/pics/s.png", "png");
        f.Manifest(new[] { new P("docs/a.md", "a.html", "A") }, new[] { new C("docs/pics/s.png", "downloads/s.png") });
        Assert.True(f.Build().Success);
        Assert.Contains("src=\"downloads/s.png\"", f.Html("user", "a.html"));
    }

    [Fact]
    public void External_image_is_an_error_because_the_site_is_offline()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n\n![x](https://example.org/x.png)\n");
        f.Manifest(new[] { new P("docs/a.md", "a.html", "A") });
        var r = f.Build();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.Line == 3 && e.Message.Contains("external"));
    }

    // ---- raw HTML links (G2a-2) ----

    private static FixtureRepo One(string md)
    {
        var f = new FixtureRepo();
        f.Write("docs/a.md", md);
        f.Manifest(new[] { new P("docs/a.md", "a.html", "A") });
        return f;
    }

    [Fact]
    public void Raw_html_anchor_link_to_a_missing_anchor_is_an_error_naming_page_line_and_anchor()
    {
        using var f = One("# A\n\ntext\n\n<a href=\"#missing\">jump</a>\n");
        var r = f.Build();
        Assert.False(r.Success);
        var e = Assert.Single(r.Errors);
        Assert.Equal("docs/a.md", e.File);
        Assert.Equal(5, e.Line);
        Assert.Contains("#missing", e.Message);
    }

    [Fact]
    public void Raw_html_anchor_link_inside_a_paragraph_to_a_missing_anchor_is_an_error()
    {
        using var f = One("# A\n\nsee <a href=\"#gone\">this</a> now\n");
        var r = f.Build();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.File == "docs/a.md" && e.Line == 3 && e.Message.Contains("#gone"));
    }

    [Fact]
    public void Raw_html_anchor_link_to_heading_attribute_and_raw_html_ids_builds()
    {
        using var f = One(
            "# A\n\n## Auto heading\n\n## Other {#custom-id}\n\n<a id=\"raw-id\"></a>\n\n<a name='raw-name'>x</a>\n\n" +
            "<a href=\"#auto-heading\">1</a> <a href=\"#custom-id\">2</a> <a href=\"#raw-id\">3</a> <a href=\"#raw-name\">4</a>\n");
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        Assert.Contains("href=\"#raw-id\"", f.Html("user", "a.html"));
    }

    // W1-3: a browser jumps to an id on any element, or to name on <a> only; text inside a quoted value is not an attribute.
    [Theory]
    [InlineData("<a name=\"x\"></a>")]
    [InlineData("<A NAME=x></A>")]
    [InlineData("<span id=\"x\">t</span>")]
    [InlineData("<span data-x=\"1\" id='x'>t</span>")]
    [InlineData("<a title=\"a > b\" id=\"x\"></a>")]
    [InlineData("<a title=\"name=y\" name=\"x\"></a>")]
    public void Raw_html_id_on_any_tag_and_name_on_a_are_anchors(string target)
    {
        using var f = One("# A\n\n" + target + "\n\n<a href=\"#x\">go</a>\n\n[md](#x)\n");
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
    }

    [Theory]
    [InlineData("<input name=\"x\">")]
    [InlineData("<meta name=\"x\">")]
    [InlineData("<div name='x'>t</div>")]
    [InlineData("<span title=\"a id=x\">t</span>")]
    [InlineData("<span title='name=x'>t</span>")]
    [InlineData("<a title=\"id=x\">t</a>")]
    [InlineData("<span data-id=\"x\">t</span>")]
    public void Raw_html_name_off_a_and_text_inside_quoted_values_are_not_anchors(string target)
    {
        using var f = One("# A\n\n" + target + "\n\n<a href=\"#x\">go</a>\n");
        var r = f.Build();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.File == "docs/a.md" && e.Line == 5 && e.Message.Contains("'#x' not found"));
    }

    [Theory]
    [InlineData("<map name=\"m\"><area href=\"#missing\" alt=\"x\"></map>", "'#missing' not found")]
    [InlineData("<map name=\"m\"><area href=\"b.md\" alt=\"x\"></map>", "Markdown link syntax")]
    [InlineData("<map name=\"m\"><area alt=\"x\" href='//example.org/'></map>", "https:")]
    public void Raw_html_area_href_is_checked_like_a_href(string raw, string message)
    {
        using var f = One("# A\n\ntext\n\n" + raw + "\n");
        var r = f.Build();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.File == "docs/a.md" && e.Line == 5 && e.Message.Contains(message));
    }

    [Fact]
    public void Raw_html_href_text_inside_a_quoted_value_is_not_a_link()
    {
        using var f = One("# A\n\n<a title=\"href=#missing\" href=\"#\">top</a>\n");
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
    }

    [Fact]
    public void Raw_html_anchor_in_a_multi_line_html_block_reports_the_line_of_the_tag()
    {
        using var f = One("# A\n\n<div>\n<p>x</p>\n<a href=\"#nowhere\">z</a>\n</div>\n");
        var r = f.Build();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.File == "docs/a.md" && e.Line == 5 && e.Message.Contains("#nowhere"));
    }

    [Theory]
    [InlineData("<a href=\"b.md\">b</a>")]
    [InlineData("<a href=\"b.md#real\">b</a>")]
    [InlineData("<a href='../x/page.html'>b</a>")]
    [InlineData("<a href=downloads/x.csv>b</a>")]
    [InlineData("<a href=\"?q=1\">b</a>")]
    public void Raw_html_relative_link_is_an_error_telling_the_author_to_use_markdown_syntax(string raw)
    {
        using var f = One("# A\n\ntext\n\n" + raw + "\n");
        f.Write("docs/b.md", "# B\n\n## Real\n");
        var r = f.Build();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.File == "docs/a.md" && e.Line == 5 && e.Message.Contains("Markdown link syntax"));
    }

    [Theory]
    [InlineData("<a href=\"https://example.org/x?y=1#z\">w</a>")]
    [InlineData("<a href=\"http://example.org/\">w</a>")]
    [InlineData("<a href=\"mailto:a@example.org\">m</a>")]
    [InlineData("<a href=\"HTTPS://example.org/\">w</a>")]
    [InlineData("<a href=\"#\">top</a>")]
    public void Raw_html_external_mailto_and_bare_hash_links_build(string raw)
    {
        using var f = One("# A\n\n" + raw + "\n");
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
    }

    // W1-2: a protocol-relative link has no scheme, so it breaks when the site is opened from disk.
    [Theory]
    [InlineData("<a href=\"//example.org/x\">w</a>")]
    [InlineData("<a href='//example.org/'>w</a>")]
    public void Raw_html_protocol_relative_link_is_an_error(string raw)
    {
        using var f = One("# A\n\ntext\n\n" + raw + "\n");
        var r = f.Build();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.File == "docs/a.md" && e.Line == 5 && e.Message.Contains("https:"));
    }

    [Fact]
    public void Raw_html_link_in_a_code_span_or_fenced_block_is_not_checked()
    {
        using var f = One(
            "# A\n\nWrite `<a href=\"#missing\">x</a>` or `<a href=\"b.md\">y</a>` in a page.\n\n" +
            "```html\n<a href=\"#missing\">x</a>\n<a href=\"other.md\">y</a>\n```\n\n    <a href=\"#indented-code\">z</a>\n");
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
    }

    [Fact]
    public void Raw_html_anchor_on_another_page_links_only_through_markdown_syntax_and_sees_raw_ids()
    {
        using var f = Two("# A\n\n[b](b.md#raw-target)\n", "# B\n\n<a name=\"raw-target\"></a>\n");
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        Assert.Contains("href=\"b.html#raw-target\"", f.Html("user", "a.html"));
    }
}
