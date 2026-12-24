using Microsoft.EntityFrameworkCore;

namespace NexusOps.WorkflowOrchestrator.OrderInvestigation;

/// <summary>
/// What the periodic check and the clean-up need from the database (feature 041). One seam, so that their
/// tests can answer without one.
/// </summary>
public interface IOrderInvestigationStore
{
    /// <summary>The references of overdue investigations, at most <see cref="OrderInvestigationQueries.MaxOverdue"/>.</summary>
    Task<IReadOnlyList<Guid>> ReadOverdueAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>The references of at most <paramref name="most"/> investigations that ended at or before <paramref name="cut"/>.</summary>
    Task<IReadOnlyList<Guid>> FindDueForDeletionAsync(DateTimeOffset cut, int most, CancellationToken cancellationToken);

    /// <summary>Deletes those of <paramref name="references"/> that are still due, and returns how many.</summary>
    Task<int> DeleteAsync(IReadOnlyList<Guid> references, DateTimeOffset cut, CancellationToken cancellationToken);
}

/// <summary>The one implementation, over <see cref="OrderInvestigationDbContext"/>, without change tracking.</summary>
public sealed class OrderInvestigationStore(OrderInvestigationDbContext db, OrderInvestigationLimit limit) : IOrderInvestigationStore
{
    private IQueryable<OrderInvestigationSagaState> Investigations => db.Investigations.AsNoTracking();

    public async Task<IReadOnlyList<Guid>> ReadOverdueAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        await OrderInvestigationQueries.Overdue(Investigations, limit, now).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> FindDueForDeletionAsync(DateTimeOffset cut, int most, CancellationToken cancellationToken) =>
        await OrderInvestigationQueries.DueForDeletion(Investigations, cut)
            .Select(x => x.CorrelationId).OrderBy(x => x).Take(most)
            .ToListAsync(cancellationToken);

    // The conditions are repeated here, so that the database checks them again on the row it locked (research D1).
    public Task<int> DeleteAsync(IReadOnlyList<Guid> references, DateTimeOffset cut, CancellationToken cancellationToken) =>
        OrderInvestigationQueries.DueForDeletion(Investigations, cut)
            .Where(x => references.Contains(x.CorrelationId))
            .ExecuteDeleteAsync(cancellationToken);
}
