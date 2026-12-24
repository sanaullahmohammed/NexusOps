using NexusOps.Contracts.Messages;

namespace NexusOps.Contracts.Bus;

/// <summary>
/// The single source of every bus participant's rights (feature 028, <c>data-model.md</c>): for each
/// message type, who may send it, how, and which endpoints consume it. The rights generator in
/// <c>NexusOps.Messaging</c> turns it into one RabbitMQ permission entry per participant.
/// </summary>
/// <remarks>
/// This declaration is <b>domain-bound</b>: it names the e-commerce message types, so it is one more
/// surface to carry in a domain pack (Constitution Principle V, ISSUES.md QUA-7). It sits beside the
/// contracts it describes rather than in <c>AppHost.cs</c>, which gains only a generic loop over
/// <see cref="BusParticipant.All"/>.
/// <para>
/// To add a message type, add one row. <c>BusDeclarationCoverageTests</c> fails until you do, naming
/// the type, and the rights snapshot diff shows which participant gained which right.
/// </para>
/// </remarks>
public static class BusDeclaration
{
    /// <summary>The exchange <c>notification-service</c> binds to (pinned by <c>[EntityName]</c> on the message).</summary>
    public const string NotificationExchange = "notification-requested";

    /// <summary>The queue <c>notification-service</c> declares and consumes. Not a MassTransit endpoint, so it has no <c>_skipped</c> name. What the service cannot read, it sets aside in the queue of this name with <c>_error</c>.</summary>
    public const string NotificationQueue = "notification-service.notification-requested";

    private const string OrderActionSagaState = "OrderActionSagaState";
    private const string OrderInvestigationSagaState = "OrderInvestigationSagaState";

    private static ConsumerEndpoint Endpoint(string name, string owner) => new(name, owner);

    private static readonly ConsumerEndpoint OrchActionSaga = Endpoint(OrderActionSagaState, BusParticipant.WorkflowOrchestrator);
    private static readonly ConsumerEndpoint OrchInvestigationSaga = Endpoint(OrderInvestigationSagaState, BusParticipant.WorkflowOrchestrator);

    /// <summary>One row per published or requested message type. Endpoint names are what MassTransit's <c>DefaultEndpointNameFormatter</c> gives the consumer, or the manual saga endpoint's name.</summary>
    public static IReadOnlyList<MessageRoute> Routes { get; } =
    [
        // Human authority: only the agent host, which holds the authenticated caller's identity.
        new(typeof(InvestigateOrderRootCause), TrustClass.HumanAuthority, BusParticipant.AgentHost, RouteKind.Request, [OrchInvestigationSaga]),
        new(typeof(RequestOrderRefund), TrustClass.HumanAuthority, BusParticipant.AgentHost, RouteKind.Request, [OrchActionSaga]),
        new(typeof(RequestOrderCancellation), TrustClass.HumanAuthority, BusParticipant.AgentHost, RouteKind.Request, [OrchActionSaga]),
        new(typeof(ApproveOrderAction), TrustClass.HumanAuthority, BusParticipant.AgentHost, RouteKind.Request, [OrchActionSaga]),
        new(typeof(RejectOrderAction), TrustClass.HumanAuthority, BusParticipant.AgentHost, RouteKind.Request, [OrchActionSaga]),
        new(typeof(ListPendingOrderActions), TrustClass.HumanAuthority, BusParticipant.AgentHost, RouteKind.Request,
            [Endpoint("PendingOrderActions", BusParticipant.WorkflowOrchestrator)]),

        // Execution: only the orchestrator may make a domain service change data or notify anyone.
        new(typeof(ExecuteOrderMutation), TrustClass.Execution, BusParticipant.WorkflowOrchestrator, RouteKind.Request,
            [Endpoint("ExecuteOrderMutation", BusParticipant.OrderService)]),
        new(typeof(CompensateOrderMutation), TrustClass.Execution, BusParticipant.WorkflowOrchestrator, RouteKind.Request,
            [Endpoint("CompensateOrderMutation", BusParticipant.OrderService)]),
        new(typeof(ExecuteInventoryRestock), TrustClass.Execution, BusParticipant.WorkflowOrchestrator, RouteKind.Request,
            [Endpoint("ExecuteInventoryRestock", BusParticipant.InventoryService)]),
        new(typeof(NotificationRequested), TrustClass.Execution, BusParticipant.WorkflowOrchestrator, RouteKind.Publish,
            [Endpoint(NotificationQueue, BusParticipant.NotificationService)]),

        // Internal: the orchestrator's own commands, events and finding requests.
        new(typeof(RequestOrderFinding), TrustClass.Internal, BusParticipant.WorkflowOrchestrator, RouteKind.Request,
            [Endpoint("RequestOrderFinding", BusParticipant.OrderService)]),
        new(typeof(RequestInventoryFinding), TrustClass.Internal, BusParticipant.WorkflowOrchestrator, RouteKind.Request,
            [Endpoint("RequestInventoryFinding", BusParticipant.InventoryService)]),
        new(typeof(RequestProductFinding), TrustClass.Internal, BusParticipant.WorkflowOrchestrator, RouteKind.Request,
            [Endpoint("RequestProductFinding", BusParticipant.ProductService)]),
        new(typeof(BeginActionValidation), TrustClass.Internal, BusParticipant.WorkflowOrchestrator, RouteKind.Publish,
            [Endpoint("OrderActionValidation", BusParticipant.WorkflowOrchestrator)]),
        new(typeof(ActionValidationCompleted), TrustClass.Internal, BusParticipant.WorkflowOrchestrator, RouteKind.Publish, [OrchActionSaga]),
        new(typeof(BeginOrderActionExecution), TrustClass.Internal, BusParticipant.WorkflowOrchestrator, RouteKind.Publish,
            [Endpoint("OrderActionExecution", BusParticipant.WorkflowOrchestrator)]),
        new(typeof(OrderActionExecutionCompleted), TrustClass.Internal, BusParticipant.WorkflowOrchestrator, RouteKind.Publish, [OrchActionSaga]),
        new(typeof(OrderActionOverdue), TrustClass.Internal, BusParticipant.WorkflowOrchestrator, RouteKind.Publish, [OrchActionSaga]),
        new(typeof(BeginInvestigationFanOut), TrustClass.Internal, BusParticipant.WorkflowOrchestrator, RouteKind.Publish,
            [Endpoint("InvestigationFanOut", BusParticipant.WorkflowOrchestrator)]),
        new(typeof(OrderFindingReported), TrustClass.Internal, BusParticipant.WorkflowOrchestrator, RouteKind.Publish, [OrchInvestigationSaga]),
        new(typeof(InventoryFindingReported), TrustClass.Internal, BusParticipant.WorkflowOrchestrator, RouteKind.Publish, [OrchInvestigationSaga]),
        new(typeof(ProductFindingReported), TrustClass.Internal, BusParticipant.WorkflowOrchestrator, RouteKind.Publish, [OrchInvestigationSaga]),
        new(typeof(OrderInvestigationOverdue), TrustClass.Internal, BusParticipant.WorkflowOrchestrator, RouteKind.Publish, [OrchInvestigationSaga]),
    ];

    /// <summary>
    /// Types that are only ever sent to a reply endpoint, never published to a type exchange, so they
    /// need no row. Their rights come from <see cref="RouteKind.Request"/> routes: a request's
    /// consumers may write into the publisher's <c>&lt;publisher&gt;_bus_</c> endpoints.
    /// </summary>
    public static IReadOnlyList<Type> ResponseTypes { get; } =
    [
        typeof(OrderActionDecisionResult),
        typeof(PendingOrderActionList),
        typeof(OrderMutationExecuted),
        typeof(OrderMutationCompensated),
        typeof(InventoryRestockExecuted),
    ];
}
