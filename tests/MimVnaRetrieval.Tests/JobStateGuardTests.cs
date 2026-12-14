namespace MimVnaRetrieval.Tests;

/// <summary>
/// A job's close and its cancellation apply only to a job that is still active, so a writer working from a stale job
/// record (a second engine instance, or a pass that read its list before a cancel request arrived) cannot overwrite a
/// final status or add a second closing audit event. All data is synthetic.
/// </summary>
[Collection(LocalDbCollection.Name)]
public sealed class JobStateGuardTests(LocalDbFixture db)
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTimeOffset Earlier = new(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);
    private const string CancelledDetail =
        "Pending work cancelled. Transfers already submitted to MIM continue to completion and are still tracked.";

    /// <summary>Seeds a job that already ended in the given status at <see cref="Earlier"/>.</summary>
    private async Task<long> FinalJobAsync(string status)
    {
        var job = await db.SeedJobAsync(status: status);
        await db.ExecAsync("UPDATE mvr.Job SET CompletedAt = @Earlier WHERE JobId = @job", new { Earlier, job });
        return job;
    }

    private Task<long> PendingRequestAsync(long job) => db.ScalarAsync<long>(
        @"INSERT INTO mvr.Request (JobId, RequestId, LineNumber, Mrn, ReferenceDate, WindowStart, WindowEnd, Status)
          OUTPUT INSERTED.RequestPk VALUES (@job, 'R-1', 2, 'SYNTH0001', '2016-02-01', '2016-01-01', '2016-03-01', 'PENDING')", new { job });

    private Task<string> RequestStatusAsync(long request) =>
        db.ScalarAsync<string>("SELECT Status FROM mvr.Request WHERE RequestPk = @request", new { request });

    /// <summary>A job's audit events as "TYPE:detail", in order, joined by '|'; empty for none.</summary>
    private Task<string> AuditAsync(long job) => db.ScalarAsync<string>(
        @"SELECT COALESCE(STRING_AGG(EventType + ':' + Detail, '|') WITHIN GROUP (ORDER BY AuditEventId), '') FROM mvr.AuditEvent
          WHERE JobId = @job", new { job });

    // Close ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("VALIDATED")]
    [InlineData("RUNNING")]
    public async Task CompleteJob_closes_an_active_job_and_writes_its_event(string from)
    {
        var job = await db.SeedJobAsync(status: from);

        var closed = await db.CreateRepository().CompleteJobAsync(job, JobStatus.CompletedWithIssues, "JOB_COMPLETED_WITH_ISSUES", "FAILED=1", Ct);

        var rec = await db.GetJobAsync(job);
        var audit = await AuditAsync(job);
        Assert.Multiple(
            () => Assert.True(closed),
            () => Assert.Equal(JobStatus.CompletedWithIssues, rec.Status),
            () => Assert.NotNull(rec.CompletedAt),
            () => Assert.Equal("JOB_COMPLETED_WITH_ISSUES:FAILED=1", audit));
    }

    [Theory]
    [InlineData("COMPLETED", "COMPLETED_WITH_ISSUES")]
    [InlineData("COMPLETED_WITH_ISSUES", "COMPLETED")]
    [InlineData("CANCELLED", "COMPLETED")]
    public async Task CompleteJob_refuses_a_job_that_is_already_final_and_writes_nothing(string final, string closeAs)
    {
        var job = await FinalJobAsync(final);

        var closed = await db.CreateRepository().CompleteJobAsync(job, closeAs, "JOB_" + closeAs, "COMPLETED=1", Ct);

        var rec = await db.GetJobAsync(job);
        var audit = await AuditAsync(job);
        Assert.Multiple(
            () => Assert.False(closed),
            () => Assert.Equal(final, rec.Status),
            () => Assert.Equal(Earlier, rec.CompletedAt),
            () => Assert.Equal("", audit));
    }

    [Theory]
    [InlineData("VALIDATED")]
    [InlineData("RUNNING")]
    public async Task CompleteJob_refuses_an_active_job_with_a_cancel_request_and_writes_nothing(string from)
    {
        // The cancel request arrived after the close pass read the job, so the caller still believes there is none.
        var job = await db.SeedJobAsync(cancelRequested: true, status: from);

        var closed = await db.CreateRepository().CompleteJobAsync(job, JobStatus.Completed, "JOB_COMPLETED", "COMPLETED=1", Ct);

        var rec = await db.GetJobAsync(job);
        var audit = await AuditAsync(job);
        Assert.Multiple(
            () => Assert.False(closed),
            () => Assert.Equal(from, rec.Status),
            () => Assert.Null(rec.CompletedAt),
            () => Assert.Equal("", audit));
    }

    // Cancellation -----------------------------------------------------------------------------

    [Theory]
    [InlineData("VALIDATED")]
    [InlineData("RUNNING")]
    public async Task CancelJobWork_cancels_an_active_job_with_its_pending_work_and_writes_its_event(string from)
    {
        var job = await db.SeedJobAsync(cancelRequested: true, status: from);
        var transfer = await db.SeedTransferAsync(job);
        var request = await PendingRequestAsync(job);

        var cancelled = await db.CreateRepository().CancelJobWorkAsync(job, Ct);

        var rec = await db.GetJobAsync(job);
        var transferStatus = (await db.GetTransferAsync(transfer)).Status;
        var requestStatus = await RequestStatusAsync(request);
        var audit = await AuditAsync(job);
        Assert.Multiple(
            () => Assert.True(cancelled),
            () => Assert.Equal(JobStatus.Cancelled, rec.Status),
            () => Assert.NotNull(rec.CompletedAt),
            () => Assert.Equal(TransferStatus.Cancelled, transferStatus),
            () => Assert.Equal(RequestStatus.Cancelled, requestStatus),
            () => Assert.Equal("JOB_CANCELLED:" + CancelledDetail, audit));
    }

    [Theory]
    [InlineData("COMPLETED")]
    [InlineData("COMPLETED_WITH_ISSUES")]
    public async Task CancelJobWork_refuses_a_job_that_is_already_closed_and_touches_nothing(string final)
    {
        // A closed job has no pending work; the PENDING rows are there only to show that a refusal leaves everything alone.
        var job = await FinalJobAsync(final);
        var transfer = await db.SeedTransferAsync(job);
        var request = await PendingRequestAsync(job);

        var cancelled = await db.CreateRepository().CancelJobWorkAsync(job, Ct);

        var rec = await db.GetJobAsync(job);
        var transferStatus = (await db.GetTransferAsync(transfer)).Status;
        var requestStatus = await RequestStatusAsync(request);
        var audit = await AuditAsync(job);
        Assert.Multiple(
            () => Assert.False(cancelled),
            () => Assert.Equal(final, rec.Status),
            () => Assert.Equal(Earlier, rec.CompletedAt),
            () => Assert.Equal(TransferStatus.Pending, transferStatus),
            () => Assert.Equal(RequestStatus.Pending, requestStatus),
            () => Assert.Equal("", audit));
    }

    [Fact]
    public async Task CancelJobWork_on_a_job_already_cancelled_writes_no_second_event()
    {
        var repo = db.CreateRepository();
        var job = await db.SeedJobAsync(cancelRequested: true);
        Assert.True(await repo.CancelJobWorkAsync(job, Ct));
        await db.ExecAsync("UPDATE mvr.Job SET CompletedAt = @Earlier WHERE JobId = @job", new { Earlier, job });

        var again = await repo.CancelJobWorkAsync(job, Ct); // a second instance working from a stale list

        var rec = await db.GetJobAsync(job);
        var audit = await AuditAsync(job);
        Assert.Multiple(
            () => Assert.False(again),
            () => Assert.Equal(Earlier, rec.CompletedAt),
            () => Assert.Equal("JOB_CANCELLED:" + CancelledDetail, audit));
    }
}
