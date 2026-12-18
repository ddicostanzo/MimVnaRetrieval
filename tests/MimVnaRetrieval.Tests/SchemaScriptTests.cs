using Dapper;
using Microsoft.Data.SqlClient;

namespace MimVnaRetrieval.Tests;

/// <summary>Schema scripts can be re-run safely; migrations are recorded.</summary>
public sealed class SchemaScriptTests : IAsyncLifetime
{
    private readonly LocalDbFixture _db = new();

    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task Rerunning_all_scripts_on_an_existing_database_is_a_no_op()
    {
        await _db.SeedJobAsync();

        await _db.ApplySqlScriptsAsync(); // must not throw

        await using var cn = new SqlConnection(_db.ConnectionString);
        Assert.Equal(new[] { 1, 2, 3, 4 }, (await cn.QueryAsync<int>("SELECT Version FROM mvr.SchemaVersion ORDER BY Version")).ToArray());
        Assert.Equal(1, await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mvr.Job"));
        Assert.Equal(-1, await cn.ExecuteScalarAsync<int>(
            "SELECT max_length FROM sys.columns WHERE object_id = OBJECT_ID('mvr.Transfer') AND name = 'AdditionalMimJobIds'"));
    }

    [Fact]
    public async Task Upgrade_reserves_every_legacy_id_and_stops_a_retry_scheduled_from_absence()
    {
        var job = await _db.SeedJobAsync();
        var known = await _db.SeedTransferAsync(job, TransferStatus.Submitted);
        var pending = await _db.SeedTransferAsync(job);
        await _db.ExecAsync(@"
DROP TABLE mvr.TransferAttemptObservedJobId;
DROP TABLE mvr.TransferAttemptEvent;
DROP TABLE mvr.TransferAttempt;
DELETE FROM mvr.SchemaVersion WHERE Version = 4;
DROP TABLE mvr.TransferJobId;
DROP INDEX IX_Transfer_NeedsReview ON mvr.Transfer;
DELETE FROM mvr.SchemaVersion WHERE Version = 3;
UPDATE mvr.Transfer SET MimJobId = 'first', AdditionalMimJobIds = 'second,third' WHERE TransferId = @known;
INSERT INTO mvr.AuditEvent (TransferId, JobId, EventType) VALUES (@pending, @job, 'RESUBMIT');", new { job, known, pending });

        await _db.ApplySqlScriptsAsync();
        await _db.ApplySqlScriptsAsync();
        var repo = _db.CreateRepository();
        foreach (var id in new[] { "first", "SECOND", "third" })
            Assert.True(await repo.IsMimJobIdKnownAsync(id, CancellationToken.None));
        var row = await _db.GetTransferRecordAsync(pending);
        Assert.Null(row.RecoveryKey);
        Assert.Equal(TransferStatus.Unknown, row.Status);
        Assert.Null(await repo.BeginSubmitAsync(pending, CancellationToken.None));
    }

    [Fact]
    public async Task An_unexpected_status_is_refused_by_the_database()
    {
        var job = await _db.SeedJobAsync();

        var ex = await Assert.ThrowsAsync<SqlException>(() => _db.ExecAsync("UPDATE mvr.Job SET Status = 'DONE' WHERE JobId = @job", new { job }));
        Assert.Contains("CK_Job_Status", ex.Message);
    }
}
