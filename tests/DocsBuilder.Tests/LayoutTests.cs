using System.Net;
using System.Text.RegularExpressions;
using DocsBuilder;

namespace DocsBuilder.Tests;

public class LayoutTests
{
    private static string Text(string html) => WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", ""));

    private static FixtureRepo Multi()
    {
        var f = new FixtureRepo();
        f.Write("docs/index.md", "# Home\n\n## Alpha\n\n### Alpha one\n\n## Beta\n");
        f.Write("docs/b.md", "# B\n").Write("docs/c.md", "# C\n").Write("docs/s.md", "# S\n").Write("docs/d.md", "# D\n");
        f.Manifest(new[]
        {
            new P("docs/index.md", "index.html", "Home", "Start", 1),
            new P("docs/c.md", "records/c/index.html", "Page C", "Records", 20),
            new P("docs/b.md", "records/b/index.html", "Page B", "Records", 10),
            new P("docs/s.md", "staff-only.html", "Staff secret", "Records", 5, "staff"),
            new P("docs/d.md", "d.html", "Page D", "Extra", 30),
        });
        return f;
    }

    [Fact]
    public void Every_page_has_navbar_header_toc_sidebar_and_footer()
    {
        using var f = Multi();
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        foreach (var (site, page) in new[] { ("user", "index.html"), ("staff", "index.html"), ("user", "records/b/index.html"), ("staff", "staff-only.html") })
        {
            var html = f.Html(site, page);
            var up = string.Concat(Enumerable.Repeat("../", page.Count(c => c == '/')));
            Assert.Contains($"<header class=\"osu-navbar\"><img src=\"{up}assets/osu-navbar.svg\" alt=\"The Ohio State University\"></header>", html);
            Assert.Contains("<span class=\"site-title\">MimVnaRetrieval</span>", html);
            Assert.Contains("<span class=\"site-subtitle\">Radiation Oncology</span>", html);
            Assert.Contains("MimVnaRetrieval · Radiation Oncology", Text(Regex.Match(html, "<div class=\"site-header\">.*?</div>", RegexOptions.Singleline).Value));
            Assert.Contains("<nav class=\"sidebar\"", html);
            Assert.Contains("<main class=\"content\">", html);
            Assert.Contains("<div class=\"layout\">", html);
            Assert.Contains($"href=\"{up}assets/docs.css\"", html);
            Assert.Contains($"href=\"{up}assets/favicon.ico\"", html);
            Assert.Matches(@"<footer class=""site-footer""><div class=""inner"">Built \d{4}-\d{2}-\d{2} from (\w{7,}|unknown commit)</div></footer>", html);
        }
    }

    [Fact]
    public void Footer_uses_the_supplied_local_date()
    {
        using var f = Multi();
        f.Build();
        Assert.Contains("Built 2026-12-04 from ", f.Html("user", "index.html"));
    }

    [Fact]
    public void Sidebar_lists_only_this_sites_pages_grouped_by_section_and_sorted_by_order()
    {
        using var f = Multi();
        Assert.True(f.Build().Success);
        var user = Regex.Match(f.Html("user", "index.html"), "<nav class=\"sidebar\".*?</nav>", RegexOptions.Singleline).Value;
        Assert.DoesNotContain("Staff secret", user);
        var titles = Regex.Matches(user, "<a [^>]*>([^<]*)</a>").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(new[] { "Home", "Page B", "Page C", "Page D" }, titles);
        var groups = Regex.Matches(user, "<h2>([^<]*)</h2>").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(new[] { "Start", "Records", "Extra" }, groups);

        var staff = Regex.Match(f.Html("staff", "index.html"), "<nav class=\"sidebar\".*?</nav>", RegexOptions.Singleline).Value;
        Assert.Contains("Staff secret", staff);
        Assert.Equal(new[] { "Home", "Staff secret", "Page B", "Page C", "Page D" }, Regex.Matches(staff, "<a [^>]*>([^<]*)</a>").Select(m => m.Groups[1].Value));
    }

    [Fact]
    public void Sidebar_links_are_relative_to_the_current_page_and_mark_the_current_page()
    {
        using var f = Multi();
        f.Build();
        var html = f.Html("user", "records/b/index.html");
        Assert.Contains("<a href=\"../../index.html\">Home</a>", html);
        Assert.Contains("<a href=\"index.html\" aria-current=\"page\">Page B</a>", html);
        Assert.Contains("<a href=\"../c/index.html\">Page C</a>", html);
        Assert.Single(Regex.Matches(html, "aria-current=\"page\""));
    }

    [Fact]
    public void Toc_lists_h2_and_h3_headings_with_links()
    {
        using var f = Multi();
        f.Build();
        var html = f.Html("user", "index.html");
        var toc = Regex.Match(html, "<div class=\"toc\">.*?</div>\\s*(?=<h1|<h2)", RegexOptions.Singleline).Value;
        Assert.Contains("<div class=\"toc-title\">On this page</div>", toc);
        Assert.Contains("<a href=\"#alpha\">Alpha</a>", toc);
        Assert.Contains("<a href=\"#alpha-one\">Alpha one</a>", toc);
        Assert.Contains("<a href=\"#beta\">Beta</a>", toc);
        Assert.DoesNotContain(">Home<", toc);
        Assert.True(html.IndexOf("class=\"toc\"", StringComparison.Ordinal) > html.IndexOf("<main class=\"content\">", StringComparison.Ordinal));
    }

    [Fact]
    public void Page_title_is_in_the_head_and_encoded()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n");
        f.Manifest(new[] { new P("docs/a.md", "a.html", "Tom & <Jerry>") });
        f.Build();
        Assert.Contains("<title>Tom &amp; &lt;Jerry&gt; | MimVnaRetrieval</title>", f.Html("user", "a.html"));
    }

    [Fact]
    public void Advanced_extensions_give_tables_and_explicit_heading_ids()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n\n## Custom {#my-anchor}\n\n| h1 | h2 |\n|---|---|\n| a | b |\n");
        f.Manifest(new[] { new P("docs/a.md", "a.html", "A") });
        Assert.True(f.Build().Success);
        var html = f.Html("user", "a.html");
        Assert.Contains("<h2 id=\"my-anchor\">Custom</h2>", html);
        Assert.Contains("<table>", html);
        Assert.Contains("href=\"#my-anchor\"", html);
    }

    [Fact]
    public void Assets_are_copied_into_each_site_and_css_font_urls_resolve()
    {
        using var f = Multi();
        Assert.True(f.Build().Success);
        foreach (var site in new[] { "user", "staff" })
        {
            foreach (var a in new[] { "docs.css", "osu-navbar.svg", "osu-horiz-gray.svg", "favicon.ico", "mermaid.min.js" })
                Assert.True(f.Exists(site, "assets/" + a), $"{site}/assets/{a}");
            var css = f.Html(site, "assets/docs.css");
            var urls = Regex.Matches(css, @"url\(\s*[""']?([^""')]+)").Select(m => m.Groups[1].Value).ToList();
            Assert.NotEmpty(urls);
            foreach (var u in urls) Assert.True(f.Exists(site, "assets/" + u), $"{site}: {u}");
        }
    }

    [Fact]
    public void Missing_branding_asset_is_an_error()
    {
        using var f = Multi();
        File.Delete(f.Path_("docs/branding/favicon.ico"));
        var r = f.Build();
        Assert.Contains(r.Errors, e => e.Message.Contains("favicon.ico"));
    }

    [Fact]
    public void Pages_are_written_as_utf8_without_bom_with_charset_meta()
    {
        using var f = Multi();
        f.Build();
        var bytes = File.ReadAllBytes(Path.Combine(f.OutDir, "user", "index.html"));
        Assert.NotEqual(0xEF, bytes[0]);
        Assert.Contains("<meta charset=\"utf-8\">", f.Html("user", "index.html"));
    }
}
