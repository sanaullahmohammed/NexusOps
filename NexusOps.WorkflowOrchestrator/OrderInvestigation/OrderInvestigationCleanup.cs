using Microsoft.Extensions.Options;
using NexusOps.WorkflowOrchestrator.Hosting;

namespace NexusOps.WorkflowOrchestrator.OrderInvestigation;

/// <summary>
/// Deletes investigations that ended longer ago than <c>OrderInvestigation:RetentionDays</c> (feature 041,
/// FR-009, FR-019), when the orchestrator starts and then every
/// <c>OrderInvestigation:CleanupIntervalSeconds</c>. A report that arrives afterwards finds no
/// investigation and is ignored.
/// </summary>
public sealed class OrderInvestigationCleanup(
    IServiceScopeFactory scopes,
    IOptions<OrderInvestigationLifecycleOptions> options,
    TimeProvider clock,
    ILogger<OrderInvestigationCleanup> logger) : PeriodicCheck(scopes)
{
    protected override TimeSpan Interval => TimeSpan.FromSeconds(options.Value.CleanupIntervalSeconds);

    protected override void LogFailure(string exceptionType) => OrderInvestigationLog.CleanupFailed(logger, exceptionType);

    protected override Task CheckOnceAsync(CheckContext check)
    {
        var cut = clock.GetUtcNow().AddDays(-options.Value.RetentionDays);
        var store = check.Services.GetRequiredService<IOrderInvestigationStore>();

        return ChangeInPortionsAsync(
            check,
            ct => store.FindDueForDeletionAsync(cut, Portion, ct),
            (references, ct) => store.DeleteAsync(references, cut, ct),
            count => OrderInvestigationLog.Deleted(logger, count));
    }
}
