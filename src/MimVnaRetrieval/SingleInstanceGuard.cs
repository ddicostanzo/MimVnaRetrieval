using System.Data;
using Microsoft.Data.SqlClient;

namespace MimVnaRetrieval;

/// <summary>
/// Ensures only one service instance (on any machine) drives a given database.
/// Holds a session-scoped SQL Server application lock (<c>sp_getapplock</c>, resource <c>MimVnaRetrieval.Engine</c>, Exclusive, timeout 0 so it never waits)
/// on a dedicated, non-pooled connection; the lock belongs to that SQL session and is scoped to the database, so it is released when the
/// connection drops, the process dies or the guard is disposed. The workers call
/// <see cref="EnsureHeldAsync"/> at the start of every cycle and skip the cycle if the lock is not held
/// (e.g. another instance owns it, or the connection dropped and the lock could not be re-acquired).
/// A second instance therefore stays running but idle: it logs one error when first refused, retries every cycle, and takes over once the first instance releases the lock.
/// sp_getapplock / APPLOCK_MODE are executable by public by default; no extra grants are needed.
/// </summary>
public sealed class SingleInstanceGuard : IAsyncDisposable
{
    private const string Resource = "MimVnaRetrieval.Engine";
    private readonly string _cs;
    private readonly ILogger<SingleInstanceGuard> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SqlConnection? _cn;
    private bool _warned;

    /// <summary>Creates the guard; no connection is opened until <see cref="EnsureHeldAsync"/> is called.</summary>
    /// <param name="config">Configuration; <c>ConnectionStrings:MimVna</c> is used (pooling is forced off for the lock connection).</param>
    /// <param name="log">Logger for lock acquisition, refusal and verification problems.</param>
    /// <exception cref="InvalidOperationException"><c>ConnectionStrings:MimVna</c> is not configured.</exception>
    public SingleInstanceGuard(IConfiguration config, ILogger<SingleInstanceGuard> log)
    {
        _cs = config.GetConnectionString("MimVna")
              ?? throw new InvalidOperationException("ConnectionStrings:MimVna is not configured.");
        _log = log;
    }

    /// <summary>Confirms this instance holds the engine lock, acquiring it if it does not. An already open lock connection is verified with
    /// <c>APPLOCK_MODE</c>; otherwise it is replaced by a new session that requests the lock without waiting. A refused request, or a SQL error while checking or acquiring
    /// (logged as a warning, the old connection discarded), returns false so the caller skips the cycle. Calls are serialized.</summary>
    /// <param name="ct">Cancels the wait for the internal gate and the SQL calls.</param>
    /// <returns>True when this instance holds the lock; false when another instance holds it or the lock could not be verified.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled; any half-opened candidate connection is closed first.</exception>
    public async Task<bool> EnsureHeldAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        // The candidate session. Ownership passes to _cn only once the lock is granted; on every other exit
        // (lock refused, SqlException, cancellation, anything else) the finally block closes it, so a failed attempt
        // can never leave an orphaned session that holds the lock while this instance believes it does not.
        SqlConnection? cn = null;
        try
        {
            if (_cn is { State: ConnectionState.Open } && await IsHeldAsync(_cn, ct)) return true;

            if (_cn is not null) { await _cn.DisposeAsync(); _cn = null; }
            // Pooling off: the lock lives and dies with this physical session.
            cn = new SqlConnection(new SqlConnectionStringBuilder(_cs) { Pooling = false }.ConnectionString);
            await cn.OpenAsync(ct);

            await using var cmd = new SqlCommand("sp_getapplock", cn) { CommandType = CommandType.StoredProcedure };
            cmd.Parameters.AddWithValue("@Resource", Resource);
            cmd.Parameters.AddWithValue("@LockMode", "Exclusive");
            cmd.Parameters.AddWithValue("@LockOwner", "Session");
            cmd.Parameters.AddWithValue("@LockTimeout", 0);
            var rc = cmd.Parameters.Add("@rc", SqlDbType.Int);
            rc.Direction = ParameterDirection.ReturnValue;
            await cmd.ExecuteNonQueryAsync(ct);

            if ((int)rc.Value >= 0)
            {
                _cn = cn;
                cn = null;
                if (_warned) _log.LogWarning("Single-instance lock acquired; resuming work.");
                _warned = false;
                return true;
            }

            if (!_warned)
                _log.LogError("Another MimVnaRetrieval instance holds the engine lock for this database; this instance will stay idle.");
            _warned = true;
            return false;
        }
        catch (SqlException ex)
        {
            _log.LogWarning(ex, "Could not verify the single-instance lock; skipping this cycle.");
            if (_cn is not null) { await _cn.DisposeAsync(); _cn = null; }
            return false;
        }
        finally
        {
            if (cn is not null) await cn.DisposeAsync();
            _gate.Release();
        }
    }

    private static async Task<bool> IsHeldAsync(SqlConnection cn, CancellationToken ct)
    {
        try
        {
            await using var cmd = new SqlCommand("SELECT APPLOCK_MODE('public', @r, 'Session')", cn);
            cmd.Parameters.AddWithValue("@r", Resource);
            return string.Equals(await cmd.ExecuteScalarAsync(ct) as string, "Exclusive", StringComparison.Ordinal);
        }
        catch (SqlException) { return false; }
    }

    /// <summary>Closes the lock connection, which releases the lock, and disposes the internal gate.</summary>
    /// <returns>A task that completes when the connection has been closed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_cn is not null) await _cn.DisposeAsync();
        _gate.Dispose();
    }
}
