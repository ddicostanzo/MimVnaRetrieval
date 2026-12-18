using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;

namespace MimVnaRetrieval.Tests;

public sealed partial class OrchestratorTests
{
    [Theory]
    [InlineData("RETRIEVE", "COPY")]
    [InlineData("COPY", "RETRIEVE")]
    public async Task Cross_kind_patient_overlap_survives_review_and_leaves_other_patients_eligible(string firstKind, string nextKind)
    {
        var repo = _db.CreateRepository();
        var first = await _db.SeedTransferAsync(await _db.SeedJobAsync(), kind: firstKind);
        var next = await _db.SeedTransferAsync(await _db.SeedJobAsync(), kind: nextKind);
        await _db.ExecAsync("UPDATE mvr.Transfer SET Mrn = 'SYNTH0001' WHERE TransferId IN (@first, @next)", new { first, next });
        var other = await _db.SeedTransferAsync(await _db.SeedJobAsync(), kind: nextKind);
        var claims = await Task.WhenAll(repo.BeginSubmitAsync(first, CancellationToken.None), repo.BeginSubmitAsync(next, CancellationToken.None));
        Assert.Single(claims, claim => claim.HasValue);
        var winner = claims[0].HasValue ? first : next;
        var loser = winner == first ? next : first;
        var winnerRecord = await _db.GetTransferRecordAsync(winner);
        await repo.CancelJobWorkAsync(winnerRecord.JobId, CancellationToken.None);
        await AgeSubmissionAsync(winner);
        await Engine().ReconcileUnknownAsync(CancellationToken.None);
        Assert.True((await _db.GetTransferRecordAsync(winner)).NeedsReview);
        Assert.Null(await repo.BeginSubmitAsync(loser, CancellationToken.None));
        Assert.DoesNotContain(await repo.GetDuePendingTransfersAsync(winner == first ? nextKind : firstKind, 200, CancellationToken.None),
            t => t.TransferId == loser);
        Assert.NotNull(await repo.BeginSubmitAsync(other, CancellationToken.None));
        Assert.Equal((TransferStatus.Pending, 0), await _db.GetTransferAsync(loser));
        await _db.ExecAsync("EXEC mvr.ReleaseTransferReview @winner, @claim, 'SYNTH-REVIEW'",
            new { winner, claim = winnerRecord.ClaimToken });
        Assert.NotNull(await repo.BeginSubmitAsync(loser, CancellationToken.None));
        Assert.Equal(0, _mim.PostCount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" synth0001 ")]
    public async Task Missing_or_normalized_patient_identity_cannot_establish_cross_kind_independence(string? mrn)
    {
        var repo = _db.CreateRepository();
        var first = await _db.SeedTransferAsync(await _db.SeedJobAsync(), kind: "RETRIEVE");
        var next = await _db.SeedTransferAsync(await _db.SeedJobAsync(), kind: "COPY");
        await _db.ExecAsync("UPDATE mvr.Transfer SET Mrn = 'SYNTH0001' WHERE TransferId = @first; UPDATE mvr.Transfer SET Mrn = @mrn WHERE TransferId = @next",
            new { first, next, mrn });
        Assert.NotNull(await repo.BeginSubmitAsync(first, CancellationToken.None));
        Assert.Null(await repo.BeginSubmitAsync(next, CancellationToken.None));
    }

    [Fact]
    public async Task Reverted_attempt_has_immutable_sequence_and_hash_independent_of_retry_budget()
    {
        var repo = _db.CreateRepository();
        var t = await _db.SeedTransferAsync(await _db.SeedJobAsync());
        const string payload = "{\"synthetic\":\"é\"}";
        await _db.ExecAsync("UPDATE mvr.Transfer SET PayloadJson = @payload WHERE TransferId = @t", new { payload, t });
        Assert.Null(await repo.BeginSubmitAsync(t, CancellationToken.None, expectedPayloadJson: "{}"));
        Assert.Equal((TransferStatus.Pending, 0), await _db.GetTransferAsync(t));
        Assert.Equal(0, await _db.ScalarAsync<int>("SELECT COUNT(*) FROM mvr.TransferAttempt"));
        var first = (await repo.BeginSubmitAsync(t, CancellationToken.None, expectedPayloadJson: payload))!.Value;
        await repo.RecordAttemptResponseAsync(first, new(TransferOutcome.NotSent, [], "TOKEN_UNAVAILABLE", null), CancellationToken.None);
        Assert.True(await repo.RevertSubmitAsync(t, first, DateTimeOffset.UtcNow.AddMinutes(-1), "Not sent", CancellationToken.None));
        var second = (await repo.BeginSubmitAsync(t, CancellationToken.None, expectedPayloadJson: payload))!.Value;
        Assert.NotEqual(first, second);
        var claims = await _db.RowsAsync<Guid>("SELECT ClaimToken FROM mvr.TransferAttempt ORDER BY AttemptSequence");
        Assert.Equal(new[] { first, second }, claims);
        Assert.Equal(1, (await _db.GetTransferAsync(t)).Attempts);
        var hash = await _db.ScalarAsync<byte[]>("SELECT PayloadSha256 FROM mvr.TransferAttempt WHERE ClaimToken = @first", new { first });
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(payload)), hash);
        await Assert.ThrowsAsync<SqlException>(() => _db.ExecAsync("UPDATE mvr.TransferAttempt SET ArmedAt = SYSDATETIMEOFFSET() WHERE ClaimToken = @first", new { first }));
        await Assert.ThrowsAsync<SqlException>(() => _db.ExecAsync("DELETE FROM mvr.TransferAttemptEvent WHERE ClaimToken = @first", new { first }));
    }

    [Fact]
    public async Task Durable_direct_acknowledgement_repairs_the_projection_without_history_or_post()
    {
        var repo = _db.CreateRepository();
        var t = await QueueCopyAsync("COPY", "9.1", "9.2");
        var opt = new MimApiOptions { BaseUrl = "https://mim.test/api/" };
        var endpoint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{opt.BaseUrl.TrimEnd('/')}/{opt.HttpTimeoutSeconds}")));
        var claim = (await repo.BeginSubmitAsync(t, CancellationToken.None, endpointKey: endpoint))!.Value;
        await repo.RecordAttemptResponseAsync(claim, new(TransferOutcome.Accepted, [IdA, IdB], null, null), CancellationToken.None);
        Assert.True(await repo.IsMimJobIdKnownAsync(IdB, CancellationToken.None));
        await AgeSubmissionAsync(t);
        var scans = 0;
        _mim.BeforeRecentActivity = () => scans++;
        await Engine().ReconcileUnknownAsync(CancellationToken.None);
        var row = await _db.GetTransferRecordAsync(t);
        Assert.Equal(TransferStatus.Submitted, row.Status);
        Assert.Equal(IdA, row.MimJobId);
        Assert.Equal(IdB, row.AdditionalMimJobIds);
        Assert.Equal(0, scans);
        Assert.Equal(0, _mim.PostCount);
        Assert.Equal("Direct", await _db.ScalarAsync<string>("SELECT Outcome FROM mvr.TransferAttemptEvent WHERE ClaimToken = @claim AND EventType = 'BOUND'", new { claim }));
    }

    [Fact]
    public async Task A_receipt_for_a_changed_payload_cannot_project_success_under_the_same_claim()
    {
        var repo = _db.CreateRepository();
        var t = await QueueCopyAsync("COPY", "9.1");
        var claim = (await repo.BeginSubmitAsync(t, CancellationToken.None))!.Value;
        await repo.RecordAttemptResponseAsync(claim, new(TransferOutcome.Accepted, [IdA], null, null), CancellationToken.None);
        await _db.ExecAsync("UPDATE mvr.Transfer SET PayloadJson = @payload WHERE TransferId = @t", new { t, payload = Payload("COPY", "9.2") });
        Assert.False(await repo.MarkSubmittedAsync(t, claim, IdA, null, CancellationToken.None));
        Assert.Equal(TransferStatus.Unknown, (await _db.GetTransferAsync(t)).Status);
        Assert.True(await repo.IsMimJobIdKnownAsync(IdA, CancellationToken.None));
    }

    [Fact]
    public async Task A_late_ack_after_review_release_retains_its_own_hold_and_never_reopens_the_transfer()
    {
        var repo = _db.CreateRepository();
        var t = await QueueCopyAsync("COPY", "9.1");
        var claim = (await repo.BeginSubmitAsync(t, CancellationToken.None))!.Value;
        await AgeSubmissionAsync(t);
        await Engine().ReconcileUnknownAsync(CancellationToken.None);
        await _db.ExecAsync("EXEC mvr.ReleaseTransferReview @t, @claim, 'SYNTH-REVIEW'", new { t, claim });
        await repo.RecordAttemptResponseAsync(claim, new(TransferOutcome.Accepted, [IdA, IdB], null, null), CancellationToken.None);
        Assert.False(await repo.MarkSubmittedAsync(t, claim, IdA, IdB, CancellationToken.None));
        var next = await QueueCopyAsync("COPY", "9.2");
        Assert.Null(await repo.BeginSubmitAsync(next, CancellationToken.None));
        Assert.True(await repo.IsMimJobIdKnownAsync(IdB, CancellationToken.None));
        var independent = await _db.SeedTransferAsync(await _db.SeedJobAsync());
        var independentClaim = await repo.BeginSubmitAsync(independent, CancellationToken.None);
        var ex = await Assert.ThrowsAsync<SqlException>(() => repo.MarkSubmittedAsync(independent, independentClaim, IdB, null, CancellationToken.None));
        Assert.Equal(51004, ex.Number);
        await _db.ExecAsync("EXEC mvr.ReleaseUnprojectedAttempt @t, @claim, 'SYNTH-LATE'", new { t, claim });
        Assert.NotNull(await repo.BeginSubmitAsync(next, CancellationToken.None));
        Assert.Equal(TransferStatus.Failed, (await _db.GetTransferAsync(t)).Status);
        Assert.Equal(0, _mim.PostCount);
    }
}
