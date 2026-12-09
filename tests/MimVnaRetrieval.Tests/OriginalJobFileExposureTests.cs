using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MimVnaRetrieval.Tests;

/// <summary>R3: the original job file carries MRNs and must never land in a submitter-readable folder.</summary>
[Collection(LocalDbCollection.Name)]
public sealed class OriginalJobFileExposureTests(LocalDbFixture db) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mvr-test-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Folder layout as install-service.ps1 creates it (the service itself does not create folders).</summary>
    private ServiceOptions Folders()
    {
        var opt = new ServiceOptions
        {
            InboxPath = Path.Combine(_root, "Inbox"),
            ProcessingPath = Path.Combine(_root, "Processing"),
            CompletedPath = Path.Combine(_root, "Completed"),
            RejectedPath = Path.Combine(_root, "Rejected"),
            ArchivePath = Path.Combine(_root, "Archive"),
        };
        foreach (var d in opt.DataFolders) Directory.CreateDirectory(d);
        return opt;
    }

    [Fact]
    public async Task Writing_results_does_not_put_the_original_job_file_in_Completed()
    {
        var opt = Folders();
        var original = Path.Combine(opt.ProcessingPath, "20261203-101500_study.mimjob");
        await File.WriteAllTextAsync(original, "#!MIMJOB v1\nsynthetic\n");

        var jobId = await db.SeedJobAsync(processingFilePath: original, status: JobStatus.Completed);
        var writer = new ResultWriter(Microsoft.Extensions.Options.Options.Create(opt), db.CreateRepository(), NullLogger<ResultWriter>.Instance);

        await writer.WriteAsync(await db.GetJobAsync(jobId), CancellationToken.None);

        Assert.Empty(Directory.EnumerateFiles(opt.CompletedPath, "*.mimjob"));
        Assert.NotEmpty(Directory.EnumerateFiles(opt.CompletedPath, "*.requests.csv"));

        var archived = Assert.Single(Directory.EnumerateFiles(opt.ArchivePath, "*.mimjob"));
        Assert.Equal(archived, (await db.GetJobAsync(jobId)).ProcessingFilePath);
    }

    [Fact]
    public void Rejecting_a_file_leaves_only_the_errors_report_in_Rejected()
    {
        var opt = Folders();
        var original = Path.Combine(opt.ProcessingPath, "20261203-101500_bad.mimjob");
        File.WriteAllText(original, "#!MIMJOB v1\nsynthetic\n");

        IntakeWorker.RejectFile(original, opt, new[] { "reference_date must be yyyy-MM-dd" });

        Assert.False(File.Exists(original));
        Assert.Empty(Directory.EnumerateFiles(opt.RejectedPath, "*.mimjob"));
        var report = Assert.Single(Directory.EnumerateFiles(opt.RejectedPath, "*.errors.txt"));
        Assert.Contains("reference_date must be yyyy-MM-dd", File.ReadAllText(report));
        Assert.Single(Directory.EnumerateFiles(opt.ArchivePath, "*.mimjob"));
    }

    [Fact]
    public void Archiving_never_overwrites_an_existing_file()
    {
        var archive = Folders().ArchivePath;
        var first = Path.Combine(_root, "a", "same.mimjob");
        var second = Path.Combine(_root, "b", "same.mimjob");
        Directory.CreateDirectory(Path.GetDirectoryName(first)!);
        Directory.CreateDirectory(Path.GetDirectoryName(second)!);
        File.WriteAllText(first, "one");
        File.WriteAllText(second, "two");

        var t1 = JobFileArchive.Move(first, archive, "000001_");
        var t2 = JobFileArchive.Move(second, archive, "000001_");

        Assert.NotEqual(t1, t2);
        Assert.Equal("one", File.ReadAllText(t1));
        Assert.Equal("two", File.ReadAllText(t2));
    }
}
