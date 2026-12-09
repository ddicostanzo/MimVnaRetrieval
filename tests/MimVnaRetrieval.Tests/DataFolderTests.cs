namespace MimVnaRetrieval.Tests;

/// <summary>
/// R4: the service must not create PHI/secret folders itself (they would inherit the volume's default ACL);
/// install-service.ps1 creates and locks them down, and the service refuses to run if one is missing.
/// </summary>
public sealed class DataFolderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mvr-test-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Missing_data_folders_are_reported()
    {
        var opt = new ServiceOptions
        {
            InboxPath = Path.Combine(_root, "Inbox"),
            ProcessingPath = Path.Combine(_root, "Processing"),
            CompletedPath = Path.Combine(_root, "Completed"),
            RejectedPath = Path.Combine(_root, "Rejected"),
            ArchivePath = Path.Combine(_root, "Archive"),
        };
        Directory.CreateDirectory(opt.InboxPath);
        Directory.CreateDirectory(opt.ProcessingPath);
        Directory.CreateDirectory(opt.RejectedPath);

        Assert.Equal(new[] { opt.CompletedPath, opt.ArchivePath }, opt.MissingDataFolders());
    }

    [Fact]
    public void Saving_the_token_does_not_create_the_secrets_folder()
    {
        var secrets = Path.Combine(_root, "Secrets");

        Assert.Throws<DirectoryNotFoundException>(() => TokenStore.Save(Path.Combine(secrets, "token.bin"), "x".PadRight(40, 'x')));
        Assert.False(Directory.Exists(secrets));
    }
}
