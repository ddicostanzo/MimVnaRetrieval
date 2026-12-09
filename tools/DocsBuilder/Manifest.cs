using System.Text.Json;
using System.Text.Json.Serialization;

namespace DocsBuilder;

/// <summary>A rendered page entry in site.json.</summary>
public sealed class PageEntry
{
    /// <summary>Markdown file, relative to the repository root.</summary>
    [JsonPropertyName("source")] public string Source { get; set; } = "";

    /// <summary>Output file inside each site, with forward slashes (for example <c>records/triage/index.html</c>).</summary>
    [JsonPropertyName("output")] public string Output { get; set; } = "";

    /// <summary>Sidebar label and the HTML title.</summary>
    [JsonPropertyName("title")] public string Title { get; set; } = "";

    /// <summary>Sidebar group heading. Empty means no heading.</summary>
    [JsonPropertyName("section")] public string Section { get; set; } = "";

    /// <summary>Sort key inside a section (and for ordering the sections themselves).</summary>
    [JsonPropertyName("order")] public int Order { get; set; }

    /// <summary>Sites that get this page: <c>user</c> and/or <c>staff</c>.</summary>
    [JsonPropertyName("sites")] public List<string> Sites { get; set; } = new();
}

/// <summary>A file copied byte-for-byte into a site.</summary>
public sealed class CopyEntry
{
    /// <summary>File to copy, relative to the repository root.</summary>
    [JsonPropertyName("source")] public string Source { get; set; } = "";

    /// <summary>Destination inside each site, with forward slashes (for example <c>downloads/x.mimjob</c>).</summary>
    [JsonPropertyName("target")] public string Target { get; set; } = "";

    /// <summary>Sites that get the file.</summary>
    [JsonPropertyName("sites")] public List<string> Sites { get; set; } = new();

    /// <summary>Single-site shorthand, merged into <see cref="Sites"/> on load.</summary>
    [JsonPropertyName("site")] public string? Site { get; set; }
}

/// <summary>The parsed site.json.</summary>
public sealed class SiteManifest
{
    /// <summary>The two site names.</summary>
    public static readonly string[] SiteNames = { "user", "staff" };

    /// <summary>Rendered pages.</summary>
    [JsonPropertyName("pages")] public List<PageEntry> Pages { get; set; } = new();

    /// <summary>Copied files.</summary>
    [JsonPropertyName("copies")] public List<CopyEntry> Copies { get; set; } = new();

    /// <summary>The manifest text, for finding line numbers in errors.</summary>
    [JsonIgnore] public string Text { get; private set; } = "";

    /// <summary>Reads the manifest; returns null and adds to <paramref name="errors"/> when it cannot be read.</summary>
    public static SiteManifest? Load(string path, string displayName, List<BuildError> errors)
    {
        if (!File.Exists(path))
        {
            errors.Add(new BuildError(displayName, 0, "manifest not found"));
            return null;
        }
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add(new BuildError(displayName, 0, "cannot read the manifest: " + ex.Message));
            return null;
        }
        try
        {
            var m = JsonSerializer.Deserialize<SiteManifest>(text, new JsonSerializerOptions
            {
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
                PropertyNameCaseInsensitive = true,
            }) ?? new SiteManifest();
            m.Text = text;
            // JSON null deserialises to null collections and entries; report them instead of crashing in validation.
            var nulls = new List<string>();
            if (m.Pages == null) { nulls.Add("\"pages\" is null"); m.Pages = new(); }
            if (m.Copies == null) { nulls.Add("\"copies\" is null"); m.Copies = new(); }
            if (m.Pages.Any(p => p == null)) nulls.Add("\"pages\" has a null entry");
            if (m.Copies.Any(c => c == null)) nulls.Add("\"copies\" has a null entry");
            if (m.Pages.Any(p => p != null && p.Sites == null)) nulls.Add("a page has \"sites\": null");
            if (m.Copies.Any(c => c != null && c.Sites == null)) nulls.Add("a copy has \"sites\": null");
            if (nulls.Count > 0)
            {
                foreach (var n in nulls) errors.Add(new BuildError(displayName, 0, "manifest: " + n));
                return null;
            }
            foreach (var c in m.Copies)
                if (!string.IsNullOrEmpty(c.Site) && !c.Sites.Contains(c.Site)) c.Sites.Add(c.Site);
            return m;
        }
        catch (JsonException ex)
        {
            errors.Add(new BuildError(displayName, (int)(ex.LineNumber ?? -1) + 1, "manifest is not valid JSON: " + ex.Message));
            return null;
        }
    }

    /// <summary>1-based line of the <paramref name="occurrence"/>-th (0-based) line holding <c>"value"</c>; 1 when not found.</summary>
    public int LineOf(string value, int occurrence = 0)
    {
        var needle = JsonSerializer.Serialize(value);
        var lines = Text.Split('\n');
        var seen = 0;
        var last = 1;
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].Contains(needle, StringComparison.Ordinal) && !lines[i].Contains("\"" + value + "\"", StringComparison.Ordinal)) continue;
            last = i + 1;
            if (seen++ == occurrence) return last;
        }
        return last;
    }
}
