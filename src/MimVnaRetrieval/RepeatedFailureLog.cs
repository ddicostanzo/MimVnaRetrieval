namespace MimVnaRetrieval;

/// <summary>
/// Throttles warnings for a failure that repeats every poll (e.g. a file whose ingest keeps hitting a SQL outage):
/// the caller logs on the 1st, 2nd, 4th, 8th... consecutive failure, with the count, instead of every cycle.
/// Keys are compared ignoring case. Not thread-safe; the intake loop is single-threaded.
/// </summary>
public sealed class RepeatedFailureLog
{
    private readonly Dictionary<string, int> _failures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Records one more consecutive failure for <paramref name="key"/>. Returns true when it should be logged (the count is a power of two).</summary>
    /// <param name="key">What failed, for example a file path.</param>
    /// <param name="consecutive">The number of consecutive failures for this key, including this one.</param>
    /// <returns>True for the 1st, 2nd, 4th, 8th, ... consecutive failure; false otherwise.</returns>
    public bool RecordFailure(string key, out int consecutive)
    {
        consecutive = _failures.TryGetValue(key, out var n) ? n + 1 : 1;
        _failures[key] = consecutive;
        return (consecutive & (consecutive - 1)) == 0; // 1, 2, 4, 8, ...
    }

    /// <summary>Resets the count after a success.</summary>
    /// <param name="key">The key that succeeded.</param>
    public void Clear(string key) => _failures.Remove(key);

    /// <summary>Drops entries for keys no longer present (file ingested elsewhere, removed or rejected).</summary>
    /// <param name="present">The keys that still exist; counts for all other keys are forgotten.</param>
    public void Retain(IEnumerable<string> present)
    {
        var keep = new HashSet<string>(present, StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _failures.Keys.Where(k => !keep.Contains(k)).ToList()) _failures.Remove(gone);
    }
}
