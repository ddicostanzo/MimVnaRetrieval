using DocsBuilder;

namespace DocsBuilder.Tests;

// Some GitInfoTests write probe files into the current and app directories, so they must not run alongside other test classes.
[CollectionDefinition("GitInfo serial", DisableParallelization = true)]
public sealed class GitInfoSerialCollection { }

/// <summary>
/// A bare git name is resolved only from absolute PATH directories (G2a-4). These tests use empty temp files and never start a process.
/// </summary>
[Collection("GitInfo serial")]
public sealed class GitInfoTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gitinfo-" + Guid.NewGuid().ToString("N"));
    private static readonly string Sep = Path.PathSeparator.ToString();

    public GitInfoTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private string Touch(string rel)
    {
        var p = Path.Combine(_dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, Array.Empty<byte>());
        return p;
    }

    // The file system is case-insensitive on Windows and the match keeps the case of the PATHEXT entry, so compare ignoring case.
    private static void Same(string expected, string? actual) => Assert.Equal(expected, actual, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Bare_name_is_found_in_an_absolute_path_directory_with_a_pathext_extension_on_windows()
    {
        var bin = Touch(Path.Combine("bin", "git.EXE"));
        var other = Path.Combine(_dir, "other");
        Directory.CreateDirectory(other);
        var found = GitInfo.Resolve("git", other + Sep + Path.GetDirectoryName(bin), ".COM;.EXE;.BAT", isWindows: true);
        Same(bin, found);
    }

    [Fact]
    public void Pathext_extensions_are_tried_in_order_and_a_missing_pathext_uses_the_defaults()
    {
        var cmd = Touch(Path.Combine("bin", "git.cmd"));
        var exe = Touch(Path.Combine("bin", "git.exe"));
        var path = Path.GetDirectoryName(cmd)!;
        Same(cmd, GitInfo.Resolve("git", path, ".CMD;.EXE", isWindows: true));
        Same(exe, GitInfo.Resolve("git", path, ".EXE;.CMD", isWindows: true));
        Same(exe, GitInfo.Resolve("git", path, null, isWindows: true));
    }

    [Fact]
    public void Name_with_an_extension_is_tried_as_given_on_windows()
    {
        var exe = Touch(Path.Combine("bin", "git.exe"));
        var path = Path.GetDirectoryName(exe)!;
        Same(exe, GitInfo.Resolve("git.exe", path, ".COM", isWindows: true));
        // "git.exe.exe" does not exist, so the PATHEXT extensions are not appended to a name that already has one.
        Assert.Null(GitInfo.Resolve("git.cmd", path, ".EXE;.CMD", isWindows: true));
    }

    [Fact]
    public void Off_windows_the_name_is_matched_exactly_and_pathext_is_ignored()
    {
        var plain = Touch(Path.Combine("bin", "git"));
        Touch(Path.Combine("bin2", "git.exe"));
        Same(plain, GitInfo.Resolve("git", Path.GetDirectoryName(plain), ".EXE", isWindows: false));
        Assert.Null(GitInfo.Resolve("git", Path.Combine(_dir, "bin2"), ".EXE", isWindows: false));
    }

    [Fact]
    public void A_match_in_the_current_directory_is_never_returned()
    {
        // A uniquely named empty file in the current directory; the shared current directory itself is not changed.
        var name = "gitinfo-probe-" + Guid.NewGuid().ToString("N");
        var inCwd = Path.Combine(Directory.GetCurrentDirectory(), name + ".exe");
        File.WriteAllBytes(inCwd, Array.Empty<byte>());
        try
        {
            Assert.Null(GitInfo.Resolve(name, null, ".EXE", isWindows: true));
            Assert.Null(GitInfo.Resolve(name, "", ".EXE", isWindows: true));
            Assert.Null(GitInfo.Resolve(name, ".", ".EXE", isWindows: true));
        }
        finally { File.Delete(inCwd); }
    }

    [Fact]
    public void A_match_in_the_app_directory_is_never_returned()
    {
        var name = "gitinfo-probe-" + Guid.NewGuid().ToString("N");
        var inApp = Path.Combine(AppContext.BaseDirectory, name + ".exe");
        File.WriteAllBytes(inApp, Array.Empty<byte>());
        try { Assert.Null(GitInfo.Resolve(name, null, ".EXE", isWindows: true)); }
        finally { File.Delete(inApp); }
    }

    [Fact]
    public void A_relative_path_entry_is_never_used()
    {
        // Relative entries resolve against the current directory, so each is skipped even where a file would exist.
        var name = "gitinfo-probe-" + Guid.NewGuid().ToString("N");
        var sub = "gitinfo-sub-" + Guid.NewGuid().ToString("N");
        var cwd = Directory.GetCurrentDirectory();
        var subDir = Path.Combine(cwd, sub);
        Directory.CreateDirectory(subDir);
        var inCwd = Path.Combine(cwd, name + ".exe");
        var inSub = Path.Combine(subDir, name + ".exe");
        File.WriteAllBytes(inCwd, Array.Empty<byte>());
        File.WriteAllBytes(inSub, Array.Empty<byte>());
        try
        {
            foreach (var entry in new[] { ".", "." + Path.DirectorySeparatorChar, sub, "." + Path.DirectorySeparatorChar + sub, "..", sub + Sep + "   " })
                Assert.Null(GitInfo.Resolve(name, entry, ".EXE", isWindows: true));
        }
        finally { File.Delete(inCwd); Directory.Delete(subDir, true); }
    }

    // W1-1: on Windows "C:rel" (drive-relative) and "\rel" (root-relative) are rooted but not fully qualified; both depend on
    // a current directory, so neither may be used as a PATH entry or as the executable name.
    [Fact]
    public void Drive_relative_and_root_relative_entries_and_names_are_never_used()
    {
        var name = "gitinfo-probe-" + Guid.NewGuid().ToString("N");
        var cwd = Directory.GetCurrentDirectory();
        var probe = Path.Combine(cwd, name + ".exe");
        File.WriteAllBytes(probe, Array.Empty<byte>());
        try
        {
            var drive = Path.GetPathRoot(cwd)!.TrimEnd('\\', '/');          // "C:" (current directory of that drive)
            var rootRelative = cwd[(Path.GetPathRoot(cwd)!.Length - 1)..];      // "\Users\..." (root of the current drive)
            foreach (var entry in new[] { drive, rootRelative })
                Assert.Null(GitInfo.Resolve(name, entry, ".EXE", isWindows: true));
            // With a real PATH entry too: Path.Combine(dir, "C:x") ignores dir, so the name must be refused before the PATH walk.
            var pathDir = Path.GetDirectoryName(Touch(Path.Combine("bin", "other.exe")));
            foreach (var path in new[] { null, pathDir })
            {
                Assert.Null(GitInfo.Resolve(drive + name + ".exe", path, ".EXE", isWindows: true));
                Assert.Null(GitInfo.Resolve(drive + name, path, ".EXE", isWindows: true));
                Assert.Null(GitInfo.Resolve(rootRelative + Path.DirectorySeparatorChar + name + ".exe", path, ".EXE", isWindows: true));
            }
        }
        finally { File.Delete(probe); }
    }

    [Fact]
    public void A_relative_entry_is_skipped_but_a_later_absolute_entry_still_matches()
    {
        var exe = Touch(Path.Combine("bin", "git.exe"));
        var found = GitInfo.Resolve("git", "." + Sep + "rel" + Sep + Path.GetDirectoryName(exe), ".EXE", isWindows: true);
        Same(exe, found);
    }

    [Fact]
    public void A_quoted_absolute_path_entry_is_unquoted()
    {
        var exe = Touch(Path.Combine("quoted dir", "git.exe"));
        Same(exe, GitInfo.Resolve("git", "\"" + Path.GetDirectoryName(exe) + "\"", ".EXE", isWindows: true));
    }

    [Fact]
    public void A_rooted_name_is_returned_as_given_when_the_file_exists_and_null_when_not()
    {
        var exe = Touch(Path.Combine("tools", "mygit.exe"));
        Same(exe, GitInfo.Resolve(exe, null, null, isWindows: true));
        Same(exe, GitInfo.Resolve(exe, "", ".EXE", isWindows: false));
        Assert.Null(GitInfo.Resolve(Path.Combine(_dir, "tools", "missing.exe"), null, null, isWindows: true));
    }

    [Theory]
    [InlineData(@"tools\git")]
    [InlineData("tools/git")]
    [InlineData(@".\git")]
    [InlineData("")]
    public void A_name_with_a_directory_part_that_is_not_rooted_is_not_resolved(string name)
    {
        var exe = Touch(Path.Combine("bin", "git.exe"));
        Assert.Null(GitInfo.Resolve(name, Path.GetDirectoryName(exe), ".EXE", isWindows: true));
    }

    [Fact]
    public void Unset_path_gives_null()
    {
        Assert.Null(GitInfo.Resolve("git", null, ".EXE", isWindows: true));
        Assert.Null(GitInfo.Resolve("git", "", ".EXE", isWindows: false));
    }

    [Fact]
    public void Short_commit_of_an_unresolvable_bare_name_is_unknown()
    {
        Assert.Equal(GitInfo.Unknown, GitInfo.ShortCommit(_dir, "no-such-git-" + Guid.NewGuid().ToString("N")));
    }

    [Fact]
    public void Short_commit_of_a_missing_absolute_path_is_unknown()
    {
        Assert.Equal(GitInfo.Unknown, GitInfo.ShortCommit(_dir, Path.Combine(_dir, "no-such-git.exe")));
    }

    // Some tests here write probe files into the current and app directories, which other test classes also read. xUnit runs
    // classes in parallel, so this class must sit in a collection whose definition turns parallelization off.
    [Fact]
    public void GitInfoTests_run_in_a_non_parallel_collection()
    {
        // xUnit 2.x does not expose the collection name on the attribute objects, so read it from the attribute data.
        var collection = typeof(GitInfoTests).CustomAttributes
            .Where(a => a.AttributeType == typeof(CollectionAttribute))
            .Select(a => (string?)a.ConstructorArguments[0].Value)
            .SingleOrDefault();
        Assert.True(collection != null, "GitInfoTests has no [Collection] attribute.");

        var definitions = typeof(GitInfoTests).Assembly.GetTypes()
            .SelectMany(t => t.CustomAttributes.Where(a => a.AttributeType == typeof(CollectionDefinitionAttribute)))
            .Where(a => (string?)a.ConstructorArguments[0].Value == collection)
            .ToList();
        Assert.True(definitions.Count == 1, "Expected exactly one [CollectionDefinition] named '" + collection + "' but found " + definitions.Count + ".");

        var disable = definitions[0].NamedArguments.FirstOrDefault(n => n.MemberName == nameof(CollectionDefinitionAttribute.DisableParallelization));
        Assert.True(disable.MemberName != null && disable.TypedValue.Value is true, "Collection '" + collection + "' must set DisableParallelization = true.");
    }
}
