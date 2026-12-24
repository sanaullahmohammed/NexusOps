using MassTransit;
using NexusOps.Contracts.Bus;
using NexusOps.Messaging;
using NexusOps.WorkflowOrchestrator.OrderAction;
using NexusOps.WorkflowOrchestrator.OrderInvestigation;

namespace NexusOps.WorkflowOrchestrator.Messaging;

/// <summary>The orchestrator's bus registration (feature 028): both sagas, under its own broker identity.</summary>
public static class WorkflowOrchestratorBus
{
    /// <summary>
    /// Stops a receive endpoint publishing <c>Fault&lt;T&gt;</c> events (feature 030, D8). No participant may
    /// configure the <c>MassTransit:Fault--…</c> exchanges, and nothing consumes <c>Fault&lt;T&gt;</c>; a refused
    /// declare there closes the receive channel and the message loops instead of reaching <c>_error</c>. A
    /// request's fault still goes to its response or fault address, and the retry policy and outboxes are
    /// unchanged.
    /// </summary>
    public static void DisableFaultPublishing(IReceiveEndpointConfigurator endpoint) =>
        NexusOpsBusExtensions.DisableFaultPublishing(endpoint);

    /// <summary>The retry intervals of every receive endpoint: 50, 100, 200 and 500 ms.</summary>
    public static IReadOnlyList<TimeSpan> RetryIntervals { get; } =
    [
        TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100),
        TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500)
    ];

    public static IServiceCollection AddWorkflowOrchestratorBus(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMassTransit(x =>
        {
            x.AddOrderInvestigationSaga(configuration);
            x.AddOrderActionSaga(configuration);

            // Reaches the endpoints ConfigureEndpoints creates, not the two manual ones below.
            x.DisableFaultPublishingOnConfiguredEndpoints();

            x.UsingRabbitMq((context, cfg) =>
            {
                cfg.UseNexusOpsHost(BusParticipant.WorkflowOrchestrator, configuration);

                // Retry a transient failure (including a saga optimistic-concurrency conflict, which
                // surfaces as a DbUpdateConcurrencyException from the EF Core repository) a few times
                // before it falls through to the broker's own redelivery/dead-letter handling.
                cfg.UseMessageRetry(r => r.Intervals(RetryIntervals.ToArray()));

                // Excludes OrderActionSagaState and OrderInvestigationSagaState from this sweep's
                // auto-discovery -- a filter scoped to this one ConfigureEndpoints call, not a type-level
                // [ExcludeFromConfigureEndpoints] attribute (an earlier version of this fix used the
                // attribute; it unconditionally excluded the saga from every registration context
                // project-wide, including MassTransit's own test harness in NexusOps.Tests, which broke all
                // of it silently until the suite was re-run). Both endpoints are configured manually below
                // instead, so each can carry its own UseEntityFrameworkOutbox.
                cfg.ConfigureEndpoints(context, x =>
                {
                    x.Exclude<OrderActionSagaState>();
                    x.Exclude<OrderInvestigationSagaState>();
                });

                // UseBusOutbox() (configured in OrderAction/ServiceCollectionExtensions.cs) only covers
                // ISendEndpointProvider/IPublishEndpoint calls made OUTSIDE of a consume context -- per
                // MassTransit's own doc comment on IEntityFrameworkOutboxConfigurator.UseBusOutbox, it
                // explicitly does not apply "when consuming messages". OrderActionSaga.Publish(...) calls
                // (e.g. BeginOrderActionExecution on Approve) run *inside* a consume context, so without a
                // receive-endpoint-level outbox, a retried DbUpdateConcurrencyException on the saga's own
                // SaveChanges does not roll back a Publish that already reached the broker -- two
                // concurrent Approve attempts could each publish BeginOrderActionExecution once, even
                // though only one attempt's state transition ultimately commits. UseEntityFrameworkOutbox
                // only has an IReceiveEndpointConfigurator overload (not a bus-wide one), so the saga's
                // endpoint is configured manually here, ensuring every publish made while consuming on this
                // one endpoint shares the saga's own SaveChanges transaction.
                cfg.ReceiveEndpoint("OrderActionSagaState", e =>
                {
                    DisableFaultPublishing(e);
                    e.UseEntityFrameworkOutbox<OrderActionDbContext>(context);
                    e.ConfigureSaga<OrderActionSagaState>(context);
                });

                // Same reasoning as OrderActionSagaState above, closing the identical race for feature 005's
                // saga (008-order-investigation-outbox research.md Decision 2): Initially(When(Requested))'s
                // Publish(BeginInvestigationFanOut) runs inside a consume context, so without a
                // receive-endpoint-level outbox it can reach the broker -- and a reply to it can come back
                // and be discarded by OnMissingInstance -- before this SaveChanges has actually committed
                // the new saga row.
                cfg.ReceiveEndpoint("OrderInvestigationSagaState", e =>
                {
                    DisableFaultPublishing(e);
                    e.UseEntityFrameworkOutbox<OrderInvestigationDbContext>(context);
                    e.ConfigureSaga<OrderInvestigationSagaState>(context);
                });
            });
        });

        return services;
    }
}
