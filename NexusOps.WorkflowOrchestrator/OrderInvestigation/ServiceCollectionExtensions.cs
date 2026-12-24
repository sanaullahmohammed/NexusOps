using MassTransit;
using NexusOps.Contracts.Messages;

namespace NexusOps.WorkflowOrchestrator.OrderInvestigation;

/// <summary>
/// The registration seam between the host and this feature's Order-specific saga
/// (research.md Decision 5). It is NOT the only thing in the host that references this saga:
/// <c>Program.cs</c> also names <c>OrderInvestigationDbContext</c> (<c>AddNpgsqlDbContext</c>,
/// <c>MigrateAsync</c>) and <c>OrderInvestigationSagaState</c> (<c>Exclude&lt;T&gt;</c> and a
/// manual <c>ReceiveEndpoint</c> with <c>UseEntityFrameworkOutbox</c>), and this saga's EF
/// migrations live in the project-root <c>Migrations/</c> folder, typed against
/// <c>OrderInvestigationDbContext</c>. Deleting this folder therefore needs those edits too,
/// and no such deletion is recorded as having been run (ISSUES.md QUA-7).
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IBusRegistrationConfigurator AddOrderInvestigationSaga(this IBusRegistrationConfigurator configurator, IConfiguration configuration)
    {
        // The time limit, the retention time and how often both are checked (feature 041). Registered here
        // and not in Program.cs, so the one registration call still brings everything this saga needs; the
        // configurator is an IServiceCollection.
        var services = (IServiceCollection)configurator;
        services.AddOrderInvestigationLifecycle(configuration);
        services.AddScoped<IOrderInvestigationStore, OrderInvestigationStore>();
        services.AddHostedService<OrderInvestigationSweep>();
        services.AddHostedService<OrderInvestigationCleanup>();

        configurator.AddSagaStateMachine<OrderInvestigationSaga, OrderInvestigationSagaState>()
            .EntityFrameworkRepository(r =>
            {
                r.ConcurrencyMode = ConcurrencyMode.Optimistic;
                r.ExistingDbContext<OrderInvestigationDbContext>();
                r.UsePostgres();
            });

        // This saga's Initially(When(Requested)) publishes BeginInvestigationFanOut while consuming
        // the initial request -- without the transactional outbox, that publish is visible to
        // consumers before this SaveChanges commits, letting a fast OrderFindingReported reply race
        // ahead of the saga row it needs to attach to (008-order-investigation-outbox research.md
        // Decision 2; the identical problem OrderActionSaga was already fixed for in feature 006).
        // No UseBusOutbox() here: that opts into BusOutboxDeliveryService, a background poller for
        // publishes made *outside* a consume context -- this saga's only publish
        // (BeginInvestigationFanOut) is always inside one, delivered inline by the endpoint-level
        // UseEntityFrameworkOutbox<T>(context) configured in Program.cs instead. OrderAction's own
        // registration DOES still call UseBusOutbox() -- deliberately kept there, not duplicated
        // here: OrderInvestigationDbContext and OrderActionDbContext share the same physical
        // InboxState/OutboxState/OutboxMessage tables (research.md Decision 4), and a background
        // delivery service is scoped per-table, not per-context, so exactly one of the two
        // registrations should run it -- OrderAction's, since it's the one that actually owns those
        // tables' lifecycle (its migration creates them). DisableInboxCleanupService() here for the
        // same reason: OrderActionDbContext's own InboxCleanupService<OrderActionDbContext> already
        // cleans those rows regardless of which context wrote them; a second cleanup service here
        // would just poll the same rows redundantly.
        configurator.AddEntityFrameworkOutbox<OrderInvestigationDbContext>(o =>
        {
            o.UsePostgres();
            o.DisableInboxCleanupService();
        });

        configurator.AddConsumer<InvestigationFanOutConsumer>();

        configurator.AddRequestClient<RequestOrderFinding>();
        configurator.AddRequestClient<RequestInventoryFinding>();
        configurator.AddRequestClient<RequestProductFinding>();

        return configurator;
    }
}
