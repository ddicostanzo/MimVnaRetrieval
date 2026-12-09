namespace MimVnaRetrieval.Tests;

/// <summary>R5: implausibly old reference dates must be rejected by the parser, not crash intake later.</summary>
public sealed class JobFileReferenceDateTests
{
    private static ServiceOptions Options() => new()
    {
        AllowedSources = { "OSU_RAD" },
        AllowedStagingAes = { new ServiceOptions().DefaultStagingAe },
        AllowedStagingLists = { "Clinical" },
        AllowedDestinations = { "DEST" },
    };

    // Synthetic identifiers only.
    private static string JobText(string referenceDate, int windowDays = 15) =>
        "#!MIMJOB v1\n" +
        "#MIM --job-name=t\n#MIM --owner=o\n#MIM --destination=DEST\n#MIM --modalities=CT\n" +
        $"#MIM --window-days={windowDays}\n" +
        "request_id,mrn,reference_date\n" +
        $"r1,TEST0001,{referenceDate}\n";

    [Theory]
    [InlineData("0001-01-05")] // AddDays(-window) underflows DateTime.MinValue
    [InlineData("0225-03-01")] // spreadsheet typo; below SQL datetime's 1753 floor
    [InlineData("1752-12-31")]
    [InlineData("1899-12-31")]
    public void Implausibly_old_reference_date_is_a_row_error(string date)
    {
        var result = JobFileParser.Parse(JobText(date), Options());

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("reference_date", StringComparison.Ordinal));
    }

    [Fact]
    public void Earliest_accepted_reference_date_plans_without_overflow()
    {
        var opt = Options();
        var result = JobFileParser.Parse(JobText("1900-01-01", opt.MaxWindowDays), opt);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var plan = WindowPlanner.Plan(result.Job!, opt.MaxMergedWindowDays);
        Assert.All(plan, p => Assert.True(p.Start.Year >= 1753, "window start must stay within SQL datetime range"));
    }
}
