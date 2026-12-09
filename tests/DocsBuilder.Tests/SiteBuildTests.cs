using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DocsBuilder;
using MimVnaRetrieval.Tests.Docs;
using MimVnaRetrieval.Tests.XmlDocs;

namespace DocsBuilder.Tests;

/// <summary>Builds the real documentation site from this repository once, for all the tests of <see cref="SiteBuildTests"/>.</summary>
public sealed class RealSiteFixture : IDisposable
{
    public string Root { get; } = FixtureRepo.RealRepoRoot;
    public string OutDir { get; } = Path.Combine(Path.GetTempPath(), "docsbuilder-site-" + Guid.NewGuid().ToString("N"));
    public int ExitCode { get; }
    public string StdOut { get; }
    public string StdErr { get; }

    public RealSiteFixture()
    {
        var xml = Path.Combine(AppContext.BaseDirectory, "MimVnaRetrieval.xml");
        var o = new StringWriter();
        var e = new StringWriter();
        ExitCode = Cli.Run(new[] { "--out", OutDir, "--root", Root, "--xml", xml }, o, e, Root);
        StdOut = o.ToString();
        StdErr = e.ToString();
    }

    public string Site(string site) => Path.Combine(OutDir, site);

    public void Dispose()
    {
        try { Directory.Delete(OutDir, true); } catch { /* best effort */ }
        try
        {
            foreach (var d in Directory.GetDirectories(Path.GetDirectoryName(OutDir)!, Path.GetFileName(OutDir) + ".tmp-*"))
                Directory.Delete(d, true);
        }
        catch { /* best effort */ }
    }
}

/// <summary>
/// End-to-end test of the documentation site: builds the real repository (manifest, guides, records, README, copies, API
/// reference) into a temp folder and checks the acceptance criteria of the site assembly task.
/// </summary>
public class SiteBuildTests : IClassFixture<RealSiteFixture>
{
    private static readonly string[] Sites = { "user", "staff" };
    private static readonly string[] UserGuidePages = { "index", "submitter-guide", "examples", "results", "faq", "how-it-works" };
    private static readonly string[] StaffGuidePages = { "operator-guide", "process", "architecture", "known-limitations", "security", "development" };
    private static readonly string[] VerifyAnchors = { "verify-or-group", "verify-event-rules", "verify-retention", "verify-reconciliation", "verify-multi-job-ids" };
    private const string VendorTitle = "MIM Assistant API (vendor specification)";

    private readonly RealSiteFixture _site;
    private readonly string _root;

    public SiteBuildTests(RealSiteFixture site)
    {
        _site = site;
        _root = site.Root;
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private static string Norm(string path) => path.Replace('\\', '/');

    private string RepoText(string rel) => File.ReadAllText(Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar)));

    private SiteManifest Manifest()
    {
        var errors = new List<BuildError>();
        var m = SiteManifest.Load(Path.Combine(_root, "docs", "guide", "site.json"), "docs/guide/site.json", errors);
        Assert.Empty(errors);
        return Assert.IsType<SiteManifest>(m);
    }

    private static bool InSite(IEnumerable<string> sites, string site) => sites.Contains(site, StringComparer.OrdinalIgnoreCase);

    // The vendor's own assistant.html (a copy of a third-party page) is the only page a caller can leave out; the rendered
    // vendor/index.html is one of ours and is always included.
    private IEnumerable<string> HtmlFiles(string site, bool includeAssistant = true) =>
        Directory.EnumerateFiles(_site.Site(site), "*.html", SearchOption.AllDirectories)
            .Where(f => includeAssistant || Norm(Path.GetRelativePath(_site.Site(site), f)) != "vendor/assistant.html");

    private string SiteRel(string site, string file) => Norm(Path.GetRelativePath(_site.Site(site), file));

    private static string VisibleText(string html) =>
        Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, @"(?is)<(script|style)\b.*?</\1\s*>", " "), "<[^>]+>", " ")), @"\s+", " ").Trim();

    private static readonly Regex UrlAttribute = new(@"<(?:a|link|img|script|source)\b[^>]*?\b(?:href|src)\s*=\s*""(?<u>[^""]*)""", RegexOptions.Singleline | RegexOptions.IgnoreCase);
    private static readonly Regex IdAttribute = new(@"\b(?:id|name)\s*=\s*""(?<i>[^""]*)""", RegexOptions.IgnoreCase);

    private static string VersionHash(string root)
    {
        var line = File.ReadAllLines(Path.Combine(root, "docs", "vendor", "mermaid", "VERSION"))
            .Single(l => l.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase));
        return line["sha256:".Length..].Trim().ToLowerInvariant();
    }

    private static string Sha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    // ------------------------------------------------------------------------------------------------ manifest

    [Fact]
    public void Manifest_lists_every_guide_page_with_the_right_sites()
    {
        var m = Manifest();
        var guideDir = Path.Combine(_root, "docs", "guide");
        var guideFiles = Directory.GetFiles(guideDir, "*.md").Select(f => Path.GetFileNameWithoutExtension(f)).OrderBy(x => x).ToArray();
        Assert.Equal(UserGuidePages.Concat(StaffGuidePages).OrderBy(x => x).ToArray(), guideFiles);

        foreach (var name in UserGuidePages)
        {
            var p = Assert.Single(m.Pages, x => x.Source == $"docs/guide/{name}.md");
            Assert.Equal(new[] { "staff", "user" }, p.Sites.Select(s => s.ToLowerInvariant()).OrderBy(s => s).ToArray());
            Assert.Equal($"{name}.html", p.Output);
        }
        foreach (var name in StaffGuidePages)
        {
            var p = Assert.Single(m.Pages, x => x.Source == $"docs/guide/{name}.md");
            Assert.Equal(new[] { "staff" }, p.Sites.Select(s => s.ToLowerInvariant()).ToArray());
            Assert.Equal($"{name}.html", p.Output);
        }
        var readme = Assert.Single(m.Pages, x => x.Source == "README.md");
        Assert.Equal("readme.html", readme.Output);
        Assert.Equal(new[] { "staff" }, readme.Sites.Select(s => s.ToLowerInvariant()).ToArray());
    }

    [Fact]
    public void Manifest_renders_the_records_under_records_folder_and_the_triage_readme_as_the_folder_index()
    {
        var m = Manifest();
        var triage = Assert.Single(m.Pages, x => x.Source == "docs/triage/README.md");
        Assert.Equal("records/triage/index.html", triage.Output);

        foreach (var folder in new[] { "review", "triage", "pilot" })
        {
            var files = Directory.GetFiles(Path.Combine(_root, "docs", folder), "*.md");
            Assert.NotEmpty(files);
            foreach (var f in files)
            {
                var src = $"docs/{folder}/{Path.GetFileName(f)}";
                var p = Assert.Single(m.Pages, x => x.Source == src);
                Assert.StartsWith($"records/{folder}/", p.Output);
                Assert.Equal(new[] { "staff" }, p.Sites.Select(s => s.ToLowerInvariant()).ToArray());
            }
        }
    }

    [Fact]
    public void Manifest_copies_examples_and_the_template_into_both_sites_and_the_vendor_spec_into_staff()
    {
        var m = Manifest();
        var examples = Directory.GetFiles(Path.Combine(_root, "examples"), "*.mimjob").Select(Path.GetFileName).OrderBy(x => x).ToArray();
        Assert.NotEmpty(examples);
        foreach (var name in examples.Append("job-template.csv"))
        {
            var src = name == "job-template.csv" ? "docs/templates/job-template.csv" : $"examples/{name}";
            var c = Assert.Single(m.Copies, x => x.Source == src);
            Assert.Equal($"downloads/{name}", c.Target);
            Assert.Equal(new[] { "staff", "user" }, c.Sites.Select(s => s.ToLowerInvariant()).OrderBy(s => s).ToArray());
        }
        var vendor = Assert.Single(m.Copies, x => x.Source == "docs/api/assistant.html");
        Assert.Equal("vendor/assistant.html", vendor.Target);
        Assert.Equal(new[] { "staff" }, vendor.Sites.Select(s => s.ToLowerInvariant()).ToArray());
    }

    // ------------------------------------------------------------------------------------------------ build, user site contents

    [Fact]
    public void Build_exits_zero_and_produces_both_index_pages()
    {
        Assert.True(_site.ExitCode == 0, "exit code " + _site.ExitCode + Environment.NewLine + _site.StdErr);
        Assert.True(File.Exists(Path.Combine(_site.Site("user"), "index.html")));
        Assert.True(File.Exists(Path.Combine(_site.Site("staff"), "index.html")));
        Assert.True(File.Exists(Path.Combine(_site.Site("staff"), "api", "index.html")));
    }

    [Fact]
    public void Each_site_holds_exactly_the_pages_and_copies_flagged_for_it()
    {
        var m = Manifest();
        foreach (var site in Sites)
        {
            var expected = m.Pages.Where(p => InSite(p.Sites, site)).Select(p => p.Output)
                .Concat(m.Copies.Where(c => InSite(c.Sites, site)).Select(c => c.Target)).ToHashSet(StringComparer.Ordinal);
            var actual = Directory.EnumerateFiles(_site.Site(site), "*", SearchOption.AllDirectories)
                .Select(f => SiteRel(site, f))
                .Where(f => !f.StartsWith("assets/", StringComparison.Ordinal))
                .Where(f => site == "user" || !f.StartsWith("api/", StringComparison.Ordinal))
                .ToHashSet(StringComparer.Ordinal);
            Assert.Equal(expected.OrderBy(x => x), actual.OrderBy(x => x));
        }
        // Staff-only material never reaches the user site.
        var user = _site.Site("user");
        Assert.False(Directory.Exists(Path.Combine(user, "api")));
        Assert.False(Directory.Exists(Path.Combine(user, "vendor")));
        Assert.False(Directory.Exists(Path.Combine(user, "records")));
        Assert.False(File.Exists(Path.Combine(user, "readme.html")));
        foreach (var name in StaffGuidePages) Assert.False(File.Exists(Path.Combine(user, name + ".html")), name);
        foreach (var name in UserGuidePages) Assert.True(File.Exists(Path.Combine(user, name + ".html")), name);
    }

    [Fact]
    public void Copies_are_byte_identical_to_their_sources()
    {
        var m = Manifest();
        foreach (var c in m.Copies)
            foreach (var site in c.Sites)
                Assert.Equal(File.ReadAllBytes(Path.Combine(_root, c.Source.Replace('/', Path.DirectorySeparatorChar))),
                    File.ReadAllBytes(Path.Combine(_site.Site(site), c.Target.Replace('/', Path.DirectorySeparatorChar))));
    }

    [Fact]
    public void User_pages_link_every_download_and_the_links_resolve_in_the_user_site()
    {
        var examples = File.ReadAllText(Path.Combine(_site.Site("user"), "examples.html"));
        foreach (var f in Directory.GetFiles(Path.Combine(_root, "examples"), "*.mimjob"))
            Assert.Contains($"href=\"downloads/{Path.GetFileName(f)}\"", examples);
        Assert.Contains("href=\"downloads/job-template.csv\"", File.ReadAllText(Path.Combine(_site.Site("user"), "index.html")));
        Assert.Contains("href=\"downloads/job-template.csv\"", examples);
        // Resolution of every link (downloads included) is covered by Every_internal_link_and_anchor_resolves.
        foreach (var f in Directory.GetFiles(Path.Combine(_site.Site("user"), "downloads")))
            Assert.True(new FileInfo(f).Length > 0, f);
    }

    // ------------------------------------------------------------------------------------------------ links and anchors

    [Theory]
    [InlineData("user")]
    [InlineData("staff")]
    public void Every_internal_link_and_anchor_resolves(string site)
    {
        var siteRoot = Path.GetFullPath(_site.Site(site));
        var ids = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> IdsOf(string file)
        {
            if (!ids.TryGetValue(file, out var set))
            {
                set = IdAttribute.Matches(File.ReadAllText(file)).Select(x => WebUtility.HtmlDecode(x.Groups["i"].Value)).ToHashSet(StringComparer.Ordinal);
                ids[file] = set;
            }
            return set;
        }

        var problems = new List<string>();
        var checkedLinks = 0;
        foreach (var file in HtmlFiles(site))
        {
            var dir = Path.GetDirectoryName(file)!;
            foreach (Match m in UrlAttribute.Matches(File.ReadAllText(file)))
            {
                var url = WebUtility.HtmlDecode(m.Groups["u"].Value);
                if (url.Length == 0 || Regex.IsMatch(url, @"^(?i:https?:|mailto:)")) continue;
                checkedLinks++;
                var hash = url.IndexOf('#');
                var path = hash >= 0 ? url[..hash] : url;
                var fragment = hash >= 0 ? Uri.UnescapeDataString(url[(hash + 1)..]) : "";
                var target = path.Length == 0 ? file : Path.GetFullPath(Path.Combine(dir, Uri.UnescapeDataString(path).Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(siteRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(target))
                {
                    problems.Add($"{SiteRel(site, file)}: '{url}' does not resolve to a file in the {site} site");
                    continue;
                }
                if (fragment.Length > 0 && target.EndsWith(".html", StringComparison.OrdinalIgnoreCase) && !IdsOf(target).Contains(fragment))
                    problems.Add($"{SiteRel(site, file)}: anchor '#{fragment}' not found in {SiteRel(site, target)}");
            }
        }
        Assert.True(checkedLinks > 100, "suspiciously few links checked: " + checkedLinks);
        Assert.True(problems.Count == 0, $"{problems.Count} problem(s):{Environment.NewLine}" + string.Join(Environment.NewLine, problems.Distinct().Take(50)));
    }

    [Theory]
    [InlineData("user")]
    [InlineData("staff")]
    public void No_page_loads_an_external_resource(string site)
    {
        foreach (var file in HtmlFiles(site, includeAssistant: false))
        {
            var t = File.ReadAllText(file);
            var name = SiteRel(site, file);
            Assert.False(Regex.IsMatch(t, @"(?i)\bsrc\s*=\s*[""']?\s*(https?:)?//"), name);
            Assert.False(Regex.IsMatch(t, @"(?is)<link\b[^>]*\bhref\s*=\s*[""']?\s*(https?:)?//"), name);
            Assert.False(Regex.IsMatch(t, @"(?i)url\(\s*[""']?\s*(https?:)?//"), name);
            Assert.False(Regex.IsMatch(t, @"(?i)@import"), name);
            Assert.False(Regex.IsMatch(t, @"(?i)<script[^>]*type\s*=\s*[""']?module"), name);
        }
    }

    // SP-3: the style sheet is scanned too; it can pull in a remote font, image or style sheet just as a page can.
    private static readonly Regex CssExternalUrl = new(@"(?i)url\(\s*[""']?\s*(?:https?:|//)");
    private static readonly Regex CssImport = new(@"(?i)@import");

    /// <summary>Reads assets/docs.css of one site under <paramref name="outDir"/> and lists what it loads from outside.</summary>
    private static List<string> CssExternalResources(string outDir, string site)
    {
        var css = File.ReadAllText(Path.Combine(outDir, site, "assets", "docs.css"));
        var problems = new List<string>();
        if (CssExternalUrl.IsMatch(css)) problems.Add("url() with an absolute or protocol-relative address");
        if (CssImport.IsMatch(css)) problems.Add("@import");
        return problems;
    }

    [Theory]
    [InlineData("user")]
    [InlineData("staff")]
    public void The_style_sheet_loads_no_external_resource(string site)
    {
        var css = File.ReadAllText(Path.Combine(_site.Site(site), "assets", "docs.css"));
        Assert.True(css.Length > 1000, "docs.css is suspiciously short: " + css.Length);
        Assert.Contains("url(", css);   // the check has something to look at: local fonts are referenced
        Assert.Empty(CssExternalResources(_site.OutDir, site));
    }

    [Theory]
    [InlineData("a{background:url(//cdn.example/x.png)}", "url()")]
    [InlineData("a{background:url( '//cdn.example/x.png' )}", "url()")]
    [InlineData("a{background:url(http://cdn.example/x.png)}", "url()")]
    [InlineData("a{background:URL(\"https://cdn.example/x.png\")}", "url()")]
    [InlineData("@import url(print.css);", "@import")]
    [InlineData("@IMPORT \"print.css\";", "@import")]
    public void A_planted_external_url_or_import_in_docs_css_fails_the_external_resource_check(string planted, string expected)
    {
        var copy = Path.Combine(Path.GetTempPath(), "docsbuilder-css-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var site in Sites)
            {
                var assets = Path.Combine(copy, site, "assets");
                Directory.CreateDirectory(assets);
                File.Copy(Path.Combine(_site.Site(site), "assets", "docs.css"), Path.Combine(assets, "docs.css"));
                Assert.Empty(CssExternalResources(copy, site));
                File.AppendAllText(Path.Combine(assets, "docs.css"), Environment.NewLine + planted + Environment.NewLine);
                Assert.Contains(CssExternalResources(copy, site), p => p.StartsWith(expected, StringComparison.Ordinal));
            }
        }
        finally
        {
            try { Directory.Delete(copy, true); } catch { /* best effort */ }
        }
    }

    // ------------------------------------------------------------------------------------------------ chrome and Mermaid

    [Theory]
    [InlineData("user")]
    [InlineData("staff")]
    public void Every_page_has_the_navbar_the_header_and_the_footer(string site)
    {
        var pages = HtmlFiles(site, includeAssistant: false).ToList();
        Assert.True(pages.Count >= 6, "pages found: " + pages.Count);
        foreach (var file in pages)
        {
            var html = File.ReadAllText(file);
            var name = SiteRel(site, file);
            Assert.True(Regex.IsMatch(html, @"<header class=""osu-navbar""><img src=""(\.\./)*assets/osu-navbar\.svg"""), name + ": navbar");
            Assert.True(VisibleText(html).Contains("MimVnaRetrieval \u00B7 Radiation Oncology"), name + ": header");
            Assert.True(Regex.IsMatch(html, @"<footer class=""site-footer""><div class=""inner"">Built \d{4}-\d{2}-\d{2} from (\w{7,}|unknown commit)</div></footer>"), name + ": footer");
            Assert.True(html.Contains("<nav class=\"sidebar\""), name + ": sidebar");
        }
    }

    [Theory]
    [InlineData("user")]
    [InlineData("staff")]
    public void Mermaid_loads_only_on_pages_with_a_diagram_through_a_relative_classic_script(string site)
    {
        var withDiagram = 0;
        foreach (var file in HtmlFiles(site, includeAssistant: false))
        {
            var html = File.ReadAllText(file);
            var name = SiteRel(site, file);
            var depth = name.Count(c => c == '/');
            var hasDiagram = html.Contains("<pre class=\"mermaid\">", StringComparison.Ordinal);
            var loads = Regex.IsMatch(html, @"<script[^>]*mermaid", RegexOptions.IgnoreCase) || html.Contains("mermaid.initialize", StringComparison.Ordinal);
            Assert.True(hasDiagram == loads, $"{name}: diagram={hasDiagram}, loads mermaid={loads}");
            if (!hasDiagram) continue;
            withDiagram++;
            var tag = "<script src=\"" + string.Concat(Enumerable.Repeat("../", depth)) + "assets/mermaid.min.js\"></script>";
            Assert.Contains(tag, html);
            Assert.DoesNotContain("type=\"module\"", html);
        }
        Assert.True(withDiagram >= 1, "no page with a diagram found in the " + site + " site");
        if (site == "staff") Assert.True(withDiagram >= 4, "expected the process, architecture, security and how-it-works diagrams; found " + withDiagram);
    }

    [Fact]
    public void Vendored_mermaid_matches_the_hash_in_VERSION_in_the_repo_and_in_both_sites()
    {
        var expected = VersionHash(_root);
        Assert.Matches("^[0-9a-f]{64}$", expected);
        Assert.Equal(expected, Sha256(Path.Combine(_root, "docs", "vendor", "mermaid", "mermaid.min.js")));
        foreach (var site in Sites)
            Assert.Equal(expected, Sha256(Path.Combine(_site.Site(site), "assets", "mermaid.min.js")));
    }

    // ------------------------------------------------------------------------------------------------ API reference, vendor spec

    [Fact]
    public void Staff_site_has_an_api_page_for_every_type_the_coverage_test_counts()
    {
        var assembly = Assembly.Load("MimVnaRetrieval");
        var isChecked = typeof(XmlDocCoverage).GetMethod("TypeIsChecked", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("XmlDocCoverage.TypeIsChecked not found; update this test with the rule's new name.");
        var counted = assembly.GetTypes().Where(t => (bool)isChecked.Invoke(null, new object[] { t })!).ToList();
        Assert.True(counted.Count >= 40, "types counted: " + counted.Count);

        string FileName(Type t)
        {
            var chain = new List<string>();
            for (var x = t; x != null; x = x.DeclaringType) chain.Insert(0, x.Name);
            return string.Join(".", chain).Replace('`', '-') + ".html";
        }

        var apiDir = Path.Combine(_site.Site("staff"), "api");
        var missing = counted.Select(FileName).Where(n => !File.Exists(Path.Combine(apiDir, n))).ToList();
        Assert.True(missing.Count == 0, "no API page for: " + string.Join(", ", missing));
        Assert.True(File.Exists(Path.Combine(apiDir, "index.html")));
        Assert.False(Directory.Exists(Path.Combine(_site.Site("user"), "api")));
    }

    [Fact]
    public void Vendor_spec_has_a_sidebar_entry_and_a_page_titled_as_the_vendors_specification()
    {
        var staff = _site.Site("staff");
        var page = File.ReadAllText(Path.Combine(staff, "vendor", "index.html"));
        Assert.Contains($"<title>{VendorTitle} | MimVnaRetrieval</title>", page);
        Assert.Contains($"<h1 id=\"", page);
        Assert.Contains(VendorTitle + "</h1>", page);
        Assert.Contains("href=\"assistant.html\"", page);
        Assert.True(File.Exists(Path.Combine(staff, "vendor", "assistant.html")));

        // The sidebar entry is on every staff page and points at the vendor page.
        foreach (var file in HtmlFiles("staff", includeAssistant: false))
        {
            var up = string.Concat(Enumerable.Repeat("../", SiteRel("staff", file).Count(c => c == '/')));
            // On the vendor page itself the entry is the current page: a link to itself, marked aria-current.
            var entry = SiteRel("staff", file) == "vendor/index.html" ? "<a href=\"index.html\" aria-current=\"page\"" : $"<a href=\"{up}vendor/index.html\"";
            Assert.Contains(entry, File.ReadAllText(file));
            Assert.Contains($">{VendorTitle}</a>", File.ReadAllText(file));
        }
        foreach (var file in HtmlFiles("user"))
            Assert.DoesNotContain("vendor specification", File.ReadAllText(file));
    }

    // ------------------------------------------------------------------------------------------------ user site: infrastructure details (AC14)

    private static readonly Regex DomainAccount = new(@"\b[A-Z][A-Z0-9-]+\\[\w$.-]+", RegexOptions.CultureInvariant);

    private string DefaultStagingAe()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "src", "MimVnaRetrieval", "appsettings.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var v = doc.RootElement.GetProperty("Service").GetProperty("DefaultStagingAe").GetString();
        Assert.True(Guid.TryParse(v, out _), "DefaultStagingAe is not a GUID: " + v);
        return v!;
    }

    [Fact]
    public void Domain_account_pattern_matches_accounts_and_not_share_placeholders()
    {
        Assert.Matches(DomainAccount, @"run as CORP\svc-mimvna$ today");
        Assert.Matches(DomainAccount, @"CORP-X\RadOnc-Submitters");
        Assert.DoesNotMatch(DomainAccount, @"\\<server>\<share>\Docs");
        Assert.DoesNotMatch(DomainAccount, @"\\&lt;server&gt;\&lt;share&gt;\Inbox");
        Assert.DoesNotMatch(DomainAccount, "C:\\Program Files\\x");
    }

    [Fact]
    public void User_site_pages_and_downloads_hold_no_server_ae_or_account_names()
    {
        var guid = DefaultStagingAe();
        var files = HtmlFiles("user").Concat(Directory.GetFiles(Path.Combine(_site.Site("user"), "downloads"))).ToList();
        Assert.True(files.Count >= 6 + 5, "files scanned: " + files.Count);
        var hits = new List<string>();
        foreach (var f in files)
        {
            var t = File.ReadAllText(f);
            var name = SiteRel("user", f);
            if (t.Contains("MIM-RECEIVER", StringComparison.OrdinalIgnoreCase)) hits.Add(name + ": receiver AE name");
            if (t.Contains(guid, StringComparison.OrdinalIgnoreCase)) hits.Add(name + ": DefaultStagingAe GUID");
            var m = DomainAccount.Match(t);
            if (m.Success) hits.Add(name + ": DOMAIN\\account pattern (" + m.Value[..Math.Min(4, m.Value.Length)] + "...)");
        }
        Assert.True(hits.Count == 0, string.Join(Environment.NewLine, hits));
    }

    // ------------------------------------------------------------------------------------------------ PHI in the generated output (AC10)

    [Fact]
    public void Generated_pages_and_downloads_pass_the_PHI_scan_in_both_sites_excluding_staff_vendor()
    {
        var files = new List<string>();
        foreach (var site in Sites)
        {
            files.AddRange(HtmlFiles(site, includeAssistant: false));
            files.AddRange(Directory.GetFiles(Path.Combine(_site.Site(site), "downloads")));
        }
        Assert.Contains(files, f => f.EndsWith("job-template.csv"));
        Assert.Contains(files, f => Norm(f).Contains("/staff/api/"));
        // SP-2: the rendered vendor page is scanned; only the vendor's own assistant.html is skipped.
        Assert.Contains(files, f => Norm(f).EndsWith("/staff/vendor/index.html"));
        Assert.DoesNotContain(files, f => Norm(f).EndsWith("/staff/vendor/assistant.html"));
        Assert.True(files.Count >= 90, "files scanned: " + files.Count);

        var violations = PhiScan.ScanFiles(files, _site.OutDir);
        Assert.True(violations.Count == 0, $"{violations.Count} PHI-shaped hit(s):{Environment.NewLine}" + string.Join(Environment.NewLine, violations.Take(40)));
    }

    [Fact]
    public void Page_helper_for_the_AC3_AC5_AC6_and_PHI_tests_skips_only_the_vendor_assistant_page()
    {
        var staff = HtmlFiles("staff", includeAssistant: false).Select(f => SiteRel("staff", f)).ToList();
        Assert.Contains("vendor/index.html", staff);
        Assert.DoesNotContain("vendor/assistant.html", staff);
        Assert.Contains("vendor/assistant.html", HtmlFiles("staff").Select(f => SiteRel("staff", f)));
        Assert.DoesNotContain(HtmlFiles("user", includeAssistant: false), f => SiteRel("user", f).StartsWith("vendor/", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------------ hidden text in the built pages (G4-12)

    private static readonly Regex HtmlComment = new(@"<!--(?<c>.*?)-->", RegexOptions.Singleline);
    private static readonly Regex ScriptElement = new(@"(?<open><script\b[^>]*>)(?<c>.*?)</script\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
    private static readonly Regex StartTag = new(@"<[A-Za-z][^\s/>]*(?:""[^""]*""|'[^']*'|[^>""'])*>", RegexOptions.Singleline);
    private static readonly Regex AttributeValue = new(@"\s[^\s=""'<>/]+\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)')", RegexOptions.Singleline);

    /// <summary>The text of a page that a reader does not see but that is shipped: attribute values, comments and script contents.</summary>
    private static IEnumerable<(string Kind, string Text)> HiddenText(string html)
    {
        foreach (Match m in HtmlComment.Matches(html)) yield return ("comment", m.Groups["c"].Value);
        var noComments = HtmlComment.Replace(html, " ");
        foreach (Match m in ScriptElement.Matches(noComments)) yield return ("script", m.Groups["c"].Value);
        var noScripts = ScriptElement.Replace(noComments, m => m.Groups["open"].Value + "</script>");
        foreach (Match tag in StartTag.Matches(noScripts))
            foreach (Match a in AttributeValue.Matches(tag.Value))
                yield return ("attribute", WebUtility.HtmlDecode(a.Groups["v"].Value));
    }

    /// <summary>
    /// Scans the hidden text of every built page and every script file of both sites with the PHI text rules. Skips only
    /// assets/mermaid.min.js and vendor/assistant.html, by name.
    /// </summary>
    private static List<string> HiddenTextViolations(string outDir, out int scanned)
    {
        var violations = new List<string>();
        scanned = 0;
        foreach (var site in Sites)
        {
            var siteRoot = Path.Combine(outDir, site);
            var files = Directory.EnumerateFiles(siteRoot, "*.html", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(siteRoot, "*.js", SearchOption.AllDirectories));
            foreach (var file in files)
            {
                var rel = Norm(Path.GetRelativePath(siteRoot, file));
                if (rel is "assets/mermaid.min.js" or "vendor/assistant.html") continue;
                scanned++;
                var text = File.ReadAllText(file);
                if (rel.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
                    violations.AddRange(PhiScan.ScanText($"{site}/{rel} [script file]", text));
                else
                    foreach (var (kind, hidden) in HiddenText(text))
                        violations.AddRange(PhiScan.ScanText($"{site}/{rel} [{kind}]", hidden));
            }
        }
        return violations;
    }

    // Synthetic values, built at run time so that no literal here looks like PHI; they identify nobody.
    private static string PlantedUid() => string.Join(".", "1", "2", "840", "113619", "2", "3", "4", "5", "6");
    private static string PlantedMrn() => "MRN: " + string.Concat(Enumerable.Range(1, 8).Select(i => (char)('0' + i % 10)));
    private static string PlantedBirth() => "DOB: " + string.Join("-", "1980", "03", "12");
    private static string PlantedAll() => $"{PlantedUid()} {PlantedMrn()} {PlantedBirth()}";

    private static void CopyDirectory(string from, string to)
    {
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
    }

    [Fact]
    public void Attribute_values_comments_and_scripts_of_every_built_page_hold_no_PHI_shaped_text()
    {
        var violations = HiddenTextViolations(_site.OutDir, out var scanned);
        Assert.True(scanned >= 85, "files scanned: " + scanned);
        Assert.True(violations.Count == 0, $"{violations.Count} PHI-shaped hit(s) in hidden text:{Environment.NewLine}" + string.Join(Environment.NewLine, violations.Take(40)));
    }

    [Fact]
    public void Hidden_text_extraction_finds_attribute_values_comments_and_script_contents()
    {
        var html = "<html><body data-a=\"A1\" title='A2'><!-- C1 --><script src=\"S0.js\">var s = 'S1';</script><p class=\"x\">text = \"T\"</p></body></html>";
        var found = HiddenText(html).Select(h => h.Kind + ":" + h.Text.Trim()).ToList();
        Assert.Contains("comment:C1", found);
        Assert.Contains("script:var s = 'S1';", found);
        Assert.Contains("attribute:A1", found);
        Assert.Contains("attribute:A2", found);
        Assert.Contains("attribute:S0.js", found);
        Assert.Contains("attribute:x", found);
        Assert.DoesNotContain(found, f => f.Contains("T") && f.StartsWith("attribute:"));
        Assert.DoesNotContain(found, f => f.Contains("S1") && f.StartsWith("attribute:"));
    }

    [Theory]
    [InlineData("attribute")]
    [InlineData("comment")]
    [InlineData("script")]
    public void A_planted_PHI_shaped_value_in_an_attribute_a_comment_or_a_script_fails_the_hidden_text_check(string where)
    {
        var copy = Path.Combine(Path.GetTempPath(), "docsbuilder-planted-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyDirectory(_site.OutDir, copy);
            Assert.Empty(HiddenTextViolations(copy, out _));

            var page = Path.Combine(copy, "staff", "index.html");
            var html = File.ReadAllText(page);
            var planted = where switch
            {
                "attribute" => html.Replace("<body", $"<body data-note=\"{PlantedAll()}\"", StringComparison.Ordinal),
                "comment" => html.Replace("</body>", $"<!-- {PlantedAll()} --></body>", StringComparison.Ordinal),
                _ => html.Replace("</body>", $"<script>var note = '{PlantedAll()}';</script></body>", StringComparison.Ordinal),
            };
            Assert.NotEqual(html, planted);
            File.WriteAllText(page, planted);

            var violations = HiddenTextViolations(copy, out _);
            Assert.Equal(3, violations.Count);
            Assert.All(violations, v => Assert.StartsWith($"staff/index.html [{where}]:", v));
            Assert.Contains(violations, v => v.Contains("UID outside the allowed roots"));
            Assert.Contains(violations, v => v.Contains("MRN followed by a value"));
            Assert.Contains(violations, v => v.Contains("date of birth label followed by a date"));
        }
        finally
        {
            try { Directory.Delete(copy, true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void The_hidden_text_check_skips_the_vendor_assistant_page_and_mermaid_by_name_only()
    {
        var copy = Path.Combine(Path.GetTempPath(), "docsbuilder-skip-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyDirectory(_site.OutDir, copy);
            var assistant = Path.Combine(copy, "staff", "vendor", "assistant.html");
            File.AppendAllText(assistant, $"<!-- {PlantedAll()} -->");
            File.AppendAllText(Path.Combine(copy, "staff", "assets", "mermaid.min.js"), $"/* {PlantedAll()} */");
            Assert.Empty(HiddenTextViolations(copy, out _));

            // The same text in the rendered vendor page, or in another script file, is found.
            File.AppendAllText(Path.Combine(copy, "staff", "vendor", "index.html"), $"<!-- {PlantedAll()} -->");
            File.WriteAllText(Path.Combine(copy, "user", "assets", "other.js"), $"var n = '{PlantedAll()}';");
            var v = HiddenTextViolations(copy, out _);
            Assert.Contains(v, x => x.StartsWith("staff/vendor/index.html [comment]:"));
            Assert.Contains(v, x => x.StartsWith("user/assets/other.js [script file]:"));
            Assert.Equal(6, v.Count);
        }
        finally
        {
            try { Directory.Delete(copy, true); } catch { /* best effort */ }
        }
    }

    // ------------------------------------------------------------------------------------------------ README hub (AC12)

    private static readonly Regex MdLink = new(@"\]\((?<u>[^)\s]+)(?:\s+""[^""]*"")?\)");

    private static List<string> Headings(string markdown)
    {
        var list = new List<string>();
        var fence = false;
        foreach (var line in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            if (Regex.IsMatch(line, @"^\s{0,3}(```|~~~)")) { fence = !fence; continue; }
            if (fence) continue;
            var m = Regex.Match(line, @"^\s{0,3}#{1,6}\s+(?<t>.*?)\s*#*\s*$");
            if (!m.Success) continue;
            var text = Regex.Replace(m.Groups["t"].Value, @"\s*\{#[^}]*\}\s*$", "");
            list.Add(Regex.Replace(text.Replace("`", ""), @"\s+", " ").Trim().ToLowerInvariant());
        }
        return list;
    }

    [Fact]
    public void Readme_is_a_short_hub_that_links_every_staff_page_and_repeats_no_guide_heading()
    {
        var readme = RepoText("README.md");
        var lines = readme.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        Assert.True(lines.Length <= 120, "README.md has " + lines.Length + " lines");

        Assert.DoesNotContain(lines, l => Regex.IsMatch(l, @"^\s{0,3}(```|~~~)"));

        var linked = MdLink.Matches(readme).Select(m => m.Groups["u"].Value.Split('#')[0])
            .Where(u => u.Length > 0 && !Regex.IsMatch(u, @"^(?i:https?:|mailto:)"))
            .Select(u => Norm(Path.GetRelativePath(_root, Path.GetFullPath(Path.Combine(_root, u.Replace('/', Path.DirectorySeparatorChar))))))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var staffPages = Manifest().Pages.Where(p => InSite(p.Sites, "staff")).Select(p => p.Source).ToList();
        Assert.True(staffPages.Count >= 23, "staff pages: " + staffPages.Count);
        var notLinked = staffPages.Where(p => !linked.Contains(p)).ToList();
        Assert.True(notLinked.Count == 0, "README.md does not link: " + string.Join(", ", notLinked));

        var guideHeadings = Directory.GetFiles(Path.Combine(_root, "docs", "guide"), "*.md")
            .SelectMany(f => Headings(File.ReadAllText(f))).ToHashSet();
        var readmeHeadings = Headings(readme);
        Assert.NotEmpty(readmeHeadings);
        var repeated = readmeHeadings.Where(guideHeadings.Contains).ToList();
        Assert.True(repeated.Count == 0, "README.md repeats guide heading(s): " + string.Join("; ", repeated));
    }

    [Fact]
    public void Readme_uses_only_SYNTH_mrns_and_no_PHI_shaped_text()
    {
        var violations = PhiScan.Scan(new[] { new KeyValuePair<string, string>("README.md", RepoText("README.md")) });
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    // ------------------------------------------------------------------------------------------------ run sheet (AC15)

    [Fact]
    public void Known_limitations_has_the_five_verify_anchors_and_the_run_sheet_links_them()
    {
        var kl = File.ReadAllText(Path.Combine(_site.Site("staff"), "known-limitations.html"));
        var klIds = IdAttribute.Matches(kl).Select(m => m.Groups["i"].Value).ToHashSet();
        foreach (var a in VerifyAnchors) Assert.Contains(a, klIds);

        var runSheet = RepoText("docs/pilot/2026-12-04-pilot-run-sheet.md");
        Assert.DoesNotContain("README \u00A7 7", runSheet);
        Assert.DoesNotContain("README \u00A77", runSheet);
        Assert.DoesNotContain("README section 7", runSheet, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"README\s*(\u00A7|section)", runSheet);
        foreach (var a in VerifyAnchors)
            Assert.Contains("known-limitations.md#" + a + ")", runSheet);

        // The rendered run sheet links each anchor, and the anchors resolve (Every_internal_link_and_anchor_resolves).
        var rendered = File.ReadAllText(Path.Combine(_site.Site("staff"), "records", "pilot", "2026-12-04-pilot-run-sheet.html"));
        foreach (var a in VerifyAnchors)
            Assert.Contains("known-limitations.html#" + a + "\"", rendered);
    }

    // ------------------------------------------------------------------------------------------------ test project wiring

    [Fact]
    public void Test_project_links_the_shared_test_sources_and_references_the_service_project()
    {
        var csproj = XDocument.Load(Path.Combine(_root, "tests", "DocsBuilder.Tests", "DocsBuilder.Tests.csproj"));
        var compiles = csproj.Descendants("Compile").Select(e => (Include: Norm((string?)e.Attribute("Include") ?? ""), Link: (string?)e.Attribute("Link"))).ToList();
        Assert.Contains(compiles, c => c.Include.EndsWith("MimVnaRetrieval.Tests/XmlDocs/XmlDocCoverage.cs", StringComparison.Ordinal) && !string.IsNullOrEmpty(c.Link));
        Assert.Contains(compiles, c => c.Include.EndsWith("MimVnaRetrieval.Tests/Docs/PhiScan.cs", StringComparison.Ordinal) && !string.IsNullOrEmpty(c.Link));
        Assert.Contains(csproj.Descendants("ProjectReference"), e => Norm((string?)e.Attribute("Include") ?? "").EndsWith("src/MimVnaRetrieval/MimVnaRetrieval.csproj", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(_root, "MimVnaRetrieval.sln")));
        Assert.True(File.Exists(Path.Combine(_root, "tests", "MimVnaRetrieval.Tests", "XmlDocs", "XmlDocCoverage.cs")));
        Assert.True(File.Exists(Path.Combine(_root, "tests", "MimVnaRetrieval.Tests", "Docs", "PhiScan.cs")));
    }
}
