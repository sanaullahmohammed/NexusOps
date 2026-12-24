using Microsoft.Extensions.Options;

namespace NexusOps.WorkflowOrchestrator.OrderInvestigation;

/// <summary>
/// The only place that computes an investigation's time limit (feature 041, FR-001, FR-002, research D4).
/// The saga and the periodic check's query both go through it, so they cannot disagree.
/// </summary>
public sealed class OrderInvestigationLimit(IOptions<OrderInvestigationLifecycleOptions> options, TimeProvider clock)
{
    /// <summary>The clock when the orchestrator started. Read once: an open investigation gets its full limit from here at the earliest, so that reports that waited can still arrive.</summary>
    public DateTimeOffset StartedAt { get; } = clock.GetUtcNow();

    public TimeSpan TimeLimit { get; } = TimeSpan.FromSeconds(options.Value.TimeLimitSeconds);

    /// <summary>The investigation's deadline, or null for one that has ended.</summary>
    public DateTimeOffset? DeadlineOf(OrderInvestigationSagaState investigation)
    {
        ArgumentNullException.ThrowIfNull(investigation);

        if (investigation.CurrentState != nameof(OrderInvestigationSaga.Investigating)) return null;

        return (investigation.StartedAt > StartedAt ? investigation.StartedAt : StartedAt) + TimeLimit;
    }

    /// <summary>True when the investigation is open and the clock has reached its deadline.</summary>
    public bool IsOverdue(OrderInvestigationSagaState investigation, DateTimeOffset now) =>
        DeadlineOf(investigation) is { } deadline && now >= deadline;
}
