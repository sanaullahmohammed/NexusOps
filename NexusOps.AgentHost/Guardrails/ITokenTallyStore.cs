namespace NexusOps.AgentHost.Guardrails;

/// <summary>
/// The shared daily token tally (feature 018 research D4): per UTC day, one cumulative count per
/// AgentHost instance. Implementations throw on failure; <see cref="DailyTokenBudget"/> decides what
/// an outage means.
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
    /// <summary>
    /// Raises <paramref name="instance"/>'s count for <paramref name="day"/> to
    /// <paramref name="instanceTotal"/> if that is higher, then reads the day back.
    /// </summary>
    Task<TallyReading> PublishAsync(DateOnly day, string instance, long instanceTotal, CancellationToken cancellationToken = default);
}

/// <summary>The day's total across all instances, and the count the store now holds for the caller.</summary>
public readonly record struct TallyReading(long DayTotal, long InstanceTotal);
