using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace MimVnaRetrieval.Tests;

/// <summary>
/// Creates a throw-away database on SQL Server LocalDB, applies all schema scripts, and drops it afterwards.
/// All seeded data is synthetic.
/// </summary>
public sealed class LocalDbFixture : IAsyncLifetime
{
    private const string Server = @"(localdb)\MSSQLLocalDB";
    private readonly string _db = "MimVnaTest_" + Guid.NewGuid().ToString("N");

    public string ConnectionString => new SqlConnectionStringBuilder
    {
        DataSource = Server, InitialCatalog = _db, IntegratedSecurity = true, TrustServerCertificate = true
    }.ConnectionString;

    private string MasterConnectionString => new SqlConnectionStringBuilder
    {
        DataSource = Server, InitialCatalog = "master", IntegratedSecurity = true, TrustServerCertificate = true
    }.ConnectionString;

    public Repository CreateRepository() =>
        new(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:MimVna"] = ConnectionString })
            .Build());

    public async Task InitializeAsync()
    {
        await using (var master = new SqlConnection(MasterConnectionString))
        {
            await master.OpenAsync();
            await master.ExecuteAsync($"CREATE DATABASE [{_db}]");
        }

        await ApplySqlScriptsAsync();
    }

    /// <summary>Applies every script in sql/ in name order (001 baseline, then migrations), as a deployment would.</summary>
    public async Task ApplySqlScriptsAsync()
    {
        await using var cn = new SqlConnection(ConnectionString);
        await cn.OpenAsync();
        foreach (var file in Directory.GetFiles(FindSqlFolder(), "*.sql").OrderBy(f => f, StringComparer.Ordinal))
        {
            var batches = Regex.Split(await File.ReadAllTextAsync(file), @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)
                               .Where(b => !string.IsNullOrWhiteSpace(b));
            foreach (var batch in batches)
                await cn.ExecuteAsync(batch);
        }
    }

    public async Task DisposeAsync()
    {
        SqlConnection.ClearAllPools();
        await using var master = new SqlConnection(MasterConnectionString);
        await master.OpenAsync();
        await master.ExecuteAsync($"ALTER DATABASE [{_db}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_db}];");
    }

    /// <summary>Inserts a synthetic job (VALIDATED by default) and returns its id.</summary>
    public async Task<long> SeedJobAsync(bool cancelRequested = false, string? processingFilePath = null, string status = "VALIDATED",
                                         string sourceLocationJson = "{}")
    {
        await using var cn = new SqlConnection(ConnectionString);
        return await cn.ExecuteScalarAsync<long>(@"
INSERT INTO mvr.Job (JobName, Owner, SourceFileName, ProcessingFilePath, SourceFileSha256, SourceName, SourceLocationJson,
    StagingName, StagingLocationJson, StagingListName, StagingListJson, DestinationName, DestinationJson, FinalOperation,
    WindowDays, Modalities, SelectionRule, RequestCount, Status, CancelRequested)
OUTPUT INSERTED.JobId
VALUES ('test-job', 'tester', 'test.mimjob', @path, @sha, 'SRC', @sourceLocationJson, 'STG', '{}', 'LIST', '{}', 'DST', '{}', 'COPY',
    30, 'MR', 'REVIEW', 1, @status, @cancelRequested);",
            new { status, sourceLocationJson, path = processingFilePath ?? @"C:\nowhere\" + Guid.NewGuid().ToString("N"), sha = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"), cancelRequested });
    }

    /// <summary>Inserts a synthetic transfer in the given status and returns its id.</summary>
    public async Task<long> SeedTransferAsync(long jobId, string status = "PENDING", string kind = "RETRIEVE")
    {
        await using var cn = new SqlConnection(ConnectionString);
        return await cn.ExecuteScalarAsync<long>(@"
INSERT INTO mvr.Transfer (JobId, Kind, Status, PayloadJson, Mrn)
OUTPUT INSERTED.TransferId
VALUES (@jobId, @kind, @status, '{}', @mrn);",
            new { jobId, kind, status, mrn = "SYNTH" + Guid.NewGuid().ToString("N")[..16] });
    }

    /// <summary>Runs arbitrary SQL against the test database (for seeding columns the helpers don't cover).</summary>
    public async Task ExecAsync(string sql, object? param = null)
    {
        await using var cn = new SqlConnection(ConnectionString);
        await cn.ExecuteAsync(sql, param);
    }

    /// <summary>Runs a query against the test database and returns its first column of the first row.</summary>
    public async Task<T> ScalarAsync<T>(string sql, object? param = null)
    {
        await using var cn = new SqlConnection(ConnectionString);
        return await cn.ExecuteScalarAsync<T>(sql, param) ?? throw new InvalidOperationException("No row: " + sql);
    }

    /// <summary>Runs a query against the test database and maps its single row (e.g. to a tuple).</summary>
    public async Task<T> ScalarRowAsync<T>(string sql, object? param = null)
    {
        await using var cn = new SqlConnection(ConnectionString);
        return await cn.QuerySingleAsync<T>(sql, param);
    }

    /// <summary>Runs a query against the test database and maps every row (e.g. to a tuple), in the order the query gives.</summary>
    public async Task<List<T>> RowsAsync<T>(string sql, object? param = null)
    {
        await using var cn = new SqlConnection(ConnectionString);
        return (await cn.QueryAsync<T>(sql, param)).ToList();
    }

    public async Task<TransferRecord> GetTransferRecordAsync(long transferId)
    {
        await using var cn = new SqlConnection(ConnectionString);
        return await cn.QuerySingleAsync<TransferRecord>("SELECT * FROM mvr.Transfer WHERE TransferId = @transferId", new { transferId });
    }

    public async Task<JobRecord> GetJobAsync(long jobId)
    {
        await using var cn = new SqlConnection(ConnectionString);
        return await cn.QuerySingleAsync<JobRecord>("SELECT * FROM mvr.Job WHERE JobId = @jobId", new { jobId });
    }

    public async Task<(string Status, int Attempts)> GetTransferAsync(long transferId)
    {
        await using var cn = new SqlConnection(ConnectionString);
        return await cn.QuerySingleAsync<(string, int)>(
            "SELECT Status, Attempts FROM mvr.Transfer WHERE TransferId = @transferId", new { transferId });
    }

    private static string FindSqlFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "sql");
            if (File.Exists(Path.Combine(candidate, "001_create_schema.sql"))) return candidate;
        }
        throw new DirectoryNotFoundException("sql/ (with 001_create_schema.sql) not found above the test output directory.");
    }
}

[CollectionDefinition(Name)]
public sealed class LocalDbCollection : ICollectionFixture<LocalDbFixture>
{
    public const string Name = "LocalDb";
}
