namespace MimVnaRetrieval.Tests;

/// <summary>Issue #19: the <c>status</c> command reads the job's warned copies from the database.</summary>
[Collection(LocalDbCollection.Name)]
public sealed class CliStatusLineDbTests(LocalDbFixture db)
{
    [Fact]
    public async Task The_status_line_counts_the_jobs_warned_copies()
    {
        var jobId = await db.SeedJobAsync(status: JobStatus.Running);
        var requestPk = await db.ScalarAsync<long>(@"INSERT INTO mvr.Request (JobId, RequestId, LineNumber, Mrn, ReferenceDate, WindowStart, WindowEnd, Status)
            OUTPUT INSERTED.RequestPk VALUES (@jobId, 'R-1', 2, 'SYNTH0001', '2016-02-01', '2016-01-01', '2016-03-01', 'COMPLETED')", new { jobId });
        var copy = await db.SeedTransferAsync(jobId, TransferStatus.Finished, "COPY");
        await db.ExecAsync("UPDATE mvr.Transfer SET RequestPk = @requestPk, FailureReason = N'copy warning' WHERE TransferId = @copy",
            new { requestPk, copy });

        var line = await Cli.StatusLineAsync(db.CreateRepository(), await db.GetJobAsync(jobId), CancellationToken.None);

        Assert.EndsWith("COMPLETED=1  UNLISTED_COPIES=1", line);
    }
}
