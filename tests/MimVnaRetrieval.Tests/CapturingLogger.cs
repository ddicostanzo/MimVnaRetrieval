using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace MimVnaRetrieval.Tests;

/// <summary>One line a <see cref="CapturingLogger{T}"/> received: its level, its formatted text and its exception, if any.</summary>
internal sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

/// <summary>
/// A logger that keeps every line it receives, so a test can assert a line that is the only record of an event (a refused
/// update writes nothing to the database). Each instance has its own list, and a test may read it while a worker writes.
/// </summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    /// <summary>Every line received so far, in order.</summary>
    public LogEntry[] Entries => _entries.ToArray();

    /// <summary>The formatted text of the lines received at <paramref name="level"/>, in order.</summary>
    public string[] At(LogLevel level) => _entries.Where(e => e.Level == level).Select(e => e.Message).ToArray();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        _entries.Enqueue(new LogEntry(logLevel, formatter(state, exception), exception));
}
