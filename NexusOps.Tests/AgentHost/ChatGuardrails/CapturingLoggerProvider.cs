using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace NexusOps.Tests.AgentHost.ChatGuardrails;

/// <summary>Captures every log entry (message, structured state, exception) for feature 018's log assertions.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider, ILoggerFactory
{
    public sealed record Entry(string Category, LogLevel Level, string Message, IReadOnlyList<KeyValuePair<string, object?>> State, Exception? Exception);

    private readonly ConcurrentQueue<Entry> _entries = new();
    private readonly ConcurrentQueue<string> _scopes = new();

    public IReadOnlyList<Entry> Entries => [.. _entries];

    /// <summary>The text of every scope that was opened (feature 043).</summary>
    public IReadOnlyList<string> Scopes => [.. _scopes];

    public IEnumerable<Entry> Named(string eventName) => Entries.Where(e => e.Message.StartsWith(eventName, StringComparison.Ordinal));

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, _entries, _scopes);

    public void AddProvider(ILoggerProvider provider) { }

    public void Dispose() { }

    private sealed class CapturingLogger(string category, ConcurrentQueue<Entry> entries, ConcurrentQueue<string> scopes) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            scopes.Enqueue(state is IEnumerable<KeyValuePair<string, object?>> values ? string.Join(' ', values) : state.ToString() ?? "");
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            // Copied now: the extended logging generator passes a pooled state object that is
            // cleared and reused once this call returns.
            IReadOnlyList<KeyValuePair<string, object?>> pairs = state is IEnumerable<KeyValuePair<string, object?>> values ? [.. values] : [];
            entries.Enqueue(new Entry(category, logLevel, formatter(state, exception), pairs, exception));
        }
    }
}
