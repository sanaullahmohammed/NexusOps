using NexusOps.Contracts.Dtos;

namespace NexusOps.WorkflowOrchestrator.OrderAction;

/// <summary>The waiting actions' count and the oldest request among them.</summary>
public sealed record PendingBacklog(int Count, DateTimeOffset? OldestRequestedAt);

/// <summary>
/// The queries behind the periodic check, the list (feature 032, research D1, D8, D15) and the clean-up
/// (feature 041). They are
/// expressions over <see cref="IQueryable{T}"/>, so the database filters and a test can run the same
/// text over a list. Each of the first four takes the policy and the time, and must agree with
/// <see cref="OrderActionDeadlines.IsOverdue"/>: a test holds them to it.
/// </summary>
public static class OrderActionQueries
{
    /// <summary>The most references one check reads.</summary>
    public const int MaxOverdue = 500;

    /// <summary>The most actions the list shows.</summary>
    public const int MaxListed = 50;

    private static readonly string Validating = nameof(OrderActionSaga.Validating);
    private static readonly string AwaitingApproval = nameof(OrderActionSaga.AwaitingApproval);
    private static readonly string Executing = nameof(OrderActionSaga.Executing);

    /// <summary>The references of overdue actions, oldest request first, at most <see cref="MaxOverdue"/>.</summary>
    public static IQueryable<Guid> Overdue(IQueryable<OrderActionSagaState> actions, OrderActionDeadlines deadlines, DateTimeOffset now)
    {
        var validating = Validating;
        var waiting = AwaitingApproval;
        var executing = Executing;
        var validationCut = now - deadlines.ValidationTimeout;
        var executionCut = now - deadlines.ExecutionTimeout;
        var windowMinutes = deadlines.ApprovalWindow.TotalMinutes;
        // An executing action gets its full limit from the orchestrator's start (data-model.md §3).
        var armed = now >= deadlines.StartedAt + deadlines.ExecutionTimeout;

        return actions
            .Where(x =>
                (x.CurrentState == validating && x.RequestedAt <= validationCut) ||
                (x.CurrentState == waiting && (x.ApprovalExpiresAt ?? x.RequestedAt.AddMinutes(windowMinutes)) <= now) ||
                (armed && x.CurrentState == executing && (x.DecidedAt ?? x.RequestedAt) <= executionCut))
            .OrderBy(x => x.RequestedAt).ThenBy(x => x.CorrelationId)
            .Select(x => x.CorrelationId)
            .Take(MaxOverdue);
    }

    /// <summary>The actions that wait for a decision and can still get one.</summary>
    public static IQueryable<OrderActionSagaState> Pending(IQueryable<OrderActionSagaState> actions, OrderActionDeadlines deadlines, DateTimeOffset now)
    {
        var waiting = AwaitingApproval;
        var windowCut = now - deadlines.ApprovalWindow;
        return actions.Where(x =>
            x.CurrentState == waiting &&
            ((x.ApprovalExpiresAt != null && x.ApprovalExpiresAt > now) ||
             (x.ApprovalExpiresAt == null && x.RequestedAt > windowCut)));
    }

    /// <summary>One page of <see cref="Pending"/>: oldest request first, at most <see cref="MaxListed"/> + 1 rows, so the caller can tell that the list is cut off.</summary>
    public static IQueryable<OrderActionSagaState> PendingPage(IQueryable<OrderActionSagaState> actions, OrderActionDeadlines deadlines, DateTimeOffset now) =>
        Pending(actions, deadlines, now)
            .OrderBy(x => x.RequestedAt).ThenBy(x => x.CorrelationId)
            .Take(MaxListed + 1);

    /// <summary>The count and the oldest request of <see cref="Pending"/>. There is no row if nothing waits.</summary>
    public static IQueryable<PendingBacklog> Backlog(IQueryable<OrderActionSagaState> actions, OrderActionDeadlines deadlines, DateTimeOffset now) =>
        Pending(actions, deadlines, now)
            .GroupBy(_ => 1)
            .Select(g => new PendingBacklog(g.Count(), g.Min(x => x.RequestedAt)));

    /// <summary>
    /// The ended actions that still hold personal data although their retention time has passed (feature
    /// 041, FR-010, FR-013, FR-014, data-model.md section 1): those that ended at or before
    /// <paramref name="cut"/>. One that needs reconciliation waits for the operator's note, and counts from it.
    /// <para>
    /// Never put <c>Take(n)</c> directly before <c>ExecuteUpdate</c>: the database then checks these
    /// conditions only once, before it waits for a row that is being changed, and removes the data of an
    /// action that a late result has just corrected (research D1, seen in a trial).
    /// </para>
    /// </summary>
    public static IQueryable<OrderActionSagaState> DueForCleanup(IQueryable<OrderActionSagaState> actions, DateTimeOffset cut)
    {
        var completed = nameof(OrderActionSaga.Completed);
        var rejected = nameof(OrderActionSaga.Rejected);
        var expired = nameof(OrderActionSaga.Expired);
        var failed = nameof(OrderActionSaga.Failed);

        return actions.Where(x =>
            x.PersonalDataRemovedAt == null &&
            (x.CurrentState == completed || x.CurrentState == rejected || x.CurrentState == expired || x.CurrentState == failed) &&
            (x.CompletedAt ?? x.DecidedAt ?? x.RequestedAt) <= cut &&
            (x.ExecutionOutcome != OrderActionExecutionOutcome.RequiresReconciliation ||
             (x.ReconciledAt != null &&
              x.ReconciledAt >= (x.CompletedAt ?? x.DecidedAt ?? x.RequestedAt) &&
              x.ReconciledAt <= cut)));
    }
}
