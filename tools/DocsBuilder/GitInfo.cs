using System.Diagnostics;

namespace DocsBuilder;

/// <summary>Reads the current commit for the footer.</summary>
public static class GitInfo
{
    /// <summary>Text used when the commit cannot be determined.</summary>
    public const string Unknown = "unknown commit";

    private const string DefaultPathExt = ".COM;.EXE;.BAT;.CMD";

    /// <summary>
    /// Finds <paramref name="name"/> without consulting the current directory or the app directory (which the OS would search
    /// first for a bare name). A fully qualified name is returned as given when the file exists (drive-relative <c>C:x</c> and root-relative <c>\x</c> forms depend on a current directory and are not). A bare name is looked up only in the
    /// fully qualified directories of <paramref name="pathEnv"/> (split on the platform path separator; relative, drive-relative, root-relative, empty and unparsable
    /// entries are skipped). On Windows a name with an extension is tried as given, otherwise each <paramref name="pathExt"/>
    /// extension is tried in order (defaults when null). Any other name, such as <c>tools/git</c>, is not resolved. Returns the full path or null.
    /// </summary>
    internal static string? Resolve(string name, string? pathEnv, string? pathExt, bool isWindows)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (Path.IsPathFullyQualified(name)) return File.Exists(name) ? name : null;
        // A rooted but not fully qualified name (C:git, \git) would make Path.Combine below ignore the PATH directory.
        if (Path.IsPathRooted(name) || name.IndexOfAny(new[] { '/', '\\' }) >= 0 || string.IsNullOrWhiteSpace(pathEnv)) return null;

        var candidates = new List<string>();
        if (!isWindows || Path.HasExtension(name)) candidates.Add(name);
        else
            foreach (var ext in (string.IsNullOrWhiteSpace(pathExt) ? DefaultPathExt : pathExt).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                candidates.Add(name + (ext.StartsWith('.') ? ext : "." + ext));

        foreach (var raw in pathEnv.Split(Path.PathSeparator))
        {
            var dir = raw.Trim().Trim('"');
            if (dir.Length == 0 || !Path.IsPathFullyQualified(dir)) continue;
            foreach (var candidate in candidates)
            {
                try
                {
                    var full = Path.Combine(dir, candidate);
                    if (File.Exists(full)) return full;
                }
                catch (ArgumentException) { /* invalid characters in a PATH entry */ }
            }
        }
        return null;
    }

    /// <summary>Runs <c>git rev-parse --short HEAD</c> in <paramref name="root"/> (5 s timeout). A bare executable name is resolved by <see cref="Resolve"/>; any failure, including an unresolvable name, gives <see cref="Unknown"/>.</summary>
    public static string ShortCommit(string root, string gitExecutable = "git")
    {
        try
        {
            var exe = Resolve(gitExecutable, Environment.GetEnvironmentVariable("PATH"), Environment.GetEnvironmentVariable("PATHEXT"), OperatingSystem.IsWindows());
            if (exe == null) return Unknown;
            var psi = new ProcessStartInfo(exe)
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("rev-parse");
            psi.ArgumentList.Add("--short");
            psi.ArgumentList.Add("HEAD");
            using var p = Process.Start(psi);
            if (p == null) return Unknown;
            var stdout = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(5000))
            {
                try { p.Kill(true); } catch { /* already gone */ }
                return Unknown;
            }
            var sha = stdout.GetAwaiter().GetResult().Trim();
            return p.ExitCode == 0 && sha.Length > 0 && sha.All(char.IsAsciiHexDigit) ? sha : Unknown;
        }
        catch
        {
            return Unknown;
        }
    }
}
