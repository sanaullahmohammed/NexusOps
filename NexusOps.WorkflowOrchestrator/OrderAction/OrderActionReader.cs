using Microsoft.EntityFrameworkCore;

namespace NexusOps.WorkflowOrchestrator.OrderAction;

/// <summary>
/// Reads the open order actions for the periodic check and the list (feature 032, research D1). One
/// seam, so the check's and the list's tests can answer without a database.
/// </summary>
public interface IOrderActionReader
{
    /// <summary>The waiting actions' count and oldest request. Never null: nothing waiting reads as <c>(0, null)</c>.</summary>
    Task<PendingBacklog> ReadBacklogAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>The references of overdue actions, at most <see cref="OrderActionQueries.MaxOverdue"/>.</summary>
    Task<IReadOnlyList<Guid>> ReadOverdueAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>The first page of waiting actions, at most <see cref="OrderActionQueries.MaxListed"/> + 1 rows.</summary>
    Task<IReadOnlyList<OrderActionSagaState>> ReadPendingAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>How many actions wait for a decision.</summary>
    Task<int> CountPendingAsync(DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>The one implementation, over <see cref="OrderActionDbContext"/>, without change tracking.</summary>
public sealed class OrderActionReader(OrderActionDbContext db, OrderActionDeadlines deadlines) : IOrderActionReader
{
    private IQueryable<OrderActionSagaState> Actions => db.OrderActions.AsNoTracking();

    public async Task<PendingBacklog> ReadBacklogAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        await OrderActionQueries.Backlog(Actions, deadlines, now).SingleOrDefaultAsync(cancellationToken)
        ?? new PendingBacklog(0, null);

    public async Task<IReadOnlyList<Guid>> ReadOverdueAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        await OrderActionQueries.Overdue(Actions, deadlines, now).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<OrderActionSagaState>> ReadPendingAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        await OrderActionQueries.PendingPage(Actions, deadlines, now).ToListAsync(cancellationToken);

    public Task<int> CountPendingAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        OrderActionQueries.Pending(Actions, deadlines, now).CountAsync(cancellationToken);
}
