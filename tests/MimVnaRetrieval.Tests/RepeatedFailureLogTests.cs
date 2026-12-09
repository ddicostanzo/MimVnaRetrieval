namespace MimVnaRetrieval.Tests;

/// <summary>R5 gap: a transient intake failure that persists is logged on the 1st, 2nd, 4th, 8th... cycle, not every poll.</summary>
public sealed class RepeatedFailureLogTests
{
    [Fact]
    public void Logs_on_the_first_failure_then_at_doubling_intervals()
    {
        var log = new RepeatedFailureLog();

        var logged = Enumerable.Range(1, 20).Where(_ => log.RecordFailure("a.mimjob", out _)).ToList();

        Assert.Equal(new[] { 1, 2, 4, 8, 16 }, logged);
    }

    [Fact]
    public void Reports_the_consecutive_failure_count()
    {
        var log = new RepeatedFailureLog();
        log.RecordFailure("a.mimjob", out _);
        log.RecordFailure("a.mimjob", out _);
        log.RecordFailure("a.mimjob", out var count);

        Assert.Equal(3, count);
    }

    [Fact]
    public void A_success_or_a_removed_file_resets_the_count()
    {
        var log = new RepeatedFailureLog();
        log.RecordFailure("a.mimjob", out _);
        log.RecordFailure("a.mimjob", out _);
        log.RecordFailure("a.mimjob", out _);

        log.Clear("a.mimjob");

        Assert.True(log.RecordFailure("a.mimjob", out var count));
        Assert.Equal(1, count);
    }

    [Fact]
    public void Files_are_tracked_independently()
    {
        var log = new RepeatedFailureLog();
        log.RecordFailure("a.mimjob", out _);
        log.RecordFailure("a.mimjob", out _);
        log.RecordFailure("a.mimjob", out _);

        Assert.True(log.RecordFailure("b.mimjob", out var count));
        Assert.Equal(1, count);
    }

    [Fact]
    public void Forgets_files_that_are_no_longer_present()
    {
        var log = new RepeatedFailureLog();
        log.RecordFailure("a.mimjob", out _);
        log.RecordFailure("b.mimjob", out _);

        log.Retain(new[] { "b.mimjob" });

        Assert.True(log.RecordFailure("a.mimjob", out var count));
        Assert.Equal(1, count);
        log.RecordFailure("b.mimjob", out count);
        Assert.Equal(2, count);
    }
}
