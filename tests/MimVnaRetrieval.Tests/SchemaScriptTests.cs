using Dapper;
using Microsoft.Data.SqlClient;

namespace MimVnaRetrieval.Tests;

/// <summary>Schema scripts can be re-run safely; migrations are recorded.</summary>
public sealed class SchemaScriptTests : IAsyncLifetime
{
    private readonly LocalDbFixture _db = new();

    public Task InitializeAsync() => _db.InitializeAsync();
    public Task DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task Rerunning_all_scripts_on_an_existing_database_is_a_no_op()
    {
        await _db.SeedJobAsync();

        await _db.ApplySqlScriptsAsync(); // must not throw

        await using var cn = new SqlConnection(_db.ConnectionString);
        Assert.Equal(new[] { 1, 2 }, (await cn.QueryAsync<int>("SELECT Version FROM mvr.SchemaVersion ORDER BY Version")).ToArray());
        Assert.Equal(1, await cn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM mvr.Job"));
        Assert.Equal(-1, await cn.ExecuteScalarAsync<int>(
            "SELECT max_length FROM sys.columns WHERE object_id = OBJECT_ID('mvr.Transfer') AND name = 'AdditionalMimJobIds'"));
    }

    [Fact]
    public async Task An_unexpected_status_is_refused_by_the_database()
    {
        var job = await _db.SeedJobAsync();

        var ex = await Assert.ThrowsAsync<SqlException>(() => _db.ExecAsync("UPDATE mvr.Job SET Status = 'DONE' WHERE JobId = @job", new { job }));
        Assert.Contains("CK_Job_Status", ex.Message);
    }
}
