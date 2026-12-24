using NexusOps.AgentHost.Services;

namespace NexusOps.AgentHost.Guardrails;

/// <summary>
/// The daily token tally (feature 018 research D4): per UTC day, one cumulative count per AgentHost
/// instance, kept once for everybody and once for each caller (feature 043 D1). Implementations throw on
/// failure; <see cref="DailyTokenBudget"/> decides what an outage means.
/// </summary>
/// <remarks>
/// Writes are idempotent by design. An instance always sends its whole cumulative total for the day,
/// and the store keeps the highest value it has seen for that instance. A write that timed out on the
/// client but still landed later, a retry, or a duplicate therefore never adds usage twice. (A delta
/// design based on <c>INCRBY</c> was measured live over-counting 2.6x after a Redis stall: abandoned
/// increments queued in the client landed on recovery alongside their re-sends.)
/// </remarks>
public interface ITokenTallyStore
{
    /// <summary>Completes when there is a connection to the store, or throws. It has no time limit of its own.</summary>
    Task ConnectAsync();

    /// <summary>
    /// Raises <paramref name="instance"/>'s count for <paramref name="day"/> to
    /// <paramref name="instanceTotal"/> if that is higher, then reads the day back.
    /// </summary>
    /// <param name="day">The UTC day.</param>
    /// <param name="caller">Whose count, or null for the count of all callers together.</param>
    /// <param name="instance">This AgentHost process.</param>
    /// <param name="instanceTotal">Everything this process has charged on that day.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<TallyReading> PublishAsync(DateOnly day, SessionOwner? caller, string instance, long instanceTotal, CancellationToken cancellationToken = default);
}

/// <summary>
/// The day's total across all instances, the count the store now holds for this instance, and the one it
/// held before the write. The last one shows a store that has lost its data (feature 043 D2).
/// </summary>
public readonly record struct TallyReading(long DayTotal, long InstanceTotal, long Found);
