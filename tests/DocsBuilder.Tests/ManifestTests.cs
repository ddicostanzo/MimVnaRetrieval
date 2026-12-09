using DocsBuilder;

namespace DocsBuilder.Tests;

public class ManifestTests
{
    [Fact]
    public void Missing_page_source_is_an_error_naming_the_manifest_line()
    {
        using var f = new FixtureRepo();
        f.Manifest(new[] { new P("docs/ghost.md", "ghost.html", "Ghost") });
        var r = f.Build();
        Assert.False(r.Success);
        var e = Assert.Single(r.Errors);
        Assert.Equal("docs/guide/site.json", e.File);
        Assert.True(e.Line > 0);
        Assert.Contains("docs/ghost.md", e.Message);
        Assert.Contains("not found", e.Message);
    }

    [Fact]
    public void Missing_copy_source_is_an_error()
    {
        using var f = FixtureRepo.Simple();
        f.Manifest(new[] { new P("docs/guide/index.md", "index.html", "Home") }, new[] { new C("examples/none.mimjob", "downloads/none.mimjob") });
        var r = f.Build();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.File == "docs/guide/site.json" && e.Line > 0 && e.Message.Contains("examples/none.mimjob"));
    }

    [Fact]
    public void Duplicate_output_path_in_one_site_is_an_error()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n").Write("docs/b.md", "# B\n");
        f.Manifest(new[] { new P("docs/a.md", "same.html", "A"), new P("docs/b.md", "same.html", "B") });
        var r = f.Build();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.Message.Contains("duplicate output path") && e.Message.Contains("same.html") && e.Line > 0);
        Assert.False(Directory.Exists(Path.Combine(f.OutDir, "user")));
    }

    [Fact]
    public void Duplicate_output_between_a_page_and_a_copy_is_an_error()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n").Write("x.txt", "x");
        f.Manifest(new[] { new P("docs/a.md", "same.html", "A") }, new[] { new C("x.txt", "same.html") });
        Assert.Contains(f.Build().Errors, e => e.Message.Contains("duplicate output path"));
    }

    [Fact]
    public void Same_output_path_in_different_sites_is_fine()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n").Write("docs/b.md", "# B\n");
        f.Manifest(new[] { new P("docs/a.md", "same.html", "A", "S", 1, "user"), new P("docs/b.md", "same.html", "B", "S", 1, "staff") });
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        Assert.Contains("<h1 id=\"a\">A</h1>", f.Html("user", "same.html"));
        Assert.Contains("<h1 id=\"b\">B</h1>", f.Html("staff", "same.html"));
    }

    [Fact]
    public void Unknown_site_name_and_bad_output_paths_are_errors()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n").Write("docs/b.md", "# B\n").Write("docs/c.md", "# C\n").Write("docs/d.md", "# D\n");
        f.Manifest(new[]
        {
            new P("docs/a.md", "a.html", "A", "S", 1, "everyone"),
            new P("docs/b.md", "../escape.html", "B", "S", 1, "user"),
            new P("docs/c.md", "assets/x.html", "C", "S", 1, "user"),
            new P("docs/d.md", "noext", "D", "S", 1, "user"),
        });
        var r = f.Build();
        Assert.Equal(4, r.Errors.Count(e => e.File == "docs/guide/site.json"));
        Assert.Contains(r.Errors, e => e.Message.Contains("everyone"));
    }

    [Fact]
    public void Same_source_listed_twice_for_one_site_is_an_error()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n");
        f.Manifest(new[] { new P("docs/a.md", "a.html", "A"), new P("docs/a.md", "a2.html", "A again") });
        Assert.Contains(f.Build().Errors, e => e.Message.Contains("listed twice"));
    }

    [Fact]
    public void Invalid_json_is_an_error_with_a_line()
    {
        using var f = new FixtureRepo();
        f.Write("docs/guide/site.json", "{\n  \"pages\": [\n    { oops }\n  ]\n}\n");
        var r = f.Build();
        var e = Assert.Single(r.Errors);
        Assert.Equal("docs/guide/site.json", e.File);
        Assert.Equal(3, e.Line);
    }

    [Fact]
    public void Missing_manifest_is_an_error()
    {
        using var f = new FixtureRepo();
        var r = f.Build();
        Assert.Contains(r.Errors, e => e.Message.Contains("manifest") && e.Message.Contains("not found"));
    }

    [Fact]
    public void Manifest_option_overrides_the_default_location_and_paths_stay_relative_to_root()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n");
        f.Manifest(new[] { new P("docs/a.md", "index.html", "A") }, rel: "other/my-site.json");
        var r = f.Build(o => o.ManifestPath = "other/my-site.json");
        Assert.True(r.Success, string.Join("\n", r.Errors));
        Assert.True(f.Exists("user", "index.html"));
    }

    [Fact]
    public void The_manifest_may_say_site_instead_of_sites_for_a_copy()
    {
        using var f = FixtureRepo.Simple();
        f.Write("x.txt", "x");
        f.Write("docs/guide/site.json", """
        { "pages": [ { "source": "docs/guide/index.md", "output": "index.html", "title": "Home", "section": "Start", "order": 1, "sites": ["user","staff"] } ],
          "copies": [ { "source": "x.txt", "site": "staff", "target": "downloads/x.txt" } ] }
        """);
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        Assert.True(f.Exists("staff", "downloads/x.txt"));
        Assert.False(f.Exists("user", "downloads/x.txt"));
    }

    [Fact]
    public void Sites_contain_only_their_own_pages()
    {
        using var f = new FixtureRepo();
        f.Write("docs/u.md", "# U\n").Write("docs/s.md", "# S\n").Write("docs/both.md", "# Both\n");
        f.Manifest(new[]
        {
            new P("docs/both.md", "index.html", "Both", "G", 1),
            new P("docs/u.md", "u.html", "User only", "G", 2, "user"),
            new P("docs/s.md", "s.html", "Staff only", "G", 3, "staff"),
        });
        Assert.True(f.Build().Success);
        Assert.True(f.Exists("user", "u.html"));
        Assert.False(f.Exists("user", "s.html"));
        Assert.True(f.Exists("staff", "s.html"));
        Assert.False(f.Exists("staff", "u.html"));
    }
}
