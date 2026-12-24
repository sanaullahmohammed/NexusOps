using Microsoft.EntityFrameworkCore;

namespace NexusOps.WorkflowOrchestrator.OrderAction;

/// <summary>
/// What the clean-up of ended actions needs from the database (feature 041, research D1). One seam, so that
/// its tests can answer without one.
/// </summary>
public interface IOrderActionRetentionStore
{
    /// <summary>The references of at most <paramref name="most"/> actions that are due for the clean-up.</summary>
    Task<IReadOnlyList<Guid>> FindDueAsync(DateTimeOffset cut, int most, CancellationToken cancellationToken);

    /// <summary>Removes the personal data of those of <paramref name="references"/> that are still due, and returns how many.</summary>
    Task<int> RemovePersonalDataAsync(
        IReadOnlyList<Guid> references, DateTimeOffset cut, DateTimeOffset removedAt, CancellationToken cancellationToken);
}

/// <summary>
/// The one implementation, over <see cref="OrderActionDbContext"/>. It changes the rows directly and does not
/// ask the saga, because nothing is decided. A saga that changes such a row at the same moment gets a
/// concurrency conflict and tries again.
/// </summary>
public sealed class OrderActionRetentionStore(OrderActionDbContext db) : IOrderActionRetentionStore
{
    public async Task<IReadOnlyList<Guid>> FindDueAsync(DateTimeOffset cut, int most, CancellationToken cancellationToken) =>
        await OrderActionQueries.DueForCleanup(db.OrderActions.AsNoTracking(), cut)
            .Select(x => x.CorrelationId).OrderBy(x => x).Take(most)
            .ToListAsync(cancellationToken);

    // The conditions are repeated here, so that the database checks them again on the row it locked (research D1).
    public Task<int> RemovePersonalDataAsync(
        IReadOnlyList<Guid> references, DateTimeOffset cut, DateTimeOffset removedAt, CancellationToken cancellationToken) =>
        OrderActionQueries.DueForCleanup(db.OrderActions.AsNoTracking(), cut)
            .Where(x => references.Contains(x.CorrelationId))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.RequestedByIssuer, (string?)null)
                .SetProperty(x => x.RequestedBySubject, (string?)null)
                .SetProperty(x => x.RequestedByName, (string?)null)
                .SetProperty(x => x.DecidedByIssuer, (string?)null)
                .SetProperty(x => x.DecidedBySubject, (string?)null)
                .SetProperty(x => x.DecidedByName, (string?)null)
                .SetProperty(x => x.Reason, (string?)null)
                .SetProperty(x => x.RejectionReason, (string?)null)
                .SetProperty(x => x.PersonalDataRemovedAt, removedAt), cancellationToken);
}
