using System.Net;
using System.Text.RegularExpressions;
using DocsBuilder;

namespace DocsBuilder.Tests;

public static class ApiFixtures
{
    public static string Xml { get; } = Path.Combine(AppContext.BaseDirectory, "Fixtures", "api-fixture.xml");

    public static string RealXml { get; } = Path.Combine(AppContext.BaseDirectory, "MimVnaRetrieval.xml");

    public static BuildResult BuildWithApi(this FixtureRepo f, Action<BuildOptions>? tweak = null)
        => f.Build(o => { o.XmlDocPath = Xml; tweak?.Invoke(o); });

    /// <summary>The visible text of an HTML fragment.</summary>
    public static string Text(string html) => WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", ""));

    /// <summary>Every relative href/src in every html file of a site must resolve to a file, and any fragment to an id on that page.</summary>
    public static List<string> BrokenLinks(string siteDir)
    {
        var broken = new List<string>();
        var ids = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> IdsOf(string file)
        {
            if (!ids.TryGetValue(file, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                foreach (Match m in Regex.Matches(File.ReadAllText(file), "\\sid=\"([^\"]*)\"")) set.Add(WebUtility.HtmlDecode(m.Groups[1].Value));
                ids[file] = set;
            }
            return set;
        }
        foreach (var file in Directory.GetFiles(siteDir, "*.html", SearchOption.AllDirectories))
        {
            var html = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(html, "\\b(?:href|src)=\"([^\"]*)\""))
            {
                var url = WebUtility.HtmlDecode(m.Groups[1].Value);
                if (url.Length == 0 || Regex.IsMatch(url, "^[A-Za-z][A-Za-z0-9+.\\-]*:")) continue;
                var hash = url.IndexOf('#');
                var path = hash < 0 ? url : url[..hash];
                var frag = hash < 0 ? "" : Uri.UnescapeDataString(url[(hash + 1)..]);
                var target = path.Length == 0 ? file : Path.GetFullPath(Uri.UnescapeDataString(path).Replace('/', Path.DirectorySeparatorChar), Path.GetDirectoryName(file)!);
                if (!File.Exists(target)) { broken.Add($"{Path.GetRelativePath(siteDir, file)}: {url} (missing file)"); continue; }
                if (frag.Length > 0 && target.EndsWith(".html", StringComparison.OrdinalIgnoreCase) && !IdsOf(target).Contains(frag))
                    broken.Add($"{Path.GetRelativePath(siteDir, file)}: {url} (missing anchor)");
            }
        }
        return broken;
    }

    public static List<string> DuplicateIds(string siteDir)
    {
        var dups = new List<string>();
        foreach (var file in Directory.GetFiles(siteDir, "*.html", SearchOption.AllDirectories))
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in Regex.Matches(File.ReadAllText(file), "\\sid=\"([^\"]*)\""))
                if (!seen.Add(m.Groups[1].Value)) dups.Add($"{Path.GetRelativePath(siteDir, file)}: {m.Groups[1].Value}");
        }
        return dups;
    }
}

public class ApiReferenceTests
{
    private static FixtureRepo Built()
    {
        var f = FixtureRepo.Simple();
        var r = f.BuildWithApi();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        return f;
    }

    [Fact]
    public void Writes_index_and_one_page_per_documented_type_to_the_staff_site_only()
    {
        using var f = Built();
        foreach (var page in new[] { "api/index.html", "api/Widget.html", "api/Widget.Inner.html", "api/Box-1.html", "api/Gadget.html", "api/Mode.html", "api/Escaper.html", "api/Undocumented.html" })
            Assert.True(f.Exists("staff", page), page);
        Assert.Equal(8, Directory.GetFiles(Path.Combine(f.OutDir, "staff", "api"), "*.html").Length);
        Assert.False(Directory.Exists(Path.Combine(f.OutDir, "user", "api")));
        Assert.DoesNotContain(Directory.GetFiles(Path.Combine(f.OutDir, "user"), "*", SearchOption.AllDirectories), p => p.Contains($"{Path.DirectorySeparatorChar}api{Path.DirectorySeparatorChar}"));
    }

    [Theory]
    [InlineData("Other.Thing.#ctor(System.String)", "Thing")]
    [InlineData("Other.Thing.#cctor", "Thing")]
    [InlineData("Other.Thing.Run(System.Int32)", "Thing.Run")]
    [InlineData("Other.Thing.op_Addition(Other.Thing,Other.Thing)", "Thing.operator +")]
    [InlineData("Other.Thing.op_Implicit(System.Int32)~Other.Thing", "Thing.implicit operator Thing")]
    [InlineData("Other.Thing.System#IEquatable{Other#Thing}#Equals(Other.Thing)", "Thing.IEquatable<Thing>.Equals")]
    public void Label_for_a_cref_outside_the_reference_names_a_constructor_by_its_type(string rest, string expected)
    {
        Assert.Equal(expected, ApiReference.MemberShortLabel('M', rest));
    }

    [Theory]
    // The declaring type's arity (summed over nesting) and the method's arity name the type parameters.
    [InlineData('M', "Other.Pair`2.System#IEquatable{Other#Pair{`0,`1}}#Equals(Other.Pair{`0,`1})", "Pair.IEquatable<Pair<T1, T2>>.Equals")]
    [InlineData('M', "Other.Outer`1.Inner`1.System#IEquatable{`1}#Equals(`1)", "Inner.IEquatable<T2>.Equals")]
    [InlineData('M', "Other.Thing.System#IConverter{``0,``1}#Convert``2(``0)", "Thing.IConverter<TMethod1, TMethod2>.Convert")]
    [InlineData('M', "Other.Pair`2.op_Implicit(`0)~Other.Pair{`0,`1}", "Pair.implicit operator Pair<T1, T2>")]
    [InlineData('P', "Other.Pair`2.System#Collections#Generic#IList{`1}#Item(System.Int32)", "Pair.IList<T2>.Item")]
    // Only a method can be an operator: a property, field or event keeps its metadata name.
    [InlineData('P', "Other.Thing.op_Addition", "Thing.op_Addition")]
    [InlineData('F', "Other.Thing.op_Implicit", "Thing.op_Implicit")]
    public void Label_for_a_cref_outside_the_reference_uses_the_real_kind_and_arities(char kind, string rest, string expected)
    {
        Assert.Equal(expected, ApiReference.MemberShortLabel(kind, rest));
    }

    [Fact]
    public void Build_result_counts_api_pages()
    {
        using var f = FixtureRepo.Simple();
        var r = f.BuildWithApi();
        Assert.Equal(8, r.ApiPages);
        Assert.Equal(1, r.PagesPerSite["staff"]); // manifest pages only
    }

    [Fact]
    public void Without_an_xml_path_the_library_build_writes_no_api_and_no_sidebar_entry()
    {
        using var f = FixtureRepo.Simple();
        Assert.True(f.Build().Success);
        Assert.False(Directory.Exists(Path.Combine(f.OutDir, "staff", "api")));
        Assert.DoesNotContain("API reference", f.Html("staff", "index.html"));
    }

    [Fact]
    public void Type_page_renders_summary_remarks_and_member_sections_in_order()
    {
        using var f = Built();
        var html = f.Html("staff", "api/Widget.html");
        Assert.Contains("<title>Widget | MimVnaRetrieval</title>", html);
        Assert.Contains("<h1>Widget</h1>", html);
        Assert.Contains("Demo.Core", Text(Regex.Match(html, "<p class=\"api-namespace\">.*?</p>", RegexOptions.Singleline).Value));
        Assert.Contains("A widget that works with a", html);
        Assert.Contains("<h2 id=\"remarks\">Remarks</h2>", html);
        Assert.Contains("<p>Widgets are not thread safe.</p>", html);
        Assert.Contains("<li>First rule</li>", html);
        Assert.Contains("<pre><code>var w = new Widget(&quot;a&quot;, 1);</code></pre>", html);
        Assert.Contains("<code>Reset</code> between runs", html);
        var order = new[] { "id=\"constructors\"", "id=\"properties\"", "id=\"methods\"", "id=\"fields\"", "id=\"events\"" }.Select(s => html.IndexOf(s, StringComparison.Ordinal)).ToArray();
        Assert.All(order, i => Assert.True(i > 0));
        Assert.Equal(order.OrderBy(i => i), order);
    }

    [Fact]
    public void Method_renders_signature_summary_params_returns_remarks_and_exceptions()
    {
        using var f = Built();
        var html = f.Html("staff", "api/Widget.html");
        Assert.Contains("<h3 id=\"M_BeginSubmitAsync_long_CancellationToken\"><code>BeginSubmitAsync(long, CancellationToken)</code></h3>", html);
        var block = Regex.Match(html, "<section class=\"api-member\">\\s*<h3 id=\"M_BeginSubmitAsync_long_CancellationToken\">.*?</section>", RegexOptions.Singleline).Value;
        Assert.NotEmpty(block);
        Assert.Contains("Starts a submission.", block);
        Assert.Matches(@"<tr><td><code>requestId</code></td><td>The request id\.</td></tr>", block);
        Assert.Matches(@"<tr><td><code>ct</code></td><td>Cancels the wait\.</td></tr>", block);
        Assert.Contains("<h4>Returns</h4>", block);
        Assert.Contains("The new job id, or <code>null</code> when nothing was queued.", block);
        Assert.Contains("<h4>Remarks</h4>", block);
        Assert.Contains("Runs on the thread pool.", block);
        Assert.Contains("<h4>Exceptions</h4>", block);
        Assert.Matches(@"<tr><td><code>InvalidOperationException</code></td><td>The widget is not reset\.</td></tr>", block);
    }

    [Fact]
    public void Constructor_property_indexer_field_and_event_signatures()
    {
        using var f = Built();
        var html = f.Html("staff", "api/Widget.html");
        Assert.Contains("<code>Widget(string, int)</code>", html);
        Assert.Contains("<h3 id=\"P_Name\"><code>Name</code></h3>", html);
        Assert.Contains("<code>Item[int]</code>", html);
        Assert.Contains("<h3 id=\"F_MaxItems\"><code>MaxItems</code></h3>", html);
        Assert.Contains("<h3 id=\"E_Changed\"><code>Changed</code></h3>", html);
        Assert.Matches(@"<td><code>name</code></td><td>The widget name\.</td>", html);
        // paramref in an exception condition
        Assert.Matches(@"<td><code>ArgumentNullException</code></td><td><code>name</code> is null\.</td>", html);
    }

    [Fact]
    public void Overloads_get_distinct_signatures_and_unique_anchors()
    {
        using var f = Built();
        var html = f.Html("staff", "api/Widget.html");
        Assert.Contains("<h3 id=\"M_Reset\"><code>Reset()</code></h3>", html);
        Assert.Contains("<h3 id=\"M_Reset_bool\"><code>Reset(bool)</code></h3>", html);
        Assert.Empty(ApiFixtures.DuplicateIds(Path.Combine(f.OutDir, "staff")));
    }

    [Fact]
    public void Generic_type_and_generic_method_use_T_and_TMethod_names()
    {
        using var f = Built();
        var box = f.Html("staff", "api/Box-1.html");
        Assert.Contains("<h1>Box&lt;T&gt;</h1>", box);
        Assert.Contains("<code>Box(T)</code>", box);
        var widget = f.Html("staff", "api/Widget.html");
        Assert.Contains("<code>Map&lt;TMethod&gt;(IEnumerable&lt;TMethod&gt;, Func&lt;TMethod, string&gt;)</code>", widget);
    }

    [Fact]
    public void Common_shapes_ref_array_nested_generic_and_nullable_are_readable()
    {
        using var f = Built();
        var html = f.Html("staff", "api/Escaper.html");
        Assert.Contains("<code>Wrap(ref string, int[], Dictionary&lt;string, List&lt;int&gt;&gt;, DateTime?)</code>", html);
    }

    [Fact]
    public void See_cref_to_a_type_in_the_reference_is_a_link_and_otherwise_plain_code()
    {
        using var f = Built();
        var html = f.Html("staff", "api/Widget.html");
        Assert.Contains("<a href=\"Gadget.html\"><code>Gadget</code></a>", html);
        Assert.Contains("<code>File</code>", html);
        Assert.DoesNotContain("href=\"File.html\"", html);
        // member cref -> type page plus member anchor (also across pages)
        Assert.Contains("<a href=\"Widget.html#M_Reset\"><code>Widget.Reset</code></a>", html);
        Assert.Contains("<a href=\"Widget.html#M_Reset_bool\"><code>Widget.Reset</code></a>", html);
        Assert.Contains("<a href=\"Widget.html#P_Name\"><code>Widget.Name</code></a>", f.Html("staff", "api/Gadget.html"));
        // exception cref to a type in the reference links too
        Assert.Contains("<td><a href=\"Gadget.html\"><code>Gadget</code></a></td><td>The gadget is busy.</td>", html);
    }

    [Fact]
    public void Nested_type_has_its_own_page_and_is_listed_on_the_outer_page()
    {
        using var f = Built();
        var inner = f.Html("staff", "api/Widget.Inner.html");
        Assert.Contains("<h1>Widget.Inner</h1>", inner);
        Assert.Contains("A nested helper.", inner);
        Assert.Contains("<code>Run()</code>", inner);
        var outer = f.Html("staff", "api/Widget.html");
        Assert.Contains("<h2 id=\"nested-types\">Nested types</h2>", outer);
        Assert.Contains("<a href=\"Widget.Inner.html\">", outer);
        Assert.DoesNotContain("<code>Run()</code>", outer);
    }

    [Fact]
    public void Enum_fields_and_a_type_without_its_own_doc_entry_are_included()
    {
        using var f = Built();
        var mode = f.Html("staff", "api/Mode.html");
        Assert.Contains("<h2 id=\"fields\">Fields</h2>", mode);
        Assert.Contains("<code>Fast</code>", mode);
        Assert.Contains("Check everything.", mode);
        var u = f.Html("staff", "api/Undocumented.html");
        Assert.Contains("<h1>Undocumented</h1>", u);
        Assert.Contains("<code>Run()</code>", u);
    }

    [Fact]
    public void Index_groups_types_by_namespace_with_one_line_summaries_and_links()
    {
        using var f = Built();
        var html = f.Html("staff", "api/index.html");
        Assert.Contains("<h1>API reference</h1>", html);
        var core = html.IndexOf("<h2 id=\"ns-Demo.Core\">Demo.Core</h2>", StringComparison.Ordinal);
        var extra = html.IndexOf("<h2 id=\"ns-Demo.Extra\">Demo.Extra</h2>", StringComparison.Ordinal);
        Assert.True(core > 0 && extra > core);
        Assert.Matches(@"<td><a href=""Widget\.html""><code>Widget</code></a></td><td>A widget that works with a", html);
        Assert.Contains("<a href=\"Widget.Inner.html\"><code>Widget.Inner</code></a></td><td>A nested helper.</td>", html);
        Assert.Contains("<a href=\"Box-1.html\"><code>Box&lt;T&gt;</code></a></td><td>Holds one value.</td>", html);
        // Mode is in Demo.Extra, i.e. after that heading
        Assert.True(html.IndexOf("href=\"Mode.html\"", StringComparison.Ordinal) > extra);
        Assert.True(html.IndexOf("href=\"Gadget.html\"", StringComparison.Ordinal) < extra);
    }

    [Fact]
    public void Api_pages_use_the_same_layout_and_the_staff_sidebar_has_an_API_reference_entry()
    {
        using var f = Built();
        foreach (var page in new[] { "index.html", "api/index.html", "api/Widget.html" })
        {
            var html = f.Html("staff", page);
            var up = string.Concat(Enumerable.Repeat("../", page.Count(c => c == '/')));
            Assert.Contains($"<header class=\"osu-navbar\"><img src=\"{up}assets/osu-navbar.svg\"", html);
            Assert.Contains("<span class=\"site-subtitle\">Radiation Oncology</span>", html);
            Assert.Contains("<main class=\"content\">", html);
            Assert.Matches(@"<footer class=""site-footer""><div class=""inner"">Built \d{4}-\d{2}-\d{2} from (\w{7,}|unknown commit)</div></footer>", html);
            var nav = Regex.Match(html, "<nav class=\"sidebar\".*?</nav>", RegexOptions.Singleline).Value;
            Assert.Contains($"<a href=\"{(page.StartsWith("api/") ? "" : "api/")}index.html\"", nav);
            Assert.Contains(">API reference</a>", nav);
            Assert.Contains($"<a href=\"{up}index.html\"", nav);
        }
        Assert.Contains("<a href=\"index.html\" aria-current=\"page\">API reference</a>", f.Html("staff", "api/index.html"));
        Assert.DoesNotContain("API reference", f.Html("user", "index.html"));
    }

    [Fact]
    public void Api_pages_pass_the_link_and_anchor_check_and_have_a_contents_list()
    {
        using var f = Built();
        Assert.Empty(ApiFixtures.BrokenLinks(Path.Combine(f.OutDir, "staff")));
        Assert.Empty(ApiFixtures.DuplicateIds(Path.Combine(f.OutDir, "staff")));
        var html = f.Html("staff", "api/Widget.html");
        Assert.Contains("<div class=\"toc-title\">On this page</div>", html);
        Assert.Contains("<a href=\"#M_Reset\">", html);
    }

    [Fact]
    public void Doc_text_is_html_escaped_and_never_becomes_markup()
    {
        using var f = Built();
        var html = f.Html("staff", "api/Escaper.html");
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
        Assert.DoesNotContain("<script>alert", html);
        Assert.Contains("&amp; &quot;quotes&quot; safely.", html);
        var main = Regex.Match(html, "<main class=\"content\">.*?</main>", RegexOptions.Singleline).Value;
        Assert.DoesNotContain("<img", main);
        Assert.DoesNotContain("example.org", html);
    }

    [Fact]
    public void Staff_markdown_can_link_api_pages_and_members_and_gets_relative_urls()
    {
        using var f = new FixtureRepo();
        f.Write("docs/guide/a.md", "# A\n\n[w](../api/Widget.html) [idx](api/index.html) [m](../api/Widget.html#M_Reset_bool)\n");
        f.Write("docs/guide/deep.md", "# Deep\n\n[w](../api/Widget.html)\n");
        f.Manifest(new[]
        {
            new P("docs/guide/a.md", "a.html", "A", "S", 1, "staff"),
            new P("docs/guide/deep.md", "records/deep/index.html", "Deep", "S", 2, "staff"),
        });
        var r = f.BuildWithApi();
        Assert.True(r.Success, string.Join("\n", r.Errors));
        var a = f.Html("staff", "a.html");
        Assert.Contains("<a href=\"api/Widget.html\">w</a>", a);
        Assert.Contains("<a href=\"api/index.html\">idx</a>", a);
        Assert.Contains("<a href=\"api/Widget.html#M_Reset_bool\">m</a>", a);
        Assert.Contains("<a href=\"../../api/Widget.html\">w</a>", f.Html("staff", "records/deep/index.html"));
        Assert.Empty(ApiFixtures.BrokenLinks(Path.Combine(f.OutDir, "staff")));
    }

    [Fact]
    public void Staff_markdown_link_to_a_missing_api_page_or_anchor_fails()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n\n[x](../api/Nope.html)\n\n[y](../api/Widget.html#nope)\n");
        f.Manifest(new[] { new P("docs/a.md", "a.html", "A", "S", 1, "staff") });
        var r = f.BuildWithApi();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.File == "docs/a.md" && e.Line == 3 && e.Message.Contains("Nope.html"));
        Assert.Contains(r.Errors, e => e.File == "docs/a.md" && e.Line == 5 && e.Message.Contains("#nope"));
    }

    [Fact]
    public void User_page_linking_an_api_page_fails_the_cross_site_check()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n\n[w](../api/Widget.html)\n");
        f.Manifest(new[] { new P("docs/a.md", "a.html", "A", "S", 1, "user", "staff") });
        var r = f.BuildWithApi();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.File == "docs/a.md" && e.Line == 3 && e.Message.Contains("is not in the user site"));
        Assert.DoesNotContain(r.Errors, e => e.Message.Contains("is not in the staff site"));
    }

    [Fact]
    public void Manifest_output_inside_staff_api_folder_is_reserved()
    {
        using var f = new FixtureRepo();
        f.Write("docs/a.md", "# A\n");
        f.Manifest(new[] { new P("docs/a.md", "api/index.html", "A", "S", 1, "staff") });
        var r = f.BuildWithApi();
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.Message.Contains("api/") && e.Message.Contains("reserved"));
    }

    [Fact]
    public void Missing_xml_file_fails_the_build_naming_the_path_and_leaves_old_output()
    {
        using var f = FixtureRepo.Simple();
        Assert.True(f.BuildWithApi().Success);
        var missing = Path.Combine(f.Root, "nope", "MimVnaRetrieval.xml");
        var r = f.Build(o => o.XmlDocPath = missing);
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.ToString().Contains(missing));
        Assert.True(f.Exists("staff", "api/Widget.html"));
    }

    [Fact]
    public void Malformed_xml_fails_the_build_naming_the_file()
    {
        using var f = FixtureRepo.Simple();
        f.Write("bad.xml", "<doc><members><member name=\"T:A.B\"></members>");
        var r = f.Build(o => o.XmlDocPath = Path.Combine(f.Root, "bad.xml"));
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.ToString().Contains("bad.xml"));
    }

    private static (int code, string stdout, string stderr) Run(string cwd, params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var code = Cli.Run(args, o, e, cwd);
        return (code, o.ToString(), e.ToString());
    }

    [Fact]
    public void Cli_xml_flag_builds_the_api_reference()
    {
        using var f = FixtureRepo.Simple();
        var (code, stdout, err) = Run(f.Root, "--out", "artifacts/docs", "--xml", ApiFixtures.Xml);
        Assert.True(code == 0, err);
        Assert.True(f.Exists("staff", "api/Widget.html"));
        Assert.Contains("api", stdout);
    }

    [Fact]
    public void Cli_missing_xml_exits_non_zero_and_names_the_path()
    {
        using var f = FixtureRepo.Simple();
        var missing = Path.Combine(f.Root, "missing.xml");
        var (code, _, err) = Run(f.Root, "--out", "artifacts/docs", "--xml", missing);
        Assert.NotEqual(0, code);
        Assert.Contains(missing, err);
        Assert.False(Directory.Exists(Path.Combine(f.OutDir, "staff")));
    }

    [Fact]
    public void Cli_xml_flag_without_a_value_is_a_usage_error()
    {
        using var f = FixtureRepo.Simple();
        var (code, _, err) = Run(f.Root, "--out", "artifacts/docs", "--xml");
        Assert.Equal(2, code);
        Assert.Contains("Usage", err);
        Assert.Contains("--xml", err);
    }

    [Fact]
    public void Real_service_xml_is_next_to_the_test_assembly_via_the_project_reference_chain()
    {
        Assert.True(File.Exists(ApiFixtures.RealXml), "MimVnaRetrieval.xml missing from " + AppContext.BaseDirectory);
    }

    [Fact]
    public void Real_xml_via_the_default_xml_path_yields_pages_for_the_core_types()
    {
        using var f = FixtureRepo.Simple();
        var (code, _, err) = Run(f.Root, "--out", "artifacts/docs"); // no --xml: AppContext.BaseDirectory/MimVnaRetrieval.xml
        Assert.True(code == 0, err);
        foreach (var t in new[] { "TransferOutcome", "Repository", "SelectionEngine" })
            Assert.True(f.Exists("staff", $"api/{t}.html"), t);
        Assert.Contains("Select", Text(f.Html("staff", "api/SelectionEngine.html")));
        Assert.True(Directory.GetFiles(Path.Combine(f.OutDir, "staff", "api"), "*.html").Length > 30);
        Assert.False(Directory.Exists(Path.Combine(f.OutDir, "user", "api")));
        var staff = Path.Combine(f.OutDir, "staff");
        Assert.Empty(ApiFixtures.BrokenLinks(staff));
        Assert.Empty(ApiFixtures.DuplicateIds(staff));
    }

    private static string Text(string html) => ApiFixtures.Text(html);
}

/// <summary>G3-5: explicit generic interface implementations, operators and function pointers read like C#.</summary>
public class ApiSignatureCosmeticsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "api-cosmetics-" + Guid.NewGuid().ToString("N"));

    public ApiSignatureCosmeticsTests() => Directory.CreateDirectory(_dir);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string WriteXml(params string[] ids)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".xml");
        var members = string.Join("\n", ids.Select(i => $"<member name=\"{System.Security.SecurityElement.Escape(i)}\"><summary>x</summary></member>"));
        File.WriteAllText(path, $"<?xml version=\"1.0\"?><doc><assembly><name>T</name></assembly><members>{members}</members></doc>");
        return path;
    }

    private ApiReference Load(params string[] ids) => ApiReference.Load(WriteXml(ids));

    private static string Sig(ApiReference api, string id) => api.MembersById[id].Signature;

    [Theory]
    [InlineData("M:N.C.System#Collections#Generic#IEnumerable{T}#GetEnumerator", "IEnumerable<T>.GetEnumerator()")]
    [InlineData("M:N.C.System#IEquatable{N#Foo}#Equals(N.Foo)", "IEquatable<Foo>.Equals(Foo)")]
    [InlineData("M:N.C.System#Collections#Generic#IDictionary{System#String,N#Foo}#TryGetValue(System.String,N.Foo@)", "IDictionary<string, Foo>.TryGetValue(string, ref Foo)")]
    [InlineData("M:N.C.System#Collections#Generic#IDictionary{System#String,System#Collections#Generic#List{N#Foo}}#Clear", "IDictionary<string, List<Foo>>.Clear()")]
    [InlineData("M:N.C`1.System#Collections#Generic#IEnumerable{T}#GetEnumerator", "IEnumerable<T>.GetEnumerator()")]
    [InlineData("M:N.C.N#IMapper{N#Foo}#Map``1(``0)", "IMapper<Foo>.Map<TMethod>(TMethod)")]
    [InlineData("P:N.C.System#Collections#Generic#IList{T}#Item(System.Int32)", "IList<T>.Item[int]")]
    [InlineData("P:N.C.System#Collections#Generic#ICollection{T}#Count", "ICollection<T>.Count")]
    [InlineData("E:N.C.N#IHasEvent{N#Foo}#Changed", "IHasEvent<Foo>.Changed")]
    [InlineData("M:N.C#System#Collections#Generic#IEnumerable{T}#GetEnumerator", "IEnumerable<T>.GetEnumerator()")]
    public void Explicit_implementation_of_a_generic_interface_renders_angle_brackets(string id, string expected)
    {
        var api = Load(id);
        var sig = Sig(api, id);
        Assert.Equal(expected, sig);
        Assert.DoesNotContain("{", sig);
        Assert.DoesNotContain("#", sig);
    }

    [Fact]
    public void Explicit_implementation_of_a_non_generic_interface_is_left_as_it_was()
    {
        var id = "M:N.C.System#IDisposable#Dispose";
        Assert.Equal("System.IDisposable.Dispose()", Sig(Load(id), id));
    }

    [Theory]
    [InlineData("op_UnaryPlus", "+")]
    [InlineData("op_UnaryNegation", "-")]
    [InlineData("op_LogicalNot", "!")]
    [InlineData("op_OnesComplement", "~")]
    [InlineData("op_Increment", "++")]
    [InlineData("op_Decrement", "--")]
    [InlineData("op_True", "true")]
    [InlineData("op_False", "false")]
    [InlineData("op_CheckedUnaryNegation", "checked -")]
    [InlineData("op_CheckedIncrement", "checked ++")]
    [InlineData("op_CheckedDecrement", "checked --")]
    public void Unary_operators_render_with_their_symbol(string metadataName, string symbol)
    {
        var id = $"M:N.Vec.{metadataName}(N.Vec)";
        Assert.Equal($"operator {symbol}(Vec)", Sig(Load(id), id));
    }

    [Theory]
    [InlineData("op_Addition", "+")]
    [InlineData("op_Subtraction", "-")]
    [InlineData("op_Multiply", "*")]
    [InlineData("op_Division", "/")]
    [InlineData("op_Modulus", "%")]
    [InlineData("op_BitwiseAnd", "&")]
    [InlineData("op_BitwiseOr", "|")]
    [InlineData("op_ExclusiveOr", "^")]
    [InlineData("op_LeftShift", "<<")]
    [InlineData("op_RightShift", ">>")]
    [InlineData("op_UnsignedRightShift", ">>>")]
    [InlineData("op_Equality", "==")]
    [InlineData("op_Inequality", "!=")]
    [InlineData("op_LessThan", "<")]
    [InlineData("op_GreaterThan", ">")]
    [InlineData("op_LessThanOrEqual", "<=")]
    [InlineData("op_GreaterThanOrEqual", ">=")]
    [InlineData("op_CheckedAddition", "checked +")]
    [InlineData("op_CheckedSubtraction", "checked -")]
    [InlineData("op_CheckedMultiply", "checked *")]
    [InlineData("op_CheckedDivision", "checked /")]
    [InlineData("op_AdditionAssignment", "+=")]
    [InlineData("op_SubtractionAssignment", "-=")]
    [InlineData("op_MultiplicationAssignment", "*=")]
    [InlineData("op_DivisionAssignment", "/=")]
    [InlineData("op_CheckedMultiplicationAssignment", "checked *=")]
    [InlineData("op_CheckedIncrementAssignment", "checked ++")]
    [InlineData("op_ModulusAssignment", "%=")]
    [InlineData("op_BitwiseAndAssignment", "&=")]
    [InlineData("op_BitwiseOrAssignment", "|=")]
    [InlineData("op_ExclusiveOrAssignment", "^=")]
    [InlineData("op_LeftShiftAssignment", "<<=")]
    [InlineData("op_RightShiftAssignment", ">>=")]
    [InlineData("op_UnsignedRightShiftAssignment", ">>>=")]
    public void Binary_operators_render_with_their_symbol(string metadataName, string symbol)
    {
        var id = $"M:N.Vec.{metadataName}(N.Vec,System.Int32)";
        var sig = Sig(Load(id), id);
        Assert.Equal($"operator {symbol}(Vec, int)", sig);
        Assert.DoesNotContain("op_", sig);
    }

    [Fact]
    public void A_checked_compound_assignment_spelled_with_the_plain_multiply_name_is_not_an_operator()
    {
        // The compiler emits op_CheckedMultiplicationAssignment; op_CheckedMultiplyAssignment is an ordinary method name.
        var id = "M:N.Vec.op_CheckedMultiplyAssignment(N.Vec)";
        Assert.Equal("op_CheckedMultiplyAssignment(Vec)", Sig(Load(id), id));
    }

    [Theory]
    [InlineData("M:N.Vec.op_Implicit(System.Int32)~N.Vec", "implicit operator Vec(int)")]
    [InlineData("M:N.Vec.op_Explicit(N.Vec)~System.Int32", "explicit operator int(Vec)")]
    [InlineData("M:N.Vec.op_Explicit(N.Vec)~System.Collections.Generic.List{System.String}", "explicit operator List<string>(Vec)")]
    [InlineData("M:N.Vec.op_CheckedExplicit(N.Vec)~System.Int64", "explicit operator checked long(Vec)")]
    public void Conversion_operators_name_the_target_type_after_the_tilde(string id, string expected)
    {
        var sig = Sig(Load(id), id);
        Assert.Equal(expected, sig);
        Assert.DoesNotContain("→", sig);
    }

    [Fact]
    public void An_operator_on_a_generic_type_uses_the_type_parameter_name()
    {
        var id = "M:N.Box`1.op_Implicit(`0)~N.Box{`0}";
        Assert.Equal("implicit operator Box<T>(T)", Sig(Load(id), id));
    }

    [Theory]
    [InlineData("M:N.C.Run(=FUNC:System.Void(System.Int32,System.String))", "Run(delegate*<int, string, void>)")]
    [InlineData("M:N.C.Run(=FUNC:System.Int32())", "Run(delegate*<int>)")]
    [InlineData("M:N.C.Run(=FUNC:System.Void(System.Int32),System.String)", "Run(delegate*<int, void>, string)")]
    [InlineData("M:N.C.Run(System.String,=FUNC:System.Void(=FUNC:System.Void(System.Int32)))", "Run(string, delegate*<delegate*<int, void>, void>)")]
    [InlineData("M:N.C.Run(=FUNC:System.Void(System.Int32)[])", "Run(delegate*<int, void>[])")]
    [InlineData("M:N.C.Run(=FUNC:System.Void(System.Int32)*)", "Run(delegate*<int, void>*)")]
    [InlineData("M:N.C.Run(=FUNC:System.Collections.Generic.List{System.Int32}(N.Foo@))", "Run(delegate*<ref Foo, List<int>>)")]
    public void Function_pointer_parameter_renders_as_delegate_star(string id, string expected)
    {
        Assert.Equal(expected, Sig(Load(id), id));
    }

    [Theory]
    [InlineData("M:N.C.Run(=FUNC:)")]
    [InlineData("M:N.C.Run(=FUNC:System.Void(System.Int32")]
    [InlineData("M:N.C.Run(=FUNC:System.Void)")]
    [InlineData("M:N.C.Run(=FUNC:(System.Int32))")]
    [InlineData("M:N.C.Run(=FUNC:System.Void(,))")]
    [InlineData("M:N.C.Run(=FUNC:System.Void(System.Int32!x))")]
    [InlineData("M:N.C.Run(=FUNC:")]
    public void Malformed_function_pointer_never_throws_and_leaves_no_raw_marker(string id)
    {
        var sig = Sig(Load(id), id);
        Assert.DoesNotContain("=FUNC", sig);
        Assert.StartsWith("Run(", sig);
    }

    [Theory]
    [InlineData("op_Equality", "op_Inequality")]
    [InlineData("op_Addition", "op_Subtraction")]
    [InlineData("op_LessThan", "op_GreaterThan")]
    [InlineData("op_CheckedAddition", "op_CheckedSubtraction")]
    [InlineData("op_AdditionAssignment", "op_SubtractionAssignment")]
    public void Operators_with_the_same_parameters_get_anchors_from_their_metadata_names_in_any_order(string first, string second)
    {
        var a = $"M:N.Vec.{first}(N.Vec,N.Vec)";
        var b = $"M:N.Vec.{second}(N.Vec,N.Vec)";
        foreach (var api in new[] { Load(a, b), Load(b, a) })
        {
            Assert.Equal($"M_{first}_Vec_Vec", api.MembersById[a].Anchor);
            Assert.Equal($"M_{second}_Vec_Vec", api.MembersById[b].Anchor);
        }
    }

    [Fact]
    public void Unary_operators_and_conversions_get_distinct_anchors()
    {
        var api = Load("M:N.Vec.op_UnaryPlus(N.Vec)", "M:N.Vec.op_UnaryNegation(N.Vec)",
            "M:N.Vec.op_Implicit(System.Int32)~N.Vec", "M:N.Vec.op_Explicit(N.Vec)~System.Int32", "M:N.Vec.op_CheckedExplicit(N.Vec)~System.Int32");
        Assert.Equal("M_op_UnaryPlus_Vec", api.MembersById["M:N.Vec.op_UnaryPlus(N.Vec)"].Anchor);
        Assert.Equal("M_op_UnaryNegation_Vec", api.MembersById["M:N.Vec.op_UnaryNegation(N.Vec)"].Anchor);
        // A conversion names its target type, which tells overloads apart, so its anchor still comes from the signature.
        Assert.Equal("M_implicit_operator_Vec_int", api.MembersById["M:N.Vec.op_Implicit(System.Int32)~N.Vec"].Anchor);
        Assert.Equal("M_explicit_operator_int_Vec", api.MembersById["M:N.Vec.op_Explicit(N.Vec)~System.Int32"].Anchor);
        Assert.Equal("M_explicit_operator_checked_int_Vec", api.MembersById["M:N.Vec.op_CheckedExplicit(N.Vec)~System.Int32"].Anchor);
    }

    [Fact]
    public void Built_pages_show_the_new_signatures_keep_file_names_and_unique_anchors()
    {
        var xml = WriteXml(
            "M:N.Vec.op_Addition(N.Vec,N.Vec)", "M:N.Vec.op_Equality(N.Vec,N.Vec)", "M:N.Vec.op_Inequality(N.Vec,N.Vec)",
            "M:N.Vec.op_Implicit(System.Int32)~N.Vec", "M:N.Vec.op_Explicit(N.Vec)~System.Int32",
            "M:N.Vec.System#Collections#Generic#IEnumerable{N#Foo}#GetEnumerator", "M:N.Vec.System#IEquatable{N#Vec}#Equals(N.Vec)",
            "M:N.Vec.Plain(System.Int32)", "M:N.Vec.Run(=FUNC:System.Void(System.Int32))");
        using var f = FixtureRepo.Simple();
        var r = f.Build(o => o.XmlDocPath = xml);
        Assert.True(r.Success, string.Join("\n", r.Errors));
        Assert.True(f.Exists("staff", "api/Vec.html"));
        var html = f.Html("staff", "api/Vec.html");
        var text = ApiFixtures.Text(html);
        foreach (var s in new[] { "operator +(Vec, Vec)", "operator ==(Vec, Vec)", "operator !=(Vec, Vec)", "implicit operator Vec(int)", "explicit operator int(Vec)",
                     "IEnumerable<Foo>.GetEnumerator()", "IEquatable<Vec>.Equals(Vec)", "Run(delegate*<int, void>)", "Plain(int)" })
            Assert.Contains(s, text);
        Assert.DoesNotContain("op_", text);
        Assert.DoesNotContain("=FUNC", text);
        Assert.DoesNotContain("#", Regex.Replace(text, "N#", ""));
        Assert.Empty(ApiFixtures.DuplicateIds(Path.Combine(f.OutDir, "staff")));
        Assert.Empty(ApiFixtures.BrokenLinks(Path.Combine(f.OutDir, "staff")));
        Assert.Contains("id=\"M_Plain_int\"", html); // ordinary members keep their anchors
    }
}
