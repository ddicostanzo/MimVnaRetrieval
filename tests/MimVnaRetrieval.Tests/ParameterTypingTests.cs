using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using Microsoft.Data.SqlClient;

namespace MimVnaRetrieval.Tests;

/// <summary>
/// M-e: lookups against VARCHAR/CHAR columns must send VARCHAR parameters. An NVARCHAR parameter forces an implicit
/// conversion of the column, which can turn index seeks (UX_Job_Sha256, UX_Transfer_MimJobId, IX_Transfer_Status)
/// into scans. The test captures the commands SqlClient sends through its diagnostic events. (Reading the server plan
/// cache instead is racy: other tests drop databases, which flushes the whole cache.)
/// </summary>
[Collection(LocalDbCollection.Name)]
public sealed class ParameterTypingTests(LocalDbFixture db) : IDisposable
{
    private readonly CommandCapture _capture = new();

    public void Dispose() => _capture.Dispose();

    private SqlDbType TypeOf(string sqlFragment, string parameter)
    {
        var hit = _capture.Commands.FirstOrDefault(c => c.Text.Contains(sqlFragment, StringComparison.Ordinal)
                                                        && c.Parameters.ContainsKey(parameter));
        Assert.True(hit.Text is not null, $"No command containing '{sqlFragment}' with {parameter} was captured.");
        return hit.Parameters[parameter];
    }

    [Fact]
    public async Task Hash_lookup_sends_varchar()
    {
        await db.CreateRepository().FindJobByHashAsync(new string('a', 64), CancellationToken.None);

        Assert.Equal(SqlDbType.VarChar, TypeOf("SourceFileSha256 = @sha256", "@sha256"));
    }

    [Fact]
    public async Task Status_and_kind_lookups_send_varchar()
    {
        var repo = db.CreateRepository();
        await repo.GetTransfersByStatusAsync(TransferStatus.Submitted, CancellationToken.None);
        await repo.GetDuePendingTransfersAsync("RETRIEVE", 5, CancellationToken.None);
        await repo.GetRequestsByStatusAsync(RequestStatus.Completed, CancellationToken.None);
        await repo.GetJobsByStatusAsync([JobStatus.Completed], CancellationToken.None);
        await repo.CountActiveTransfersAsync("RETRIEVE", CancellationToken.None);

        Assert.Equal(SqlDbType.VarChar, TypeOf("FROM mvr.Transfer WHERE Status = @status", "@status"));
        Assert.Equal(SqlDbType.VarChar, TypeOf("t.Kind = @kind", "@kind"));
        Assert.Equal(SqlDbType.VarChar, TypeOf("FROM mvr.Request WHERE Status = @status", "@status"));
        Assert.Equal(SqlDbType.VarChar, TypeOf("FROM mvr.Job WHERE Status IN", "@statuses1"));
        Assert.Equal(SqlDbType.VarChar, TypeOf("WHERE Kind = @kind AND Status IN", "@active1"));
    }

    [Fact]
    public async Task Mim_job_id_lookup_sends_varchar()
    {
        await db.CreateRepository().IsMimJobIdKnownAsync("JOB-1", CancellationToken.None);

        Assert.Equal(SqlDbType.VarChar, TypeOf("WHERE MimJobId = @mimJobId", "@mimJobId"));
    }

    /// <summary>Records every SqlCommand sent in this process (text and parameter types) while alive.</summary>
    private sealed class CommandCapture : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly IDisposable _all;
        private readonly ConcurrentBag<IDisposable> _subs = new();
        public ConcurrentQueue<(string Text, Dictionary<string, SqlDbType> Parameters)> Commands { get; } = new();

        public CommandCapture() => _all = DiagnosticListener.AllListeners.Subscribe(this);

        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "SqlClientDiagnosticListener") _subs.Add(listener.Subscribe(this));
        }

        public void OnNext(KeyValuePair<string, object?> e)
        {
            if (!e.Key.EndsWith("WriteCommandBefore", StringComparison.Ordinal) || e.Value is null) return;
            if (e.Value.GetType().GetProperty("Command")?.GetValue(e.Value) is not SqlCommand cmd) return;
            Commands.Enqueue((cmd.CommandText,
                cmd.Parameters.Cast<SqlParameter>().ToDictionary(p => p.ParameterName.StartsWith('@') ? p.ParameterName : "@" + p.ParameterName, p => p.SqlDbType)));
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }

        public void Dispose()
        {
            _all.Dispose();
            foreach (var s in _subs) s.Dispose();
        }
    }
}
