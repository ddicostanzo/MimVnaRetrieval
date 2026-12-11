namespace MimVnaRetrieval.Tests;

/// <summary>R1: transfer state transitions must be compare-and-swap so two engine instances cannot both submit.</summary>
[Collection(LocalDbCollection.Name)]
public sealed class TransferStateGuardTests(LocalDbFixture db)
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    [Fact]
    public async Task BeginSubmit_claims_a_pending_transfer_once()
    {
        var repo = db.CreateRepository();
        var transferId = await db.SeedTransferAsync(await db.SeedJobAsync());

        Assert.NotNull(await repo.BeginSubmitAsync(transferId, Ct));
        Assert.Null(await repo.BeginSubmitAsync(transferId, Ct)); // a second instance racing on a stale PENDING list

        var (status, attempts) = await db.GetTransferAsync(transferId);
        Assert.Equal(TransferStatus.Unknown, status);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task BeginSubmit_refuses_a_transfer_whose_job_has_a_cancel_request()
    {
        var repo = db.CreateRepository();
        var transferId = await db.SeedTransferAsync(await db.SeedJobAsync(cancelRequested: true));

        Assert.Null(await repo.BeginSubmitAsync(transferId, Ct));

        var (status, attempts) = await db.GetTransferAsync(transferId);
        Assert.Equal(TransferStatus.Pending, status);
        Assert.Equal(0, attempts);
    }

    [Theory]
    [InlineData("PENDING")]
    [InlineData("SUBMITTED")]
    [InlineData("CANCELLED")]
    public async Task MarkSubmitted_only_applies_to_an_in_flight_submission(string fromStatus)
    {
        var repo = db.CreateRepository();
        var transferId = await db.SeedTransferAsync(await db.SeedJobAsync(), fromStatus);

        await repo.MarkSubmittedAsync(transferId, null, "mim-" + Guid.NewGuid().ToString("N"), null, Ct);

        Assert.Equal(fromStatus, (await db.GetTransferAsync(transferId)).Status);
    }

    [Theory]
    [InlineData("PENDING")]
    [InlineData("FINISHED")]
    [InlineData("CANCELLED")]
    public async Task MarkTerminal_does_not_overwrite_a_pending_or_terminal_transfer(string fromStatus)
    {
        var repo = db.CreateRepository();
        var transferId = await db.SeedTransferAsync(await db.SeedJobAsync(), fromStatus);

        await repo.MarkTerminalAsync(transferId, null, TransferStatus.Failed, null, null, "stale writer", Ct);

        Assert.Equal(fromStatus, (await db.GetTransferAsync(transferId)).Status);
    }

    [Fact]
    public async Task Requeue_only_applies_to_an_in_flight_submission()
    {
        var repo = db.CreateRepository();
        var transferId = await db.SeedTransferAsync(await db.SeedJobAsync(), TransferStatus.Submitted);

        await repo.RequeueAsync(transferId, null, DateTimeOffset.Now, "stale writer", Ct);

        Assert.Equal(TransferStatus.Submitted, (await db.GetTransferAsync(transferId)).Status);
    }

    [Theory]
    [InlineData("UNKNOWN")]
    [InlineData("SUBMITTED")]
    public async Task MarkTerminal_still_closes_in_flight_transfers(string fromStatus)
    {
        var repo = db.CreateRepository();
        var transferId = await db.SeedTransferAsync(await db.SeedJobAsync(), fromStatus);

        await repo.MarkTerminalAsync(transferId, null, TransferStatus.Finished, "FINISHED", 3, null, Ct);

        Assert.Equal(TransferStatus.Finished, (await db.GetTransferAsync(transferId)).Status);
    }

    /// <summary>
    /// R1 gap: claim A is reverted (auth failure) and the row is re-claimed as B by another instance. The holder of the
    /// stale claim A must not be able to complete B's submission. Attempts cannot serve as the token because a revert
    /// decrements it, so A and B would carry the same attempt number.
    /// </summary>
    [Fact]
    public async Task A_stale_claim_cannot_complete_a_newer_claim_of_the_same_row()
    {
        var repo = db.CreateRepository();
        var transferId = await db.SeedTransferAsync(await db.SeedJobAsync());

        var stale = await repo.BeginSubmitAsync(transferId, Ct);
        await repo.RevertSubmitAsync(transferId, stale, DateTimeOffset.Now, "auth failure", Ct);
        var current = await repo.BeginSubmitAsync(transferId, Ct);
        Assert.NotNull(current);
        Assert.NotEqual(stale, current);

        Assert.False(await repo.MarkSubmittedAsync(transferId, stale, "mim-" + Guid.NewGuid().ToString("N"), null, Ct));
        Assert.False(await repo.RequeueAsync(transferId, stale, DateTimeOffset.Now, "stale writer", Ct));
        Assert.False(await repo.MarkTerminalAsync(transferId, stale, TransferStatus.Failed, null, null, "stale writer", Ct));
        Assert.Equal(TransferStatus.Unknown, (await db.GetTransferAsync(transferId)).Status);

        Assert.True(await repo.MarkSubmittedAsync(transferId, current, "mim-" + Guid.NewGuid().ToString("N"), null, Ct));
    }

    [Fact]
    public async Task FinishWarnedCopy_with_the_current_claim_writes_everything()
    {
        var repo = db.CreateRepository();
        var jobId = await db.SeedJobAsync();
        var transferId = await db.SeedTransferAsync(jobId, kind: "COPY");
        var requestPk = await db.ScalarAsync<long>(@"INSERT INTO mvr.Request (JobId, RequestId, LineNumber, Mrn, ReferenceDate, WindowStart, WindowEnd, Status)
            OUTPUT INSERTED.RequestPk VALUES (@jobId, 'R-1', 2, 'SYNTH0001', '2016-02-01', '2016-01-01', '2016-03-01', 'COPYING')", new { jobId });
        var claim = await repo.BeginSubmitAsync(transferId, Ct);
        Assert.True(await repo.MarkSubmittedAsync(transferId, claim, "mim-" + Guid.NewGuid().ToString("N"), null, Ct));

        Assert.True(await repo.FinishWarnedCopyAsync(jobId, transferId, claim, 1, "copy warning", [(requestPk, "request warning")], Ct));

        var rec = await db.GetTransferRecordAsync(transferId);
        Assert.Equal(TransferStatus.Finished, rec.Status);
        Assert.Equal("copy warning", rec.FailureReason);
        Assert.Equal(1, await db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM mvr.AuditEvent WHERE TransferId = @transferId AND EventType = 'COPY_SERIES_UNLISTED'", new { transferId }));
        Assert.Equal("request warning", await db.ScalarAsync<string>("SELECT Message FROM mvr.Request WHERE RequestPk = @requestPk", new { requestPk }));
    }

    /// <summary>Issue #16: a request warning for a request row that does not exist is skipped; the rest is written.</summary>
    [Fact]
    public async Task FinishWarnedCopy_skips_a_missing_request_and_writes_the_others()
    {
        var repo = db.CreateRepository();
        var jobId = await db.SeedJobAsync();
        var transferId = await db.SeedTransferAsync(jobId, kind: "COPY");
        var requestPk = await db.ScalarAsync<long>(@"INSERT INTO mvr.Request (JobId, RequestId, LineNumber, Mrn, ReferenceDate, WindowStart, WindowEnd, Status)
            OUTPUT INSERTED.RequestPk VALUES (@jobId, 'R-1', 2, 'SYNTH0001', '2016-02-01', '2016-01-01', '2016-03-01', 'COPYING')", new { jobId });
        const long missing = -1; // no such RequestPk; requests are written in RequestPk order, so it comes first
        var claim = await repo.BeginSubmitAsync(transferId, Ct);
        Assert.True(await repo.MarkSubmittedAsync(transferId, claim, "mim-" + Guid.NewGuid().ToString("N"), null, Ct));

        Assert.True(await repo.FinishWarnedCopyAsync(jobId, transferId, claim, 1, "copy warning",
            [(requestPk, "request warning"), (missing, "lost warning")], Ct));

        Assert.Equal(TransferStatus.Finished, (await db.GetTransferRecordAsync(transferId)).Status);
        Assert.Equal("request warning", await db.ScalarAsync<string>("SELECT Message FROM mvr.Request WHERE RequestPk = @requestPk", new { requestPk }));
        Assert.Equal(0, await db.ScalarAsync<int>("SELECT COUNT(*) FROM mvr.Request WHERE RequestPk = @missing", new { missing }));
    }

    /// <summary>Issue #14: a stale writer of a warned copy writes neither the mark, the audit event nor the request warning.</summary>
    [Theory]
    [InlineData("SUBMITTED", true)]   // in flight, but the caller's claim is not the row's
    [InlineData("FINISHED", false)]   // already terminal
    public async Task FinishWarnedCopy_by_a_stale_writer_writes_nothing(string fromStatus, bool wrongClaim)
    {
        var repo = db.CreateRepository();
        var jobId = await db.SeedJobAsync();
        var transferId = await db.SeedTransferAsync(jobId, fromStatus, "COPY");
        var requestPk = await db.ScalarAsync<long>(@"INSERT INTO mvr.Request (JobId, RequestId, LineNumber, Mrn, ReferenceDate, WindowStart, WindowEnd, Status)
            OUTPUT INSERTED.RequestPk VALUES (@jobId, 'R-1', 2, 'SYNTH0001', '2016-02-01', '2016-01-01', '2016-03-01', 'COPYING')", new { jobId });
        Guid? claim = wrongClaim ? Guid.NewGuid() : null;

        Assert.False(await repo.FinishWarnedCopyAsync(jobId, transferId, claim, 1, "warning", [(requestPk, "warning")], Ct));

        var rec = await db.GetTransferRecordAsync(transferId);
        Assert.Equal(fromStatus, rec.Status);
        Assert.Null(rec.FailureReason);
        Assert.Equal(0, await db.ScalarAsync<int>("SELECT COUNT(*) FROM mvr.AuditEvent WHERE TransferId = @transferId", new { transferId }));
        Assert.Equal(1, await db.ScalarAsync<int>("SELECT COUNT(*) FROM mvr.Request WHERE RequestPk = @requestPk AND Message IS NULL", new { requestPk }));
    }

    [Fact]
    public async Task FailTransferWithAudit_with_the_current_claim_writes_the_mark_and_the_audit_event()
    {
        var repo = db.CreateRepository();
        var jobId = await db.SeedJobAsync();
        var transferId = await db.SeedTransferAsync(jobId, kind: "COPY");
        var claim = await repo.BeginSubmitAsync(transferId, Ct);
        Assert.True(await repo.MarkSubmittedAsync(transferId, claim, "mim-" + Guid.NewGuid().ToString("N"), null, Ct));

        Assert.True(await repo.FailTransferWithAuditAsync(jobId, transferId, claim, "FINISHED", 0, "copy failed", Ct));

        var rec = await db.GetTransferRecordAsync(transferId);
        Assert.Equal(TransferStatus.Failed, rec.Status);
        Assert.Equal("FINISHED", rec.MimStatus);
        Assert.Equal("copy failed", rec.FailureReason);
        Assert.Equal(1, await db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM mvr.Transfer WHERE TransferId = @transferId AND SeriesCount = 0 AND CompletedAt IS NOT NULL AND LastCheckedAt IS NOT NULL",
            new { transferId }));
        Assert.Equal(1, await db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM mvr.AuditEvent WHERE JobId = @jobId AND TransferId = @transferId AND EventType = 'TRANSFER_FAILED' AND Detail = N'copy failed'",
            new { jobId, transferId }));
    }

    /// <summary>Issue #25: a stale writer of a failed transfer writes neither the mark nor the audit event.</summary>
    [Theory]
    [InlineData("SUBMITTED", true)]   // in flight, but the caller's claim is not the row's
    [InlineData("FINISHED", false)]   // already terminal
    public async Task FailTransferWithAudit_by_a_stale_writer_writes_nothing(string fromStatus, bool wrongClaim)
    {
        var repo = db.CreateRepository();
        var jobId = await db.SeedJobAsync();
        var transferId = await db.SeedTransferAsync(jobId, fromStatus, "COPY");
        Guid? claim = wrongClaim ? Guid.NewGuid() : null;

        Assert.False(await repo.FailTransferWithAuditAsync(jobId, transferId, claim, "FINISHED", 0, "stale writer", Ct));

        var rec = await db.GetTransferRecordAsync(transferId);
        Assert.Equal(fromStatus, rec.Status);
        Assert.Null(rec.FailureReason);
        Assert.Equal(0, await db.ScalarAsync<int>("SELECT COUNT(*) FROM mvr.AuditEvent WHERE TransferId = @transferId", new { transferId }));
    }

    [Fact]
    public async Task FailStalledTransferWithAudit_with_the_current_claim_writes_the_mark_and_a_stalled_event()
    {
        var repo = db.CreateRepository();
        var jobId = await db.SeedJobAsync();
        var transferId = await db.SeedTransferAsync(jobId);
        var claim = await repo.BeginSubmitAsync(transferId, Ct);
        Assert.True(await repo.MarkSubmittedAsync(transferId, claim, "mim-" + Guid.NewGuid().ToString("N"), null, Ct));

        Assert.True(await repo.FailStalledTransferWithAuditAsync(jobId, transferId, claim, "RUNNING", "stalled", Ct));

        var rec = await db.GetTransferRecordAsync(transferId);
        Assert.Equal(TransferStatus.Failed, rec.Status);
        Assert.Equal("RUNNING", rec.MimStatus);
        Assert.Equal("stalled", rec.FailureReason);
        Assert.Equal(1, await db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM mvr.Transfer WHERE TransferId = @transferId AND SeriesCount IS NULL AND CompletedAt IS NOT NULL", new { transferId }));
        Assert.Equal("TRANSFER_STALLED:stalled", await db.ScalarAsync<string>(
            "SELECT COALESCE(STRING_AGG(EventType + ':' + Detail, '|'), '') FROM mvr.AuditEvent WHERE JobId = @jobId AND TransferId = @transferId",
            new { jobId, transferId }));
    }

    [Theory]
    [InlineData("SUBMITTED", true)]   // in flight, but the caller's claim is not the row's
    [InlineData("FAILED", false)]     // already terminal
    public async Task FailStalledTransferWithAudit_by_a_stale_writer_writes_nothing(string fromStatus, bool wrongClaim)
    {
        var repo = db.CreateRepository();
        var jobId = await db.SeedJobAsync();
        var transferId = await db.SeedTransferAsync(jobId, fromStatus);
        Guid? claim = wrongClaim ? Guid.NewGuid() : null;

        Assert.False(await repo.FailStalledTransferWithAuditAsync(jobId, transferId, claim, "RUNNING", "stale writer", Ct));

        var rec = await db.GetTransferRecordAsync(transferId);
        Assert.Equal(fromStatus, rec.Status);
        Assert.Null(rec.FailureReason);
        Assert.Equal(0, await db.ScalarAsync<int>("SELECT COUNT(*) FROM mvr.AuditEvent WHERE TransferId = @transferId", new { transferId }));
    }

    [Fact]
    public async Task RequeueWithAudit_with_the_current_claim_requeues_and_writes_a_resubmit_event()
    {
        var repo = db.CreateRepository();
        var jobId = await db.SeedJobAsync();
        var transferId = await db.SeedTransferAsync(jobId);
        var claim = await repo.BeginSubmitAsync(transferId, Ct); // UNKNOWN, Attempts 1

        Assert.True(await repo.RequeueWithAuditAsync(jobId, transferId, claim, DateTimeOffset.Now, "requeue reason", "audit detail", Ct));

        var rec = await db.GetTransferRecordAsync(transferId);
        Assert.Equal(TransferStatus.Pending, rec.Status);
        Assert.Equal(1, rec.Attempts);
        Assert.NotNull(rec.NextAttemptAt);
        Assert.Equal("requeue reason", rec.FailureReason);
        Assert.Equal("RESUBMIT:audit detail", await db.ScalarAsync<string>(
            "SELECT COALESCE(STRING_AGG(EventType + ':' + Detail, '|'), '') FROM mvr.AuditEvent WHERE JobId = @jobId AND TransferId = @transferId",
            new { jobId, transferId }));
    }

    [Theory]
    [InlineData("UNKNOWN", true)]     // in flight, but the caller's claim is not the row's
    [InlineData("SUBMITTED", false)]  // no longer UNKNOWN
    public async Task RequeueWithAudit_by_a_stale_writer_writes_nothing(string fromStatus, bool wrongClaim)
    {
        var repo = db.CreateRepository();
        var jobId = await db.SeedJobAsync();
        var transferId = await db.SeedTransferAsync(jobId, fromStatus);
        Guid? claim = wrongClaim ? Guid.NewGuid() : null;

        Assert.False(await repo.RequeueWithAuditAsync(jobId, transferId, claim, DateTimeOffset.Now, "stale writer", "stale writer", Ct));

        var rec = await db.GetTransferRecordAsync(transferId);
        Assert.Equal(fromStatus, rec.Status);
        Assert.Null(rec.FailureReason);
        Assert.Equal(0, await db.ScalarAsync<int>("SELECT COUNT(*) FROM mvr.AuditEvent WHERE TransferId = @transferId", new { transferId }));
    }
}
