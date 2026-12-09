namespace DocsBuilder;

/// <summary>Finds the repository root.</summary>
public static class RootLocator
{
    /// <summary>The solution file that marks the root.</summary>
    public const string SolutionFile = "MimVnaRetrieval.sln";

    /// <summary>Walks up from <paramref name="startDirectory"/> to the folder containing the solution file, or returns null.</summary>
    public static string? Find(string startDirectory)
    {
        var dir = new DirectoryInfo(Path.GetFullPath(startDirectory));
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, SolutionFile))) return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }
}
