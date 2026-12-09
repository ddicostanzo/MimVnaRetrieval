using System.Text.RegularExpressions;
using DocsBuilder;

namespace DocsBuilder.Tests;

public class OutputTests
{
    private static FixtureRepo Rich()
    {
        var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n\n[ext](https://example.org/) <https://example.org/auto>\n\n```mermaid\ngraph TD\n  A-->B\n```\n\n```\nsrc=\"https://not-a-real-attribute.example\"\n```\n");
        f.Manifest(new[] { new P("docs/a.md", "index.html", "A") });
        return f;
    }

    [Fact]
    public void Generated_output_has_no_external_url_in_src_link_href_css_url_or_import()
    {
        using var f = Rich();
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        var files = Directory.GetFiles(f.OutDir, "*.html", SearchOption.AllDirectories).Concat(Directory.GetFiles(f.OutDir, "*.css", SearchOption.AllDirectories)).ToList();
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var t = File.ReadAllText(file);
            Assert.DoesNotMatch(@"(?i)\bsrc\s*=\s*[""']?\s*(https?:)?//", t);
            Assert.DoesNotMatch(@"(?is)<link\b[^>]*\bhref\s*=\s*[""']?\s*(https?:)?//", t);
            Assert.DoesNotMatch(@"(?i)url\(\s*[""']?\s*(https?:)?//", t);
            Assert.DoesNotMatch(@"(?i)@import", t);
            Assert.DoesNotMatch(@"(?i)<script[^>]*type\s*=\s*[""']?module", t);
        }
        Assert.Contains("<a href=\"https://example.org/\">ext</a>", f.Html("user", "index.html"));
    }

    [Theory]
    [InlineData("<img src=\"https://example.org/x.png\">")]
    [InlineData("<script src=\"//cdn.example.org/x.js\"></script>")]
    [InlineData("<link rel=\"stylesheet\" href=\"https://example.org/x.css\">")]
    [InlineData("<style>@import url(https://example.org/x.css);</style>")]
    [InlineData("<style>a{background:url(https://example.org/x.png)}</style>")]
    [InlineData("<script type=\"module\">import x from './x.js'</script>")]
    public void Raw_html_that_pulls_in_an_external_resource_fails_the_build(string raw)
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n\n" + raw + "\n");
        f.Manifest(new[] { new P("docs/a.md", "index.html", "A") });
        var r = f.Build();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.File == "docs/a.md");
    }

    [Fact]
    public void Failed_build_leaves_previous_output_untouched_and_no_temp_folder()
    {
        using var f = FixtureRepo.Simple();
        Assert.True(f.Build().Success);
        File.WriteAllText(Path.Combine(f.OutDir, "user", "marker.txt"), "old");
        File.WriteAllText(Path.Combine(f.OutDir, "keep.txt"), "unrelated");
        var before = f.Html("user", "index.html");

        f.Write("docs/guide/index.md", "# Home\n\n[bad](nowhere.md)\n");
        var r = f.Build();
        Assert.False(r.Success);

        Assert.Equal("old", File.ReadAllText(Path.Combine(f.OutDir, "user", "marker.txt")));
        Assert.Equal(before, f.Html("user", "index.html"));
        Assert.True(Directory.Exists(Path.Combine(f.OutDir, "staff")));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(f.OutDir)!, "docs.tmp-*"));
    }

    [Fact]
    public void Successful_build_replaces_old_sites_keeps_unrelated_files_and_removes_temp()
    {
        using var f = FixtureRepo.Simple();
        Directory.CreateDirectory(Path.Combine(f.OutDir, "user"));
        File.WriteAllText(Path.Combine(f.OutDir, "user", "stale.html"), "stale");
        File.WriteAllText(Path.Combine(f.OutDir, "keep.txt"), "unrelated");
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        Assert.False(f.Exists("user", "stale.html"));
        Assert.True(f.Exists("user", "index.html"));
        Assert.True(f.Exists("staff", "index.html"));
        Assert.Equal("unrelated", File.ReadAllText(Path.Combine(f.OutDir, "keep.txt")));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(f.OutDir)!, "docs.tmp-*"));
    }

    [Fact]
    public void Failed_first_build_creates_no_output_folder()
    {
        using var f = FixtureRepo.Simple();
        f.Write("docs/guide/index.md", "# Home\n\n[bad](nowhere.md)\n");
        Assert.False(f.Build().Success);
        Assert.False(Directory.Exists(f.OutDir));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(f.OutDir)!, "docs.tmp-*"));
    }
}

public class CommitFooterTests
{
    private static string Footer(string html) => Regex.Match(html, @"Built \d{4}-\d{2}-\d{2} from [^<]+").Value;

    [Fact]
    public void Non_git_root_gives_unknown_commit_and_the_build_succeeds()
    {
        using var f = FixtureRepo.Simple();
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        Assert.Equal("Built 2026-12-04 from unknown commit", Footer(f.Html("user", "index.html")));
        Assert.Equal("unknown commit", r.Commit);
    }

    [Fact]
    public void Missing_git_executable_gives_unknown_commit()
    {
        using var f = FixtureRepo.Simple();
        var r = f.Build(o => o.GitExecutable = Path.Combine(f.Root, "no-such-git.exe"));
        Assert.True(r.Success);
        Assert.Contains("from unknown commit", f.Html("staff", "index.html"));
    }

    [Fact]
    public void Git_repo_root_shows_the_short_sha()
    {
        using var f = FixtureRepo.Simple();
        FixtureRepo.GitOut(f.Root, "init", "-q");
        FixtureRepo.GitOut(f.Root, "add", "-A");
        FixtureRepo.GitOut(f.Root, "-c", "user.name=t", "-c", "user.email=t@example.org", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "x");
        var sha = FixtureRepo.GitOut(f.Root, "rev-parse", "--short", "HEAD");
        Assert.Matches(@"^\w{7,}$", sha);
        var r = f.Build();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        Assert.Equal($"Built 2026-12-04 from {sha}", Footer(f.Html("user", "index.html")));
        Assert.Equal(sha, r.Commit);
    }
}

public class RootDiscoveryTests
{
    [Fact]
    public void Find_walks_up_to_the_folder_with_the_solution_file()
    {
        using var f = FixtureRepo.Simple();
        var deep = Path.Combine(f.Root, "a", "b", "c");
        Directory.CreateDirectory(deep);
        Assert.Equal(f.Root, RootLocator.Find(deep));
        Assert.Equal(f.Root, RootLocator.Find(f.Root));
    }

    [Fact]
    public void Find_returns_null_when_there_is_no_solution_above()
    {
        var dir = Path.Combine(Path.GetTempPath(), "docsbuilder-noroot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try { Assert.Null(RootLocator.Find(dir)); }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Build_without_root_uses_discovery_from_the_start_directory_and_default_manifest()
    {
        using var f = FixtureRepo.Simple();
        var deep = Path.Combine(f.Root, "tools", "x");
        Directory.CreateDirectory(deep);
        var r = f.Build(o => { o.Root = null; o.StartDirectory = deep; });
        Assert.True(r.Success, string.Join("\n", r.Errors));
        Assert.Equal(f.Root, r.Root);
        Assert.True(f.Exists("user", "index.html"));
    }

    [Fact]
    public void Build_without_root_and_no_solution_above_is_an_error()
    {
        var dir = Path.Combine(Path.GetTempPath(), "docsbuilder-noroot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var r = SiteBuilder.Build(new BuildOptions { OutDir = Path.Combine(dir, "out"), StartDirectory = dir });
            Assert.False(r.Success);
            Assert.Contains(r.Errors, e => e.Message.Contains("MimVnaRetrieval.sln"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Relative_out_is_resolved_against_the_start_directory()
    {
        using var f = FixtureRepo.Simple();
        var r = f.Build(o => { o.OutDir = "artifacts/docs"; });
        Assert.True(r.Success, string.Join("\n", r.Errors));
        Assert.True(f.Exists("user", "index.html"));
    }
}

public class CliTests
{
    private static (int code, string stdout, string stderr) Run(string cwd, params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var code = Cli.Run(args, o, e, cwd);
        return (code, o.ToString(), e.ToString());
    }

    [Fact]
    public void Success_exits_zero_with_default_root_discovery()
    {
        using var f = FixtureRepo.Simple();
        var (code, _, err) = Run(f.Root, "--out", "artifacts/docs", "--xml", ApiFixtures.Xml);
        Assert.True(code == 0, err);
        Assert.True(f.Exists("user", "index.html"));
        Assert.True(f.Exists("staff", "index.html"));
    }

    [Fact]
    public void Explicit_root_and_manifest_are_honoured_from_any_directory()
    {
        using var f = FixtureRepo.Simple();
        f.Manifest(new[] { new P("docs/guide/index.md", "index.html", "Home") }, rel: "m/custom.json");
        var elsewhere = Path.GetTempPath();
        var (code, _, err) = Run(elsewhere, "--root", f.Root, "--manifest", Path.Combine(f.Root, "m", "custom.json"), "--out", f.OutDir, "--xml", ApiFixtures.Xml);
        Assert.True(code == 0, err);
        Assert.True(f.Exists("user", "index.html"));
    }

    [Fact]
    public void Build_errors_exit_one_and_print_file_line_message_on_stderr()
    {
        using var f = FixtureRepo.Simple();
        f.Write("docs/guide/index.md", "# Home\n\n[bad](nowhere.md)\n");
        var (code, _, err) = Run(f.Root, "--out", "artifacts/docs", "--xml", ApiFixtures.Xml);
        Assert.Equal(1, code);
        Assert.Contains("docs/guide/index.md:3: link to docs/guide/nowhere.md is not in the user site", err);
    }

    [Theory]
    [InlineData("")]
    [InlineData("--bogus")]
    [InlineData("--out")]
    public void Bad_arguments_exit_two_with_usage(string argLine)
    {
        using var f = FixtureRepo.Simple();
        var (code, _, err) = Run(f.Root, argLine.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(2, code);
        Assert.Contains("Usage", err);
    }
}
