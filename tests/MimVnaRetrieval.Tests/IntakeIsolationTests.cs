namespace MimVnaRetrieval.Tests;

/// <summary>R5: one file that fails to ingest must not block the files after it.</summary>
public sealed class IntakeIsolationTests
{
    [Fact]
    public async Task A_failing_file_does_not_block_later_files_and_is_reported_as_permanent()
    {
        var ingested = new List<string>();
        var permanent = new List<string>();
        var transient = new List<string>();

        await IntakeWorker.ProcessEachAsync(
            new[] { "a", "b", "c" },
            path => path == "b" ? throw new ArgumentOutOfRangeException("value") : Task.Run(() => ingested.Add(path)),
            (path, _) => transient.Add(path),
            (path, _) => permanent.Add(path),
            CancellationToken.None);

        Assert.Equal(new[] { "a", "c" }, ingested);
        Assert.Equal(new[] { "b" }, permanent);
        Assert.Empty(transient);
    }

    [Fact]
    public async Task An_io_failure_is_transient_and_leaves_the_file_for_the_next_cycle()
    {
        var permanent = new List<string>();
        var transient = new List<string>();

        await IntakeWorker.ProcessEachAsync(
            new[] { "a", "b" },
            path => path == "a" ? throw new IOException("locked") : Task.CompletedTask,
            (path, _) => transient.Add(path),
            (path, _) => permanent.Add(path),
            CancellationToken.None);

        Assert.Equal(new[] { "a" }, transient);
        Assert.Empty(permanent);
    }

    [Fact]
    public async Task Shutdown_cancellation_propagates()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => IntakeWorker.ProcessEachAsync(
            new[] { "a" },
            _ => throw new OperationCanceledException(cts.Token),
            (_, _) => { }, (_, _) => { }, cts.Token));
    }
}
