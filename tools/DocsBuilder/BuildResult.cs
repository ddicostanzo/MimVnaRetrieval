namespace DocsBuilder;

/// <summary>A swap failed and the previous output could not be put back in full.</summary>
internal sealed class SwapRestoreException : IOException
{
    public SwapRestoreException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>One problem found while building. Printed as <c>file:line: message</c>.</summary>
/// <param name="File">Path relative to the repository root (forward slashes) when the file is inside it.</param>
/// <param name="Line">1-based line, or 0 when the problem has no line.</param>
/// <param name="Message">What is wrong.</param>
public sealed record BuildError(string File, int Line, string Message)
{
    /// <inheritdoc />
    public override string ToString() => Line > 0 ? $"{File}:{Line}: {Message}" : $"{File}: {Message}";
}

/// <summary>Outcome of <see cref="SiteBuilder.Build"/>.</summary>
public sealed class BuildResult
{
    /// <summary>Every problem found. Empty on success.</summary>
    public List<BuildError> Errors { get; } = new();

    /// <summary>True when the build produced output and swapped it into place.</summary>
    public bool Success => Errors.Count == 0;

    /// <summary>False when a failed swap could not put the previous output back; the error says where the previous copy was left.</summary>
    public bool PreviousOutputIntact { get; set; } = true;

    /// <summary>Pages written per site name (<c>user</c>, <c>staff</c>).</summary>
    public Dictionary<string, int> PagesPerSite { get; } = new();

    /// <summary>API reference pages written to the staff site (the index plus one per type). Zero when no XML doc file was given.</summary>
    public int ApiPages { get; set; }

    /// <summary>The commit text used in the footer (short sha or "unknown commit").</summary>
    public string Commit { get; set; } = "";

    /// <summary>The resolved repository root, or null when it could not be found.</summary>
    public string? Root { get; set; }
}
