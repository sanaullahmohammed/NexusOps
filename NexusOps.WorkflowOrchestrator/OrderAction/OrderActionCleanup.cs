using Microsoft.Extensions.Options;
using NexusOps.WorkflowOrchestrator.Hosting;

namespace NexusOps.WorkflowOrchestrator.OrderAction;

/// <summary>
/// Removes the personal data of actions that ended longer ago than <c>OrderAction:RetentionDays</c>
/// (feature 041, FR-010, FR-019), when the orchestrator starts and then every
/// <c>OrderAction:CleanupIntervalSeconds</c>. The rest of the record stays, so a later decision still gets
/// its answer. What it removes cannot be brought back.
/// </summary>
public sealed class OrderActionCleanup(
    IServiceScopeFactory scopes,
    IOptions<OrderActionLifecycleOptions> options,
    TimeProvider clock,
    ILogger<OrderActionCleanup> logger) : PeriodicCheck(scopes)
{
    protected override TimeSpan Interval => TimeSpan.FromSeconds(options.Value.CleanupIntervalSeconds);

    protected override void LogFailure(string exceptionType) => OrderActionSagaLog.CleanupFailed(logger, exceptionType);

    protected override Task CheckOnceAsync(CheckContext check)
    {
        var now = clock.GetUtcNow();
        var cut = now.AddDays(-options.Value.RetentionDays);
        var store = check.Services.GetRequiredService<IOrderActionRetentionStore>();

        return ChangeInPortionsAsync(
            check,
            ct => store.FindDueAsync(cut, Portion, ct),
            (references, ct) => store.RemovePersonalDataAsync(references, cut, now, ct),
            count => OrderActionSagaLog.PersonalDataRemoved(logger, count));
    }
}
