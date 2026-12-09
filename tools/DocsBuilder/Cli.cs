namespace DocsBuilder;

/// <summary>Command-line front end.</summary>
public static class Cli
{
    private const string Usage = "Usage: DocsBuilder --out <dir> [--root <dir>] [--manifest <path>] [--xml <path>]";

    /// <summary>Runs the tool and returns the exit code (0 ok, 1 build errors, 2 bad arguments).</summary>
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, string currentDirectory)
    {
        string? outDir = null, root = null, manifest = null, xml = null;
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            string? inline = null;
            var eq = a.IndexOf('=');
            if (a.StartsWith("--", StringComparison.Ordinal) && eq > 0) { inline = a[(eq + 1)..]; a = a[..eq]; }
            if (a is "-h" or "--help") { stdout.WriteLine(Usage); return 0; }
            if (a is not ("--out" or "--root" or "--manifest" or "--xml"))
            {
                stderr.WriteLine($"Unknown argument '{args[i]}'.");
                stderr.WriteLine(Usage);
                return 2;
            }
            var value = inline ?? (i + 1 < args.Length ? args[++i] : null);
            if (string.IsNullOrWhiteSpace(value))
            {
                stderr.WriteLine($"{a} needs a value.");
                stderr.WriteLine(Usage);
                return 2;
            }
            switch (a)
            {
                case "--out": outDir = value; break;
                case "--root": root = value; break;
                case "--xml": xml = value; break;
                default: manifest = value; break;
            }
        }
        if (outDir == null)
        {
            stderr.WriteLine("--out is required.");
            stderr.WriteLine(Usage);
            return 2;
        }

        var result = SiteBuilder.Build(new BuildOptions { OutDir = outDir, Root = root, ManifestPath = manifest, StartDirectory = currentDirectory, XmlDocPath = xml ?? Path.Combine(AppContext.BaseDirectory, "MimVnaRetrieval.xml") });
        if (!result.Success)
        {
            foreach (var e in result.Errors) stderr.WriteLine(e.ToString());
            stderr.WriteLine(result.PreviousOutputIntact
                ? $"{result.Errors.Count} error(s); the previous output was not changed."
                : $"{result.Errors.Count} error(s); the previous output could not be fully restored (see above).");
            return 1;
        }
        foreach (var (site, count) in result.PagesPerSite)
            stdout.WriteLine($"{site}: {count} page(s)" + (site == "staff" ? $" + {result.ApiPages} api page(s)" : ""));
        stdout.WriteLine($"Built into {Path.GetFullPath(outDir, currentDirectory)} ({result.Commit})");
        return 0;
    }
}
