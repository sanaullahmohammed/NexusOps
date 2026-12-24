using System.Collections.Concurrent;
using NexusOps.WorkflowOrchestrator.OrderAction;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// The actions' retention store over a list, for the clean-up (feature 041). It decides with the same
/// expression as the database does; <c>RetentionSqlTests</c> covers the statement itself. A hook makes a
/// call fail or hang.
/// </summary>
public sealed class InMemoryRetentionStore : IOrderActionRetentionStore
{
    public List<OrderActionSagaState> Rows { get; } = [];

    /// <summary>Called before each call, with its name: <c>find</c> or <c>change</c>.</summary>
    public Func<string, CancellationToken, Task>? Before { get; set; }

    public ConcurrentQueue<(string Call, int Size)> Calls { get; } = [];

    public ConcurrentQueue<DateTimeOffset> Cuts { get; } = [];

    public ConcurrentQueue<DateTimeOffset> RemovedAt { get; } = [];

    public async Task<IReadOnlyList<Guid>> FindDueAsync(DateTimeOffset cut, int most, CancellationToken cancellationToken)
    {
        if (Before is { } hook) await hook("find", cancellationToken);
        Cuts.Enqueue(cut);
        Guid[] found = [.. OrderActionQueries.DueForCleanup(Rows.AsQueryable(), cut).Select(x => x.CorrelationId).Take(most)];
        Calls.Enqueue(("find", found.Length));
        return found;
    }

    public async Task<int> RemovePersonalDataAsync(
        IReadOnlyList<Guid> references, DateTimeOffset cut, DateTimeOffset removedAt, CancellationToken cancellationToken)
    {
        if (Before is { } hook) await hook("change", cancellationToken);
        Cuts.Enqueue(cut);
        RemovedAt.Enqueue(removedAt);
        var wanted = references.ToHashSet();
        var due = OrderActionQueries.DueForCleanup(Rows.AsQueryable(), cut).Where(x => wanted.Contains(x.CorrelationId)).ToList();
        foreach (var row in due) row.PersonalDataRemovedAt = removedAt;
        Calls.Enqueue(("change", due.Count));
        return due.Count;
    }
}
