using System.Collections.Concurrent;
using NexusOps.WorkflowOrchestrator.OrderInvestigation;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// The investigations' store over a list, for the periodic check and the clean-up (feature 041). It runs
/// the same expressions as the database does. A hook makes a call fail or hang.
/// </summary>
public sealed class InMemoryInvestigationStore(OrderInvestigationLimit limit) : IOrderInvestigationStore
{
    public List<OrderInvestigationSagaState> Rows { get; } = [];

    /// <summary>Called before each call, with its name: <c>overdue</c>, <c>find</c> or <c>change</c>.</summary>
    public Func<string, CancellationToken, Task>? Before { get; set; }

    public ConcurrentQueue<(string Call, int Size)> Calls { get; } = [];

    public ConcurrentQueue<DateTimeOffset> Cuts { get; } = [];

    public async Task<IReadOnlyList<Guid>> ReadOverdueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (Before is { } hook) await hook("overdue", cancellationToken);
        Guid[] found = [.. OrderInvestigationQueries.Overdue(Rows.AsQueryable(), limit, now)];
        Calls.Enqueue(("overdue", found.Length));
        return found;
    }

    public async Task<IReadOnlyList<Guid>> FindDueForDeletionAsync(DateTimeOffset cut, int most, CancellationToken cancellationToken)
    {
        if (Before is { } hook) await hook("find", cancellationToken);
        Cuts.Enqueue(cut);
        Guid[] found = [.. OrderInvestigationQueries.DueForDeletion(Rows.AsQueryable(), cut).Select(x => x.CorrelationId).Take(most)];
        Calls.Enqueue(("find", found.Length));
        return found;
    }

    public async Task<int> DeleteAsync(IReadOnlyList<Guid> references, DateTimeOffset cut, CancellationToken cancellationToken)
    {
        if (Before is { } hook) await hook("change", cancellationToken);
        Cuts.Enqueue(cut);
        var due = OrderInvestigationQueries.DueForDeletion(Rows.AsQueryable(), cut).Select(x => x.CorrelationId).ToHashSet();
        due.IntersectWith(references);
        var removed = Rows.RemoveAll(x => due.Contains(x.CorrelationId));
        Calls.Enqueue(("change", removed));
        return removed;
    }
}
