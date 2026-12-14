using System.Diagnostics;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace MimVnaRetrieval.Tests;

/// <summary>R2: a failed lock acquisition must not leave its dedicated (non-pooled) SQL session open.</summary>
[Collection(LocalDbCollection.Name)]
public sealed class SingleInstanceGuardTests(LocalDbFixture db)
{
    [Fact]
    public async Task Cancelled_acquisition_closes_its_session()
    {
        var tag = "GuardTest-" + Guid.NewGuid().ToString("N");
        var cs = new SqlConnectionStringBuilder(db.ConnectionString) { ApplicationName = tag }.ConnectionString;
        var guard = new SingleInstanceGuard(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:MimVna"] = cs }).Build(),
            NullLogger<SingleInstanceGuard>.Instance);

        using var cts = new CancellationTokenSource();
        // Cancel exactly when sp_getapplock is about to run on the guard's own connection: the session is open,
        // the command fails, and the guard never takes ownership of the connection.
        using var hook = SqlCommandHook.OnBefore(tag, "sp_getapplock", cts.Cancel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => guard.EnsureHeldAsync(cts.Token));
        Assert.True(hook.Fired, "the diagnostic hook never fired; the test did not exercise the failure path");

        await guard.DisposeAsync();
        Assert.Equal(0, await CountSessionsAsync(tag));
    }

    [Fact]
    public async Task Only_one_guard_holds_the_lock_and_it_is_released_on_dispose()
    {
        var first = CreateGuard(db.ConnectionString);
        var second = CreateGuard(db.ConnectionString);
        try
        {
            Assert.True(await first.EnsureHeldAsync(CancellationToken.None));
            Assert.True(await first.EnsureHeldAsync(CancellationToken.None)); // re-check on the held session
            Assert.False(await second.EnsureHeldAsync(CancellationToken.None));

            await first.DisposeAsync();
            Assert.True(await second.EnsureHeldAsync(CancellationToken.None));
        }
        finally { await second.DisposeAsync(); }
    }

    private static SingleInstanceGuard CreateGuard(string cs) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:MimVna"] = cs }).Build(),
            NullLogger<SingleInstanceGuard>.Instance);

    private async Task<int> CountSessionsAsync(string programName)
    {
        await using var cn = new SqlConnection(db.ConnectionString);
        return await cn.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE program_name = @programName", new { programName });
    }
}

/// <summary>
/// Runs a callback, once, when SqlClient is about to execute the first matching command on a connection with the given
/// ApplicationName. The callback runs on the thread that sends the command, before it is sent.
/// </summary>
internal sealed class SqlCommandHook : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
    private readonly string _appName;
    private readonly Func<string, bool> _matches;
    private readonly Action _action;
    private readonly IDisposable _allListeners;
    private readonly List<IDisposable> _subscriptions = new();
    public bool Fired { get; private set; }

    private SqlCommandHook(string appName, Func<string, bool> matches, Action action)
    {
        (_appName, _matches, _action) = (appName, matches, action);
        _allListeners = DiagnosticListener.AllListeners.Subscribe(this);
    }

    /// <summary>Hooks the command whose text is exactly <paramref name="commandText"/>.</summary>
    public static SqlCommandHook OnBefore(string appName, string commandText, Action action) => new(appName, text => text == commandText, action);

    /// <summary>Hooks the first command whose text <paramref name="matches"/> accepts.</summary>
    public static SqlCommandHook OnBefore(string appName, Func<string, bool> matches, Action action) => new(appName, matches, action);

    public void OnNext(DiagnosticListener listener)
    {
        if (listener.Name == "SqlClientDiagnosticListener")
            lock (_subscriptions) _subscriptions.Add(listener.Subscribe(this));
    }

    public void OnNext(KeyValuePair<string, object?> evt)
    {
        if (Fired || !evt.Key.EndsWith("WriteCommandBefore", StringComparison.Ordinal) || evt.Value is null) return;
        if (evt.Value.GetType().GetProperty("Command")?.GetValue(evt.Value) is not SqlCommand cmd) return;
        if (!_matches(cmd.CommandText)) return;
        if (new SqlConnectionStringBuilder(cmd.Connection.ConnectionString).ApplicationName != _appName) return;
        Fired = true;
        _action();
    }

    public void OnCompleted() { }
    public void OnError(Exception error) { }

    public void Dispose()
    {
        _allListeners.Dispose();
        lock (_subscriptions) foreach (var s in _subscriptions) s.Dispose();
    }
}
