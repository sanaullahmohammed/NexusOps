using NexusOps.Contracts.Identity;

namespace NexusOps.AgentHost.Authentication;

/// <summary>
/// The caller on whose behalf the current chat turn is running (feature 025, research D8). The
/// mutation tools read it to attribute a request, because a tool's arguments come from the model
/// and an identity must never be read from them (E4).
/// </summary>
public interface ICallerContext
{
    /// <summary>The caller of the turn in progress, or null outside one.</summary>
    CallerIdentity? Current { get; }

    /// <summary>Makes <paramref name="caller"/> current until the returned scope is disposed, which restores the previous value.</summary>
    IDisposable Begin(CallerIdentity caller);
}

/// <summary>An <see cref="ICallerContext"/> over an <see cref="AsyncLocal{T}"/>, safe as a singleton.</summary>
public sealed class CallerContext : ICallerContext
{
    private static readonly AsyncLocal<CallerIdentity?> Slot = new();

    public CallerIdentity? Current => Slot.Value;

    public IDisposable Begin(CallerIdentity caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var previous = Slot.Value;
        Slot.Value = caller;
        return new Scope(previous);
    }

    private sealed class Scope(CallerIdentity? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Slot.Value = previous;
        }
    }
}
