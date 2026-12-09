namespace DocsBuilder;

/// <summary>Path helpers. Repo paths and site paths are always forward-slash and relative.</summary>
public static class SitePaths
{
    /// <summary>Normalises a root-relative path ("./a\b/../c" becomes "a/c"). Returns null when it leaves the root.</summary>
    public static string? NormalizeUnderRoot(string root, string relativeToRoot) => Resolve(root, root, relativeToRoot);

    /// <summary>Resolves <paramref name="path"/> against <paramref name="baseDir"/> and returns it relative to <paramref name="root"/>, or null when outside the root.</summary>
    public static string? Resolve(string root, string baseDir, string path)
    {
        string full;
        try { full = Path.GetFullPath(path.Replace('/', Path.DirectorySeparatorChar), baseDir); }
        catch (ArgumentException) { return null; }
        var rel = Path.GetRelativePath(root, full).Replace('\\', '/');
        if (rel == ".." || rel.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(rel)) return null;
        return rel;
    }

    /// <summary>The URL from the page at site path <paramref name="fromPage"/> to site path <paramref name="to"/>.</summary>
    public static string Relative(string fromPage, string to)
    {
        var from = fromPage.Split('/')[..^1];
        var dest = to.Split('/');
        var common = 0;
        while (common < from.Length && common < dest.Length - 1 && string.Equals(from[common], dest[common], StringComparison.OrdinalIgnoreCase)) common++;
        var parts = Enumerable.Repeat("..", from.Length - common).Concat(dest.Skip(common)).Select(EscapeSegment);
        return string.Join('/', parts);
    }

    /// <summary>The prefix ("", "../", "../../") that climbs from the page's folder to the site root.</summary>
    public static string UpToRoot(string pagePath) => string.Concat(Enumerable.Repeat("../", pagePath.Split('/').Length - 1));

    private static string EscapeSegment(string s) => s == ".." ? s : Uri.EscapeDataString(s);
}
