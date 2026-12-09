using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DocsBuilder;

/// <summary>One generated API page before it is wrapped in the site layout.</summary>
internal sealed record ApiPageBody(string Output, string Title, string Body, List<TocItem> Toc, HashSet<string> Ids);

/// <summary>Turns the parsed XML doc model into HTML page bodies. All text is HTML-escaped.</summary>
internal sealed class ApiRenderer
{
    private static readonly Regex IdAttr = new("\\sid=\"([^\"]*)\"", RegexOptions.Compiled);
    private static readonly Regex HrefAttr = new("\\bhref=\"([^\"]*)\"", RegexOptions.Compiled);
    private static readonly Regex Spaces = new("\\s+", RegexOptions.Compiled);

    private readonly ApiReference _api;

    private ApiRenderer(ApiReference api) => _api = api;

    private static string E(string s) => WebUtility.HtmlEncode(s);

    /// <summary>Renders the index and one page per type. Problems (duplicate ids, broken internal links) are returned in <paramref name="problems"/>.</summary>
    public static List<ApiPageBody> RenderAll(ApiReference api, List<(string File, string Message)> problems)
    {
        var r = new ApiRenderer(api);
        var pages = new List<ApiPageBody> { r.RenderIndex() };
        pages.AddRange(api.Types.Select(r.RenderType));
        r.Verify(pages, problems);
        return pages;
    }

    // ---- pages ----

    private ApiPageBody RenderIndex()
    {
        var sb = new StringBuilder();
        var toc = new List<TocItem>();
        sb.Append("<h1>API reference</h1>\n");
        sb.Append("<p>Every documented type, grouped by namespace. Generated from the compiler's XML documentation file.</p>\n");
        foreach (var g in _api.ByNamespace())
        {
            var ns = g.Key.Length == 0 ? "(global namespace)" : g.Key;
            var id = "ns-" + ns;
            toc.Add(new TocItem(2, id, ns));
            sb.Append("<h2 id=\"").Append(E(id)).Append("\">").Append(E(ns)).Append("</h2>\n");
            sb.Append("<table class=\"api-types\">\n<thead><tr><th>Type</th><th>Summary</th></tr></thead>\n<tbody>\n");
            foreach (var t in g) sb.Append(TypeRow(t));
            sb.Append("</tbody>\n</table>\n");
        }
        return Page(ApiReference.IndexOutput, "API reference", sb, toc);
    }

    private string TypeRow(ApiType t)
        => "<tr><td><a href=\"" + E(t.FileName) + "\"><code>" + E(t.Display) + "</code></a></td><td>" + SummaryLine(t.Doc) + "</td></tr>\n";

    private ApiPageBody RenderType(ApiType t)
    {
        var sb = new StringBuilder();
        var toc = new List<TocItem>();
        sb.Append("<h1>").Append(E(t.Display)).Append("</h1>\n");
        sb.Append("<p class=\"api-namespace\">Namespace: <code>").Append(E(t.Namespace.Length == 0 ? "(global namespace)" : t.Namespace)).Append("</code></p>\n");
        if (t.Doc != null)
        {
            sb.Append(Blocks(t.Doc.Element("summary")));
            Tables(sb, t.Doc, "Type parameters", "typeparam");
            Tables(sb, t.Doc, "Parameters", "param");
            if (HasContent(t.Doc.Element("remarks")))
            {
                toc.Add(new TocItem(2, "remarks", "Remarks"));
                sb.Append("<h2 id=\"remarks\">Remarks</h2>\n").Append(Blocks(t.Doc.Element("remarks")));
            }
            SeeAlso(sb, t.Doc);
        }
        if (t.Nested.Count > 0)
        {
            toc.Add(new TocItem(2, "nested-types", "Nested types"));
            sb.Append("<h2 id=\"nested-types\">Nested types</h2>\n<table class=\"api-types\">\n<thead><tr><th>Type</th><th>Summary</th></tr></thead>\n<tbody>\n");
            foreach (var n in t.Nested) sb.Append(TypeRow(n));
            sb.Append("</tbody>\n</table>\n");
        }
        foreach (var (kind, id, title) in new[]
        {
            (ApiMemberKind.Constructor, "constructors", "Constructors"), (ApiMemberKind.Property, "properties", "Properties"),
            (ApiMemberKind.Method, "methods", "Methods"), (ApiMemberKind.Field, "fields", "Fields"), (ApiMemberKind.Event, "events", "Events"),
        })
        {
            var members = t.Members.Where(m => m.Kind == kind).ToList();
            if (members.Count == 0) continue;
            toc.Add(new TocItem(2, id, title));
            sb.Append("<h2 id=\"").Append(id).Append("\">").Append(title).Append("</h2>\n");
            foreach (var m in members)
            {
                toc.Add(new TocItem(3, m.Anchor, m.Signature));
                RenderMember(sb, m);
            }
        }
        return Page(t.Output, t.Display, sb, toc);
    }

    private ApiPageBody Page(string output, string title, StringBuilder body, List<TocItem> toc)
    {
        var html = body.ToString();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in IdAttr.Matches(html)) ids.Add(WebUtility.HtmlDecode(m.Groups[1].Value));
        return new ApiPageBody(output, title, html, toc, ids);
    }

    private void RenderMember(StringBuilder sb, ApiMember m)
    {
        sb.Append("<section class=\"api-member\">\n<h3 id=\"").Append(E(m.Anchor)).Append("\"><code>").Append(E(m.Signature)).Append("</code></h3>\n");
        var d = m.Doc;
        if (d != null)
        {
            sb.Append(Blocks(d.Element("summary")));
            Tables(sb, d, "Type parameters", "typeparam");
            Tables(sb, d, "Parameters", "param");
            if (HasContent(d.Element("returns"))) sb.Append("<h4>Returns</h4>\n").Append(Blocks(d.Element("returns")));
            if (HasContent(d.Element("remarks"))) sb.Append("<h4>Remarks</h4>\n").Append(Blocks(d.Element("remarks")));
            var ex = d.Elements("exception").ToList();
            if (ex.Count > 0)
            {
                sb.Append("<h4>Exceptions</h4>\n<table class=\"api-exceptions\">\n<thead><tr><th>Exception</th><th>Condition</th></tr></thead>\n<tbody>\n");
                foreach (var e in ex)
                    sb.Append("<tr><td>").Append(Cref((string?)e.Attribute("cref"))).Append("</td><td>").Append(Cell(e)).Append("</td></tr>\n");
                sb.Append("</tbody>\n</table>\n");
            }
            SeeAlso(sb, d);
        }
        sb.Append("</section>\n");
    }

    private void Tables(StringBuilder sb, XElement doc, string heading, string element)
    {
        var items = doc.Elements(element).ToList();
        if (items.Count == 0) return;
        sb.Append("<h4>").Append(heading).Append("</h4>\n<table class=\"api-params\">\n<thead><tr><th>Name</th><th>Description</th></tr></thead>\n<tbody>\n");
        foreach (var p in items)
            sb.Append("<tr><td><code>").Append(E((string?)p.Attribute("name") ?? "")).Append("</code></td><td>").Append(Cell(p)).Append("</td></tr>\n");
        sb.Append("</tbody>\n</table>\n");
    }

    private void SeeAlso(StringBuilder sb, XElement doc)
    {
        var items = doc.Elements("seealso").ToList();
        if (items.Count == 0) return;
        sb.Append("<h4>See also</h4>\n<ul>\n");
        foreach (var s in items) sb.Append("<li>").Append(Inline(new[] { s })).Append("</li>\n");
        sb.Append("</ul>\n");
    }

    // ---- doc text ----

    private static bool HasContent(XElement? e) => e != null && (e.Elements().Any() || e.Value.Trim().Length > 0);

    /// <summary>Block content: paragraphs, lists and code blocks.</summary>
    private string Blocks(XElement? e) => e == null ? "" : BlocksOf(e.Nodes());

    private string BlocksOf(IEnumerable<XNode> nodes)
    {
        var outp = new StringBuilder();
        var buf = new StringBuilder();
        void Flush()
        {
            var text = buf.ToString().Trim();
            buf.Clear();
            if (text.Length > 0) outp.Append("<p>").Append(text).Append("</p>\n");
        }
        foreach (var n in nodes)
        {
            if (n is XElement el)
            {
                switch (el.Name.LocalName)
                {
                    case "para": Flush(); outp.Append(BlocksOf(el.Nodes())); continue;
                    case "list": Flush(); outp.Append(List(el)); continue;
                    case "code": Flush(); outp.Append("<pre><code>").Append(E(Dedent(PlainText(el)))).Append("</code></pre>\n"); continue;
                }
            }
            buf.Append(Inline(new[] { n }));
        }
        Flush();
        return outp.ToString();
    }

    /// <summary>A table cell: one paragraph is unwrapped, more stay as blocks.</summary>
    private string Cell(XElement e)
    {
        var html = BlocksOf(e.Nodes());
        return html.StartsWith("<p>", StringComparison.Ordinal) && html.EndsWith("</p>\n", StringComparison.Ordinal) && html.IndexOf("</p>", StringComparison.Ordinal) == html.Length - 5
            ? html[3..^5]
            : html;
    }

    private string SummaryLine(XElement? doc)
    {
        var html = Blocks(doc?.Element("summary"));
        var m = Regex.Match(html, "^<p>(.*?)</p>", RegexOptions.Singleline);
        return m.Success ? m.Groups[1].Value : "";
    }

    private string List(XElement list)
    {
        var type = ((string?)list.Attribute("type") ?? "bullet").ToLowerInvariant();
        var sb = new StringBuilder();
        if (type == "table")
        {
            sb.Append("<table class=\"api-list\">\n");
            var header = list.Element("listheader");
            if (header != null)
                sb.Append("<thead><tr><th>").Append(InlineOf(header.Element("term"))).Append("</th><th>").Append(InlineOf(header.Element("description"))).Append("</th></tr></thead>\n");
            sb.Append("<tbody>\n");
            foreach (var item in list.Elements("item"))
                sb.Append("<tr><td>").Append(InlineOf(item.Element("term"))).Append("</td><td>").Append(InlineOf(item.Element("description"))).Append("</td></tr>\n");
            sb.Append("</tbody>\n</table>\n");
            return sb.ToString();
        }
        var tag = type == "number" ? "ol" : "ul";
        sb.Append('<').Append(tag).Append(">\n");
        foreach (var item in list.Elements("item"))
        {
            var term = item.Element("term");
            var desc = item.Element("description");
            string text;
            if (term != null && desc != null) text = "<strong>" + InlineOf(term) + "</strong> – " + InlineOf(desc);
            else text = desc != null ? InlineOf(desc) : term != null ? InlineOf(term) : Inline(item.Nodes()).Trim();
            sb.Append("<li>").Append(text).Append("</li>\n");
        }
        sb.Append("</").Append(tag).Append(">\n");
        return sb.ToString();
    }

    private string InlineOf(XElement? e) => e == null ? "" : Inline(e.Nodes()).Trim();

    private string Inline(IEnumerable<XNode> nodes)
    {
        var sb = new StringBuilder();
        foreach (var n in nodes)
        {
            switch (n)
            {
                case XText t:
                    sb.Append(E(Spaces.Replace(t.Value, " ")));
                    break;
                case XElement el:
                    sb.Append(InlineElement(el));
                    break;
            }
        }
        return sb.ToString();
    }

    private string InlineElement(XElement el)
    {
        switch (el.Name.LocalName)
        {
            case "see":
            case "seealso":
                if ((string?)el.Attribute("cref") is { Length: > 0 } cref) return Cref(cref);
                if ((string?)el.Attribute("langword") is { Length: > 0 } lw) return "<code>" + E(lw) + "</code>";
                if ((string?)el.Attribute("href") is { Length: > 0 } href)
                {
                    var text = Inline(el.Nodes()).Trim();
                    if (text.Length == 0) text = E(href);
                    return Regex.IsMatch(href, "^(https?://|mailto:)", RegexOptions.IgnoreCase) ? "<a href=\"" + E(href) + "\">" + text + "</a>" : "<code>" + text + "</code>";
                }
                return Inline(el.Nodes());
            case "paramref":
            case "typeparamref":
                return "<code>" + E((string?)el.Attribute("name") ?? "") + "</code>";
            case "c":
                return "<code>" + E(Spaces.Replace(PlainText(el), " ")) + "</code>";
            case "code":
                return "<code>" + E(Spaces.Replace(PlainText(el), " ").Trim()) + "</code>";
            case "br":
                return "<br>";
            case "inheritdoc":
                return "";
            default:
                return Inline(el.Nodes());
        }
    }

    private static string PlainText(XElement el) => string.Concat(el.DescendantNodes().OfType<XText>().Select(t => t.Value));

    private static string Dedent(string raw)
    {
        var lines = raw.Replace("\r\n", "\n").Split('\n').ToList();
        while (lines.Count > 0 && lines[0].Trim().Length == 0) lines.RemoveAt(0);
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        if (lines.Count == 0) return "";
        var min = lines.Where(l => l.Trim().Length > 0).Min(l => l.Length - l.TrimStart().Length);
        return string.Join("\n", lines.Select(l => l.Length >= min ? l[min..].TrimEnd() : l.Trim()));
    }

    // ---- cref ----

    /// <summary>A link to the type page (plus member anchor) when the target is in the reference, otherwise the short name in code.</summary>
    private string Cref(string? cref)
    {
        if (string.IsNullOrWhiteSpace(cref)) return "<code></code>";
        var prefix = cref.Length > 2 && cref[1] == ':' ? cref[0] : '\0';
        var rest = prefix == '\0' ? cref : cref[2..];
        if (prefix == 'T' && _api.TypesByKey.TryGetValue(rest, out var t))
        {
            return "<a href=\"" + E(t.FileName) + "\"><code>" + E(t.Display) + "</code></a>";
        }
        if (prefix is 'M' or 'P' or 'F' or 'E' && _api.MembersById.TryGetValue(cref, out var member))
        {
            var label = member.Kind == ApiMemberKind.Constructor ? member.Type.Display : member.Type.Display + "." + member.Name;
            return "<a href=\"" + E(member.Type.FileName) + "#" + E(member.Anchor) + "\"><code>" + E(label) + "</code></a>";
        }
        var text = prefix is 'M' or 'P' or 'F' or 'E' ? ApiReference.MemberShortLabel(prefix, rest) : ApiReference.ShortName(rest);
        return "<code>" + E(text) + "</code>";
    }

    // ---- checks ----

    private void Verify(List<ApiPageBody> pages, List<(string File, string Message)> problems)
    {
        var byFile = pages.ToDictionary(p => p.Output["api/".Length..], StringComparer.Ordinal);
        foreach (var p in pages)
        {
            // duplicate ids
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in IdAttr.Matches(p.Body))
                if (!seen.Add(m.Groups[1].Value)) problems.Add((p.Output, $"duplicate id '{WebUtility.HtmlDecode(m.Groups[1].Value)}'"));
            // internal links: sibling api pages and their anchors
            foreach (Match m in HrefAttr.Matches(p.Body))
            {
                var href = WebUtility.HtmlDecode(m.Groups[1].Value);
                if (Regex.IsMatch(href, "^[A-Za-z][A-Za-z0-9+.\\-]*:")) continue;
                var hash = href.IndexOf('#');
                var file = hash < 0 ? href : href[..hash];
                var frag = hash < 0 ? "" : href[(hash + 1)..];
                ApiPageBody? target = file.Length == 0 ? p : byFile.GetValueOrDefault(file);
                if (target == null) problems.Add((p.Output, $"link to '{href}' does not match an API page"));
                else if (frag.Length > 0 && !target.Ids.Contains(frag)) problems.Add((p.Output, $"anchor '#{frag}' not found in {target.Output}"));
            }
        }
    }
}
