using Dapper;
using Microsoft.Data.SqlClient;

namespace MimVnaRetrieval.Tests;

/// <summary>Low-severity findings: CSV injection prefixes (L1), token input (protect-token), cancel audit (M6).</summary>
[Collection(LocalDbCollection.Name)]
public sealed class SmallFixesTests(LocalDbFixture db)
{
    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+1", "'+1")]
    [InlineData("-1", "'-1")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("\t=1", "'\t=1")]
    [InlineData("\r=1", "\"'\r=1\"")]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    public void Csv_values_cannot_start_a_spreadsheet_formula(string value, string expected) =>
        Assert.Equal(expected, ResultWriter.Csv(value));

    [Fact]
    public void Token_input_ignores_navigation_and_control_keys()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var k in new[]
                 {
                     new ConsoleKeyInfo('a', ConsoleKey.A, false, false, false),
                     new ConsoleKeyInfo('\0', ConsoleKey.LeftArrow, false, false, false),
                     new ConsoleKeyInfo('\t', ConsoleKey.Tab, false, false, false),
                     new ConsoleKeyInfo('\u001b', ConsoleKey.Escape, false, false, false),
                     new ConsoleKeyInfo('b', ConsoleKey.B, false, false, false),
                     new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, false, false),
                     new ConsoleKeyInfo('c', ConsoleKey.C, false, false, false),
                 })
            Cli.ApplyTokenKey(sb, k);

        Assert.Equal("ac", sb.ToString());
    }

    [Fact]
    public async Task Cancel_requests_are_audited_with_who_asked()
    {
        var repo = db.CreateRepository();
        var job = await db.SeedJobAsync();

        Assert.Equal(1, await repo.RequestCancelAsync(job, @"TESTDOMAIN\operator1", CancellationToken.None));

        await using var cn = new SqlConnection(db.ConnectionString);
        var detail = await cn.ExecuteScalarAsync<string>(
            "SELECT Detail FROM mvr.AuditEvent WHERE JobId = @job AND EventType = 'CANCEL_REQUESTED'", new { job });
        Assert.Contains(@"TESTDOMAIN\operator1", detail);
    }

    [Fact]
    public async Task Cancelling_an_inactive_job_records_nothing()
    {
        var repo = db.CreateRepository();
        var job = await db.SeedJobAsync(status: JobStatus.Completed);

        Assert.Equal(0, await repo.RequestCancelAsync(job, "someone", CancellationToken.None));

        await using var cn = new SqlConnection(db.ConnectionString);
        Assert.Equal(0, await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mvr.AuditEvent WHERE JobId = @job", new { job }));
    }
}
