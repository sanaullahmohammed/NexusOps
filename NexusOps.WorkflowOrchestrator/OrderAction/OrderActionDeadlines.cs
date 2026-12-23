using Microsoft.Extensions.Options;

namespace NexusOps.WorkflowOrchestrator.OrderAction;

/// <summary>
/// The only place that computes an order action's deadline (feature 032, research D2, data-model.md
/// §3). The saga's gate, the periodic check's query and the list all go through it, so they cannot
/// disagree.
/// </summary>
public sealed class OrderActionDeadlines(IOptions<OrderActionLifecycleOptions> options, TimeProvider clock)
{
    /// <summary>The clock when the orchestrator started. Read once: an executing action gets its full limit from here at the earliest.</summary>
    public DateTimeOffset StartedAt { get; } = clock.GetUtcNow();

    public TimeSpan ApprovalWindow { get; } = TimeSpan.FromMinutes(options.Value.ApprovalWindowMinutes);

    public TimeSpan ExecutionTimeout { get; } = TimeSpan.FromSeconds(options.Value.ExecutionTimeoutSeconds);

    public TimeSpan ValidationTimeout { get; } = TimeSpan.FromSeconds(options.Value.ValidationTimeoutSeconds);

    /// <summary>The action's deadline, or null for an action that has ended.</summary>
    public DateTimeOffset? DeadlineOf(OrderActionSagaState action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (action.CurrentState == nameof(OrderActionSaga.Validating))
            return action.RequestedAt + ValidationTimeout;

        if (action.CurrentState == nameof(OrderActionSaga.AwaitingApproval))
            return action.ApprovalExpiresAt ?? action.RequestedAt + ApprovalWindow;

        if (action.CurrentState == nameof(OrderActionSaga.Executing))
        {
            var decided = action.DecidedAt ?? action.RequestedAt;
            return (decided > StartedAt ? decided : StartedAt) + ExecutionTimeout;
        }

        return null;
    }

    /// <summary>True when the action has a deadline and the clock has reached it.</summary>
    public bool IsOverdue(OrderActionSagaState action, DateTimeOffset now) =>
        DeadlineOf(action) is { } deadline && now >= deadline;
}
