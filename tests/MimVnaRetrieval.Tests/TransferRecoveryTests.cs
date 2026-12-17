using System.Net;
using System.Text.Json;

namespace MimVnaRetrieval.Tests;

public sealed partial class OrchestratorTests
{
    private const string IdA = "11111111-1111-4111-8111-111111111111";
    private const string IdB = "22222222-2222-4222-8222-222222222222";

    private static DataLocation ListLocation(string list) => new()
    {
        Type = "RPL", ServerId = "33333333-3333-4333-8333-333333333333", PatientListName = list
    };

    private static string Payload(string operation, params string[] suffixes) => FilterBuilder.ToJson(new TransferRequest
    {
        SeriesToMove = new SeriesSearchParam
        {
            DataLocationIdentifier = ListLocation("Source"),
            SeriesFilter = FilterBuilder.SeriesUids(suffixes.Select(Uid).ToList())
        },
        Destination = ListLocation("Target"),
        Type = operation
    });

    private static MimJobHistory CopyActivity(string id, params string[] suffixes) => new()
    {
        JobId = id, Status = "FINISHED", RuleName = Rule, PatientId = "SYNTH0001",
        SourceIdentifier = ListLocation("Source"), DestinationIdentifier = ListLocation("Target"),
        ReceivedTime = MimTime.Format(DateTimeOffset.UtcNow.AddMinutes(-14)),
        Series = suffixes.Select(s => new Dictionary<string, JsonElement>
        {
            ["SeriesInstanceUID"] = JsonSerializer.SerializeToElement(Uid(s)),
            ["PatientID"] = JsonSerializer.SerializeToElement("SYNTH0001")
        }).ToList()
    };

    private async Task<long> QueueCopyAsync(string operation, params string[] suffixes)
    {
        var job = await _db.SeedJobAsync();
        var request = await CopyingRequestAsync(job, "R-1");
        var t = await _db.SeedTransferAsync(job, TransferStatus.Pending, "COPY");
        await _db.ExecAsync(@"
UPDATE mvr.Job SET StagingListJson = @source, DestinationJson = @destination, FinalOperation = @operation WHERE JobId = @job;
UPDATE mvr.Transfer SET Mrn = 'SYNTH0001', RequestPk = @request, ExpectedSeriesCount = @n, PayloadJson = @payload WHERE TransferId = @t;",
            new
            {
                source = JsonSerializer.Serialize(ListLocation("Source"), MimJson.Options),
                destination = JsonSerializer.Serialize(ListLocation("Target"), MimJson.Options),
                operation, job, request, n = suffixes.Length, payload = Payload(operation, suffixes), t
            });
        await SeriesForCopyAsync(request, t, suffixes);
        return t;
    }

    private async Task<(Orchestrator Engine, long Transfer)> LostCopyAsync(bool exclusive = true, string operation = "COPY")
    {
        var t = await QueueCopyAsync(operation, "9.1", "9.2");
        var engine = Engine(new ServiceOptions { ExclusiveApiSubmitter = exclusive });
        _mim.Post = () => (HttpStatusCode.RequestTimeout, "");
        await engine.SubmitPendingAsync("COPY", 5, CancellationToken.None);
        Assert.Equal((TransferStatus.Unknown, 1), await _db.GetTransferAsync(t));
        await AgeSubmissionAsync(t);
        return (engine, t);
    }

    [Theory]
    [InlineData(false, "FINISHED", true)]
    [InlineData(false, "RUNNING", false)]
    [InlineData(false, "FAILED", false)]
    [InlineData(true, "FINISHED", true)]
    public async Task A_same_patient_api_retrieval_neither_adopts_nor_extends_the_deadline(bool exclusive, string status, bool series)
    {
        var job = await _db.SeedJobAsync(sourceLocationJson: "{\"aeTitle\":\"SRCAE\"}");
        var t = await UnknownRetrievalAsync(job, 1);
        var engine = Engine(new ServiceOptions { ExclusiveApiSubmitter = exclusive });
        _mim.RecentActivity[status] = [History(IdA, status, series)];
        var scans = 0;
        _mim.BeforeRecentActivity = () => scans++;
        await engine.ReconcileUnknownAsync(CancellationToken.None);
        Assert.Equal(TransferStatus.Unknown, (await _db.GetTransferAsync(t)).Status);
        await AgeSubmissionAsync(t);
        await engine.ReconcileUnknownAsync(CancellationToken.None);
        await engine.SubmitPendingAsync("RETRIEVE", 5, CancellationToken.None);
        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Failed, rec.Status);
        Assert.True(rec.NeedsReview);
        Assert.Null(rec.MimJobId);
        Assert.Equal(0, scans);
        Assert.Equal(0, _mim.PostCount);
        Assert.Equal("", await AuditDetailsAsync(t, "RECONCILED"));
        Assert.Equal("", await AuditDetailsAsync(t, "RESUBMIT"));
    }

    [Theory]
    [InlineData("shared")]
    [InlineData("enabled later")]
    [InlineData("disabled later")]
    [InlineData("different endpoint")]
    [InlineData("MOVE")]
    [InlineData("legacy")]
    public async Task An_exact_match_requires_exclusivity_on_the_same_endpoint_at_claim_and_recovery(string mode)
    {
        var (engine, t) = await LostCopyAsync(mode is not ("shared" or "enabled later"), mode == "MOVE" ? "MOVE" : "COPY");
        if (mode == "enabled later") engine = Engine(new ServiceOptions { ExclusiveApiSubmitter = true });
        if (mode == "disabled later") engine = Engine();
        if (mode == "different endpoint") await _db.ExecAsync("UPDATE mvr.Transfer SET RecoveryKey = 'changed' WHERE TransferId = @t", new { t });
        if (mode == "legacy") await _db.ExecAsync("UPDATE mvr.Transfer SET ClaimToken = NULL, RecoveryKey = NULL WHERE TransferId = @t", new { t });
        _mim.RecentActivity["FINISHED"] = [CopyActivity(IdA, "9.1", "9.2")];
        var scans = 0;
        _mim.BeforeRecentActivity = () => scans++;
        await engine.ReconcileUnknownAsync(CancellationToken.None);
        var rec = await _db.GetTransferRecordAsync(t);
        Assert.Equal(0, scans);
        Assert.True(rec.NeedsReview);
        Assert.Equal(TransferStatus.Failed, rec.Status);
        Assert.Null(rec.MimJobId);
        Assert.Equal(1, _mim.PostCount);
    }

    [Theory]
    [InlineData("absent")]
    [InlineData("partial")]
    [InlineData("ambiguous")]
    [InlineData("empty sibling")]
    [InlineData("incomplete scan")]
    [InlineData("cancelled")]
    [InlineData("owned secondary")]
    public async Task Uncertain_copy_goes_to_review_once_without_posting_again(string scenario)
    {
        var (engine, t) = await LostCopyAsync();
        var full = CopyActivity(IdA, "9.1", "9.2");
        _mim.RecentActivity["FINISHED"] = scenario switch
        {
            "absent" => [],
            "partial" => [CopyActivity(IdA, "9.1")],
            "ambiguous" => [full, CopyActivity(IdB, "9.1")],
            _ => [full]
        };
        if (scenario == "empty sibling")
        {
            var empty = CopyActivity(IdB);
            empty.Status = "RUNNING";
            _mim.RecentActivity["RUNNING"] = [empty];
        }
        if (scenario == "incomplete scan")
        {
            var count = 0;
            _mim.BeforeRecentActivity = () => { if (++count == 11) throw new HttpRequestException(); };
        }
        if (scenario == "cancelled")
            await _db.CreateRepository().CancelJobWorkAsync((await _db.GetTransferRecordAsync(t)).JobId, CancellationToken.None);
        if (scenario == "owned secondary")
        {
            var repo = _db.CreateRepository();
            var other = await _db.SeedTransferAsync(await _db.SeedJobAsync());
            var claim = await repo.BeginSubmitAsync(other, CancellationToken.None);
            Assert.True(await repo.MarkSubmittedAsync(other, claim, IdB, IdA, CancellationToken.None));
        }
        await engine.ReconcileUnknownAsync(CancellationToken.None);
        await engine.ReconcileUnknownAsync(CancellationToken.None);
        await engine.SubmitPendingAsync("COPY", 5, CancellationToken.None);
        var rec = await _db.GetTransferRecordAsync(t);
        Assert.True(rec.NeedsReview);
        Assert.Equal(TransferStatus.Failed, rec.Status);
        Assert.Null(rec.MimJobId);
        Assert.Null(rec.NextAttemptAt);
        Assert.Equal(rec.FailureReason, await AuditDetailsAsync(t, "TRANSFER_FAILED"));
        Assert.Equal("", await AuditDetailsAsync(t, "RECONCILED"));
        Assert.Equal("", await AuditDetailsAsync(t, "RESUBMIT"));
        Assert.Equal(1, _mim.PostCount);
    }

    [Fact]
    public async Task A_copy_match_depends_on_the_payload_route_patient_time_and_every_listed_series()
    {
        var (_, t) = await LostCopyAsync();
        var transfer = await _db.GetTransferRecordAsync(t);
        var job = await _db.GetJobAsync(transfer.JobId);
        var rows = await _db.CreateRepository().GetCopySeriesAsync(t, CancellationToken.None);
        IReadOnlyList<string> Match(params MimJobHistory[] history) =>
            CopyRecovery.Match(transfer, job, rows, history, TimeSpan.FromMinutes(4));
        var full = CopyActivity(IdA, "9.1", "9.2");
        Assert.Equal(IdA, Assert.Single(Match(full)));
        Assert.Empty(Match(CopyActivity(IdA, "9.1", "9.2", "9.3")));
        Assert.Empty(Match(CopyActivity(IdA, "9.1"), CopyActivity(IdA, "9.2")));
        foreach (var change in new Action<MimJobHistory>[]
        {
            h => h.JobId = "invalid", h => h.RuleName = "Other", h => h.RuleId = IdB,
            h => h.PreviousAttempts = [IdB], h => h.Status = "SHUTDOWN", h => h.Status = "UNKNOWN",
            h => h.PatientId = "SYNTH0002", h => h.SourceIdentifier = null, h => h.DestinationIdentifier = null,
            h => h.SourceIdentifier!.ServerId = IdB, h => h.DestinationIdentifier = ListLocation("Source"),
            h => h.ReceivedTime = "invalid", h => h.ReceivedTime = MimTime.Format(transfer.SubmittedAt!.Value.AddSeconds(-1)),
            h => h.ReceivedTime = MimTime.Format(transfer.SubmittedAt!.Value.AddMinutes(5)),
            h => h.Series![0].Remove("PatientID"), h => h.Series![0].Remove("SeriesInstanceUID"),
            h => h.Series![1]["PatientID"] = JsonSerializer.SerializeToElement("SYNTH0002")
        })
        {
            var changed = CopyActivity(IdA, "9.1", "9.2");
            change(changed);
            Assert.Empty(Match(changed));
        }
        transfer.PayloadJson = Payload("MOVE", "9.1", "9.2");
        Assert.Empty(Match(full));
        transfer.PayloadJson = Payload("COPY", "9.1", "9.3");
        Assert.Empty(Match(full));
        transfer.PayloadJson = "{";
        Assert.Empty(Match(full));
        Assert.Equal(1, _mim.PostCount);
    }

    [Fact]
    public async Task Recovery_survives_restart_and_blocks_only_the_overlapping_copy_even_after_cancellation()
    {
        // Seed a crash after the pre-POST claim. No engine lock is retained by the old process.
        var t = await QueueCopyAsync("COPY", "9.1", "9.2");
        var repo = _db.CreateRepository();
        Assert.NotNull(await repo.BeginSubmitAsync(t, CancellationToken.None));
        var overlap = await QueueCopyAsync("COPY", "9.2", "9.3");
        var independent = await QueueCopyAsync("COPY", "9.4");
        Assert.Null(await repo.BeginSubmitAsync(overlap, CancellationToken.None));
        await repo.CancelJobWorkAsync((await _db.GetTransferRecordAsync(t)).JobId, CancellationToken.None);
        await AgeSubmissionAsync(t);
        await Engine().ReconcileUnknownAsync(CancellationToken.None);

        var restarted = Engine();
        _mim.Post = () => (HttpStatusCode.OK, JsonSerializer.Serialize(new { acknowledged = true, jobIds = new[] { IdB } }));
        await restarted.SubmitPendingAsync("COPY", 5, CancellationToken.None);
        Assert.Equal(1, _mim.PostCount);
        Assert.True((await _db.GetTransferRecordAsync(t)).NeedsReview);
        Assert.Equal((TransferStatus.Pending, 0), await _db.GetTransferAsync(overlap));
        Assert.Equal((TransferStatus.Submitted, 1), await _db.GetTransferAsync(independent));
        Assert.Null(await repo.BeginSubmitAsync(overlap, CancellationToken.None));
    }

    [Fact]
    public async Task Review_release_is_guarded_audited_and_never_reopens_the_failed_transfer()
    {
        var (engine, t) = await LostCopyAsync(exclusive: false);
        await engine.ReconcileUnknownAsync(CancellationToken.None);
        var row = await _db.GetTransferRecordAsync(t);
        var next = await QueueCopyAsync("COPY", "9.1");
        var repo = _db.CreateRepository();
        const string sql = "EXEC mvr.ReleaseTransferReview @t, @claim, 'SYNTH-51'";
        Task Release(Guid? claim) => _db.ExecAsync(sql, new { t, claim });
        await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => Release(Guid.NewGuid()));
        await FailAuditAsync("REVIEW_RELEASED");
        await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => Release(row.ClaimToken));
        Assert.Null(await repo.BeginSubmitAsync(next, CancellationToken.None));
        await AllowAuditAsync();
        await Release(row.ClaimToken);
        await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => Release(row.ClaimToken));
        Assert.EndsWith(" / SYNTH-51", await AuditDetailsAsync(t, "REVIEW_RELEASED"));
        Assert.Equal((TransferStatus.Failed, 1), await _db.GetTransferAsync(t));
        Assert.NotNull(await repo.BeginSubmitAsync(next, CancellationToken.None));
        Assert.Equal(1, _mim.PostCount);
    }

    [Theory]
    [InlineData("COPY", true)]
    [InlineData("MOVE", false)]
    public async Task A_move_also_conflicts_across_destinations(string operation, bool allowed)
    {
        var repo = _db.CreateRepository();
        var first = await QueueCopyAsync(operation, "9.1");
        var next = await QueueCopyAsync("COPY", "9.1");
        await _db.ExecAsync("UPDATE mvr.Job SET DestinationJson = @dest WHERE JobId = (SELECT JobId FROM mvr.Transfer WHERE TransferId = @next)",
            new { next, dest = JsonSerializer.Serialize(ListLocation("Elsewhere"), MimJson.Options) });
        Assert.NotNull(await repo.BeginSubmitAsync(first, CancellationToken.None));
        Assert.Equal(allowed, (await repo.BeginSubmitAsync(next, CancellationToken.None)).HasValue);
    }

    [Fact]
    public async Task Two_racing_claims_for_inclusive_overlapping_windows_cannot_both_win()
    {
        var repo = _db.CreateRepository();
        var first = await _db.SeedTransferAsync(await _db.SeedJobAsync());
        var second = await _db.SeedTransferAsync(await _db.SeedJobAsync());
        await _db.ExecAsync(@"
UPDATE mvr.Transfer SET Mrn = 'SYNTH0001', Modality = 'MR', WindowStart = '2016-01-01', WindowEnd = '2016-02-01';
UPDATE mvr.Transfer SET WindowStart = '2016-02-01', WindowEnd = '2016-03-01' WHERE TransferId = @second;", new { second });
        var claims = await Task.WhenAll(repo.BeginSubmitAsync(first, CancellationToken.None), repo.BeginSubmitAsync(second, CancellationToken.None));
        Assert.Single(claims, c => c.HasValue);
        var loser = claims[0].HasValue ? second : first;
        Assert.Equal((TransferStatus.Pending, 0), await _db.GetTransferAsync(loser));
        await _db.ExecAsync("UPDATE mvr.Transfer SET Modality = 'CT' WHERE TransferId = @loser", new { loser });
        Assert.NotNull(await repo.BeginSubmitAsync(loser, CancellationToken.None));
    }

    [Fact]
    public async Task Review_holds_are_filtered_before_the_queue_limit()
    {
        var job = await _db.SeedJobAsync();
        var held = await UnknownRetrievalAsync(job, 15);
        await Engine().ReconcileUnknownAsync(CancellationToken.None);
        Assert.True((await _db.GetTransferRecordAsync(held)).NeedsReview);
        await _db.ExecAsync(@"
INSERT INTO mvr.Transfer (JobId, Kind, Status, Mrn, Modality, WindowStart, WindowEnd, PayloadJson)
SELECT TOP (201) @job, 'RETRIEVE', 'PENDING', 'SYNTH0001', 'MR', '2016-01-01', '2016-02-01', '{}'
FROM sys.all_objects;", new { job });
        var independent = await _db.SeedTransferAsync(job);
        var queue = await _db.CreateRepository().GetDuePendingTransfersAsync("RETRIEVE", 200, CancellationToken.None);
        Assert.Equal(independent, Assert.Single(queue).TransferId);
    }

    [Fact]
    public async Task A_secondary_id_collision_rolls_back_the_whole_acknowledgement()
    {
        var repo = _db.CreateRepository();
        var first = await _db.SeedTransferAsync(await _db.SeedJobAsync());
        var second = await _db.SeedTransferAsync(await _db.SeedJobAsync());
        var a = await repo.BeginSubmitAsync(first, CancellationToken.None);
        Assert.True(await repo.MarkSubmittedAsync(first, a, IdA, IdB, CancellationToken.None));
        var b = await repo.BeginSubmitAsync(second, CancellationToken.None);
        var fresh = Guid.NewGuid().ToString();
        await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() =>
            repo.MarkSubmittedAsync(second, b, fresh, IdB, CancellationToken.None));
        Assert.False(await repo.IsMimJobIdKnownAsync(fresh, CancellationToken.None));
        var row = await _db.GetTransferRecordAsync(second);
        Assert.Null(row.MimJobId);
        Assert.Equal(TransferStatus.Unknown, row.Status);
    }
}
