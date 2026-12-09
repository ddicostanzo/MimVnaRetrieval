namespace DocsBuilder;

/// <summary>Inputs for one site build.</summary>
public sealed class BuildOptions
{
    /// <summary>Output folder. <c>user/</c> and <c>staff/</c> are written below it.</summary>
    public string OutDir { get; set; } = "";

    /// <summary>Repository root. When null it is found by walking up from <see cref="StartDirectory"/> to the folder holding MimVnaRetrieval.sln.</summary>
    public string? Root { get; set; }

    /// <summary>Manifest path. Defaults to <c>&lt;root&gt;/docs/guide/site.json</c>. A relative path is resolved against <see cref="StartDirectory"/>.</summary>
    public string? ManifestPath { get; set; }

    /// <summary>Base for relative paths and the start of the root search. Defaults to the current directory.</summary>
    public string StartDirectory { get; set; } = Directory.GetCurrentDirectory();

    /// <summary>
    /// The compiler's XML doc file (<c>MimVnaRetrieval.xml</c>). When set, the API reference is written to the staff site
    /// (<c>api/</c>) and a missing or unreadable file is a build error. When null no API reference is built; the command line
    /// always sets it (default <c>AppContext.BaseDirectory/MimVnaRetrieval.xml</c>). A relative path is resolved against <see cref="StartDirectory"/>.
    /// </summary>
    public string? XmlDocPath { get; set; }

    /// <summary>The git executable used for the footer commit. Tests point it at a missing file to simulate "git unavailable".</summary>
    public string GitExecutable { get; set; } = "git";

    /// <summary>The build time shown in the footer (local date). Defaults to now.</summary>
    public DateTime? Now { get; set; }

    /// <summary>The directory move used when the new sites are swapped into place; null means
    /// <see cref="Directory.Move(string, string)"/>. A test seam.</summary>
    internal Action<string, string>? Move { get; set; }
}
