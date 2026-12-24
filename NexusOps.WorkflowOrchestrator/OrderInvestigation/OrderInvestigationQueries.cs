namespace NexusOps.WorkflowOrchestrator.OrderInvestigation;

/// <summary>
/// The queries behind the periodic check and the clean-up of investigations (feature 041). They are
/// expressions over <see cref="IQueryable{T}"/>, so the database filters and a test can run the same text
/// over a list. <see cref="Overdue"/> must agree with <see cref="OrderInvestigationLimit.IsOverdue"/>: a
/// test holds them to it.
/// </summary>
public static class OrderInvestigationQueries
{
    /// <summary>The most references one check reads.</summary>
    public const int MaxOverdue = 500;

    /// <summary>The references of overdue investigations, oldest first, at most <see cref="MaxOverdue"/>.</summary>
    public static IQueryable<Guid> Overdue(IQueryable<OrderInvestigationSagaState> investigations, OrderInvestigationLimit limit, DateTimeOffset now)
    {
        var investigating = nameof(OrderInvestigationSaga.Investigating);
        var cut = now - limit.TimeLimit;
        // An open investigation gets its full limit from the orchestrator's start.
        var armed = now >= limit.StartedAt + limit.TimeLimit;

        return investigations
            .Where(x => armed && x.CurrentState == investigating && x.StartedAt <= cut)
            .OrderBy(x => x.StartedAt).ThenBy(x => x.CorrelationId)
            .Select(x => x.CorrelationId)
            .Take(MaxOverdue);
    }

    /// <summary>
    /// The ended investigations whose retention time has passed: those that ended at or before
    /// <paramref name="cut"/>. One without an end time counts from its start.
    /// <para>
    /// Never put <c>Take(n)</c> directly before <c>ExecuteDelete</c>: the database then checks these
    /// conditions only once, before it waits for a row that is being changed (research D1).
    /// </para>
    /// </summary>
    public static IQueryable<OrderInvestigationSagaState> DueForDeletion(IQueryable<OrderInvestigationSagaState> investigations, DateTimeOffset cut)
    {
        var completed = nameof(OrderInvestigationSaga.Completed);
        var failed = nameof(OrderInvestigationSaga.Failed);

        return investigations.Where(x =>
            (x.CurrentState == completed || x.CurrentState == failed) &&
            (x.CompletedAt ?? x.StartedAt) <= cut);
    }
}
