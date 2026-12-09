using System.Net;
using System.Text;

namespace DocsBuilder;

/// <summary>One sidebar entry.</summary>
public sealed record NavItem(string Title, string Output, string Section, int Order);

/// <summary>One in-page contents entry.</summary>
public sealed record TocItem(int Level, string Id, string Text);

/// <summary>Wraps rendered page content in the site chrome.</summary>
public static class PageTemplate
{
    private const string MermaidInit =
        "mermaid.initialize({startOnLoad:true, theme:'base', themeVariables:{primaryColor:'#ffffff', primaryBorderColor:'#BA0C2F', primaryTextColor:'#212325', lineColor:'#3F4443', fontFamily:'BuckeyeSans, system-ui, sans-serif'}});";

    private static string E(string s) => WebUtility.HtmlEncode(s);

    /// <summary>Builds the full HTML document.</summary>
    public static string Render(string title, string output, string bodyHtml, IReadOnlyList<NavItem> nav, IReadOnlyList<TocItem> toc, bool hasMermaid, string footerText)
    {
        var up = SitePaths.UpToRoot(output);
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n");
        sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
        sb.Append("<title>").Append(E(title)).Append(" | MimVnaRetrieval</title>\n");
        sb.Append("<link rel=\"icon\" href=\"").Append(up).Append("assets/favicon.ico\">\n");
        sb.Append("<link rel=\"stylesheet\" href=\"").Append(up).Append("assets/docs.css\">\n");
        sb.Append("</head>\n<body>\n");
        sb.Append("<header class=\"osu-navbar\"><img src=\"").Append(up).Append("assets/osu-navbar.svg\" alt=\"The Ohio State University\"></header>\n");
        sb.Append("<div class=\"site-header\"><span class=\"site-title\">MimVnaRetrieval</span> · <span class=\"site-subtitle\">Radiation Oncology</span></div>\n");
        sb.Append("<div class=\"layout\">\n");
        AppendSidebar(sb, output, nav);
        sb.Append("<main class=\"content\">\n");
        AppendToc(sb, toc);
        sb.Append(bodyHtml);
        if (!bodyHtml.EndsWith('\n')) sb.Append('\n');
        sb.Append("</main>\n</div>\n");
        sb.Append("<footer class=\"site-footer\"><div class=\"inner\">").Append(E(footerText)).Append("</div></footer>\n");
        if (hasMermaid)
        {
            sb.Append("<script src=\"").Append(up).Append("assets/mermaid.min.js\"></script>\n");
            sb.Append("<script>").Append(MermaidInit).Append("</script>\n");
        }
        sb.Append("</body>\n</html>\n");
        return sb.ToString();
    }

    private static void AppendSidebar(StringBuilder sb, string output, IReadOnlyList<NavItem> nav)
    {
        sb.Append("<nav class=\"sidebar\" aria-label=\"Site navigation\">\n");
        // Sections are ordered by their lowest page order (then name); pages by order (then title).
        var groups = nav.GroupBy(n => n.Section)
            .OrderBy(g => g.Min(n => n.Order)).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var g in groups)
        {
            if (g.Key.Length > 0) sb.Append("<h2>").Append(E(g.Key)).Append("</h2>\n");
            sb.Append("<ul>\n");
            foreach (var n in g.OrderBy(n => n.Order).ThenBy(n => n.Title, StringComparer.OrdinalIgnoreCase))
            {
                var current = string.Equals(n.Output, output, StringComparison.OrdinalIgnoreCase) ? " aria-current=\"page\"" : "";
                sb.Append("<li><a href=\"").Append(SitePaths.Relative(output, n.Output)).Append('"').Append(current).Append('>').Append(E(n.Title)).Append("</a></li>\n");
            }
            sb.Append("</ul>\n");
        }
        sb.Append("</nav>\n");
    }

    private static void AppendToc(StringBuilder sb, IReadOnlyList<TocItem> toc)
    {
        if (toc.Count == 0) return;
        sb.Append("<div class=\"toc\"><div class=\"toc-title\">On this page</div>\n<ul>\n");
        var open = false; // a nested <ul> for h3 entries is open
        for (var i = 0; i < toc.Count; i++)
        {
            var t = toc[i];
            var a = "<a href=\"#" + E(t.Id) + "\">" + E(t.Text) + "</a>";
            if (t.Level == 2)
            {
                if (open) { sb.Append("</ul></li>\n"); open = false; }
                else if (i > 0) sb.Append("</li>\n");
                sb.Append("<li>").Append(a);
            }
            else
            {
                if (i == 0) { sb.Append("<li>").Append(a); continue; } // h3 before any h2: top-level entry
                if (!open) { sb.Append("\n<ul>\n"); open = true; }
                sb.Append("<li>").Append(a).Append("</li>\n");
            }
        }
        if (open) sb.Append("</ul>");
        sb.Append("</li>\n</ul></div>\n");
    }
}
