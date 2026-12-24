using MassTransit;
using NexusOps.Contracts.Messages;

namespace NexusOps.WorkflowOrchestrator.OrderAction;

/// <summary>
/// The registration seam between the host and this feature's Order-action-specific saga
/// (mirrors <c>OrderInvestigation/ServiceCollectionExtensions.cs</c>'s role for feature 005).
/// It is NOT the only thing in the host that references this saga: <c>Program.cs</c> also names
/// <c>OrderActionDbContext</c> (<c>AddNpgsqlDbContext</c>, <c>MigrateAsync</c>) and
/// <c>OrderActionSagaState</c> (<c>Exclude&lt;T&gt;</c> and a manual <c>ReceiveEndpoint</c> with
/// <c>UseEntityFrameworkOutbox</c>). Deleting this folder also needs those edits, and would
/// silently stop cleanup of the inbox table shared with <c>OrderInvestigation</c>, whose own
/// registration disables its inbox cleanup service on the strength of this one's. No such
/// deletion is recorded as having been run (ISSUES.md QUA-7).
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IBusRegistrationConfigurator AddOrderActionSaga(this IBusRegistrationConfigurator configurator, IConfiguration configuration)
    {
        // The saga counts an action it cannot confirm (feature 030). Registered here and not in
        // Program.cs, so the one registration call still brings everything this saga needs; the
        // configurator is an IServiceCollection.
        var services = (IServiceCollection)configurator;
        services.AddOrderActionMetrics();

        // Deadlines (feature 032): the settings and policy, the reader the periodic check and the
        // list use, the check itself and the list's consumer. The hosted service takes the policy, so
        // its start time is the moment the host starts.
        services.AddOrderActionLifecycle(configuration);
        services.AddScoped<IOrderActionReader, OrderActionReader>();
        services.AddHostedService<OrderActionDeadlineSweep>();

        // The clean-up of ended actions (feature 041), a service of its own, so that it can neither delay
        // nor stop the check of the deadlines.
        services.AddScoped<IOrderActionRetentionStore, OrderActionRetentionStore>();
        services.AddHostedService<OrderActionCleanup>();

        configurator.AddSagaStateMachine<OrderActionSaga, OrderActionSagaState>()
            .EntityFrameworkRepository(r =>
            {
                r.ConcurrencyMode = ConcurrencyMode.Optimistic;
                r.ExistingDbContext<OrderActionDbContext>();
                r.UsePostgres();
            });

        // This saga publishes side-effecting commands (BeginOrderActionExecution ultimately drives
        // real order/inventory mutations), unlike feature 005's read-only saga -- a redelivered
        // message here must not be able to double-execute a mutation. The transactional outbox ties
        // the saga's own state commit and its outbound publish to one transaction (research.md
        // Decision 6).
        configurator.AddEntityFrameworkOutbox<OrderActionDbContext>(o =>
        {
            o.UsePostgres();
            o.UseBusOutbox();
        });

        configurator.AddConsumer<OrderActionValidationConsumer>();
        configurator.AddConsumer<OrderActionExecutionConsumer>();
        configurator.AddConsumer<PendingOrderActionsConsumer>();

        // Self-contained: this saga declares its own dependency on the shared RequestOrderFinding
        // contract rather than relying on OrderInvestigation's registration of the same client,
        // so this one registration does not depend on OrderInvestigation's -- one real decoupling
        // step, not full independent deletability (see the class summary and ISSUES.md QUA-7),
        // even though it reuses 005's request/response contract for validation (research.md
        // Decision 1).
        configurator.AddRequestClient<RequestOrderFinding>();
        configurator.AddRequestClient<ExecuteOrderMutation>();
        configurator.AddRequestClient<ExecuteInventoryRestock>();
        configurator.AddRequestClient<CompensateOrderMutation>();

        return configurator;
    }
}
