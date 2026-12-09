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
}
