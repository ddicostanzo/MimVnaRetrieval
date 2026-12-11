using Microsoft.Data.SqlClient;

namespace MimVnaRetrieval.Tests;

/// <summary>
/// Issue #8: <see cref="Repository.CreateJobAsync"/> writes the job's JOB_ACCEPTED and JOB_WARNING audit events in the same
/// transaction as the job. Each test gets its own database because some add a trigger to mvr.AuditEvent.
/// All identifiers are synthetic.
/// </summary>
public sealed class CreateJobTests : IAsyncLifetime
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private readonly LocalDbFixture _db = new();

    public Task InitializeAsync() => _db.InitializeAsync();

    public Task DisposeAsync() => _db.DisposeAsync();

    private static NewJob Job() => new()
    {
        JobName = "test-job", Owner = "tester", SourceFileName = "test.mimjob",
        ProcessingFilePath = @"C:\nowhere\" + Guid.NewGuid().ToString("N"),
        SourceFileSha256 = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
        SourceName = "SRC", SourceLocationJson = "{}", StagingName = "STG", StagingLocationJson = "{}",
        StagingListName = "LIST", StagingListJson = "{}", DestinationName = "DST", DestinationJson = "{}",
        WindowDays = 30, Modalities = "MR", SelectionRule = "REVIEW", RequestCount = 2
    };

    private static readonly JobRow[] Rows =
    [
        new(2, "R-1", "SYNTH0001", new DateTime(2016, 2, 1), null, null),
        new(3, "R-2", "SYNTH0001", new DateTime(2016, 2, 10), null, null)
    ];

    private static readonly NewRetrieval[] Retrievals =
        [new("SYNTH0001", "MR", new DateTime(2016, 1, 2), new DateTime(2016, 3, 11), "{}", ["R-1", "R-2"])];

    private Task<int> CountAsync(string table) => _db.ScalarAsync<int>($"SELECT COUNT(*) FROM mvr.{table}");

    [Fact]
    public async Task CreateJob_writes_the_accepted_event_and_one_event_per_warning()
    {
        var jobId = await _db.CreateRepository().CreateJobAsync(Job(), Rows, 30, Retrievals, ["first warning", "second warning"], Ct);

        Assert.Equal(2, await CountAsync("Request"));
        Assert.Equal(1, await CountAsync("Transfer"));
        Assert.Equal(1, await _db.ScalarAsync<int>(
            @"SELECT COUNT(*) FROM mvr.AuditEvent WHERE JobId = @jobId AND TransferId IS NULL AND EventType = 'JOB_ACCEPTED'
                AND Detail = N'2 requests, 1 VNA retrievals, destination ''DST'', owner ''tester''.'", new { jobId }));
        // The accepted event comes first, then the warnings in the order given.
        Assert.Equal("JOB_ACCEPTED|JOB_WARNING:first warning|JOB_WARNING:second warning", await _db.ScalarAsync<string>(
            @"SELECT COALESCE(STRING_AGG(CASE WHEN EventType = 'JOB_WARNING' THEN EventType + ':' + Detail ELSE EventType END, '|')
                WITHIN GROUP (ORDER BY AuditEventId), '') FROM mvr.AuditEvent WHERE JobId = @jobId", new { jobId }));
    }

    [Fact]
    public async Task CreateJob_without_warnings_writes_only_the_accepted_event()
    {
        var jobId = await _db.CreateRepository().CreateJobAsync(Job(), Rows, 30, Retrievals, [], Ct);

        Assert.Equal("JOB_ACCEPTED", await _db.ScalarAsync<string>(
            "SELECT COALESCE(STRING_AGG(EventType, '|'), '') FROM mvr.AuditEvent WHERE JobId = @jobId", new { jobId }));
    }

    [Theory]
    [InlineData("JOB_ACCEPTED")]
    [InlineData("JOB_WARNING")]   // the last write of the transaction
    public async Task A_failed_audit_event_stores_nothing_and_the_same_file_can_be_stored_later(string failingEvent)
    {
        var repo = _db.CreateRepository();
        var job = Job();
        await _db.ExecAsync($@"CREATE TRIGGER mvr.TestFailJobAudit ON mvr.AuditEvent AFTER INSERT AS
            IF EXISTS (SELECT 1 FROM inserted WHERE EventType = '{failingEvent}') THROW 50000, 'injected failure', 1;");

        await Assert.ThrowsAsync<SqlException>(() => repo.CreateJobAsync(job, Rows, 30, Retrievals, ["a warning"], Ct));

        foreach (var table in new[] { "Job", "Request", "Transfer", "RequestRetrieval", "AuditEvent" })
            Assert.Equal(0, await CountAsync(table));
        // Intake asks this before ingesting a file in Processing: the file is still unregistered, so the next cycle retries it.
        Assert.False(await repo.IsProcessingFileRegisteredAsync(job.ProcessingFilePath, Ct));

        await _db.ExecAsync("DROP TRIGGER mvr.TestFailJobAudit");
        var jobId = await repo.CreateJobAsync(job, Rows, 30, Retrievals, ["a warning"], Ct);

        Assert.Equal(1, await CountAsync("Job"));
        Assert.Equal("JOB_ACCEPTED|JOB_WARNING", await _db.ScalarAsync<string>(
            "SELECT COALESCE(STRING_AGG(EventType, '|') WITHIN GROUP (ORDER BY AuditEventId), '') FROM mvr.AuditEvent WHERE JobId = @jobId", new { jobId }));
    }

    [Fact]
    public async Task A_warning_longer_than_the_detail_limit_is_cut_and_the_job_is_stored()
    {
        var jobId = await _db.CreateRepository().CreateJobAsync(Job(), Rows, 30, Retrievals, [new string('w', 2500)], Ct);

        Assert.Equal(2000, await _db.ScalarAsync<int>(
            "SELECT LEN(Detail) FROM mvr.AuditEvent WHERE JobId = @jobId AND EventType = 'JOB_WARNING'", new { jobId }));
    }
}
