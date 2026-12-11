namespace MimVnaRetrieval.Tests;

/// <summary>Issue #19: the <c>status</c> command's line per job, including the count of warned copies.</summary>
public sealed class CliStatusLineTests
{
    private static readonly JobRecord Job = new() { JobId = 42, JobName = "SYNTH job", Status = JobStatus.Running, DestinationName = "TEST_DEST" };

    private static readonly Dictionary<string, int> Counts = new() { [RequestStatus.Pending] = 1, [RequestStatus.Completed] = 2 };

    private static string Head => $"{42,6}  {"SYNTH job",-30} {JobStatus.Running,-22} -> {"TEST_DEST",-20} ";

    [Fact]
    public void Shows_the_request_counts_sorted_by_status_and_no_unlisted_copies_when_there_are_none()
    {
        Assert.Equal(Head + "COMPLETED=2  PENDING=1", Cli.StatusLine(Job, Counts, 0));
    }

    [Fact]
    public void Ends_with_the_number_of_warned_copies_when_there_are_any()
    {
        Assert.Equal(Head + "COMPLETED=2  PENDING=1  UNLISTED_COPIES=3", Cli.StatusLine(Job, Counts, 3));
    }

    [Fact]
    public void Shows_unlisted_copies_alone_when_the_job_has_no_requests()
    {
        Assert.Equal(Head + "UNLISTED_COPIES=1", Cli.StatusLine(Job, new Dictionary<string, int>(), 1));
    }
}
