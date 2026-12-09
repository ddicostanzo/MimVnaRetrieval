namespace MimVnaRetrieval.Tests;

/// <summary>Low-severity parser findings: directive case, near-miss directives, Excel artefacts, CSV quoting.</summary>
public sealed class JobFileParsingEdgeCaseTests
{
    private static ServiceOptions Options() => new()
    {
        AllowedSources = { "OSU_RAD" },
        AllowedStagingAes = { new ServiceOptions().DefaultStagingAe },
        AllowedStagingLists = { "Clinical" },
        AllowedDestinations = { "DEST" },
    };

    private static string Job(string extraDirectives = "", string rows = "r1,TEST0001,2020-01-01\n") =>
        "#!MIMJOB v1\n#MIM --job-name=t\n#MIM --owner=o\n#MIM --destination=DEST\n#MIM --modalities=CT\n" +
        extraDirectives + "request_id,mrn,reference_date\n" + rows;

    [Fact]
    public void Lowercase_directive_prefix_is_honoured()
    {
        var r = JobFileParser.Parse(Job("#mim --window-days=30\n"), Options());

        Assert.True(r.IsValid, string.Join("; ", r.Errors));
        Assert.Equal(30, r.Job!.WindowDays);
    }

    [Theory]
    [InlineData("#MIM--window-days=30")]
    [InlineData("# MIM --window-days=30")]
    public void A_near_miss_directive_is_an_error_not_a_silent_comment(string line)
    {
        var r = JobFileParser.Parse(Job(line + "\n"), Options());

        Assert.False(r.IsValid);
        Assert.Contains(r.Errors, e => e.Contains("directive", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Ordinary_comments_mentioning_mim_are_still_comments()
    {
        var r = JobFileParser.Parse(Job("# MIM receiver notes: none\n"), Options());

        Assert.True(r.IsValid, string.Join("; ", r.Errors));
    }

    [Fact]
    public void Excel_trailing_comma_only_rows_are_ignored()
    {
        var r = JobFileParser.Parse(Job(rows: "r1,TEST0001,2020-01-01\n,,\n , , \n"), Options());

        Assert.True(r.IsValid, string.Join("; ", r.Errors));
        Assert.Single(r.Job!.Rows);
    }

    [Fact]
    public void A_quote_inside_an_unquoted_field_is_literal()
    {
        var fields = JobFileParser.SplitCsv("a,b\"c,d", out var error);

        Assert.Null(error);
        Assert.Equal(new[] { "a", "b\"c", "d" }, fields);
    }

    [Fact]
    public void An_inline_comment_in_exclude_series_is_flagged()
    {
        var r = JobFileParser.Parse(Job("#MIM --exclude-series=scout;localizer  # skip planning series\n"), Options());

        Assert.Contains(r.Warnings, w => w.Contains("exclude-series", StringComparison.Ordinal) && w.Contains('#'));
    }
}
