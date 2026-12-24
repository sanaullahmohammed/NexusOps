using MassTransit;
using Microsoft.Extensions.Options;
using NexusOps.Contracts.Messages;
using NexusOps.WorkflowOrchestrator.Hosting;

namespace NexusOps.WorkflowOrchestrator.OrderAction;

/// <summary>
/// The periodic check for overdue actions (feature 032, FR-002, FR-027, research D1). It checks when the
/// orchestrator starts and then every <c>OrderAction:SweepIntervalSeconds</c>. One check reads how many
/// actions wait (for the gauges), reads the references of the overdue ones, and publishes one
/// <see cref="OrderActionOverdue"/> for each. It never changes a row: the saga receives the message,
/// compares the action's own deadline with the clock, and decides. <see cref="PeriodicCheck"/> bounds its
/// calls and keeps a failure inside one check.
/// <para>
/// It publishes through the singleton <see cref="IBus"/>, never the scoped <c>IPublishEndpoint</c>, which
/// goes through the bus outbox and would keep the message for a <c>SaveChanges</c> that never comes.
/// </para>
/// </summary>
public sealed class OrderActionDeadlineSweep(
    IServiceScopeFactory scopes,
    IBus bus,
    IOptions<OrderActionLifecycleOptions> options,
    OrderActionDeadlines deadlines,
    OrderActionMetrics metrics,
    TimeProvider clock,
    ILogger<OrderActionDeadlineSweep> logger) : PeriodicCheck(scopes)
{
    /// <summary>How long an <see cref="OrderActionOverdue"/> may wait in the queue. A stale one does no harm, and a long life lets a redelivery after a crash still send the notification (research D12).</summary>
    public static readonly TimeSpan MessageTimeToLive = TimeSpan.FromHours(1);

    // Held so that the policy's start time is the moment the host starts, not the moment of the first message.
    private readonly OrderActionDeadlines _deadlines = deadlines;

    protected override TimeSpan Interval => TimeSpan.FromSeconds(options.Value.SweepIntervalSeconds);

    protected override void LogFailure(string exceptionType) => OrderActionSagaLog.SweepFailed(logger, exceptionType);

    protected override async Task CheckOnceAsync(CheckContext check)
    {
        // One reading of the clock for the whole check.
        var now = clock.GetUtcNow();
        var reader = check.Services.GetRequiredService<IOrderActionReader>();

        PendingBacklog backlog;
        try
        {
            backlog = await check.CallAsync(ct => reader.ReadBacklogAsync(now, ct)).ConfigureAwait(false);
        }
        catch
        {
            // No reading is not "nothing waits": the gauges report nothing until a check reads again.
            metrics.SetBacklog(null);
            throw;
        }

        metrics.SetBacklog(backlog);

        var due = await check.CallAsync(ct => reader.ReadOverdueAsync(now, ct)).ConfigureAwait(false);
        if (due.Count == 0) return;

        OrderActionSagaLog.Sweep(logger, due.Count);
        foreach (var reference in due)
        {
            // The first publish that fails ends the check: a refused or hanging bus would otherwise
            // cost one bound per reference.
            await check.CallOutsideScopeAsync(ct => bus.Publish(
                new OrderActionOverdue(reference),
                Pipe.Execute<PublishContext<OrderActionOverdue>>(c => c.TimeToLive = MessageTimeToLive),
                ct)).ConfigureAwait(false);
        }
    }
}
