using MassTransit;
using Microsoft.Extensions.Options;
using NexusOps.Contracts.Messages;
using NexusOps.WorkflowOrchestrator.Hosting;

namespace NexusOps.WorkflowOrchestrator.OrderInvestigation;

/// <summary>
/// The periodic check for investigations whose reports never came (feature 041, FR-001, research D4). It
/// publishes one <see cref="OrderInvestigationOverdue"/> for each overdue one and never changes a row: the
/// saga compares the investigation's own limit with the clock, and decides.
/// <para>
/// It publishes through the singleton <see cref="IBus"/>, never the scoped <c>IPublishEndpoint</c>, which
/// goes through the bus outbox and would keep the message for a <c>SaveChanges</c> that never comes.
/// </para>
/// </summary>
public sealed class OrderInvestigationSweep(
    IServiceScopeFactory scopes,
    IBus bus,
    IOptions<OrderInvestigationLifecycleOptions> options,
    OrderInvestigationLimit limit,
    TimeProvider clock,
    ILogger<OrderInvestigationSweep> logger) : PeriodicCheck(scopes)
{
    /// <summary>How long an <see cref="OrderInvestigationOverdue"/> may wait in the queue. The next check sends another.</summary>
    public static readonly TimeSpan MessageTimeToLive = TimeSpan.FromMinutes(1);

    // Held so that the limit's start time is the moment the host starts, not the moment of the first message.
    private readonly OrderInvestigationLimit _limit = limit;

    protected override TimeSpan Interval => TimeSpan.FromSeconds(options.Value.SweepIntervalSeconds);

    protected override void LogFailure(string exceptionType) => OrderInvestigationLog.SweepFailed(logger, exceptionType);

    protected override async Task CheckOnceAsync(CheckContext check)
    {
        var now = clock.GetUtcNow();
        var store = check.Services.GetRequiredService<IOrderInvestigationStore>();

        foreach (var reference in await check.CallAsync(ct => store.ReadOverdueAsync(now, ct)).ConfigureAwait(false))
        {
            // The first publish that fails ends the check: a refused or hanging bus would otherwise
            // cost one bound per reference.
            await check.CallOutsideScopeAsync(ct => bus.Publish(
                new OrderInvestigationOverdue(reference),
                Pipe.Execute<PublishContext<OrderInvestigationOverdue>>(c => c.TimeToLive = MessageTimeToLive),
                ct)).ConfigureAwait(false);
        }
    }
}
